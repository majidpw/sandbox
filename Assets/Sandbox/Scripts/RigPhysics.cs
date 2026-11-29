using System.Linq;
using UnityEngine;

namespace QuestSandbox {
public enum PhysicsMode { Static, PoseSprings, ActiveRagdoll, PassiveRagdoll }

// Builds a 12-body articulated rig for common humanoid skeletons:
// fitted capsules, anatomically oriented joint axes, per-joint limits, and
// (in driven modes) slerp drives managed by RagdollController.
// No VaM soft-body solver; collision proxies are separate from visual deformation.
public static class RigPhysics {
    // Twist (angular X) and swing (Y/Z) limits per body, degrees. Hinges use asymmetric X limits.
    struct Limit { public float TwistLow, TwistHigh, SwingY, SwingZ; public bool Hinge; }
    static readonly Limit[] Limits = {
        default, // hips (root)
        new Limit{TwistLow=-20,TwistHigh=20,SwingY=25,SwingZ=25},  // spine
        new Limit{TwistLow=-20,TwistHigh=20,SwingY=20,SwingZ=20},  // chest
        new Limit{TwistLow=-55,TwistHigh=55,SwingY=35,SwingZ=40},  // head
        new Limit{TwistLow=-70,TwistHigh=70,SwingY=85,SwingZ=85},  // upper arm
        new Limit{TwistLow=-135,TwistHigh=5,SwingY=8,SwingZ=30,Hinge=true}, // forearm (elbow flexion negative, see BuildJoint)
        new Limit{TwistLow=-70,TwistHigh=70,SwingY=85,SwingZ=85},
        new Limit{TwistLow=-135,TwistHigh=5,SwingY=8,SwingZ=30,Hinge=true},
        new Limit{TwistLow=-35,TwistHigh=35,SwingY=70,SwingZ=70},  // thigh
        new Limit{TwistLow=-140,TwistHigh=4,SwingY=5,SwingZ=8,Hinge=true},  // shin (knee)
        new Limit{TwistLow=-35,TwistHigh=35,SwingY=70,SwingZ=70},
        new Limit{TwistLow=-140,TwistHigh=4,SwingY=5,SwingZ=8,Hinge=true},
    };
    static readonly float[] MassFraction = {.14f,.12f,.16f,.08f,.03f,.025f,.03f,.025f,.1f,.05f,.1f,.05f};
    // Sign of the PhysX angular-X value for a flexion (rotation about cross(dir, flex)). Verified by
    // RigPhysicsPlayModeTests.KneeFlexesBackward; flip here if that test reports otherwise.
    public const float HingeFlexSign = -1f;
    public const float TotalMass = 40f; // light, stable mass for interaction with 0.25 kg props and hand proxies

    public static bool TryAttach(GameObject root, out string note, PhysicsMode mode) {
        note = "Static display.";
        if (mode == PhysicsMode.Static) return false;
        var map = HumanoidMap.Build(root);
        if (map.AllBones.Length == 0) { note = "No skin rig; imported as a static model."; return false; }
        if (!map.Complete) { note = "Unsupported or incomplete skeleton; static only. " + map.Describe(); return false; }
        foreach (var a in root.GetComponentsInChildren<Animator>()) a.enabled = false;
        foreach (var a in root.GetComponentsInChildren<Animation>()) a.enabled = false;
        var restLocal = map.Bones.Select(b => b.localRotation).ToArray();
        var fits = ColliderFitter.Fit(root, map, out var fitNote);
        var bodies = new Rigidbody[HumanoidMap.BodyCount];
        var colliders = new Collider[HumanoidMap.BodyCount];
        float settingsMass = TotalMass;
        for (int i = 0; i < bodies.Length; i++) {
            var t = map.Bones[i];
            var rb = t.gameObject.AddComponent<Rigidbody>();
            rb.mass = settingsMass * MassFraction[i];
            rb.linearDamping = .3f; rb.angularDamping = 2f; rb.maxAngularVelocity = 12;
            rb.maxDepenetrationVelocity = 1.5f; // prevents explosive separation when a hand proxy penetrates
            rb.solverIterations = SandboxSettings.SolverIterations; rb.solverVelocityIterations = 4;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
            rb.interpolation = RigidbodyInterpolation.Interpolate;
            bodies[i] = rb;
            colliders[i] = AddCapsule(fits[i]);
        }
        // Skeleton-derived facing direction (importer axis conventions vary).
        var rest = RestPose.Capture(root.transform, map);
        var forward = rest.WorldForward(root.transform);
        for (int i = 1; i < bodies.Length; i++) BuildJoint(map, i, bodies, forward, mode);
        for (int i = 0; i < colliders.Length; i++) for (int k = i + 1; k < colliders.Length; k++) Physics.IgnoreCollision(colliders[i], colliders[k]);
        foreach (var s in root.GetComponentsInChildren<SkinnedMeshRenderer>()) s.updateWhenOffscreen = true;
        var controller = root.AddComponent<RagdollController>();
        controller.Init(map, bodies, restLocal, mode, rest);
        controller.Capsules = fits;
        note = mode switch {
            PhysicsMode.PoseSprings => "Anchored pose springs (kinematic pelvis). ",
            PhysicsMode.ActiveRagdoll => "Active ragdoll: muscle drives + balance assist + recovery. ",
            _ => "Passive ragdoll. ",
        } + fitNote;
        return true;
    }

    static Collider AddCapsule(CapsuleFit fit) {
        var go = new GameObject("Physics capsule");
        go.transform.SetParent(fit.Bone, false);
        go.transform.localPosition = fit.LocalCenter;
        go.transform.localRotation = Quaternion.FromToRotation(Vector3.up, fit.LocalAxis);
        float s = Mathf.Max(.0001f, Mathf.Abs(fit.Bone.lossyScale.y));
        var c = go.AddComponent<CapsuleCollider>();
        c.direction = 1; c.radius = fit.Radius / s; c.height = Mathf.Max(2 * c.radius, fit.Length / s);
        return c;
    }

    static void BuildJoint(HumanoidMap map, int i, Rigidbody[] bodies, Vector3 characterForward, PhysicsMode mode) {
        var t = map.Bones[i];
        var j = t.gameObject.AddComponent<ConfigurableJoint>();
        j.connectedBody = bodies[HumanoidMap.Parent[i]];
        j.enableCollision = false;
        ColliderFitter.GetSegment(map, i, out var a, out var b);
        var dir = (b - a).sqrMagnitude > 1e-8f ? (b - a).normalized : t.up;
        var lim = Limits[i];
        Vector3 axisWorld, secondaryWorld;
        if (lim.Hinge) {
            // Elbows flex forward, knees flex backward. Rotating dir about cross(dir, flex) moves it toward flex;
            // PhysX reports that rotation as a negative angular-X value, hence limits [-flex, +small].
            var flex = (i == (int)Body.LeftShin || i == (int)Body.RightShin) ? -characterForward : characterForward;
            axisWorld = Vector3.Cross(dir, flex);
            if (axisWorld.sqrMagnitude < 1e-6f) axisWorld = Vector3.Cross(dir, Vector3.up);
            axisWorld.Normalize();
            secondaryWorld = dir;
        } else {
            axisWorld = dir; // twist about the bone
            secondaryWorld = Vector3.Cross(dir, characterForward).sqrMagnitude > 1e-6f ? Vector3.Cross(dir, characterForward).normalized : Vector3.Cross(dir, Vector3.right).normalized;
        }
        j.axis = t.InverseTransformDirection(axisWorld);
        j.secondaryAxis = t.InverseTransformDirection(secondaryWorld);
        j.xMotion = j.yMotion = j.zMotion = ConfigurableJointMotion.Locked;
        j.angularXMotion = j.angularYMotion = j.angularZMotion = ConfigurableJointMotion.Limited;
        float low = lim.TwistLow, high = lim.TwistHigh;
        if (lim.Hinge && HingeFlexSign > 0) { low = -lim.TwistHigh; high = -lim.TwistLow; }
        j.lowAngularXLimit = new SoftJointLimit { limit = low };
        j.highAngularXLimit = new SoftJointLimit { limit = high };
        j.angularYLimit = new SoftJointLimit { limit = lim.SwingY };
        j.angularZLimit = new SoftJointLimit { limit = lim.SwingZ };
        j.angularXLimitSpring = j.angularYZLimitSpring = new SoftJointLimitSpring { spring = 0, damper = 0 };
        j.projectionMode = JointProjectionMode.PositionAndRotation; j.projectionDistance = .03f; j.projectionAngle = 10;
        j.rotationDriveMode = RotationDriveMode.Slerp;
        j.configuredInWorldSpace = false;
    }

    // targetRotation for a ConfigurableJoint expressed as a desired local rotation
    // relative to the local rotation the joint started with (joint space conversion).
    public static void SetTargetLocalRotation(ConfigurableJoint joint, Quaternion targetLocal, Quaternion startLocal) {
        var right = joint.axis;
        var forward = Vector3.Cross(joint.axis, joint.secondaryAxis).normalized;
        var up = Vector3.Cross(forward, right).normalized;
        var worldToJoint = Quaternion.LookRotation(forward, up);
        var result = Quaternion.Inverse(worldToJoint);
        result *= Quaternion.Inverse(targetLocal) * startLocal;
        result *= worldToJoint;
        joint.targetRotation = result;
    }
}
}
