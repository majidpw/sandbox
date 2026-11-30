using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace QuestSandbox {
// Optical hand tracking (XR Hands, 26 joints) -> kinematic collision proxies:
// 15 phalanx capsules + 5 fingertip spheres + palm sphere per hand.
// Pinch (thumb-index) or whole-hand grip grabs the nearest dynamic body with a FixedJoint.
// Controller fallback: grip grabs, trigger selects buttons with a ray.
// Visible pointer ray (controller always, hand when aiming at a menu button): pinch or trigger presses
// the highlighted button.
public sealed class HandContacts : MonoBehaviour {
    static readonly XRHandJointID[] joints = { XRHandJointID.Palm, XRHandJointID.Wrist,
        XRHandJointID.ThumbMetacarpal, XRHandJointID.ThumbProximal, XRHandJointID.ThumbDistal, XRHandJointID.ThumbTip,
        XRHandJointID.IndexMetacarpal, XRHandJointID.IndexProximal, XRHandJointID.IndexIntermediate, XRHandJointID.IndexDistal, XRHandJointID.IndexTip,
        XRHandJointID.MiddleMetacarpal, XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate, XRHandJointID.MiddleDistal, XRHandJointID.MiddleTip,
        XRHandJointID.RingMetacarpal, XRHandJointID.RingProximal, XRHandJointID.RingIntermediate, XRHandJointID.RingDistal, XRHandJointID.RingTip,
        XRHandJointID.LittleMetacarpal, XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate, XRHandJointID.LittleDistal, XRHandJointID.LittleTip };
    // Phalanx segments (indices into joints[]).
    static readonly int[,] segments = { {2,3},{3,4},{4,5}, {7,8},{8,9},{9,10}, {12,13},{13,14},{14,15}, {17,18},{18,19},{19,20}, {22,23},{23,24},{24,25} };
    static readonly int[] tips = { 5, 10, 15, 20, 25 };
    public const int HandLayer = 8;
    const float PhalanxRadius = .009f, TipRadius = .009f, PalmRadius = .035f;
    const float PinchOn = .022f, PinchOff = .04f, GripOn = .075f, GripOff = .095f;

    public Transform trackingSpace;
    public bool left;
    public bool Tracked => tracked;
    public bool ControllerActive { get; private set; }
    public static readonly List<HandContacts> All = new();
    public static bool LeftPointerBlocked;
    public bool PointingAtUI => hover || dragging;          // the beam is on a menu button / slider
    public bool Holding => grabbed;                          // grip holds a prop   // the left hand holds the pose menu
    Collider poke;
    void OnEnable() { if (!All.Contains(this)) All.Add(this); }
    // Fingertip points for soft skin touch: 5 tracked fingertips, or the controller nose.
    public void TouchPoints(List<Vector3> into) {
        if (tracked) { foreach (int t in tips) if (valid[t]) into.Add(poses[t].position); }
        else if (ControllerActive && valid[0]) into.Add(poses[0].position + poses[0].rotation * new Vector3(0, -.01f, .055f));
    }
    // A grabbable prop within reach of this hand/controller (the character grab must not start then).
    public bool PropNear(float radius = .12f) {
        var p = PalmPosition; if (!p.HasValue) return false;
        int n = Physics.OverlapSphereNonAlloc(p.Value, radius, nearby, ~(1 << HandLayer), QueryTriggerInteraction.Ignore);
        for (int i = 0; i < n; i++) { var rb = nearby[i].attachedRigidbody; if (rb && (!rb.isKinematic || rb.GetComponent<Grabbable>()) && !IsCharacterBody(rb)) return true; }
        return false;
    }
    static bool IsCharacterBody(Rigidbody rb) => rb.GetComponentInParent<RagdollController>() != null || rb.GetComponentInParent<IdleLife>() != null;
    public Vector3? PalmPosition => tracked && valid[0] ? poses[0].position : ControllerActive ? poses[0].position : (Vector3?)null;

    readonly List<XRHandSubsystem> subsystems = new();
    readonly List<Rigidbody> proxyBodies = new();
    readonly List<Collider> proxyColliders = new();
    readonly List<Renderer> proxyRenderers = new();
    readonly List<int> proxySegment = new(); // -1 = joint sphere at proxyJoint, otherwise segment index
    readonly List<int> proxyJoint = new();
    readonly Pose[] poses = new Pose[joints.Length];
    readonly bool[] valid = new bool[joints.Length];
    readonly Collider[] nearby = new Collider[32];
    readonly Vector3[] velocityHistory = new Vector3[6]; int velocityIndex;
    Rigidbody anchor; FixedJoint held; Rigidbody grabbed; Collider[] grabbedColliders;
    LineRenderer ray; Transform rayDot; WorldButton hover;
    bool wasGrabbing, tracked, lastTrigger, proxiesVisible = true; Vector3 targetPoint, lastAnchorPos; Quaternion targetRotation;

    void Start() {
        Physics.IgnoreLayerCollision(HandLayer, HandLayer, true);
        var color = left ? new Color(.2f, .75f, 1) : new Color(1, .65f, .2f);
        for (int s = 0; s < segments.GetLength(0); s++) AddProxy(PrimitiveType.Capsule, s, segments[s, 1], color);
        foreach (int t in tips) AddProxy(PrimitiveType.Sphere, -1, t, color);
        AddProxy(PrimitiveType.Sphere, -1, 0, color);
        var a = new GameObject("Grab anchor"); a.transform.SetParent(transform, false);
        anchor = a.AddComponent<Rigidbody>(); anchor.isKinematic = true; anchor.useGravity = false;
        var r = new GameObject((left ? "L" : "R") + " pointer"); r.transform.SetParent(transform, false);
        ray = r.AddComponent<LineRenderer>(); ray.positionCount = 2; ray.useWorldSpace = true;
        ray.startWidth = .004f; ray.endWidth = .0015f; ray.sharedMaterial = Visuals.Unlit(Color.white);
        ray.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; ray.receiveShadows = false; ray.enabled = false;
        var dot = Visuals.Primitive(PrimitiveType.Sphere); dot.name = "Pointer dot"; Destroy(dot.GetComponent<Collider>());
        dot.transform.SetParent(transform, false); dot.transform.localScale = Vector3.one * .012f; Visuals.Paint(dot, color, false);
        rayDot = dot.transform; dot.SetActive(false);
        // Controller "fingertip": touches menu buttons directly (trigger only, never pushes anything).
        var pk = new GameObject((left ? "L" : "R") + " controller poke"); pk.layer = HandLayer; pk.transform.SetParent(transform, false);
        var sc = pk.AddComponent<SphereCollider>(); sc.radius = .012f; sc.isTrigger = true; poke = sc;
        var prb = pk.AddComponent<Rigidbody>(); prb.isKinematic = true; prb.useGravity = false;
    }


    // Ray origin/direction for this frame. Controller: the OpenXR aim pose when exposed, else the grip
    // pose. Hand: from the pinch point, along an estimated shoulder->hand line (stable while pinching).
    bool PointerRay(out Ray r) {
        r = default;
        if (ControllerActive) {
            if (XRInput.TryAim(left, out var pp, out var pr)) {
                var w = World(new Pose(pp, pr)); r = new Ray(w.position, w.rotation * Vector3.forward);
            } else r = new Ray(poses[0].position, poses[0].rotation * Vector3.forward);
            return true;
        }
        if (!tracked || !valid[5] || !valid[7] || !Camera.main) return false;
        var head = Camera.main.transform;
        var shoulder = head.position + Vector3.down * .17f + head.right * (left ? -.17f : .17f);
        var origin = Vector3.Lerp(poses[5].position, poses[7].position, .5f);
        var dir = origin - shoulder; if (dir.sqrMagnitude < 1e-4f) return false;
        r = new Ray(origin, dir.normalized); return true;
    }

    WorldSlider dragging; bool selectHeld;
    void UpdatePointer() {
        WorldButton target = null; WorldSlider slider = null; bool show = false; Vector3 end = Vector3.zero;
        if (left && LeftPointerBlocked) { ray.enabled = false; rayDot.gameObject.SetActive(false); if (hover) { hover.SetHover(false); hover = null; } return; }
        if (PointerRay(out var r)) {
            bool hit = Physics.Raycast(r, out var h, 3f, ~(1 << HandLayer), QueryTriggerInteraction.Collide);
            if (hit) { target = h.collider.GetComponentInParent<WorldButton>(); slider = h.collider.GetComponent<WorldSlider>(); }
            // Sliders: drag while trigger is held / hand pinches; keeps dragging if the ray slips off the track.
            if (!selectHeld) dragging = null;
            else if (!dragging && slider) dragging = slider;
            if (dragging) {
                var plane = new Plane(dragging.transform.forward, dragging.transform.position);
                if (plane.Raycast(r, out float dist)) dragging.Drag(r.GetPoint(dist));
            }
            // Controllers always show the ray; hands only while aiming at a control (no clutter while touching things).
            show = ControllerActive || target || slider || dragging;
            end = hit ? h.point : r.origin + r.direction * 1.2f;
            if (show) { ray.SetPosition(0, r.origin); ray.SetPosition(1, end); }
            rayDot.gameObject.SetActive(show && hit); if (hit) rayDot.position = h.point;
        } else rayDot.gameObject.SetActive(false);
        ray.enabled = show;
        if (hover != target) { if (hover) hover.SetHover(false); hover = target; if (hover) { hover.SetHover(true); if (ControllerActive) XRInput.Haptic(left, .12f, .015f); } }
    }

    void AddProxy(PrimitiveType type, int segment, int joint, Color color) {
        var go = Visuals.Primitive(type);
        go.name = (left ? "L " : "R ") + (segment >= 0 ? "phalanx " + segment : joints[joint].ToString());
        go.transform.SetParent(transform, false); go.layer = HandLayer;
        float r = segment >= 0 ? PhalanxRadius : joint == 0 ? PalmRadius : TipRadius;
        go.transform.localScale = segment >= 0 ? new Vector3(r * 2, .02f, r * 2) : Vector3.one * r * 2;
        var c = go.GetComponent<Collider>(); c.enabled = false;
        var rend = go.GetComponent<Renderer>(); rend.sharedMaterial = Visuals.Lit(color); rend.enabled = false;
        var b = go.AddComponent<Rigidbody>(); b.isKinematic = true; b.useGravity = false; b.interpolation = RigidbodyInterpolation.None;
        b.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        proxyBodies.Add(b); proxyColliders.Add(c); proxyRenderers.Add(rend); proxySegment.Add(segment); proxyJoint.Add(joint);
    }

    void Update() {
        if (!anchor) return;
        subsystems.Clear(); SubsystemManager.GetSubsystems(subsystems);
        XRHandSubsystem sub = subsystems.Find(s => s.running);
        System.Array.Clear(valid, 0, valid.Length); tracked = false; ControllerActive = false; bool prevSelect = selectHeld; selectHeld = false;
        if (sub != null) {
            var hand = left ? sub.leftHand : sub.rightHand;
            if (hand.isTracked) for (int i = 0; i < joints.Length; i++)
                if (hand.GetJoint(joints[i]).TryGetPose(out var p)) { poses[i] = World(p); valid[i] = true; tracked = true; }
        }
        bool grab = false; Vector3 point = Vector3.zero; Quaternion rotation = Quaternion.identity; float radius = .055f;
        if (tracked && valid[5] && valid[10]) {
            float pinchDist = Vector3.Distance(poses[5].position, poses[10].position);
            bool pinch = pinchDist < (wasGrabbing ? PinchOff : PinchOn);
            selectHeld = pinchDist < (prevSelect ? PinchOff : PinchOn);
            bool grip = valid[0] && GripDistance() < (wasGrabbing ? GripOff : GripOn);
            rotation = valid[0] ? poses[0].rotation : poses[10].rotation;
            if (pinch) { point = (poses[5].position + poses[10].position) * .5f; grab = true; }
            else if (grip) { point = poses[0].position; grab = true; radius = .09f; }
        } else if (!tracked) {
            if (XRInput.TryPose(left, out Vector3 pos, out Quaternion rot)) {
                ControllerActive = true;
                poses[0] = World(new Pose(pos, rot)); valid[0] = true;
                poke.transform.SetPositionAndRotation(poses[0].position + poses[0].rotation * new Vector3(0, -.01f, .055f), poses[0].rotation); point = poses[0].position; rotation = poses[0].rotation;
                grab = XRInput.Grip(left) > (wasGrabbing ? .4f : .7f);
                bool trigger = XRInput.Trigger(left) > (lastTrigger ? .35f : .6f);
                selectHeld = trigger;
                UpdatePointer();
                if (trigger && !lastTrigger && hover) { hover.Press(); XRInput.Haptic(left, .35f, .03f); }
                lastTrigger = trigger;
            } else lastTrigger = false;
        }
        if (poke) poke.enabled = ControllerActive && !(left && LeftPointerBlocked);
        if (!ControllerActive) UpdatePointer();   // hand ray, or hides the ray when nothing is tracked
        if (grab) { targetPoint = point; targetRotation = rotation; }
        if (grab && !wasGrabbing) TryGrab(point, rotation, radius);
        if (!grab || (grabbed && !held)) Release();
        wasGrabbing = grab;
        bool show = SandboxSettings.ShowHandProxies;
        if (show != proxiesVisible) { proxiesVisible = show; }
    }

    float GripDistance() {
        float sum = 0; int n = 0;
        for (int k = 1; k < tips.Length; k++) if (valid[tips[k]]) { sum += Vector3.Distance(poses[tips[k]].position, poses[0].position); n++; }
        return n >= 3 ? sum / n : float.MaxValue;
    }

    void TryGrab(Vector3 point, Quaternion rotation, float radius) {
        anchor.position = point; anchor.rotation = rotation; lastAnchorPos = point;
        int n = Physics.OverlapSphereNonAlloc(point, radius, nearby, ~(1 << HandLayer), QueryTriggerInteraction.Collide);
        Rigidbody best = null; float distance = float.MaxValue;
        for (int i = 0; i < n; i++) {
            var c = nearby[i]; var button = c.GetComponentInParent<WorldButton>();
            if (button) { button.Press(); return; }
            var rb = c.attachedRigidbody; if (!rb || GrabRegistry.held.Contains(rb)) continue;
            if (rb.isKinematic && !rb.GetComponent<Grabbable>()) continue; // frozen props stay grabbable
            float d = (c.ClosestPoint(point) - point).sqrMagnitude; if (d < distance) { best = rb; distance = d; }
        }
        if (!best) { if (tracked && hover) hover.Press(); return; }
        var grab = best.GetComponent<Grabbable>();
        if (grab) { grab.OnGrabbed(); grab.SnapTo(point, rotation); }
        held = anchor.gameObject.AddComponent<FixedJoint>(); held.connectedBody = best;
        held.breakForce = 220; held.breakTorque = 60; held.enableCollision = false;
        grabbed = best; GrabRegistry.held.Add(best);
        grabbedColliders = best.GetComponentsInChildren<Collider>();
        foreach (var pc in proxyColliders) foreach (var gc in grabbedColliders) if (gc) Physics.IgnoreCollision(pc, gc, true);
    }

    Pose World(Pose p) => new Pose(trackingSpace.TransformPoint(p.position), trackingSpace.rotation * p.rotation);
    // Lowest tracked point of this hand (fingertips/palm) or controller, for floor calibration.
    public Vector3? LowestPoint() {
        Vector3? best = null;
        for (int i = 0; i < poses.Length; i++) if (valid[i] && (!best.HasValue || poses[i].position.y < best.Value.y)) best = poses[i].position;
        return best;
    }

    void FixedUpdate() {
        if (!anchor) return;
        for (int i = 0; i < proxyBodies.Count; i++) {
            int s = proxySegment[i], j = proxyJoint[i];
            bool active; Vector3 pos; Quaternion rot;
            if (s >= 0) {
                int a = segments[s, 0], b = segments[s, 1];
                active = valid[a] && valid[b] && tracked;
                var pa = poses[a].position; var pb = poses[b].position;
                pos = (pa + pb) * .5f; var dir = pb - pa;
                rot = dir.sqrMagnitude > 1e-8f ? Quaternion.FromToRotation(Vector3.up, dir.normalized) : poses[b].rotation;
                if (active) { float len = dir.magnitude; proxyBodies[i].transform.localScale = new Vector3(PhalanxRadius * 2, Mathf.Max(PhalanxRadius * 2, len * .5f + PhalanxRadius), PhalanxRadius * 2); }
            } else {
                active = valid[j] && (tracked || (j == 0 && ControllerActive));
                pos = poses[j].position; rot = poses[j].rotation;
            }
            bool was = proxyColliders[i].enabled;
            var body = proxyBodies[i];
            if (active) {
                if (!was || Vector3.Distance(body.position, pos) > .25f) { body.position = pos; body.rotation = rot; body.transform.SetPositionAndRotation(pos, rot); }
                else { body.MovePosition(pos); body.MoveRotation(rot); }
            }
            // Ignore hand-proxy collisions with whatever this hand holds.
            proxyColliders[i].enabled = active; proxyRenderers[i].enabled = active && proxiesVisible;
        }
        if (wasGrabbing) {
            velocityHistory[velocityIndex++ % velocityHistory.Length] = (targetPoint - lastAnchorPos) / Time.fixedDeltaTime;
            lastAnchorPos = targetPoint;
            anchor.MovePosition(targetPoint); anchor.MoveRotation(targetRotation);
        }
    }

    void Release() {
        if (grabbed) {
            // Throw with the averaged hand velocity (bounded).
            var v = Vector3.zero; foreach (var h in velocityHistory) v += h; v /= velocityHistory.Length;
            var grab = grabbed.GetComponent<Grabbable>();
            if (held) Destroy(held);
            held = null;
            bool frozen = grab && grab.OnReleased();
            if (!frozen && !grabbed.isKinematic) grabbed.linearVelocity = Vector3.ClampMagnitude(v, 6f);
            if (grabbedColliders != null) foreach (var pc in proxyColliders) foreach (var gc in grabbedColliders) if (gc && pc) Physics.IgnoreCollision(pc, gc, false);
            GrabRegistry.held.Remove(grabbed);
        }
        if (held) Destroy(held);
        held = null; grabbed = null; grabbedColliders = null;
        System.Array.Clear(velocityHistory, 0, velocityHistory.Length);
    }

    void OnDisable() {
        All.Remove(this);
        Release(); wasGrabbing = false;
        foreach (var c in proxyColliders) if (c) c.enabled = false;
        foreach (var r in proxyRenderers) if (r) r.enabled = false;
        if (ray) ray.enabled = false; if (rayDot) rayDot.gameObject.SetActive(false);
        if (hover) { hover.SetHover(false); hover = null; }
    }
}
static class GrabRegistry { public static readonly HashSet<Rigidbody> held = new(); }
}
