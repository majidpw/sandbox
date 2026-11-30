using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace QuestSandbox {
// Posing with grab handles: head, hips, hands, feet, elbows, knees. Grab a handle (grip / pinch) and
// move it; the body follows:
//  - hands / feet: two-bone IK, with the elbow / knee handle as the bend direction (pole);
//  - head: the head turns towards its handle (bounded);
//  - hips: moves the whole body (hands and feet stay pinned to their handles -> crouch, lean).
// Static rigs: bones are set directly. Pose-spring physics rigs: the IK result becomes joint-drive
// targets (bodies are never teleported) and the hips handle moves the rig as one piece.
// Poses can be saved by name and loaded again (Poses/*.json, local rotations of the 12 bodies).
[DefaultExecutionOrder(200)]   // after CharacterDirection / IdleLife, so the handles win
public sealed class PoseEditor : MonoBehaviour {
    public enum H { Head, Hips, LeftHand, RightHand, LeftFoot, RightFoot, LeftElbow, RightElbow, LeftKnee, RightKnee }
    static readonly Color[] Colors = { new Color(.3f, .85f, 1f), new Color(1f, .35f, .8f), new Color(1f, .62f, .2f), new Color(1f, .62f, .2f),
        new Color(.35f, .95f, .45f), new Color(.35f, .95f, .45f), new Color(1f, .9f, .3f), new Color(1f, .9f, .3f), new Color(1f, .9f, .3f), new Color(1f, .9f, .3f) };
    HumanoidMap map; RagdollController rag; Transform leftFoot, rightFoot;
    readonly Transform[] handles = new Transform[10];
    readonly Grabbable[] grabs = new Grabbable[10];
    Vector3 lastHips; bool active, visible; H? dragging;
    public bool Active => active && visible;
    public static string PoseFolder => Path.Combine(Application.persistentDataPath, "Poses");

    public string Toggle() { if (active && visible) { Hide(); return "Pose editor off (the pose is kept)."; } return Show(); }

    public string Show() {
        map = HumanoidMap.Build(gameObject); rag = GetComponent<RagdollController>();
        if (!map.Complete || !map.LeftHand || !map.RightHand) return "Pose editor needs a recognized humanoid skeleton with hands.";
        if (rag && rag.Mode != PhysicsMode.PoseSprings) return "Pose editor works in Static or Pose physics mode.";
        leftFoot = Child(map[Body.LeftShin]); rightFoot = Child(map[Body.RightShin]);
        for (int i = 0; i < handles.Length; i++) if (!handles[i]) Create((H)i);
        if (!active) SnapHandlesToBody();
        active = true; visible = true;
        foreach (var h in handles) { h.gameObject.SetActive(true); h.GetComponent<Renderer>().enabled = true; }
        return "Pose editor: grab the coloured handles (hands orange, feet green, head blue, hips pink, elbows/knees yellow).";
    }

    // Keeps the pose: static rigs hand their bone rotations to CharacterDirection (which re-applies them
    // every frame); physics rigs keep the last joint targets.
    public void Hide() {
        if (active && !rag) { var dir = GetComponent<CharacterDirection>(); if (dir) dir.CommitPose(); }
        active = false; visible = false; dragging = null; pinnedHandles.Clear();
        foreach (var h in handles) if (h) h.gameObject.SetActive(false);
    }

    // ---- direct control from the right controller (hold trigger on a body part): no handles shown.
    public bool BeginDrag(H which) {
        if (!active) {
            var msg = Show();
            if (!active) return false;
            visible = false; foreach (var h in handles) h.GetComponent<Renderer>().enabled = false;
            _ = msg;
        }
        dragging = which; pinnedHandles.Add(which);
        return true;
    }
    public Vector3 HandlePosition(H which) => handles[(int)which] ? handles[(int)which].position : transform.position;
    public void DragTo(Vector3 p) { if (dragging.HasValue) SetHandle((int)dragging.Value, p); }
    public void EndDrag() { dragging = null; if (!visible) Hide(); }
    void OnDestroy() { foreach (var h in handles) if (h) Destroy(h.gameObject); }

    void Create(H which) {
        var go = Visuals.Primitive(PrimitiveType.Sphere); go.name = "Pose handle " + which;
        bool small = which >= H.LeftElbow;
        go.transform.localScale = Vector3.one * (small ? .035f : which == H.Hips ? .06f : .045f);
        Visuals.Paint(go, Colors[(int)which], false);
        go.GetComponent<Collider>().isTrigger = true;                   // never pushes the body
        var rb = go.AddComponent<Rigidbody>(); rb.isKinematic = true; rb.useGravity = false;
        var g = go.AddComponent<Grabbable>(); g.useGrip = false; g.alwaysStay = true; g.displayName = "Pose " + which;
        handles[(int)which] = go.transform; grabs[(int)which] = g;
    }

    static Transform Child(Transform shin) {
        if (!shin) return null;
        Transform best = null; float d = 0;
        foreach (Transform c in shin) { float x = Vector3.Distance(c.position, shin.position); if (x > d) { d = x; best = c; } }
        return best;
    }

    Transform Bone(H which) => which switch {
        H.Head => map[Body.Head], H.Hips => map[Body.Hips], H.LeftHand => map.LeftHand, H.RightHand => map.RightHand,
        H.LeftFoot => leftFoot, H.RightFoot => rightFoot, H.LeftElbow => map[Body.LeftForearm], H.RightElbow => map[Body.RightForearm],
        H.LeftKnee => map[Body.LeftShin], _ => map[Body.RightShin] };

    void SnapHandlesToBody() {
        for (int i = 0; i < handles.Length; i++) {
            var b = Bone((H)i); if (!b || !handles[i]) continue;
            var p = b.position;
            if ((H)i == H.Head) p += transform.up * .14f;
            if ((H)i >= H.LeftElbow) p += Facing() * ((H)i >= H.LeftKnee ? .12f : -.1f);   // knees bend forward, elbows back
            SetHandle(i, p);
        }
        lastHips = handles[(int)H.Hips].position;
    }

    void SetHandle(int i, Vector3 p) { var g = grabs[i]; g.Body.position = p; handles[i].position = p; }
    Vector3 Facing() { var r = RestPose.BodyFrame(map, transform, out _, out _, out var f) ? transform.rotation * f : transform.forward; return r; }
    bool Held(H h) => (grabs[(int)h] && grabs[(int)h].Held) || dragging == h;

    void LateUpdate() {
        if (!active || map == null) return;
        // Hips: move the whole character; with physics through the rig's rigid move.
        var hips = handles[(int)H.Hips].position;
        if (Held(H.Hips)) {
            var delta = hips - lastHips;
            if (delta.sqrMagnitude > 1e-8f) {
                if (rag) rag.MoveAnchor(delta, 0); else transform.position += delta;
            }
        } else if (!rag) SetHandle((int)H.Hips, map[Body.Hips].position);
        lastHips = handles[(int)H.Hips].position;
        // Unheld elbow/knee/hand/foot/head handles follow the body until grabbed once; grabbed ones pin.
        var before = new Quaternion[HumanoidMap.BodyCount];
        if (rag) for (int i = 0; i < before.Length; i++) before[i] = map.Bones[i].localRotation;
        var target = new Quaternion?[HumanoidMap.BodyCount];
        Limb(Body.LeftUpperArm, Body.LeftForearm, map.LeftHand, H.LeftHand, H.LeftElbow, target);
        Limb(Body.RightUpperArm, Body.RightForearm, map.RightHand, H.RightHand, H.RightElbow, target);
        Limb(Body.LeftThigh, Body.LeftShin, leftFoot, H.LeftFoot, H.LeftKnee, target);
        Limb(Body.RightThigh, Body.RightShin, rightFoot, H.RightFoot, H.RightKnee, target);
        HeadAim(target);
        if (rag) {
            rag.SetPose(target);
            for (int i = 0; i < before.Length; i++) map.Bones[i].localRotation = before[i];   // physics keeps ownership of the bodies
        }
    }

    void Limb(Body upper, Body lower, Transform end, H endHandle, H poleHandle, Quaternion?[] target) {
        if (!end) return;
        var u = map[upper]; var l = map[lower];
        bool pinned = pinnedHandles.Contains(endHandle);
        if (Held(endHandle)) pinnedHandles.Add(endHandle);
        if (Held(poleHandle)) pinnedHandles.Add(poleHandle);
        if (!pinned && !Held(endHandle)) { SetHandle((int)endHandle, end.position); if (!pinnedHandles.Contains(poleHandle)) SetHandle((int)poleHandle, l.position + Facing() * (poleHandle >= H.LeftKnee ? .12f : -.1f)); return; }
        TwoBoneIK.Solve(u, l, end, handles[(int)endHandle].position, handles[(int)poleHandle].position);
        target[(int)upper] = u.localRotation; target[(int)lower] = l.localRotation;
    }

    void HeadAim(Quaternion?[] target) {
        var head = map[Body.Head]; if (!head) return;
        if (Held(H.Head)) pinnedHandles.Add(H.Head);
        if (!pinnedHandles.Contains(H.Head)) { SetHandle((int)H.Head, head.position + transform.up * .14f); return; }
        var from = head.position - (map.Neck ? map.Neck.position : map[Body.Chest].position);
        var to = handles[(int)H.Head].position - (map.Neck ? map.Neck.position : map[Body.Chest].position);
        var turn = Quaternion.RotateTowards(Quaternion.identity, Quaternion.FromToRotation(from, to), 60f);
        head.rotation = turn * head.rotation;
        target[(int)Body.Head] = head.localRotation;
    }

    readonly HashSet<H> pinnedHandles = new HashSet<H>();
    public string ReleasePins() { pinnedHandles.Clear(); SnapHandlesToBody(); return "Handles released: the body moves freely again."; }

    // ---- saved poses
    [System.Serializable] class PoseFile { public string name; public float[] q; }

    public string Save(string name) {
        map ??= HumanoidMap.Build(gameObject);
        if (!map.Complete) return "No humanoid skeleton to save.";
        var f = new PoseFile { name = name, q = new float[HumanoidMap.BodyCount * 4] };
        for (int i = 0; i < HumanoidMap.BodyCount; i++) { var r = map.Bones[i].localRotation; f.q[i * 4] = r.x; f.q[i * 4 + 1] = r.y; f.q[i * 4 + 2] = r.z; f.q[i * 4 + 3] = r.w; }
        Directory.CreateDirectory(PoseFolder);
        File.WriteAllText(Path.Combine(PoseFolder, Safe(name) + ".json"), JsonUtility.ToJson(f));
        return $"Pose saved: {name}";
    }

    public static string[] SavedPoses() {
        try { Directory.CreateDirectory(PoseFolder); return Directory.GetFiles(PoseFolder, "*.json"); } catch { return new string[0]; }
    }

    public string Load(string file) {
        map ??= HumanoidMap.Build(gameObject); rag = GetComponent<RagdollController>();
        PoseFile f;
        try { f = JsonUtility.FromJson<PoseFile>(File.ReadAllText(file)); } catch (System.Exception e) { return "Pose unreadable: " + e.Message; }
        if (f?.q == null || f.q.Length != HumanoidMap.BodyCount * 4) return "Pose file is not compatible.";
        var t = new Quaternion?[HumanoidMap.BodyCount];
        for (int i = 1; i < HumanoidMap.BodyCount; i++) t[i] = new Quaternion(f.q[i * 4], f.q[i * 4 + 1], f.q[i * 4 + 2], f.q[i * 4 + 3]);
        pinnedHandles.Clear();
        if (rag) { if (!rag.Driven) return "Passive ragdoll has no muscles."; rag.SetPose(t); }
        else for (int i = 1; i < HumanoidMap.BodyCount; i++) map.Bones[i].localRotation = t[i].Value;
        if (active) SnapHandlesToBody();
        return $"Pose loaded: {f.name}";
    }

    static string Safe(string s) { foreach (var c in Path.GetInvalidFileNameChars()) s = s.Replace(c, '_'); return s; }
}
}
