using System;
using System.Collections.Generic;
using UnityEngine;

namespace QuestSandbox {
// Small world-space UI kit for the sandbox: rounded panels, buttons with hover/press feedback and
// sounds, on/off toggles that show their state, sliders dragged with the pointer (trigger or pinch),
// tabs and crisp text. No extra packages: meshes are generated, interaction goes through WorldButton /
// WorldSlider and HandContacts' pointer.
public static class VRUI {
    public static readonly Color PanelColor = new Color(.04f, .055f, .07f, .78f), Card = new Color(.1f, .13f, .17f, .85f),
        ButtonColor = new Color(.13f, .2f, .27f), HoverColor = new Color(.2f, .42f, .58f), Accent = new Color(.22f, .62f, .86f),
        OnColor = new Color(.2f, .75f, .45f), OffColor = new Color(.32f, .36f, .4f), TextColor = new Color(.92f, .95f, .98f),
        Dim = new Color(.62f, .7f, .78f);
    static Font font;
    static readonly Dictionary<(int, int, int), Mesh> meshes = new Dictionary<(int, int, int), Mesh>();

    // Rounded rectangle in the XY plane, facing -Z (towards the viewer of a panel), centred on 0.
    public static Mesh RoundedRect(float w, float h, float r, int seg = 6) {
        var key = (Mathf.RoundToInt(w * 1000), Mathf.RoundToInt(h * 1000), Mathf.RoundToInt(r * 1000));
        if (meshes.TryGetValue(key, out var m) && m) return m;
        r = Mathf.Min(r, Mathf.Min(w, h) * .5f);
        var outline = new List<Vector3>();
        Vector2[] centres = { new Vector2(w / 2 - r, h / 2 - r), new Vector2(-w / 2 + r, h / 2 - r), new Vector2(-w / 2 + r, -h / 2 + r), new Vector2(w / 2 - r, -h / 2 + r) };
        for (int c = 0; c < 4; c++)
            for (int i = 0; i <= seg; i++) {
                float a = (c * 90f + i * 90f / seg) * Mathf.Deg2Rad;
                outline.Add(new Vector3(centres[c].x + Mathf.Cos(a) * r, centres[c].y + Mathf.Sin(a) * r, 0));
            }
        var verts = new List<Vector3> { Vector3.zero }; verts.AddRange(outline);
        var tris = new List<int>();
        for (int i = 1; i <= outline.Count; i++) { int j = i % outline.Count + 1; tris.Add(0); tris.Add(j); tris.Add(i); }
        var uv = new List<Vector2>(); foreach (var v in verts) uv.Add(new Vector2(v.x / w + .5f, v.y / h + .5f));
        var normals = new List<Vector3>(); foreach (var _ in verts) normals.Add(Vector3.back);
        m = new Mesh { name = $"Rounded {w:F2}x{h:F2}" };
        m.SetVertices(verts); m.SetTriangles(tris, 0); m.SetUVs(0, uv); m.SetNormals(normals); m.RecalculateBounds();
        meshes[key] = m;
        return m;
    }

    public static GameObject Rect(Transform parent, Vector3 pos, float w, float h, float r, Color color, string name = "Rect") {
        var go = new GameObject(name); go.transform.SetParent(parent, false); go.transform.localPosition = pos;
        go.AddComponent<MeshFilter>().sharedMesh = RoundedRect(w, h, r);
        go.AddComponent<MeshRenderer>().sharedMaterial = color.a < .999f ? Visuals.Transparent(color) : Visuals.Unlit(color);
        return go;
    }
    public const float MenuScale = .62f;   // world size of menus (1 = designed size)

    public static TextMesh Text(Transform parent, string words, Vector3 pos, float size, float maxW, float maxH, TextAnchor anchor = TextAnchor.MiddleCenter, Color? color = null) {
        var go = new GameObject("Text"); go.transform.SetParent(parent, false); go.transform.localPosition = pos;
        var t = go.AddComponent<TextMesh>();
        if (!font) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font) { t.font = font; go.GetComponent<MeshRenderer>().sharedMaterial = font.material; }
        // Large glyph atlas + small character size = crisp text in the headset.
        t.fontSize = 96; t.characterSize = size * .5f; t.text = words; t.anchor = anchor;
        t.alignment = anchor == TextAnchor.MiddleLeft ? TextAlignment.Left : anchor == TextAnchor.MiddleRight ? TextAlignment.Right : TextAlignment.Center;
        t.color = color ?? TextColor;
        var fit = go.AddComponent<LabelFit>(); fit.maxWidth = maxW; fit.maxHeight = maxH;
        return t;
    }

    public static WorldButton Button(Transform parent, string caption, Vector3 pos, float w, float h, Action action, Color? color = null) {
        var go = Rect(parent, pos, w, h, Mathf.Min(.018f, h * .3f), color ?? ButtonColor, "Button " + caption);
        var box = go.AddComponent<BoxCollider>(); box.size = new Vector3(w, h, .02f); box.isTrigger = true;
        var b = go.AddComponent<WorldButton>(); b.action = action;
        Text(go.transform, caption, new Vector3(0, 0, -.004f), .006f, w * .88f, h * .62f);
        return b;
    }

    // Button with an on/off pill on its right; the pill follows the getter every frame.
    public static WorldButton Toggle(Transform parent, string caption, Vector3 pos, float w, float h, Func<bool> get, Action toggle) {
        var go = Rect(parent, pos, w, h, Mathf.Min(.018f, h * .3f), ButtonColor, "Toggle " + caption);
        var box = go.AddComponent<BoxCollider>(); box.size = new Vector3(w, h, .02f); box.isTrigger = true;
        var b = go.AddComponent<WorldButton>(); b.action = toggle;
        Text(go.transform, caption, new Vector3(-w * .08f, 0, -.004f), .006f, w * .66f, h * .62f);
        var pill = Rect(go.transform, new Vector3(w / 2 - .045f, 0, -.003f), .06f, h * .5f, h * .25f, OffColor, "Pill");
        var knob = Rect(pill.transform, new Vector3(-.015f, 0, -.002f), h * .38f, h * .38f, h * .19f, TextColor, "Knob");
        var state = go.AddComponent<ToggleState>(); state.Init(get, pill.GetComponent<MeshRenderer>(), knob.transform);
        return b;
    }

    public static WorldSlider Slider(Transform parent, string caption, Vector3 pos, float w, float min, float max, Func<float> get, Action<float> set, Func<float, string> format) {
        var root = new GameObject("Slider " + caption).transform; root.SetParent(parent, false); root.localPosition = pos;
        var label = Text(root, caption, new Vector3(-w / 2, .028f, -.004f), .0055f, w * .6f, .03f, TextAnchor.MiddleLeft, Dim);
        var value = Text(root, "", new Vector3(w / 2, .028f, -.004f), .0055f, w * .35f, .03f, TextAnchor.MiddleRight, TextColor);
        Rect(root, new Vector3(0, -.012f, 0), w, .014f, .007f, OffColor, "Track");
        var fill = Rect(root, new Vector3(0, -.012f, -.001f), w, .014f, .007f, Accent, "Fill");
        var knob = Rect(root, new Vector3(0, -.012f, -.003f), .03f, .03f, .015f, TextColor, "Knob");
        var hit = new GameObject("Hit"); hit.transform.SetParent(root, false); hit.transform.localPosition = new Vector3(0, -.012f, 0);
        var box = hit.AddComponent<BoxCollider>(); box.size = new Vector3(w + .04f, .05f, .03f); box.isTrigger = true;
        var s = hit.AddComponent<WorldSlider>();
        s.Init(w, min, max, get, set, format, fill.transform, knob.transform, value);
        label.text = caption;
        return s;
    }

    // ---- sounds: short procedural ticks, no audio assets
    static AudioClip click, hover;
    public static void Click(Vector3 at) { if (!click) click = Tone("click", 1250, .035f, .5f); AudioSource.PlayClipAtPoint(click, at, .35f); }
    public static void Hover(Vector3 at) { if (!hover) hover = Tone("hover", 2200, .012f, .25f); AudioSource.PlayClipAtPoint(hover, at, .15f); }
    static AudioClip Tone(string name, float freq, float seconds, float gain) {
        int rate = 44100, n = Mathf.CeilToInt(rate * seconds);
        var data = new float[n];
        for (int i = 0; i < n; i++) { float t = (float)i / rate; data[i] = Mathf.Sin(2 * Mathf.PI * freq * t) * Mathf.Exp(-t / (seconds * .3f)) * gain; }
        var clip = AudioClip.Create(name, n, 1, rate, false); clip.SetData(data, 0);
        return clip;
    }
}

public sealed class ToggleState : MonoBehaviour {
    Func<bool> get; MeshRenderer pill; Transform knob; bool? shown;
    public void Init(Func<bool> getter, MeshRenderer pillRenderer, Transform knobTransform) { get = getter; pill = pillRenderer; knob = knobTransform; }
    void LateUpdate() {
        bool on; try { on = get(); } catch { return; }
        if (shown == on) return; shown = on;
        pill.sharedMaterial = Visuals.Unlit(on ? VRUI.OnColor : VRUI.OffColor);
        knob.localPosition = new Vector3(on ? .015f : -.015f, 0, -.002f);
    }
}

// Horizontal slider: dragged by HandContacts while the trigger is held or the hand pinches on it.
public sealed class WorldSlider : MonoBehaviour {
    float width, min, max; Func<float> get; Action<float> set; Func<float, string> format;
    Transform fill, knob; TextMesh valueText; float shown = float.NaN, lastTick;
    public void Init(float w, float mn, float mx, Func<float> g, Action<float> s, Func<float, string> f, Transform fillT, Transform knobT, TextMesh value) {
        width = w; min = mn; max = mx; get = g; set = s; format = f; fill = fillT; knob = knobT; valueText = value;
    }
    public void Drag(Vector3 worldPoint) {
        var local = transform.InverseTransformPoint(worldPoint);
        float t = Mathf.Clamp01(local.x / width + .5f);
        float v = Mathf.Lerp(min, max, t);
        try { set(v); } catch (Exception) { }
        if (Time.unscaledTime - lastTick > .06f && Mathf.Abs(t - Mathf.InverseLerp(min, max, shown)) > .02f) { lastTick = Time.unscaledTime; VRUI.Hover(transform.position); }
    }
    void LateUpdate() {
        float v; try { v = get(); } catch { return; }
        if (Mathf.Approximately(v, shown)) return; shown = v;
        float t = Mathf.InverseLerp(min, max, v);
        fill.localScale = new Vector3(Mathf.Max(.001f, t), 1, 1);
        fill.localPosition = new Vector3(-width / 2 * (1 - t), fill.localPosition.y, fill.localPosition.z);
        knob.localPosition = new Vector3(-width / 2 + width * t, knob.localPosition.y, knob.localPosition.z);
        valueText.text = format != null ? format(v) : v.ToString("F2");
    }
}
}
