using System;
using UnityEngine;

namespace QuestSandbox {
// Right-controller character handling (long holds; short presses keep their normal meaning):
//  - Hold TRIGGER with the beam on the character: the body part nearest the beam (head, hips, hands,
//    elbows, knees, feet) follows the controller (pose editor IK / joint targets); release to let go.
//    The part stays where it was left.
//  - Hold GRIP with the beam on the character: the whole character is lifted and carried with the
//    controller (position and turn); on release it is put back on the floor.
// A beam on a menu, or a prop already held, always wins.
public sealed class CharacterGrab : MonoBehaviour {
    const float HoldSeconds = .3f, MaxPartDistance = .22f;
    Transform space; HandContacts right; Func<GameObject> character; Func<float> floor; Action<string> say;
    float triggerTime, gripTime; bool dragging, carrying;
    PoseEditor editor; PoseEditor.H part; float dragDistance; Vector3 grabOffset;
    Vector3 lastPos; float lastYaw;
    public bool Busy => dragging || carrying;

    public void Init(Transform trackingSpace, HandContacts rightHand, Func<GameObject> current, Func<float> floorY, Action<string> message) {
        space = trackingSpace; right = rightHand; character = current; floor = floorY; say = message;
    }

    void Update() {
        var c = character != null ? character() : null;
        if (!c || !XRInput.TryRay(false, out var lp, out var lr)) { EndDrag(); EndCarry(c); triggerTime = gripTime = 0; return; }
        var origin = space.TransformPoint(lp); var dir = (space.rotation * lr) * Vector3.forward;
        var ray = new Ray(origin, dir);
        bool trigger = XRInput.Trigger(false) > .6f, grip = XRInput.Grip(false) > .6f;
        float dt = Time.unscaledDeltaTime;

        // ---- trigger hold: move one body part
        if (trigger && !carrying) {
            triggerTime += dt;
            if (!dragging && triggerTime >= HoldSeconds && !right.PointingAtUI && Hits(c, ray) && Pick(c, ray, out part, out dragDistance)) {
                editor = c.GetComponent<PoseEditor>() ?? c.AddComponent<PoseEditor>();
                if (editor.BeginDrag(part)) {
                    dragging = true;
                    grabOffset = editor.HandlePosition(part) - ray.GetPoint(dragDistance);
                    if (part == PoseEditor.H.Head) { var d = c.GetComponent<CharacterDirection>(); if (d) d.SetGaze(CharacterDirection.GazeMode.Neutral); }
                    say?.Invoke($"Moving {Name(part)}: release the trigger to let go.");
                } else say?.Invoke("This model's skeleton cannot be posed.");
            }
            if (dragging) editor.DragTo(ray.GetPoint(dragDistance) + grabOffset);
        } else { triggerTime = 0; EndDrag(); }

        // ---- grip hold: carry the whole character
        if (grip && !dragging) {
            gripTime += dt;
            var ctrl = space.TransformPoint(XRInput.TryPose(false, out var gp, out _) ? gp : lp);
            float yaw = (space.rotation * lr).eulerAngles.y;
            if (!carrying && gripTime >= HoldSeconds && !right.Holding && !right.PointingAtUI && Hits(c, ray)) {
                carrying = true; lastPos = ctrl; lastYaw = yaw;
                say?.Invoke("Carrying the character: release the grip to put it down.");
            }
            if (carrying) {
                var delta = ctrl - lastPos; float turn = Mathf.DeltaAngle(lastYaw, yaw);
                var rag = c.GetComponent<RagdollController>();
                if (rag) { if (!rag.MoveAnchor(delta, turn)) say?.Invoke("Passive ragdoll: switch to Pose physics to carry it."); }
                else { c.transform.position += delta; c.transform.RotateAround(ctrl, Vector3.up, turn); }
                lastPos = ctrl; lastYaw = yaw;
            }
        } else { gripTime = 0; EndCarry(c); }
    }

    void EndDrag() { if (!dragging) return; dragging = false; if (editor) editor.EndDrag(); }

    void EndCarry(GameObject c) {
        if (!carrying) return; carrying = false;
        if (c) { var d = c.GetComponent<CharacterDirection>(); if (d) d.Settle(); }
        say?.Invoke("Character placed.");
    }

    // Beam on the character: its skinned mesh bounds, slightly enlarged.
    static bool Hits(GameObject c, Ray ray) {
        foreach (var r in c.GetComponentsInChildren<SkinnedMeshRenderer>()) {
            var b = r.bounds; b.Expand(.1f);
            if (b.IntersectRay(ray, out float d) && d < 5f) return true;
        }
        return false;
    }

    // Body part whose joint is closest to the beam.
    static bool Pick(GameObject c, Ray ray, out PoseEditor.H part, out float distance) {
        part = PoseEditor.H.Hips; distance = 1;
        var map = HumanoidMap.Build(c);
        if (!map.Complete) return false;
        Transform Foot(Transform shin) { Transform best = null; float d = 0; if (shin) foreach (Transform k in shin) { float x = Vector3.Distance(k.position, shin.position); if (x > d) { d = x; best = k; } } return best; }
        var candidates = new (PoseEditor.H h, Transform t)[] {
            (PoseEditor.H.Head, map[Body.Head]), (PoseEditor.H.Hips, map[Body.Hips]), (PoseEditor.H.LeftHand, map.LeftHand), (PoseEditor.H.RightHand, map.RightHand),
            (PoseEditor.H.LeftElbow, map[Body.LeftForearm]), (PoseEditor.H.RightElbow, map[Body.RightForearm]),
            (PoseEditor.H.LeftKnee, map[Body.LeftShin]), (PoseEditor.H.RightKnee, map[Body.RightShin]),
            (PoseEditor.H.LeftFoot, Foot(map[Body.LeftShin])), (PoseEditor.H.RightFoot, Foot(map[Body.RightShin])) };
        float best = MaxPartDistance; bool found = false;
        foreach (var (h, t) in candidates) {
            if (!t) continue;
            float along = Vector3.Dot(t.position - ray.origin, ray.direction);
            if (along < .05f || along > 5f) continue;
            float off = Vector3.Distance(t.position, ray.GetPoint(along));
            if (off < best) { best = off; part = h; distance = along; found = true; }
        }
        return found;
    }

    static string Name(PoseEditor.H h) => h switch {
        PoseEditor.H.Head => "the head", PoseEditor.H.Hips => "the hips", PoseEditor.H.LeftHand => "the left hand", PoseEditor.H.RightHand => "the right hand",
        PoseEditor.H.LeftFoot => "the left foot", PoseEditor.H.RightFoot => "the right foot", PoseEditor.H.LeftElbow => "the left elbow",
        PoseEditor.H.RightElbow => "the right elbow", PoseEditor.H.LeftKnee => "the left knee", _ => "the right knee" };
}
}
