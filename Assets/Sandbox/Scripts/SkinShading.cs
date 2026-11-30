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
            bool bodyMesh = mesh.StartsWith("body:") || mesh.Contains("body") || mesh.Contains("genesis") || mesh.Contains("female") || mesh.Contains("male");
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

    static bool IsSkin(Material m, bool bodyMesh) {
        if (m.renderQueue > 2450) return false;                     // alpha-tested/transparent stay on glTF
        string n = m.name.ToLowerInvariant();
        foreach (var x in Excluded) if (n.Contains(x)) return false;
        if (!m.HasProperty(BaseTex) || !m.GetTexture(BaseTex)) return false;
        foreach (var x in SkinNames) if (n.Contains(x)) return true;
        return bodyMesh && n.Contains("defaultmat");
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
        if (src.HasProperty(Rough)) m.SetFloat(Rough, Mathf.Clamp(src.GetFloat(Rough), .35f, .8f));
        string n = src.name.ToLowerInvariant();
        if (n.Contains("lips")) { m.SetFloat("_SpecularStrength", .45f); m.SetFloat(Rough, .4f); }   // moist lips
        return m;
    }
}
}
