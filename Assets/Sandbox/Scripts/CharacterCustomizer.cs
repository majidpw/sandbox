using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;

namespace QuestSandbox {
// Appearance editing for a loaded character (works in every physics mode; nothing here moves bodies):
//  - Outfits / hair: extra GLBs converted with "outfit only"/"hair only" are bound to this
//    character's skeleton by bone name. The character always keeps an outfit (built-in or file).
//  - Accessory layers (hat, jacket, glasses, shoes, jewellery...) can be shown/hidden individually.
//  - Skin and hair tint, aging (only older than the original: grey hair, desaturation, wrinkle
//    overlays). There is deliberately no de-aging control.
//  - Morph editor over the model's blend shapes.
//  - Overlays (tattoos, wrinkles, veins, freckles): PNG files in Models/Overlays named
//    "<MaterialName>__<label>.png" (or "Body__<label>.png" for all skin materials), composited onto
//    the base texture once per change (no per-frame cost).
// Mesh naming from the converter: "body:", "cloth:", "hair:", "lashes:" prefixes.
public sealed class CharacterCustomizer : MonoBehaviour {
    static readonly string[] AccessoryWords = { "hat", "cap", "jacket", "coat", "glasses", "scarf", "glove", "shoe", "boot", "sock", "belt", "bag", "jewel", "necklace", "earring", "bracelet", "watch", "tie", "hood", "vest" };
    static readonly string[] NonSkinWords = { "iris", "cornea", "sclera", "pupil", "eye", "lash", "teeth", "tongue", "mouth", "nail", "tear", "brow" };
    public static readonly (string name, Color color)[] SkinTones = { ("Original", Color.white), ("Lighter", new Color(1.08f, 1.05f, 1.03f)), ("Warmer", new Color(1.04f, .97f, .9f)), ("Tan", new Color(.93f, .84f, .74f)), ("Deeper", new Color(.78f, .66f, .56f)), ("Cool", new Color(.96f, .97f, 1.02f)) };
    public static readonly (string name, Color color)[] HairColors = { ("Original", Color.white), ("Black", new Color(.25f, .23f, .22f)), ("Brown", new Color(.6f, .45f, .32f)), ("Auburn", new Color(.85f, .45f, .3f)), ("Blonde", new Color(1.25f, 1.12f, .85f)), ("Grey", new Color(.85f, .85f, .85f)), ("White", new Color(1.4f, 1.4f, 1.4f)) };
    static readonly int BaseColor = Shader.PropertyToID("baseColorFactor"), BaseTex = Shader.PropertyToID("baseColorTexture");

    public float Aging { get; private set; }   // 0 = as converted, 1 = noticeably older
    public int SkinTone { get; private set; }
    public int HairColor { get; private set; }
    public string Outfit { get; private set; } = "Built-in";
    public string Hair { get; private set; } = "Built-in";
    readonly Dictionary<string, Transform> bones = new Dictionary<string, Transform>();
    readonly Dictionary<Material, Color> originalColor = new Dictionary<Material, Color>();
    readonly Dictionary<Material, Texture> originalTex = new Dictionary<Material, Texture>();
    readonly Dictionary<Material, RenderTexture> composed = new Dictionary<Material, RenderTexture>();
    readonly List<GameObject> attachedOutfit = new List<GameObject>(), attachedHair = new List<GameObject>();
    readonly HashSet<string> enabledOverlays = new HashSet<string>();
    List<(SkinnedMeshRenderer r, int i)> morphs = new List<(SkinnedMeshRenderer, int)>();
    int morphIndex; string[] overlayFiles = new string[0]; int overlayIndex = -1;
    Material blend;

    public static string Kind(Renderer r) {
        var n = r.gameObject.name.ToLowerInvariant();
        int c = n.IndexOf(':');
        return c > 0 ? n.Substring(0, c) : "body";
    }

    public void Setup() {
        foreach (var smr in GetComponentsInChildren<SkinnedMeshRenderer>(true))
            foreach (var b in smr.bones) if (b && !bones.ContainsKey(b.name)) bones[b.name] = b;
        foreach (var r in GetComponentsInChildren<Renderer>(true))
            foreach (var m in Mats(r)) {
                if (!m) continue;  // empty material slot
                if (m.HasProperty(BaseColor) && !originalColor.ContainsKey(m)) originalColor[m] = m.GetColor(BaseColor);
                if (m.HasProperty(BaseTex) && !originalTex.ContainsKey(m)) originalTex[m] = m.GetTexture(BaseTex);
            }
        morphs = GetComponentsInChildren<SkinnedMeshRenderer>(true).Where(r => r.sharedMesh && Kind(r) == "body")
                 .SelectMany(r => Enumerable.Range(0, r.sharedMesh.blendShapeCount).Select(i => (r, i))).ToList();
    }

    IEnumerable<Renderer> RenderersOf(string kind) => GetComponentsInChildren<Renderer>(true).Where(r => Kind(r) == kind);

    // ---------------------------------------------------------------- outfits / hair
    public bool HasBuiltIn(string kind) => RenderersOf(kind).Any();

    // Binds every SkinnedMeshRenderer of an imported garment GLB to this character's bones.
    public string Attach(GameObject garment, string kind, string label) {
        var smrs = garment.GetComponentsInChildren<SkinnedMeshRenderer>(true);
        if (smrs.Length == 0) { Kill(garment); return label + ": no skinned meshes (convert with 'outfit only' / 'hair only')."; }
        foreach (var smr in smrs) {
            var missing = smr.bones.Where(b => b && !bones.ContainsKey(b.name)).Select(b => b.name).ToArray();
            if (missing.Length > 0) { Kill(garment); return $"{label}: skeleton mismatch ({missing.Length} bones missing, e.g. {missing[0]}). Convert it from the same character."; }
        }
        var list = kind == "hair" ? attachedHair : attachedOutfit;
        foreach (var g in list) if (g) Kill(g);
        list.Clear();
        foreach (var smr in smrs) {
            var local = garment.transform.InverseTransformPoint(smr.transform.position);
            smr.bones = smr.bones.Select(b => b ? bones[b.name] : null).ToArray();
            if (smr.rootBone && bones.TryGetValue(smr.rootBone.name, out var rb)) smr.rootBone = rb;
            smr.transform.SetParent(transform, false);
            smr.transform.localPosition = local; smr.transform.localRotation = Quaternion.identity; smr.transform.localScale = Vector3.one;
            smr.gameObject.name = (kind == "hair" ? "hair:" : "cloth:") + label + ":" + smr.gameObject.name.Split(':').Last();
            smr.updateWhenOffscreen = true;
            list.Add(smr.gameObject);
        }
        Kill(garment);  // its own skeleton is no longer referenced
        foreach (var r in RenderersOf(kind == "hair" ? "hair" : "cloth"))
            if (!list.Contains(r.gameObject)) r.enabled = false;   // hide the built-in set it replaces
        if (kind == "hair") Hair = label; else Outfit = label;
        Setup(); ApplyTints();
        return $"{(kind == "hair" ? "Hair" : "Outfit")}: {label}";
    }

    // Instances at runtime (per-character tints); shared in edit mode (tests) where instancing leaks.
    static Material[] Mats(Renderer r) => Application.isPlaying ? r.materials : r.sharedMaterials;
    static void Kill(Object o) { if (Application.isPlaying) Destroy(o); else DestroyImmediate(o); }

    public string UseBuiltIn(string kind) {
        var list = kind == "hair" ? attachedHair : attachedOutfit;
        if (!HasBuiltIn(kind == "hair" ? "hair" : "cloth")) return "This character has no built-in " + (kind == "hair" ? "hair" : "outfit") + ".";
        foreach (var g in list) if (g) Destroy(g);
        list.Clear();
        foreach (var r in RenderersOf(kind == "hair" ? "hair" : "cloth")) r.enabled = true;
        if (kind == "hair") Hair = "Built-in"; else Outfit = "Built-in";
        return $"{(kind == "hair" ? "Hair" : "Outfit")}: built-in";
    }

    // Accessory layers: only clothing items recognised as accessories can be hidden.
    public List<Renderer> Accessories() => RenderersOf("cloth").Where(r => AccessoryWords.Any(w => r.gameObject.name.ToLowerInvariant().Contains(w))).ToList();
    public string ToggleAccessory(int index) {
        var list = Accessories();
        if (list.Count == 0) return "No accessory layers (hat, jacket, glasses, shoes, jewellery...) on this outfit.";
        var r = list[((index % list.Count) + list.Count) % list.Count];
        r.enabled = !r.enabled;
        return $"{r.gameObject.name.Split(':').Last()}: {(r.enabled ? "shown" : "hidden")}";
    }

    // ---------------------------------------------------------------- tints and aging
    public string NextSkinTone() { SkinTone = (SkinTone + 1) % SkinTones.Length; ApplyTints(); return "Skin: " + SkinTones[SkinTone].name; }
    public string NextHairColor() { HairColor = (HairColor + 1) % HairColors.Length; ApplyTints(); return "Hair colour: " + HairColors[HairColor].name; }
    public string Age(float step) {
        Aging = Mathf.Clamp01(Aging + step);   // never below the original appearance
        ApplyTints(); Compose();
        return Aging <= 0 ? "Age: original" : $"Age: older {Aging * 100:F0}% (grey hair, skin tone, wrinkle overlays)";
    }

    void ApplyTints() {
        var skin = SkinTones[SkinTone].color;
        var hair = HairColors[HairColor].color;
        var grey = new Color(.82f, .82f, .82f);
        foreach (var r in GetComponentsInChildren<Renderer>(true)) {
            string kind = Kind(r);
            foreach (var m in Mats(r)) {
                if (!m) continue;  // empty material slot
                if (!originalColor.TryGetValue(m, out var c0)) continue;
                Color tint = Color.white;
                bool isSkin = kind == "body" && !NonSkinWords.Any(w => m.name.ToLowerInvariant().Contains(w));
                if (isSkin) tint = Color.Lerp(skin, skin * new Color(.97f, .95f, .94f), Aging);
                if (kind == "hair" || m.name.ToLowerInvariant().Contains("brow")) tint = Color.Lerp(hair, grey, Aging * .85f);
                m.SetColor(BaseColor, new Color(c0.r * tint.r, c0.g * tint.g, c0.b * tint.b, c0.a));
            }
        }
    }

    // ---------------------------------------------------------------- morph editor
    public string MorphStatus() {
        if (morphs.Count == 0) return "No blend shapes. Bake face/body morphs as expressions in the converter.";
        var (r, i) = morphs[morphIndex];
        return $"Morph {morphIndex + 1}/{morphs.Count}: {r.sharedMesh.GetBlendShapeName(i)} {r.GetBlendShapeWeight(i):F0}%";
    }
    public float SelectedMorphWeight => morphs.Count == 0 ? 0 : morphs[morphIndex].Item1.GetBlendShapeWeight(morphs[morphIndex].Item2);
    public string SelectMorph(int step) { if (morphs.Count > 0) morphIndex = ((morphIndex + step) % morphs.Count + morphs.Count) % morphs.Count; return MorphStatus(); }
    public string ChangeMorph(float step) {
        if (morphs.Count == 0) return MorphStatus();
        var (r, i) = morphs[morphIndex];
        r.SetBlendShapeWeight(i, Mathf.Clamp(r.GetBlendShapeWeight(i) + step, 0, 100));
        return MorphStatus();
    }
    public Dictionary<string, float> MorphWeights() {
        var d = new Dictionary<string, float>();
        foreach (var (r, i) in morphs) d[r.sharedMesh.GetBlendShapeName(i)] = r.GetBlendShapeWeight(i);
        return d;
    }
    public void SetMorphWeights(Dictionary<string, float> w) { foreach (var (r, i) in morphs) if (w.TryGetValue(r.sharedMesh.GetBlendShapeName(i), out var v)) r.SetBlendShapeWeight(i, v); }

    // ---------------------------------------------------------------- overlays
    public void ScanOverlays(string folder) {
        try { Directory.CreateDirectory(folder); overlayFiles = Directory.GetFiles(folder, "*.png").OrderBy(f => f).ToArray(); }
        catch { overlayFiles = new string[0]; }
    }
    public string NextOverlay() {
        if (overlayFiles.Length == 0) return "No overlays. Copy PNGs named <Material>__<label>.png to Models/Overlays.";
        overlayIndex = (overlayIndex + 1) % overlayFiles.Length;
        var f = overlayFiles[overlayIndex];
        return $"Overlay {overlayIndex + 1}/{overlayFiles.Length}: {Path.GetFileNameWithoutExtension(f)} ({(enabledOverlays.Contains(f) ? "on" : "off")})";
    }
    public string ToggleOverlay() {
        if (overlayIndex < 0 || overlayIndex >= overlayFiles.Length) return NextOverlay();
        var f = overlayFiles[overlayIndex];
        if (!enabledOverlays.Remove(f)) enabledOverlays.Add(f);
        Compose();
        return $"{Path.GetFileNameWithoutExtension(f)}: {(enabledOverlays.Contains(f) ? "on" : "off")}";
    }
    public IEnumerable<string> EnabledOverlays => enabledOverlays.Select(Path.GetFileName);
    public void SetOverlays(IEnumerable<string> names) {
        enabledOverlays.Clear();
        foreach (var n in names) { var f = overlayFiles.FirstOrDefault(x => Path.GetFileName(x) == n); if (f != null) enabledOverlays.Add(f); }
        Compose();
    }
    static bool IsAgingOverlay(string file) { var n = Path.GetFileName(file).ToLowerInvariant(); return n.Contains("wrinkle") || n.Contains("age"); }

    readonly Dictionary<string, Texture2D> overlayCache = new Dictionary<string, Texture2D>();
    Texture2D LoadOverlay(string file) {
        if (overlayCache.TryGetValue(file, out var t) && t) return t;
        t = new Texture2D(2, 2, TextureFormat.RGBA32, true);
        if (!t.LoadImage(File.ReadAllBytes(file))) { Destroy(t); return null; }
        overlayCache[file] = t; return t;
    }

    // Rebuild composited base textures for materials affected by enabled overlays (and aging overlays).
    void Compose() {
        var active = overlayFiles.Where(f => enabledOverlays.Contains(f) || (IsAgingOverlay(f) && Aging > 0)).ToList();
        if (!blend) { var sh = Shader.Find("Sprites/Default"); if (sh) blend = new Material(sh); }
        foreach (var r in GetComponentsInChildren<Renderer>(true)) {
            if (Kind(r) != "body") continue;
            foreach (var m in Mats(r)) {
                if (!m) continue;  // empty material slot
                if (!originalTex.TryGetValue(m, out var baseTex) || !baseTex) continue;
                string mat = m.name.Replace(" (Instance)", "").ToLowerInvariant();
                bool skin = !NonSkinWords.Any(w => mat.Contains(w));
                var mine = active.Where(f => {
                    var target = Path.GetFileNameWithoutExtension(f).Split(new[] { "__" }, System.StringSplitOptions.None)[0].ToLowerInvariant();
                    return target == "body" ? skin : mat.Contains(target);
                }).ToList();
                if (mine.Count == 0 || !blend) {
                    if (composed.TryGetValue(m, out var old)) { m.SetTexture(BaseTex, baseTex); old.Release(); Destroy(old); composed.Remove(m); }
                    continue;
                }
                if (!composed.TryGetValue(m, out var rt)) {
                    rt = new RenderTexture(baseTex.width, baseTex.height, 0, RenderTextureFormat.ARGB32, RenderTextureReadWrite.sRGB) { useMipMap = true, autoGenerateMips = true, name = m.name + " composed" };
                    rt.Create(); composed[m] = rt;
                }
                Graphics.Blit(baseTex, rt);
                foreach (var f in mine) {
                    var tex = LoadOverlay(f); if (!tex) continue;
                    float opacity = IsAgingOverlay(f) && !enabledOverlays.Contains(f) ? Aging : 1f;
                    blend.color = new Color(1, 1, 1, opacity);
                    Graphics.Blit(tex, rt, blend);
                }
                m.SetTexture(BaseTex, rt);
            }
        }
    }

    void OnDestroy() {
        foreach (var rt in composed.Values) if (rt) { rt.Release(); Destroy(rt); }
        foreach (var t in overlayCache.Values) if (t) Destroy(t);
        if (blend) Destroy(blend);
    }
}
}
