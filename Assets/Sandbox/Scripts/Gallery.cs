using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace QuestSandbox {
// Popup picker with image previews (characters, outfits, hair). Cards show the thumbnail the converter
// writes next to each GLB (<name>.thumb.png, or <name>.preview.png / <name>.png); pointing at a card
// shows it large on the right. Works with controller rays, hand rays (pinch) and direct touch.
public sealed class Gallery : MonoBehaviour {
    public struct Item { public string Label, File; }
    const int Cols = 3, Rows = 2;
    const float CardW = .2f, CardH = .25f;
    List<Item> items; Action<int> pick; int page; bool closeOnPick;
    Transform grid; Renderer bigImage; TextMesh bigLabel, pageLabel;
    static Font font;
    static readonly Dictionary<string, Texture2D> cache = new Dictionary<string, Texture2D>();
    public static Gallery Current { get; private set; }

    public static Gallery Open(string title, List<Item> list, Action<int> onPick, Transform near, bool closeOnPick) {
        if (Current) Destroy(Current.gameObject);
        var go = new GameObject("Gallery: " + title);
        go.transform.SetPositionAndRotation(near.position + near.rotation * new Vector3(0, .03f, -.03f), near.rotation);
        go.transform.localScale = Vector3.one * VRUI.MenuScale;
        var g = go.AddComponent<Gallery>();
        g.items = list; g.pick = onPick; g.closeOnPick = closeOnPick;
        g.Build(title); Current = g;
        return g;
    }

    void Build(string title) {
        VRUI.Rect(transform, new Vector3(.12f, -.02f, .012f), 1.26f, .88f, .04f, VRUI.PanelColor, "Background");
        Text(transform, title, new Vector3(-.17f, .36f, -.01f), .007f, .62f, .06f);
        var preview = Visuals.Primitive(PrimitiveType.Quad); Destroy(preview.GetComponent<Collider>());
        preview.transform.SetParent(transform, false); preview.transform.localPosition = new Vector3(.53f, .05f, -.005f);
        preview.transform.localScale = new Vector3(.38f, .48f, 1);
        bigImage = preview.GetComponent<Renderer>(); bigImage.enabled = false;
        bigLabel = Text(transform, "Point at an item to preview it", new Vector3(.53f, -.24f, -.01f), .005f, .38f, .08f);
        pageLabel = Text(transform, "", new Vector3(-.17f, -.38f, -.01f), .005f, .2f, .04f);
        Button("< Prev", new Vector3(-.4f, -.38f, 0), new Vector3(.16f, .06f, .03f), () => Flip(-1));
        Button("Next >", new Vector3(.06f, -.38f, 0), new Vector3(.16f, .06f, .03f), () => Flip(1));
        Button("Close", new Vector3(.53f, -.38f, 0), new Vector3(.2f, .06f, .03f), () => Destroy(gameObject));
        ShowPage();
    }

    void Flip(int step) {
        int pages = Mathf.Max(1, (items.Count + Cols * Rows - 1) / (Cols * Rows));
        page = (page + step + pages) % pages; ShowPage();
    }

    void ShowPage() {
        if (grid) Destroy(grid.gameObject);
        grid = new GameObject("Cards").transform; grid.SetParent(transform, false);
        int pages = Mathf.Max(1, (items.Count + Cols * Rows - 1) / (Cols * Rows));
        pageLabel.text = items.Count == 0 ? "Nothing here yet" : $"Page {page + 1}/{pages}  ({items.Count} items)";
        for (int k = 0; k < Cols * Rows; k++) {
            int i = page * Cols * Rows + k; if (i >= items.Count) break;
            int col = k % Cols, row = k / Cols;
            var pos = new Vector3(-.4f + col * (CardW + .03f), .17f - row * (CardH + .04f), 0);
            var item = items[i];
            var card = Button("", pos, new Vector3(CardW, CardH, .02f), () => { pick?.Invoke(i); if (closeOnPick && this) Destroy(gameObject); }, grid);
            var tex = Thumbnail(item.File);
            if (tex) {
                var q = Visuals.Primitive(PrimitiveType.Quad); Destroy(q.GetComponent<Collider>());
                q.transform.SetParent(card.transform, false);
                q.transform.localPosition = new Vector3(0, .08f, -.6f);
                float aspect = tex.height > 0 ? (float)tex.width / tex.height : 1;
                float h = .7f, w = Mathf.Min(.92f, h * aspect * CardH / CardW);
                q.transform.localScale = new Vector3(w, h, 1);
                q.GetComponent<Renderer>().sharedMaterial = Visuals.Textured(tex);
            }
            Text(card.transform.parent, item.Label, pos + new Vector3(0, -CardH * .4f, -.02f), .004f, CardW * .95f, .035f);
            card.GetComponent<WorldButton>().onHover = on => { if (on) Preview(item, tex); };
        }
    }

    void Preview(Item item, Texture2D tex) {
        if (!this) return;
        bigLabel.text = Visuals.Wrap(item.Label, 34);
        bigImage.enabled = tex;
        if (tex) {
            bigImage.sharedMaterial = Visuals.Textured(tex);
            float aspect = tex.height > 0 ? (float)tex.width / tex.height : 1;
            bigImage.transform.localScale = aspect >= .79f ? new Vector3(.38f, .38f / aspect, 1) : new Vector3(.48f * aspect, .48f, 1);
        }
    }

    // Thumbnail next to a GLB: <name>.thumb.png, <name>.preview.png, <name>.png. Cached; null if none.
    public static Texture2D Thumbnail(string glb) {
        if (string.IsNullOrEmpty(glb)) return null;
        if (cache.TryGetValue(glb, out var t)) return t;
        t = null;
        try {
            string stem = Path.Combine(Path.GetDirectoryName(glb) ?? "", Path.GetFileNameWithoutExtension(glb));
            foreach (var f in new[] { stem + ".thumb.png", stem + ".preview.png", stem + ".png" }) {
                if (!File.Exists(f) || new FileInfo(f).Length > 8 * 1024 * 1024) continue;
                var tex = new Texture2D(2, 2, TextureFormat.RGBA32, true) { name = Path.GetFileName(f), anisoLevel = 4 };
                if (ImageConversion.LoadImage(tex, File.ReadAllBytes(f), true)) { t = tex; break; }
                Destroy(tex);
            }
        } catch (Exception) { t = null; }
        cache[glb] = t;
        return t;
    }

    GameObject Button(string caption, Vector3 pos, Vector3 size, Action action, Transform parent = null) {
        var go = Visuals.Primitive(PrimitiveType.Cube);
        go.name = string.IsNullOrEmpty(caption) ? "Card" : caption;
        go.transform.SetParent(parent ? parent : transform, false); go.transform.localPosition = pos; go.transform.localScale = size;
        Visuals.Paint(go, new Color(.1f, .3f, .42f), false);
        go.GetComponent<Collider>().isTrigger = true;
        go.AddComponent<WorldButton>().action = action;
        if (!string.IsNullOrEmpty(caption)) Text(parent ? parent : transform, caption, pos + new Vector3(0, 0, -.02f), .005f, size.x * .9f, size.y * .7f);
        return go;
    }

    static void Box(Transform parent, Vector3 pos, Vector3 size, Color c) {
        var b = Visuals.Primitive(PrimitiveType.Cube); Destroy(b.GetComponent<Collider>());
        b.transform.SetParent(parent, false); b.transform.localPosition = pos; b.transform.localScale = size; Visuals.Paint(b, c, false);
    }

    static TextMesh Text(Transform parent, string words, Vector3 pos, float size, float maxW, float maxH) {
        var go = new GameObject("Label"); go.transform.SetParent(parent, false); go.transform.localPosition = pos;
        var t = go.AddComponent<TextMesh>();
        if (!font) font = Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");
        if (font) { t.font = font; go.GetComponent<MeshRenderer>().sharedMaterial = font.material; }
        t.text = words; t.anchor = TextAnchor.MiddleCenter; t.alignment = TextAlignment.Center; t.characterSize = size; t.fontSize = 48; t.color = Color.white;
        var fit = go.AddComponent<LabelFit>(); fit.maxWidth = maxW; fit.maxHeight = maxH;
        return t;
    }
}
}
