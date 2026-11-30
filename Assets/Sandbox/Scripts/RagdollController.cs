using UnityEngine;

namespace QuestSandbox {
// Calibrated joint drives for the 12-body rig.
//  PoseSprings   : kinematic pelvis, limbs spring toward the target pose.
//  ActiveRagdoll : dynamic pelvis with a bounded balance assist, impact weakening and automatic recovery.
//  PassiveRagdoll: no drives.
// Strengths scale with body mass so different rigs/sizes respond similarly.
public sealed class RagdollController : MonoBehaviour {
    public PhysicsMode Mode { get; private set; }
    public HumanoidMap Map { get; private set; }
    public bool Fallen { get; private set; }
    public float ImpactFactor { get; private set; } = 1;
    Rigidbody[] bodies; ConfigurableJoint[] joints;
    Quaternion[] startLocal, targetLocal;
    Vector3 anchorPos; Quaternion anchorRot; float restHipsHeight;
    Vector3[] restOffset; Quaternion[] restRotation; // relative to the anchor, for recovery
    float downTimer, recoverTimer; bool recovering;
    Quaternion? headOverride;
    const float BaseSpring = 900f, DampingRatio = .09f, RecoverSeconds = 1.2f;

    public RestPose Rest { get; private set; }
    public CapsuleFit[] Capsules { get; set; }

    public void Init(HumanoidMap map, Rigidbody[] rbs, Quaternion[] restLocal, PhysicsMode mode, RestPose rest) {
        Map = map; Rest = rest; bodies = rbs; Mode = mode;
        startLocal = (Quaternion[])restLocal.Clone();
        targetLocal = (Quaternion[])restLocal.Clone();
        joints = new ConfigurableJoint[rbs.Length];
        for (int i = 1; i < rbs.Length; i++) joints[i] = rbs[i].GetComponent<ConfigurableJoint>();
        var hips = rbs[0].transform;
        anchorPos = hips.position; anchorRot = transform.rotation;
        restHipsHeight = Mathf.Max(.2f, hips.position.y - transform.position.y);
        restOffset = new Vector3[rbs.Length]; restRotation = new Quaternion[rbs.Length];
        for (int i = 0; i < rbs.Length; i++) {
            restOffset[i] = Quaternion.Inverse(anchorRot) * (rbs[i].position - anchorPos);
            restRotation[i] = Quaternion.Inverse(anchorRot) * rbs[i].rotation;
            var events = rbs[i].gameObject.AddComponent<RagdollBodyEvents>(); events.Owner = this;
        }
        if (mode == PhysicsMode.PoseSprings) { rbs[0].isKinematic = true; }
        ApplyDrives(Driven ? SandboxSettings.MuscleStrength : 0);
    }

    // Target local rotations for each body (null entries keep the current target).
    public void SetPose(Quaternion?[] pose) {
        for (int i = 1; i < targetLocal.Length && i < pose.Length; i++) if (pose[i].HasValue) targetLocal[i] = pose[i].Value;
    }
    public void ResetPose() { for (int i = 0; i < targetLocal.Length; i++) targetLocal[i] = startLocal[i]; headOverride = null; }
    public Quaternion RestLocal(Body b) => startLocal[(int)b];
    public Quaternion TargetLocal(Body b) => targetLocal[(int)b];
    // Gaze: desired head local rotation, applied through the head joint drive (no teleporting).
    public void SetHeadOverride(Quaternion? local) => headOverride = local;
    // Small additive motion layered on the pose targets (IdleLife: breathing, sway, glances). Moves the
    // body through the joint drives like any pose, never by setting positions.
    Quaternion[] idle;
    public void SetIdle(Body b, Quaternion offset) {
        if (idle == null) { idle = new Quaternion[bodies.Length]; for (int i = 0; i < idle.Length; i++) idle[i] = Quaternion.identity; }
        idle[(int)b] = offset;
    }
    public bool Driven => Mode == PhysicsMode.PoseSprings || Mode == PhysicsMode.ActiveRagdoll;

    public void OnImpact(float impulse, float relativeSpeed) {
        if (Mode != PhysicsMode.ActiveRagdoll || recovering) return;
        // Light touches keep posture; strong hits (thrown prop, fast push) make the body go limp briefly.
        float severity = Mathf.InverseLerp(4f, 18f, impulse) + Mathf.InverseLerp(2.5f, 6f, relativeSpeed) * .5f;
        if (severity > 0) ImpactFactor = Mathf.Min(ImpactFactor, Mathf.Lerp(1f, .1f, Mathf.Clamp01(severity)));
    }

    // Moves the point the muscles/balance assist hold the pelvis to (stick locomotion). Pose-spring rigs
    // move their kinematic pelvis with it; active ragdolls are pulled along by the balance assist.
    // Passive ragdolls have no anchor and are not moved.
    // Pose-spring rigs move rigidly as one piece: the model root (which carries every bone, the mesh
    // objects and all bodies) is moved in the physics step. Moving only the pelvis left the root and any
    // bones outside the pelvis chain behind, stretching the skin back to the old spot.
    public bool MoveAnchor(Vector3 delta, float yawDegrees) {
        if (!Driven || bodies == null || !bodies[0]) return false;
        if (Mode == PhysicsMode.PoseSprings) { pendingMove += delta; pendingRot = Quaternion.AngleAxis(yawDegrees, Vector3.up) * pendingRot; return true; }
        anchorPos += delta;
        if (Mathf.Abs(yawDegrees) > 1e-4f) anchorRot = Quaternion.AngleAxis(yawDegrees, Vector3.up) * anchorRot;
        return true;
    }
    Vector3 pendingMove; Quaternion pendingRot = Quaternion.identity;
    bool lying; float groundTimer, groundFloor; Collider[] ownColliders;

    // Lifts the whole rig right after creation (before the first physics step) so no fitted capsule
    // starts inside the floor: depenetration from the floor made characters jump on load.
    public void Lift(float dy) {
        if (dy <= 0) return;
        transform.position += Vector3.up * dy; anchorPos += Vector3.up * dy;
        Physics.SyncTransforms();
    }

    // Lie down / stand up (pose-spring rigs): rigid quarter turn about the body's left-right axis.
    public bool SetLying(bool lie) {
        if (Mode != PhysicsMode.PoseSprings || lie == lying) return Mode == PhysicsMode.PoseSprings;
        var right = transform.rotation * (Rest != null ? Rest.Right : Vector3.right);
        pendingRot = Quaternion.AngleAxis(lie ? -90f : 90f, right) * pendingRot; lying = lie;
        return true;
    }
    // Keeps the lowest body collider on the floor for a while (after sit/kneel/lie poses).
    public void GroundFor(float seconds, float floorY) { groundTimer = seconds; groundFloor = floorY; }

    void ApplyGrounding(float dt) {
        if (groundTimer <= 0 || Mode != PhysicsMode.PoseSprings) return;
        groundTimer -= dt;
        if (ownColliders == null) { var list = new System.Collections.Generic.List<Collider>(); foreach (var b in bodies) if (b) list.AddRange(b.GetComponents<Collider>()); ownColliders = list.ToArray(); }
        float min = float.MaxValue; foreach (var c in ownColliders) if (c) min = Mathf.Min(min, c.bounds.min.y);
        if (min == float.MaxValue) return;
        pendingMove.y += Mathf.Clamp((groundFloor + .004f - min) * .25f, -.03f, .03f);
    }

    void ApplyPendingMove() {
        if (pendingMove == Vector3.zero && Quaternion.Angle(pendingRot, Quaternion.identity) < 1e-3f) return;
        var pivot = bodies[0].position;
        var q = pendingRot;
        transform.SetPositionAndRotation(pivot + q * (transform.position - pivot) + pendingMove, q * transform.rotation);
        Physics.SyncTransforms();                       // bodies follow their (moved) transforms this step
        foreach (var rb in bodies) if (rb && !rb.isKinematic) { rb.linearVelocity = q * rb.linearVelocity; rb.angularVelocity = q * rb.angularVelocity; }
        anchorPos = pivot + q * (anchorPos - pivot) + pendingMove; anchorRot = q * anchorRot;
        pendingMove = Vector3.zero; pendingRot = Quaternion.identity;
    }

    public void Recover() {
        if (Mode == PhysicsMode.PassiveRagdoll || Mode == PhysicsMode.PoseSprings) { SnapToRest(); return; }
        recovering = true; recoverTimer = 0; bodies[0].isKinematic = true;
    }

    void SnapToRest() {
        for (int i = 0; i < bodies.Length; i++) {
            bodies[i].linearVelocity = Vector3.zero; bodies[i].angularVelocity = Vector3.zero;
            bodies[i].position = anchorPos + anchorRot * restOffset[i];
            bodies[i].rotation = anchorRot * restRotation[i];
            bodies[i].transform.SetPositionAndRotation(bodies[i].position, bodies[i].rotation);
        }
        ImpactFactor = 1; Fallen = false; downTimer = 0;
    }

    void FixedUpdate() {
        if (bodies == null || !bodies[0]) return;
        float dt = Time.fixedDeltaTime;
        ApplyGrounding(dt);
        ApplyPendingMove();
        ImpactFactor = Mathf.MoveTowards(ImpactFactor, 1, .55f * dt);
        float strength = Driven ? SandboxSettings.MuscleStrength * ImpactFactor : 0;
        if (recovering) strength = Mathf.Max(strength, .9f);
        ApplyDrives(strength);
        if (Mode != PhysicsMode.ActiveRagdoll) return;
        var hips = bodies[0];
        if (recovering) {
            recoverTimer += dt;
            float k = Mathf.Clamp01(recoverTimer / RecoverSeconds);
            var targetPos = anchorPos + anchorRot * restOffset[0];
            var targetRot = anchorRot * restRotation[0];
            hips.MovePosition(Vector3.Lerp(hips.position, targetPos, k * .25f + .02f));
            hips.MoveRotation(Quaternion.Slerp(hips.rotation, targetRot, k * .25f + .02f));
            if (k >= 1) { recovering = false; hips.isKinematic = false; ImpactFactor = 1; Fallen = false; downTimer = 0; }
            return;
        }
        float height = hips.position.y - transform.position.y;
        Fallen = height < restHipsHeight * .55f;
        downTimer = Fallen ? downTimer + dt : 0;
        if (Fallen && downTimer > 2.5f && SandboxSettings.AutoRecover) { Recover(); return; }
        // Balance assist: bounded support force at the pelvis and upright torque on pelvis and chest.
        float assist = SandboxSettings.MuscleStrength * ImpactFactor * ImpactFactor;
        if (assist < .05f || Fallen) return;
        float mass = RigPhysics.TotalMass;
        var target = anchorPos + anchorRot * restOffset[0];
        var error = target - hips.position;
        var horizontal = new Vector3(error.x, 0, error.z);
        var force = new Vector3(0, error.y * 120f - hips.linearVelocity.y * 14f, 0) + (horizontal * 25f - new Vector3(hips.linearVelocity.x, 0, hips.linearVelocity.z) * 6f);
        force = Vector3.ClampMagnitude(force * mass * assist, mass * 12f);
        force.y += mass * -Physics.gravity.y * .9f * Mathf.Clamp01(assist * 2f); // carry most body weight (puppet-style assist)
        hips.AddForce(force);
        Upright(hips, anchorRot * restRotation[0], assist);
        Upright(bodies[(int)Body.Chest], anchorRot * restRotation[(int)Body.Chest], assist * .6f);
    }

    void Upright(Rigidbody rb, Quaternion desired, float assist) {
        var delta = desired * Quaternion.Inverse(rb.rotation);
        delta.ToAngleAxis(out float angle, out Vector3 axis);
        if (angle > 180) angle -= 360;
        if (float.IsNaN(axis.x) || Mathf.Abs(angle) < .01f) return;
        var torque = axis.normalized * (angle * Mathf.Deg2Rad * 60f) - rb.angularVelocity * 8f;
        rb.AddTorque(Vector3.ClampMagnitude(torque * rb.mass * assist, 40f * rb.mass), ForceMode.Force);
    }

    void ApplyDrives(float strength) {
        for (int i = 1; i < joints.Length; i++) {
            var j = joints[i]; if (!j) continue;
            float spring = BaseSpring * bodies[i].mass * strength * (i <= (int)Body.Head ? 1.6f : 1f);
            j.slerpDrive = new JointDrive { positionSpring = spring, positionDamper = spring * DampingRatio, maximumForce = spring > 0 ? spring * 4f : 0 };
            var target = targetLocal[i];
            if (i == (int)Body.Head && headOverride.HasValue) target = headOverride.Value;
            else if (idle != null) target = target * idle[i];
            RigPhysics.SetTargetLocalRotation(j, target, startLocal[i]);
        }
    }
}

public sealed class RagdollBodyEvents : MonoBehaviour {
    public RagdollController Owner;
    void OnCollisionEnter(Collision c) { if (Owner) Owner.OnImpact(c.impulse.magnitude, c.relativeVelocity.magnitude); }
}
}
