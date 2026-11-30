using System.Collections.Generic;
using UnityEngine;

namespace QuestSandbox {
// Materials and text helpers for objects created at runtime.
// Runtime-created primitives would use the Built-in "Standard" shader, which is NOT in the player
// build because no scene material references it (it rendered magenta on device). The glTF shaders
// are always included (QuestSetup), so all app visuals use them: lit = glTF/PbrMetallicRoughness,
// flat = glTF/Unlit. Materials are cached per colour.
public static class Visuals {
    static readonly int BaseColor = Shader.PropertyToID("baseColorFactor");
    static readonly int Metallic = Shader.PropertyToID("metallicFactor");
    static readonly int Roughness = Shader.PropertyToID("roughnessFactor");
    static readonly Dictionary<(Color, bool), Material> cache = new Dictionary<(Color, bool), Material>();
    static Shader lit, unlit;

    public static Material Lit(Color c) => Get(c, true);
    public static Material Unlit(Color c) => Get(c, false);

    static Material Get(Color c, bool isLit) {
        if (cache.TryGetValue((c, isLit), out var m) && m) return m;
        if (!lit) lit = Shader.Find("glTF/PbrMetallicRoughness");
        if (!unlit) unlit = Shader.Find("glTF/Unlit");
        var shader = isLit ? lit : unlit;
        if (!shader) shader = isLit ? unlit : lit;        // either one is better than the error shader
        m = shader ? new Material(shader) : new Material(Shader.Find("Hidden/InternalErrorShader"));
        m.name = (isLit ? "Lit " : "Unlit ") + ColorUtility.ToHtmlStringRGB(c);
        if (m.HasProperty(BaseColor)) m.SetColor(BaseColor, c); else m.color = c;
        if (m.HasProperty(Metallic)) m.SetFloat(Metallic, 0f);
        if (m.HasProperty(Roughness)) m.SetFloat(Roughness, .6f);
        m.enableInstancing = true;
        cache[(c, isLit)] = m;
        return m;
    }

    // GameObject.CreatePrimitive plus a guaranteed collider of the matching type. Referencing the collider
    // types here also keeps them from being stripped from the player (see Assets/link.xml).
    public static GameObject Primitive(PrimitiveType type) {
        var go = GameObject.CreatePrimitive(type);
        if (!go.GetComponent<Collider>()) {
            switch (type) {
                case PrimitiveType.Sphere: go.AddComponent<SphereCollider>(); break;
                case PrimitiveType.Capsule: case PrimitiveType.Cylinder: go.AddComponent<CapsuleCollider>(); break;
                case PrimitiveType.Cube: go.AddComponent<BoxCollider>(); break;
                default: go.AddComponent<MeshCollider>(); break;
            }
        }
        return go;
    }

    static readonly Dictionary<Texture, Material> textured = new Dictionary<Texture, Material>();
    static readonly int BaseTexture = Shader.PropertyToID("baseColorTexture");
    // Unlit material showing a picture (gallery thumbnails).
    public static Material Textured(Texture tex) {
        if (textured.TryGetValue(tex, out var m) && m) return m;
        m = new Material(Unlit(Color.white)) { name = "Picture " + tex.name };
        if (m.HasProperty(BaseTexture)) m.SetTexture(BaseTexture, tex); else m.mainTexture = tex;
        textured[tex] = m;
        return m;
    }

    // See-through colour (menu backgrounds). Sprites/Default is always included in the build.
    static readonly Dictionary<Color, Material> transparent = new Dictionary<Color, Material>();
    public static Material Transparent(Color c) {
        if (transparent.TryGetValue(c, out var m) && m) return m;
        var sh = Shader.Find("Sprites/Default");
        m = sh ? new Material(sh) { color = c, name = "Transparent " + ColorUtility.ToHtmlStringRGBA(c) } : Unlit(c);
        transparent[c] = m;
        return m;
    }

    public static void Paint(GameObject go, Color c, bool isLit = true) {
        var r = go.GetComponent<Renderer>(); if (r) r.sharedMaterial = isLit ? Lit(c) : Unlit(c);
    }

    // Inserts line breaks so TextMesh (which never wraps) stays within maxChars per line.
    public static string Wrap(string text, int maxChars) {
        if (string.IsNullOrEmpty(text)) return text;
        var sb = new System.Text.StringBuilder();
        foreach (var line in text.Split('\n')) {
            int col = 0;
            foreach (var word in line.Split(' ')) {
                if (col > 0 && col + word.Length + 1 > maxChars) { sb.Append('\n'); col = 0; }
                else if (col > 0) { sb.Append(' '); col++; }
                sb.Append(word); col += word.Length;
            }
            sb.Append('\n');
        }
        return sb.ToString().TrimEnd('\n');
    }
}

// Scales a TextMesh down (never up) so its rendered bounds fit a box: keeps button labels inside
// their buttons and the status text inside the panel, independent of font metrics.
[RequireComponent(typeof(TextMesh))]
public sealed class LabelFit : MonoBehaviour {
    public float maxWidth = .33f, maxHeight = .07f;
    Vector3 baseScale; string lastText; MeshRenderer r; TextMesh t;
    void Awake() { baseScale = transform.localScale; r = GetComponent<MeshRenderer>(); t = GetComponent<TextMesh>(); }
    void LateUpdate() {
        if (t.text == lastText) return;
        transform.localScale = baseScale;
        var size = r.bounds.size;
        if (size.x <= 1e-5f) return;                       // mesh not generated yet; retry next frame
        lastText = t.text;
        var parentScale = transform.parent ? transform.parent.lossyScale.x : 1f;
        float w = size.x / parentScale, h = size.y / parentScale;
        float k = Mathf.Min(1f, maxWidth / Mathf.Max(w, 1e-5f), maxHeight / Mathf.Max(h, 1e-5f));
        transform.localScale = baseScale * k;
    }
}
}
