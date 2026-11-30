using System;
using UnityEngine;

namespace QuestSandbox {
// Right-controller character handling (long holds; short presses keep their normal meaning):
//  - Hold TRIGGER with the beam on the character: the body part nearest the beam (head, hips, hands,
//    elbows, knees, feet) follows the controller (pose editor IK / joint targets); release to let go.
//    The part stays where it was left.
//  - Hold GRIP with the beam on the character: the whole character is lifted and carried with the
//    controller (position and turn); on release it is put back on the floor.
// Who gets a press is decided once, at the moment the button goes down (Meta interaction guidance):
// a menu under the beam, a prop in the hand or within reach always win, and only a press that
// starts with the beam on the character can ever move it. Grabbing a ball can no longer move her.
// While aiming, the part that would be grabbed glows and the controller ticks (hover feedback).
public sealed class CharacterGrab : MonoBehaviour {
    const float HoldSeconds = .3f, MaxPartDistance = .22f;
    Transform space; HandContacts right; Func<GameObject> character; Func<float> floor; Action<string> say;
    float triggerTime, gripTime; bool dragging, carrying, lastTrigger, lastGrip, triggerArmed, gripArmed;
    PoseEditor editor; PoseEditor.H part, hoverPart; bool hoverValid; float dragDistance; Vector3 grabOffset;
    Vector3 lastPos; float lastYaw;
    GameObject highlight;
    public bool Busy => dragging || carrying;

    public void Init(Transform trackingSpace, HandContacts rightHand, Func<GameObject> current, Func<float> floorY, Action<string> message) {
        space = trackingSpace; right = rightHand; character = current; floor = floorY; say = message;
    }

    void Update() {
        var c = character != null ? character() : null;
        if (!c || !XRInput.TryRay(false, out var lp, out var lr)) { EndDrag(); EndCarry(c); triggerTime = gripTime = 0; triggerArmed = gripArmed = false; ShowHighlight(null); return; }
        var origin = space.TransformPoint(lp); var dir = (space.rotation * lr) * Vector3.forward;
        var ray = new Ray(origin, dir);
        bool trigger = XRInput.Trigger(false) > (lastTrigger ? .35f : .6f), grip = XRInput.Grip(false) > (lastGrip ? .4f : .7f);
        float dt = Time.unscaledDeltaTime;
        bool free = !right.PointingAtUI && !right.Holding && !right.PropNear();
        bool onCharacter = free && Hits(c, ray);

        // ---- hover feedback: the part a trigger hold would move
        if (!dragging && !carrying && !trigger && !grip && onCharacter && Pick(c, ray, out var hp, out _, out var ht)) {
            if (!hoverValid || hp != hoverPart) XRInput.Haptic(false, .08f, .012f);
            hoverPart = hp; hoverValid = true; ShowHighlight(ht);
        } else if (!dragging) { hoverValid = false; ShowHighlight(null); }

        // ---- trigger hold: move one body part (armed only by a press that starts on the character)
        if (trigger && !lastTrigger) triggerArmed = onCharacter && !carrying;
        if (trigger && triggerArmed && !carrying) {
            triggerTime += dt;
            if (!dragging && triggerTime >= HoldSeconds && Pick(c, ray, out part, out dragDistance, out _)) {
                editor = c.GetComponent<PoseEditor>() ?? c.AddComponent<PoseEditor>();
                if (editor.BeginDrag(part)) {
                    dragging = true; XRInput.Haptic(false, .4f, .05f);
                    grabOffset = editor.HandlePosition(part) - ray.GetPoint(dragDistance);
                    if (part == PoseEditor.H.Head) { var d = c.GetComponent<CharacterDirection>(); if (d) d.SetGaze(CharacterDirection.GazeMode.Neutral); }
                    say?.Invoke($"Moving {Name(part)}: release the trigger to let go.");
                } else { triggerArmed = false; say?.Invoke("This model's skeleton cannot be posed."); }
            }
            if (dragging) { editor.DragTo(ray.GetPoint(dragDistance) + grabOffset); ShowHighlight(null); }
        } else { triggerTime = 0; if (!trigger) triggerArmed = false; EndDrag(); }

        // ---- grip hold: carry the whole character (armed only by a press that starts on the character)
        if (grip && !lastGrip) gripArmed = onCharacter && !dragging;
        if (grip && gripArmed && !dragging) {
            gripTime += dt;
            var ctrl = space.TransformPoint(XRInput.TryPose(false, out var gp, out _) ? gp : lp);
            float yaw = (space.rotation * lr).eulerAngles.y;
            if (!carrying && gripTime >= HoldSeconds && !right.Holding) {
                carrying = true; lastPos = ctrl; lastYaw = yaw; XRInput.Haptic(false, .5f, .06f);
                say?.Invoke("Carrying the character: release the grip to put it down.");
            }
            if (carrying) {
                var delta = ctrl - lastPos; float turn = Mathf.DeltaAngle(lastYaw, yaw);
                var rag = c.GetComponent<RagdollController>();
                if (rag) { if (!rag.MoveAnchor(delta, turn)) say?.Invoke("Passive ragdoll: switch to Pose physics to carry it."); }
                else { c.transform.position += delta; c.transform.RotateAround(ctrl, Vector3.up, turn); }
                lastPos = ctrl; lastYaw = yaw;
            }
        } else { gripTime = 0; if (!grip) gripArmed = false; EndCarry(c); }
        lastTrigger = trigger; lastGrip = grip;
    }

    // Soft glowing marker on the joint a trigger hold would grab.
    void ShowHighlight(Transform at) {
        if (!at) { if (highlight) highlight.SetActive(false); return; }
        if (!highlight) {
            highlight = Visuals.Primitive(PrimitiveType.Sphere); highlight.name = "Grab highlight";
            var col = highlight.GetComponent<Collider>(); if (col) Destroy(col);
            highlight.GetComponent<Renderer>().sharedMaterial = Visuals.Transparent(new Color(1f, .75f, .3f, .35f));
            highlight.transform.localScale = Vector3.one * .07f;
        }
        highlight.SetActive(true);
        highlight.transform.position = at.position;
        highlight.transform.localScale = Vector3.one * (.06f + .01f * Mathf.Sin(Time.unscaledTime * 6f));
    }

    GameObject mapOwner; HumanoidMap mapCache;
    HumanoidMap Map(GameObject c) { if (mapOwner != c || mapCache == null) { mapOwner = c; mapCache = HumanoidMap.Build(c); } return mapCache; }

    void OnDisable() { if (highlight) highlight.SetActive(false); }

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
    bool Pick(GameObject c, Ray ray, out PoseEditor.H part, out float distance, out Transform joint) {
        part = PoseEditor.H.Hips; distance = 1; joint = null;
        var map = Map(c);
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
            if (off < best) { best = off; part = h; distance = along; joint = t; found = true; }
        }
        return found;
    }

    static string Name(PoseEditor.H h) => h switch {
        PoseEditor.H.Head => "the head", PoseEditor.H.Hips => "the hips", PoseEditor.H.LeftHand => "the left hand", PoseEditor.H.RightHand => "the right hand",
        PoseEditor.H.LeftFoot => "the left foot", PoseEditor.H.RightFoot => "the right foot", PoseEditor.H.LeftElbow => "the left elbow",
        PoseEditor.H.RightElbow => "the right elbow", PoseEditor.H.LeftKnee => "the left knee", _ => "the right knee" };
}
}
