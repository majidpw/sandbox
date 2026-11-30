using System.Collections.Generic;
using UnityEngine;

namespace QuestSandbox {
// Builds an original skinned box mannequin (same 12-bone layout as Samples/Robot.glb,
// facing +Z, with an optional 3-bone hair chain). Used by automated tests and as a
// fallback test subject; contains no third-party assets.
public static class ProceduralRig {
    static readonly string[] Names = {"hips","spine","chest","head","leftarm","leftforearm","rightarm","rightforearm","leftupleg","leftleg","rightupleg","rightleg"};
    // Character faces +Z, so its left side is -X.
    static readonly Vector3[] Positions = {
        new(0,.85f,0), new(0,1.04f,0), new(0,1.24f,0), new(0,1.58f,0),
        new(-.22f,1.33f,0), new(-.46f,1.33f,0), new(.22f,1.33f,0), new(.46f,1.33f,0),
        new(-.12f,.8f,0), new(-.12f,.42f,0), new(.12f,.8f,0), new(.12f,.42f,0)};
    static readonly int[] Parents = {-1,0,1,2,2,4,2,6,0,8,0,10};
    static readonly Vector3[] BoxCenter = {
        new(0,.87f,0), new(0,1.05f,0), new(0,1.27f,0), new(0,1.62f,0),
        new(-.34f,1.33f,0), new(-.57f,1.33f,0), new(.34f,1.33f,0), new(.57f,1.33f,0),
        new(-.12f,.61f,0), new(-.12f,.22f,0), new(.12f,.61f,0), new(.12f,.22f,0)};
    static readonly Vector3[] BoxSize = {
        new(.32f,.19f,.2f), new(.24f,.2f,.18f), new(.38f,.24f,.22f), new(.19f,.23f,.19f),
        new(.24f,.1f,.1f), new(.23f,.09f,.09f), new(.24f,.1f,.1f), new(.23f,.09f,.09f),
        new(.13f,.36f,.14f), new(.11f,.38f,.14f), new(.13f,.36f,.14f), new(.11f,.38f,.14f)};

    public static GameObject Create(string name = "Procedural mannequin", bool hair = true) {
        var root = new GameObject(name);
        var bones = new List<Transform>();
        for (int i = 0; i < Names.Length; i++) {
            var t = new GameObject(Names[i]).transform;
            t.SetParent(Parents[i] >= 0 ? bones[Parents[i]] : root.transform, false);
            t.position = Positions[i];
            bones.Add(t);
        }
        var centers = new List<Vector3>(BoxCenter); var sizes = new List<Vector3>(BoxSize);
        if (hair) {
            var parent = bones[3];
            for (int k = 0; k < 3; k++) {
                var t = new GameObject("hair_" + k).transform; t.SetParent(parent, false);
                t.position = new Vector3(0, 1.66f - k * .08f, -.11f - k * .01f); parent = t; bones.Add(t);
                centers.Add(t.position + new Vector3(0, -.04f, 0)); sizes.Add(new Vector3(.08f, .08f, .02f));
            }
        }
        var mesh = new Mesh { name = name + " mesh" };
        var verts = new List<Vector3>(); var weights = new List<BoneWeight>(); var tris = new List<int>();
        for (int b = 0; b < centers.Count; b++) AddBox(centers[b], sizes[b], b, verts, weights, tris);
        mesh.SetVertices(verts); mesh.SetTriangles(tris, 0); mesh.boneWeights = weights.ToArray();
        var bind = new Matrix4x4[bones.Count];
        for (int i = 0; i < bones.Count; i++) bind[i] = bones[i].worldToLocalMatrix * root.transform.localToWorldMatrix;
        mesh.bindposes = bind; mesh.RecalculateNormals(); mesh.RecalculateBounds();
        var skin = new GameObject("Mannequin mesh").AddComponent<SkinnedMeshRenderer>();
        skin.transform.SetParent(root.transform, false);
        skin.sharedMesh = mesh; skin.bones = bones.ToArray(); skin.rootBone = bones[0];
        return root;
    }

    static void AddBox(Vector3 c, Vector3 s, int bone, List<Vector3> verts, List<BoneWeight> weights, List<int> tris) {
        int start = verts.Count;
        for (int i = 0; i < 8; i++) {
            verts.Add(c + Vector3.Scale(s * .5f, new Vector3((i & 1) == 0 ? -1 : 1, (i & 2) == 0 ? -1 : 1, (i & 4) == 0 ? -1 : 1)));
            weights.Add(new BoneWeight { boneIndex0 = bone, weight0 = 1 });
        }
        int[] faces = {0,2,1, 1,2,3, 4,5,6, 5,7,6, 0,1,4, 1,5,4, 2,6,3, 3,6,7, 0,4,2, 2,4,6, 1,3,5, 3,7,5};
        foreach (var f in faces) tris.Add(start + f);
    }
}
}
