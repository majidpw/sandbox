using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace QuestSandbox {
// Optical hand tracking (XR Hands, 26 joints) -> kinematic collision proxies:
// 15 phalanx capsules + 5 fingertip spheres + palm sphere per hand.
// Pinch (thumb-index) or whole-hand grip grabs the nearest dynamic body with a FixedJoint.
// Controller fallback: grip grabs, trigger selects buttons with a ray.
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
    bool wasGrabbing, tracked, lastTrigger, proxiesVisible = true; Vector3 targetPoint, lastAnchorPos; Quaternion targetRotation;

    void Start() {
        Physics.IgnoreLayerCollision(HandLayer, HandLayer, true);
        var color = left ? new Color(.2f, .75f, 1) : new Color(1, .65f, .2f);
        for (int s = 0; s < segments.GetLength(0); s++) AddProxy(PrimitiveType.Capsule, s, segments[s, 1], color);
        foreach (int t in tips) AddProxy(PrimitiveType.Sphere, -1, t, color);
        AddProxy(PrimitiveType.Sphere, -1, 0, color);
        var a = new GameObject("Grab anchor"); a.transform.SetParent(transform, false);
        anchor = a.AddComponent<Rigidbody>(); anchor.isKinematic = true; anchor.useGravity = false;
    }

    void AddProxy(PrimitiveType type, int segment, int joint, Color color) {
        var go = GameObject.CreatePrimitive(type);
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
        System.Array.Clear(valid, 0, valid.Length); tracked = false; ControllerActive = false;
        if (sub != null) {
            var hand = left ? sub.leftHand : sub.rightHand;
            if (hand.isTracked) for (int i = 0; i < joints.Length; i++)
                if (hand.GetJoint(joints[i]).TryGetPose(out var p)) { poses[i] = World(p); valid[i] = true; tracked = true; }
        }
        bool grab = false; Vector3 point = Vector3.zero; Quaternion rotation = Quaternion.identity; float radius = .055f;
        if (tracked && valid[5] && valid[10]) {
            float pinchDist = Vector3.Distance(poses[5].position, poses[10].position);
            bool pinch = pinchDist < (wasGrabbing ? PinchOff : PinchOn);
            bool grip = valid[0] && GripDistance() < (wasGrabbing ? GripOff : GripOn);
            rotation = valid[0] ? poses[0].rotation : poses[10].rotation;
            if (pinch) { point = (poses[5].position + poses[10].position) * .5f; grab = true; }
            else if (grip) { point = poses[0].position; grab = true; radius = .09f; }
        } else if (!tracked) {
            var device = InputDevices.GetDeviceAtXRNode(left ? XRNode.LeftHand : XRNode.RightHand);
            if (device.isValid && device.TryGetFeatureValue(CommonUsages.devicePosition, out Vector3 pos) && device.TryGetFeatureValue(CommonUsages.deviceRotation, out Quaternion rot)) {
                ControllerActive = true;
                poses[0] = World(new Pose(pos, rot)); valid[0] = true; point = poses[0].position; rotation = poses[0].rotation;
                device.TryGetFeatureValue(CommonUsages.grip, out float gripValue); grab = gripValue > (wasGrabbing ? .4f : .7f);
                device.TryGetFeatureValue(CommonUsages.triggerButton, out bool trigger);
                if (trigger && !lastTrigger && Physics.Raycast(point, rotation * Vector3.forward, out var hit, 3, ~(1 << HandLayer), QueryTriggerInteraction.Collide))
                    hit.collider.GetComponentInParent<WorldButton>()?.Press();
                lastTrigger = trigger;
            } else lastTrigger = false;
        }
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
        if (!best) return;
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
        Release(); wasGrabbing = false;
        foreach (var c in proxyColliders) if (c) c.enabled = false;
        foreach (var r in proxyRenderers) if (r) r.enabled = false;
    }
}
static class GrabRegistry { public static readonly HashSet<Rigidbody> held = new(); }
}
