using UnityEngine;

namespace QuestSandbox {
// Swaps body skin materials of an imported character to QuestSandbox/Skin (soft scattering, roughness
// specular, rim), copying the glTF textures and factors. Eyes, mouth interior, nails, lashes and any
// transparent material keep the glTF shader. Body meshes are named "body:..." by the converter; models
// from elsewhere are matched by skin-like material names.
public static class SkinShading {
    static Shader skin;
    static readonly string[] SkinNames = { "skin", "face", "head", "lips", "ears", "neck", "torso", "body", "chest", "hips", "legs", "arms",
                                           "limbs", "hands", "feet", "shoulders", "forearms", "nipples", "genitals", "gens", "anus" };
    static readonly string[] Excluded = { "eye", "iris", "pupil", "sclera", "cornea", "tear", "lacrimal", "lash", "brow", "teeth", "gum",
                                          "tongue", "mouth", "nail", "reflection", "hair", "cloth" };
    static readonly int BaseTex = Shader.PropertyToID("baseColorTexture"), BaseColor = Shader.PropertyToID("baseColorFactor"),
                        NormalTex = Shader.PropertyToID("normalTexture"), NormalScale = Shader.PropertyToID("normalTexture_scale"),
                        Rough = Shader.PropertyToID("roughnessFactor");

    public static int Apply(GameObject root) {
        if (!SandboxSettings.RealisticSkin) return 0;
        if (!skin) skin = Shader.Find("QuestSandbox/Skin");
        if (!skin || !skin.isSupported) return 0;
        int swapped = 0;
        foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true)) {
            string mesh = r.gameObject.name.ToLowerInvariant();
            bool bodyMesh = mesh.StartsWith("body:") || mesh.Contains("genesis") || mesh.Contains("femaledummy") || mesh.Contains("maledummy");
            if (mesh.StartsWith("cloth:") || mesh.StartsWith("hair:") || mesh.StartsWith("lashes:")) continue;
            var mats = r.sharedMaterials;
            bool changed = false;
            for (int i = 0; i < mats.Length; i++) {
                var m = mats[i];
                if (!m || m.shader == skin || !IsSkin(m, bodyMesh)) continue;
                mats[i] = Convert(m); changed = true; swapped++;
            }
            if (changed) r.sharedMaterials = mats;
        }
        return swapped;
    }

    // Some VaM exports contain a second, smaller body-part mesh lying exactly on the main body. Two
    // surfaces in the same place z-fight: patchy colours, a "divided" head, flickering lines when moving.
    // A smaller "body:" mesh whose vertices (mostly) coincide with the main body's is hidden.
    public static int HideOverlappingBodyMeshes(GameObject root) {
        var bodies = new System.Collections.Generic.List<SkinnedMeshRenderer>();
        foreach (var r in root.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            if (r.sharedMesh && r.gameObject.name.ToLowerInvariant().StartsWith("body:")) bodies.Add(r);
        if (bodies.Count < 2) return 0;
        bodies.Sort((a, b) => b.sharedMesh.vertexCount.CompareTo(a.sharedMesh.vertexCount));
        var main = bodies[0]; const float cell = .004f;
        var grid = new System.Collections.Generic.HashSet<Vector3Int>();
        foreach (var v in main.sharedMesh.vertices) { var w = main.transform.TransformPoint(v); grid.Add(Vector3Int.FloorToInt(w / cell)); }
        int hidden = 0;
        for (int k = 1; k < bodies.Count; k++) {
            var r = bodies[k]; var vs = r.sharedMesh.vertices; if (vs.Length == 0) continue;
            int step = Mathf.Max(1, vs.Length / 400), near = 0, n = 0;
            for (int i = 0; i < vs.Length; i += step) {
                n++; var c = Vector3Int.FloorToInt(r.transform.TransformPoint(vs[i]) / cell);
                bool hit = false;
                for (int dx = -1; dx <= 1 && !hit; dx++) for (int dy = -1; dy <= 1 && !hit; dy++) for (int dz = -1; dz <= 1 && !hit; dz++)
                    hit = grid.Contains(c + new Vector3Int(dx, dy, dz));
                if (hit) near++;
            }
            if (near >= .8f * n) { r.enabled = false; hidden++; }
        }
        return hidden;
    }

    static bool IsSkin(Material m, bool bodyMesh) {
        if (m.renderQueue > 2450) return false;                     // alpha-tested/transparent stay on glTF
        string n = m.name.ToLowerInvariant();
        foreach (var x in Excluded) if (n.Contains(x)) return false;
        if (!m.HasProperty(BaseTex) || !m.GetTexture(BaseTex)) return false;
        // On the converter's body mesh every remaining material is skin (VaM splits the skin into many
        // regions: face, torso, limbs, nostrils, ...); leaving some on glTF made the body patchy.
        if (bodyMesh) return true;
        foreach (var x in SkinNames) if (n.Contains(x)) return true;
        return false;
    }

    static Material Convert(Material src) {
        var m = new Material(skin) { name = src.name + " (skin)" };
        m.SetTexture(BaseTex, src.GetTexture(BaseTex));
        m.SetTextureScale(BaseTex, src.GetTextureScale(BaseTex)); m.SetTextureOffset(BaseTex, src.GetTextureOffset(BaseTex));
        if (src.HasProperty(BaseColor)) m.SetColor(BaseColor, src.GetColor(BaseColor));
        if (src.HasProperty(NormalTex) && src.GetTexture(NormalTex)) {
            m.SetTexture(NormalTex, src.GetTexture(NormalTex));
            if (src.HasProperty(NormalScale)) m.SetFloat(NormalScale, src.GetFloat(NormalScale));
        }
        // One roughness for all skin regions (per-region values made some parts shinier than others).
        m.SetFloat(Rough, .55f);
        string n = src.name.ToLowerInvariant();
        if (n.Contains("lips")) { m.SetFloat("_SpecularStrength", .45f); m.SetFloat(Rough, .42f); }   // moist lips
        return m;
    }
}
}
