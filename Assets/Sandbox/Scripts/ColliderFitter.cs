using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace QuestSandbox {
// Per-rig capsule fitting. Each skinned vertex is assigned to the mapped body that
// owns its dominant bone (or that bone's nearest mapped ancestor), and the capsule
// radius/extent is taken from a robust percentile of distances to the bone segment.
// Requires readable mesh data (GLTFAST_KEEP_MESH_DATA); otherwise uses defaults.
public struct CapsuleFit {
    public Transform Bone;
    public Vector3 LocalCenter, LocalAxis; // in bone space
    public float Radius, Length;           // world metres; Length includes both caps
    public bool Fitted;
    public Vector3 WorldCenter => Bone.TransformPoint(LocalCenter);
    public Vector3 WorldAxis => Bone.TransformDirection(LocalAxis).normalized;
    public void WorldSegment(out Vector3 a, out Vector3 b) {
        var half = Mathf.Max(0, Length * .5f - Radius) * WorldAxis;
        a = WorldCenter - half; b = WorldCenter + half;
    }
}

public static class ColliderFitter {
    public static readonly float[] DefaultRadii = {.11f,.095f,.12f,.09f,.045f,.038f,.045f,.038f,.07f,.045f,.07f,.045f};
    const int MinVertices = 8;
    const float Percentile = .8f;

    public static CapsuleFit[] Fit(GameObject root, HumanoidMap map, out string note) {
        var fits = new CapsuleFit[HumanoidMap.BodyCount];
        float scale = Mathf.Max(.001f, root.transform.lossyScale.y);
        // Default segments from the skeleton.
        for (int i = 0; i < fits.Length; i++) {
            var t = map.Bones[i];
            GetSegment(map, i, out var a, out var b);
            var axis = (b - a).sqrMagnitude > 1e-8f ? (b - a).normalized : t.up;
            float r = DefaultRadii[i] * scale;
            float len = Vector3.Distance(a, b) + r;
            fits[i] = MakeFit(t, (a + b) * .5f, axis, r, Mathf.Max(2 * r, len), false);
        }
        var samples = new List<float>[fits.Length];   // perpendicular distance to the bone axis
        var along = new List<float>[fits.Length];     // position along the bone segment (0 = joint, 1 = segment end)
        var tMin = new float[fits.Length]; var tMax = new float[fits.Length];
        for (int i = 0; i < fits.Length; i++) { samples[i] = new List<float>(); along[i] = new List<float>(); tMin[i] = float.MaxValue; tMax[i] = float.MinValue; }
        var owner = BuildOwnerLookup(map);
        int used = 0, unreadable = 0;
        var baked = new Mesh();
        foreach (var smr in root.GetComponentsInChildren<SkinnedMeshRenderer>(true)) {
            var mesh = smr.sharedMesh;
            if (!mesh) continue;
            if (!mesh.isReadable) { unreadable++; continue; }
            var weights = mesh.boneWeights; var bones = smr.bones;
            if (weights.Length != mesh.vertexCount || bones.Length == 0) continue;
            smr.BakeMesh(baked, true);
            var verts = baked.vertices;
            var m = smr.transform.localToWorldMatrix;
            if (smr.transform.lossyScale != Vector3.one) m = Matrix4x4.TRS(smr.transform.position, smr.transform.rotation, Vector3.one);
            int stride = Mathf.Max(1, verts.Length / 6000); // bounded cost on large meshes
            for (int v = 0; v < verts.Length; v += stride) {
                int bi = weights[v].boneIndex0;
                if (bi < 0 || bi >= bones.Length || !bones[bi] || !owner.TryGetValue(bones[bi], out int body)) continue;
                var p = m.MultiplyPoint3x4(verts[v]);
                GetSegment(map, body, out var a, out var b);
                var ab = b - a; float len2 = ab.sqrMagnitude;
                float tt = len2 > 1e-8f ? Vector3.Dot(p - a, ab) / len2 : 0;
                samples[body].Add(Vector3.Distance(p, a + ab * tt));
                along[body].Add(tt);
                tMin[body] = Mathf.Min(tMin[body], tt); tMax[body] = Mathf.Max(tMax[body], tt);
                used++;
            }
        }
        if (Application.isPlaying) Object.Destroy(baked); else Object.DestroyImmediate(baked);
        int fitted = 0;
        for (int i = 0; i < fits.Length; i++) {
            if (samples[i].Count < MinVertices) continue;
            // Radius from skin alongside the bone only: vertices beyond the segment (feet below shins,
            // hands beyond forearms, toes) must not inflate the limb radius; they only extend the length.
            var radial = new List<float>();
            for (int k = 0; k < samples[i].Count; k++) if (along[i][k] >= -.05f && along[i][k] <= 1.05f) radial.Add(samples[i][k]);
            if (radial.Count < MinVertices) radial = samples[i];
            radial.Sort();
            float r = radial[Mathf.Clamp((int)(radial.Count * Percentile), 0, radial.Count - 1)];
            r = Mathf.Clamp(r, .015f * scale, .3f * scale);
            GetSegment(map, i, out var a, out var b);
            var ab = b - a;
            // Extend leaf bodies (head, forearms with hands, shins with feet) to cover their skin.
            float lo = Mathf.Clamp(tMin[i], -.25f, 0f), hi = Mathf.Clamp(tMax[i], 1f, HumanoidMap.End[i] < 0 ? 4f : 1.15f);
            var a2 = a + ab * lo; var b2 = a + ab * hi;
            // Keep the capsule off the parent joint so neighbours do not overlap heavily.
            var axis = ab.sqrMagnitude > 1e-8f ? ab.normalized : map.Bones[i].up;
            float len = Mathf.Max(2 * r, Vector3.Distance(a2, b2));
            fits[i] = MakeFit(map.Bones[i], (a2 + b2) * .5f, axis, r, len, true);
            fitted++;
        }
        note = fitted > 0 ? $"Colliders fitted to skin on {fitted}/12 bodies ({used} samples)." :
               unreadable > 0 ? "Mesh not readable; default collider sizes used." : "Default collider sizes used.";
        return fits;
    }

    static CapsuleFit MakeFit(Transform bone, Vector3 worldCenter, Vector3 worldAxis, float radius, float length, bool fitted) =>
        new CapsuleFit { Bone = bone, LocalCenter = bone.InverseTransformPoint(worldCenter), LocalAxis = bone.InverseTransformDirection(worldAxis).normalized,
                         Radius = radius, Length = length, Fitted = fitted };

    // Segment from the bone to its mapped end, its farthest child, or a short default.
    public static void GetSegment(HumanoidMap map, int i, out Vector3 a, out Vector3 b) {
        var t = map.Bones[i]; a = t.position;
        int end = HumanoidMap.End[i];
        if (end >= 0 && map.Bones[end]) { b = map.Bones[end].position; return; }
        // Head: axis continues up the neck (children are eyes/hair/jaw and point sideways or backwards).
        if (i == (int)Body.Head && HumanoidMap.Parent[i] >= 0 && map.Bones[HumanoidMap.Parent[i]]) {
            var up = a - map.Bones[HumanoidMap.Parent[i]].position;
            b = a + (up.sqrMagnitude > 1e-8f ? up.normalized : Vector3.up) * .12f * Mathf.Max(.001f, t.lossyScale.y); return;
        }
        Transform child = null; float best = 0;
        foreach (Transform c in t) { float d = Vector3.Distance(c.position, a); if (d > best) { best = d; child = c; } }
        if (child && best > .01f) { b = child.position; return; }
        var parent = HumanoidMap.Parent[i] >= 0 ? map.Bones[HumanoidMap.Parent[i]] : null;
        var dir = parent ? (a - parent.position) : Vector3.up;
        b = a + (dir.sqrMagnitude > 1e-8f ? dir.normalized : Vector3.up) * .12f * Mathf.Max(.001f, t.lossyScale.y);
    }

    static Dictionary<Transform, int> BuildOwnerLookup(HumanoidMap map) {
        var owner = new Dictionary<Transform, int>();
        var mapped = new Dictionary<Transform, int>();
        for (int i = 0; i < map.Bones.Length; i++) if (map.Bones[i]) mapped[map.Bones[i]] = i;
        foreach (var bone in map.AllBones) {
            for (var t = bone; t; t = t.parent) if (mapped.TryGetValue(t, out int i)) { owner[bone] = i; break; }
        }
        return owner;
    }
}
}
