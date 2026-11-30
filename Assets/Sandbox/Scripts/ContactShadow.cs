using System;
using UnityEngine;

namespace QuestSandbox {
// Grounds the character in passthrough (Meta MR guidance: a drop shadow "pins" virtual content to
// the real floor). A soft blob under the whole body follows its footprint (standing, sitting or
// lying) and fades as the body is lifted; two small darker blobs under the feet give contact.
// Premultiplied Sprites/Default writes alpha, so the shadow darkens the real floor in passthrough.
// Cost: three quads, no shadow maps.
public sealed class ContactShadow : MonoBehaviour {
    Func<float> floor; Renderer[] body; Transform leftFoot, rightFoot;
    Transform main, footL, footR; Material mainMat, footMat;
    static Texture2D blob;

    public static ContactShadow Attach(GameObject character, Func<float> floorY) {
        var s = character.GetComponent<ContactShadow>() ?? character.AddComponent<ContactShadow>();
        s.floor = floorY; return s;
    }

    void Start() {
        body = GetComponentsInChildren<SkinnedMeshRenderer>();
        var map = HumanoidMap.Build(gameObject);
        leftFoot = Foot(map[Body.LeftShin]); rightFoot = Foot(map[Body.RightShin]);
        mainMat = Make(.42f); footMat = Make(.5f);
        main = Quad("Shadow", mainMat); footL = Quad("Foot shadow L", footMat); footR = Quad("Foot shadow R", footMat);
    }

    static Transform Foot(Transform shin) {
        Transform best = null; float d = 0;
        if (shin) foreach (Transform k in shin) { float x = Vector3.Distance(k.position, shin.position); if (x > d) { d = x; best = k; } }
        return best;
    }

    Material Make(float alpha) {
        var sh = Shader.Find("Sprites/Default");
        var m = sh ? new Material(sh) : new Material(Shader.Find("Unlit/Transparent"));
        m.mainTexture = Blob(); m.color = new Color(0, 0, 0, alpha); m.renderQueue = 2990;   // before other transparent UI
        return m;
    }

    // Radial gradient: opaque centre, smooth (smoothstep) falloff to the edge.
    static Texture2D Blob() {
        if (blob) return blob;
        const int n = 64; blob = new Texture2D(n, n, TextureFormat.RGBA32, true) { wrapMode = TextureWrapMode.Clamp, name = "Contact shadow" };
        var px = new Color32[n * n];
        for (int y = 0; y < n; y++) for (int x = 0; x < n; x++) {
            float dx = (x + .5f) / n * 2 - 1, dy = (y + .5f) / n * 2 - 1, r = Mathf.Sqrt(dx * dx + dy * dy);
            float a = 1 - Mathf.SmoothStep(0, 1, Mathf.Clamp01(r)); a *= a;
            px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255));
        }
        blob.SetPixels32(px); blob.Apply(true, true);
        return blob;
    }

    Transform Quad(string name, Material m) {
        var q = Visuals.Primitive(PrimitiveType.Quad); q.name = name;
        var col = q.GetComponent<Collider>(); if (col) Destroy(col);
        var r = q.GetComponent<Renderer>(); r.sharedMaterial = m;
        r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off; r.receiveShadows = false;
        return q.transform;   // not parented: stays flat on the floor whatever the body does
    }

    void LateUpdate() {
        if (!main || floor == null) return;
        float y = floor();
        bool any = false; Bounds b = default;
        foreach (var r in body) { if (!r || !r.enabled) continue; if (!any) { b = r.bounds; any = true; } else b.Encapsulate(r.bounds); }
        if (!any) { main.gameObject.SetActive(false); footL.gameObject.SetActive(false); footR.gameObject.SetActive(false); return; }
        float lift = Mathf.Max(0, b.min.y - y);
        // Footprint of the body, slightly wider than its bounds, flattened onto the floor.
        Place(main, new Vector3(b.center.x, y + .002f, b.center.z), new Vector2(b.size.x * .9f + .25f, b.size.z * .9f + .25f), mainMat, .42f * Mathf.Clamp01(1 - lift / .8f));
        PlaceFoot(footL, leftFoot, y); PlaceFoot(footR, rightFoot, y);
    }

    void PlaceFoot(Transform q, Transform foot, float y) {
        if (!foot) { q.gameObject.SetActive(false); return; }
        float h = Mathf.Max(0, foot.position.y - y - .05f);
        var fwd = foot.parent ? Vector3.ProjectOnPlane(foot.position - foot.parent.position, Vector3.up) : transform.forward;
        if (fwd.sqrMagnitude < 1e-4f) fwd = transform.forward;
        q.gameObject.SetActive(true);
        q.SetPositionAndRotation(new Vector3(foot.position.x, y + .003f, foot.position.z) + fwd.normalized * .05f,
                                 Quaternion.LookRotation(Vector3.down, fwd.normalized));
        q.localScale = new Vector3(.13f, .26f, 1);
        footMat.color = new Color(0, 0, 0, .5f * Mathf.Clamp01(1 - h / .15f));
    }

    static void Place(Transform q, Vector3 pos, Vector2 size, Material m, float alpha) {
        q.gameObject.SetActive(alpha > .01f);
        q.SetPositionAndRotation(pos, Quaternion.Euler(90, 0, 0));
        q.localScale = new Vector3(size.x, size.y, 1);
        m.color = new Color(0, 0, 0, alpha);
    }

    void OnDestroy() {
        foreach (var t in new[] { main, footL, footR }) if (t) Destroy(t.gameObject);
        if (mainMat) Destroy(mainMat); if (footMat) Destroy(footMat);
    }
}
}
