using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace QuestSandbox {
// Lightweight secondary motion for hair and clothing bone chains (verlet spring bones).
// Chains are detected from bone names (hair, ponytail, skirt, cape, coat, sleeve, ribbon...).
// Particles collide with the fitted body capsules. Visual-only: no mesh-level cloth solver,
// no self-collision, bounded to SandboxSettings.MaxSpringJoints particles per model.
public sealed class SecondaryMotion : MonoBehaviour {
    static readonly string[] Keywords = {"hair","ponytail","braid","bang","fringe","pigtail","skirt","cape","cloak","coat","scarf","ribbon","sleeve","dress","cloth","hood","necktie","tassel","earring","tail"};
    static readonly string[] Excluded = {"breast","pec","butt","glute","nipple","genital","belly"};
    public const float Stiffness = 1.1f, Drag = .35f, Gravity = .45f, ParticleRadius = .015f;

    sealed class Node {
        public Transform Bone; public Quaternion RestLocal; public Vector3 LocalTailDir; public float Length;
        public Vector3 Tail, PrevTail; public float Stiffness;
    }
    readonly List<Node> nodes = new();
    CapsuleFit[] capsules = System.Array.Empty<CapsuleFit>();
    bool wasEnabled = true; Vector3 lastRootPos;
    public int Count => nodes.Count;

    public static bool IsSecondaryBone(string boneName) {
        var n = HumanoidMap.Norm(boneName);
        if (Excluded.Any(e => n.Contains(e))) return false;
        return Keywords.Any(k => n.Contains(k));
    }

    public int Setup(HumanoidMap map, CapsuleFit[] bodyCapsules) {
        nodes.Clear();
        capsules = bodyCapsules ?? System.Array.Empty<CapsuleFit>();
        var core = new HashSet<Transform>(map.Bones.Where(b => b));
        var candidates = map.AllBones.Where(b => b && !core.Contains(b) && IsSecondaryBone(b.name) && !b.GetComponent<Rigidbody>())
                                     .OrderBy(Depth).ToList();
        foreach (var bone in candidates) {
            if (nodes.Count >= SandboxSettings.MaxSpringJoints) break;
            Transform child = null; float best = 0;
            foreach (Transform c in bone) { float d = Vector3.Distance(c.position, bone.position); if (d > best) { best = d; child = c; } }
            Vector3 tailWorld;
            if (child && best > .005f) tailWorld = child.position;
            else {
                var dir = bone.parent ? bone.position - bone.parent.position : -transform.up;
                float len = Mathf.Clamp(dir.magnitude * .6f, .02f, .15f);
                tailWorld = bone.position + (dir.sqrMagnitude > 1e-8f ? dir.normalized : -transform.up) * len;
            }
            var n = new Node { Bone = bone, RestLocal = bone.localRotation, Length = Vector3.Distance(bone.position, tailWorld),
                               LocalTailDir = bone.InverseTransformDirection(tailWorld - bone.position).normalized, Tail = tailWorld, PrevTail = tailWorld,
                               Stiffness = Stiffness * (IsCloth(bone.name) ? 1.4f : 1f) };
            if (n.Length > 1e-4f) nodes.Add(n);
        }
        lastRootPos = transform.position;
        return nodes.Count;
    }

    static bool IsCloth(string name) { var n = HumanoidMap.Norm(name); return n.Contains("skirt") || n.Contains("coat") || n.Contains("dress") || n.Contains("cape") || n.Contains("cloak"); }
    static int Depth(Transform t) { int d = 0; while (t.parent) { d++; t = t.parent; } return d; }

    public void ResetTails() { foreach (var n in nodes) { n.Bone.localRotation = n.RestLocal; n.Tail = n.PrevTail = n.Bone.position + n.Bone.rotation * n.LocalTailDir * n.Length; } }

    void LateUpdate() {
        if (nodes.Count == 0) return;
        bool on = SandboxSettings.SecondaryMotion;
        if (!on) { if (wasEnabled) { foreach (var n in nodes) n.Bone.localRotation = n.RestLocal; wasEnabled = false; } return; }
        if (!wasEnabled || (transform.position - lastRootPos).sqrMagnitude > .25f) { ResetTails(); wasEnabled = true; }
        lastRootPos = transform.position;
        float dt = Mathf.Min(Time.deltaTime, 1f / 30f);
        var gravity = Vector3.down * Gravity * dt;
        foreach (var n in nodes) {
            n.Bone.localRotation = n.RestLocal;
            var head = n.Bone.position;
            var restDir = n.Bone.rotation * n.LocalTailDir;
            var next = n.Tail + (n.Tail - n.PrevTail) * (1 - Drag) + restDir * (n.Stiffness * dt) + gravity;
            next = head + (next - head).normalized * n.Length;
            next = Collide(next, head, n.Length);
            n.PrevTail = n.Tail; n.Tail = next;
            n.Bone.rotation = Quaternion.FromToRotation(restDir, next - head) * n.Bone.rotation;
        }
    }

    Vector3 Collide(Vector3 p, Vector3 head, float length) {
        for (int i = 0; i < capsules.Length; i++) {
            if (!capsules[i].Bone) continue;
            capsules[i].WorldSegment(out var a, out var b);
            var ab = b - a; float l2 = ab.sqrMagnitude;
            var q = l2 > 1e-8f ? a + ab * Mathf.Clamp01(Vector3.Dot(p - a, ab) / l2) : a;
            var d = p - q; float r = capsules[i].Radius + ParticleRadius;
            if (d.sqrMagnitude < r * r && d.sqrMagnitude > 1e-10f) {
                p = q + d.normalized * r;
                p = head + (p - head).normalized * length;
            }
        }
        return p;
    }
}
}
