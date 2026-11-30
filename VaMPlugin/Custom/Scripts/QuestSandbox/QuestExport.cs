// QuestExport: VaM plugin that exports the *resolved* Person appearance (all morphs applied,
// clothing and mesh hair as currently displayed, skeleton, materials and textures) to a
// QSX file for the Quest Sandbox ModelConverter. Runs entirely inside the user's own VaM,
// writes only under Saves/QuestExport/, sends nothing over the network.
//
// Usage: add to a Person atom (Plugins tab > Add plugin > QuestExport.cs). Reset the pose
// (Control tab > Reset pose) so bones are in the bind pose, then press "Export character".
// "Export base mesh" additionally writes the neutral (unmorphed) base mesh used by the
// converter's offline VAP/VMB morph application.
//
// VaM plugins cannot use System.IO or reflection; only Unity APIs, VaM types and
// FileManagerSecure are used. VaM-specific members used here: MVRScript, Atom,
// SuperController, FileManagerSecure, DAZMesh (materials, baseMesh,
// uvMappedMesh, morphedUVMappedMesh) and DAZBone. If a VaM update renames one of them the
// plugin fails to compile; the VaM error log names the member to adjust in VaMAccess below.
using System;
using System.Collections;
using System.Collections.Generic;
using System.Text;
using MVR.FileManagementSecure;
using SimpleJSON;
using UnityEngine;

namespace QuestSandbox
{
    public class QuestExport : MVRScript
    {
        const string Version = "1.3";
        const string OutRoot = "Saves/QuestExport";
        JSONStorableString status;
        JSONStorableFloat textureSize;
        JSONStorableBool includeClothing, includeHair;
        AutoWorker auto;
        void Update() { if (auto != null) auto.Tick(); }

        public override void Init()
        {
            if (containingAtom == null || containingAtom.type != "Person")
            {
                // Not on a Person: run as the converter's background worker (session plugin).
                auto = new AutoWorker(this);
                SuperController.LogMessage("QuestExport: automatic export worker active (watching " + AutoWorker.Folder + ").");
                return;
            }
            status = new JSONStorableString("status", "Reset the pose, then export.");
            CreateTextField(status, true);
            textureSize = new JSONStorableFloat("Max texture size", 4096f, 256f, 8192f, true);
            CreateSlider(textureSize);
            includeClothing = new JSONStorableBool("Include clothing", true); CreateToggle(includeClothing);
            includeHair = new JSONStorableBool("Include mesh hair", true); CreateToggle(includeHair);
            CreateButton("Export character").button.onClick.AddListener(() => Run(false));
            CreateButton("Export character + neutral base mesh").button.onClick.AddListener(() => Run(true));
        }

        void Run(bool withBase)
        {
            try
            {
                string name = Safe(containingAtom.uid);
                string folder = OutRoot + "/" + name;
                FileManagerSecure.CreateDirectory(folder);
                string path = folder + "/" + name + ".qsx.json";
                var doc = Export(containingAtom, withBase, (int)textureSize.val, includeClothing.val, includeHair.val, folder + "/" + name);
                FileManagerSecure.WriteAllText(path, doc.ToString());
                status.val = "Exported " + path + "\n" + doc["notes"].Count + " note(s). Open it in ModelConverter.";
                SuperController.LogMessage("QuestExport: wrote " + path);
            }
            catch (Exception e)
            {
                status.val = "Export failed: " + e.Message;
                SuperController.LogError("QuestExport: " + e);
            }
        }

        // texturePrefix: path prefix for the texture PNGs written next to the .qsx.json (one file each;
        // embedding them as base64 made a multi-GB JSON string and VaM ran out of memory).
        public static JSONClass Export(Atom containingAtom, bool withBase, int maxTexture, bool clothing, bool hair, string texturePrefix)
        {
            var doc = new JSONClass();
            doc["format"] = "qsx"; doc["version"].AsInt = 1; doc["exporter"] = "QuestExport " + Version;
            doc["atom"] = containingAtom.uid; doc["units"] = "meters"; doc["space"] = "unity-world";
            var notes = new JSONArray(); doc["notes"] = notes;
            var textures = new TextureCache(maxTexture, texturePrefix);

            // Skeleton (world-space, current pose; expected to be the reset/bind pose).
            var bones = VaMAccess.Bones(containingAtom);
            var boneIndex = new Dictionary<Transform, int>();
            for (int i = 0; i < bones.Count; i++) boneIndex[bones[i]] = i;
            var jb = new JSONArray();
            foreach (var b in bones)
            {
                var o = new JSONClass();
                o["name"] = b.name;
                int parent = -1;
                for (var p = b.parent; p != null; p = p.parent) if (boneIndex.TryGetValue(p, out parent)) break; else parent = -1;
                o["parent"].AsInt = parent;
                o["position"] = Vec(b.position); o["rotation"] = Quat(b.rotation);
                jb.Add(o);
            }
            doc["bones"] = jb;
            if (bones.Count == 0) notes.Add("No DAZBone components found under the atom.");

            var meshes = new JSONArray(); doc["meshes"] = meshes;
            var materials = new JSONArray(); doc["materials"] = materials;
            var materialIds = new Dictionary<Material, int>();
            foreach (var dm in VaMAccess.Meshes(containingAtom))
            {
                string kind = VaMAccess.Kind(dm.Component, containingAtom);
                if (kind == "clothing" && !clothing) continue;
                if (kind == "hair" && !hair) continue;
                Mesh render = dm.Morphed != null ? dm.Morphed : dm.Rest;
                if (render == null || render.vertexCount == 0) continue;
                var m = new JSONClass();
                m["name"] = dm.Component.name; m["kind"] = kind;
                Matrix4x4 toWorld = dm.Component.transform.localToWorldMatrix;
                m["vertices"] = Floats(Transform(render.vertices, toWorld));
                m["uv"] = Floats(render.uv);
                if (render.normals != null && render.normals.Length == render.vertexCount) m["normals"] = Floats(TransformDir(render.normals, toWorld));
                var subs = new JSONArray();
                var mats = VaMAccess.Materials(dm.Component);
                if (kind == "body" && !VaMAccess.AnyMaterial(mats)) notes.Add("No render materials on body mesh " + dm.Component.name + ": " + VaMAccess.MaterialDiagnostics(dm.Component) + ". The model will be untextured.");
                for (int s = 0; s < render.subMeshCount; s++)
                {
                    var tri = render.GetTriangles(s);
                    if (tri.Length == 0) continue;
                    var so = new JSONClass();
                    Material mat = mats != null && s < mats.Length ? mats[s] : null;
                    so["material"].AsInt = mat != null ? MaterialId(mat, materials, materialIds, textures, notes) : -1;
                    so["triangles"] = Ints(tri);
                    subs.Add(so);
                }
                m["submeshes"] = subs;
                if (kind == "body")
                {
                    // Welded base vertices (morph-delta index space), morphed and optionally neutral.
                    // Neutral welded base + neutral render vertices: the converter maps render vertices to
                    // morph-delta (base) indices from these (VaM 1.22 has no morphedBaseMesh). Always exported.
                    if (dm.BaseMesh != null) m["base_vertices_neutral"] = Floats(dm.BaseMesh.vertices);
                    if (dm.Rest != null) m["uv_vertices_neutral"] = Floats(dm.Rest.vertices);
                    m["to_world"] = Mat(toWorld);
                }
                meshes.Add(m);
            }
            notes.Add("Strand (simulated) hair is not exported as geometry; mesh hair items are.");
            notes.Add("Skin weights are regenerated by the converter (bone-heat); DAZ TriAx weights are not exposed to plugins.");
            return doc;
        }

        static int MaterialId(Material mat, JSONArray materials, Dictionary<Material, int> ids, TextureCache tex, JSONArray notes)
        {
            int id;
            if (ids.TryGetValue(mat, out id)) return id;
            var o = new JSONClass();
            o["name"] = mat.name; o["shader"] = mat.shader != null ? mat.shader.name : "";
            var t = new JSONClass();
            foreach (var slot in new[] { "_MainTex:diffuse", "_BumpMap:normal", "_SpecTex:specular", "_GlossTex:gloss", "_AlphaTex:alpha", "_DecalTex:decal" })
            {
                var parts = slot.Split(':');
                if (!mat.HasProperty(parts[0])) continue;
                var texture = mat.GetTexture(parts[0]);
                if (texture == null) continue;
                string png = tex.Encode(texture, parts[1] == "normal");
                if (png != null) t[parts[1]] = png; else notes.Add("Texture " + parts[0] + " on " + mat.name + " could not be captured.");
            }
            o["textures_png_files"] = t;
            if (mat.HasProperty("_Color")) o["color"] = Color(mat.GetColor("_Color"));
            if (mat.HasProperty("_SpecColor")) o["specular_color"] = Color(mat.GetColor("_SpecColor"));
            if (mat.HasProperty("_Shininess")) o["gloss"].AsFloat = mat.GetFloat("_Shininess");
            if (mat.HasProperty("_GlossOffset")) o["gloss_offset"].AsFloat = mat.GetFloat("_GlossOffset");
            if (mat.HasProperty("_AlphaAdjust")) o["alpha_adjust"].AsFloat = mat.GetFloat("_AlphaAdjust");
            o["render_queue"].AsInt = mat.renderQueue;
            id = materials.Count; materials.Add(o); ids[mat] = id;
            return id;
        }

        static string Safe(string s)
        {
            var sb = new StringBuilder();
            foreach (char c in s) sb.Append(char.IsLetterOrDigit(c) || c == '-' || c == '_' ? c : '_');
            return sb.Length > 0 ? sb.ToString() : "Person";
        }
        static Vector3[] Transform(Vector3[] v, Matrix4x4 m) { var r = new Vector3[v.Length]; for (int i = 0; i < v.Length; i++) r[i] = m.MultiplyPoint3x4(v[i]); return r; }
        static Vector3[] TransformDir(Vector3[] v, Matrix4x4 m) { var r = new Vector3[v.Length]; for (int i = 0; i < v.Length; i++) r[i] = m.MultiplyVector(v[i]).normalized; return r; }
        static JSONArray Vec(Vector3 v) { var a = new JSONArray(); a.Add(new JSONData(v.x)); a.Add(new JSONData(v.y)); a.Add(new JSONData(v.z)); return a; }
        static JSONArray Quat(Quaternion q) { var a = new JSONArray(); a.Add(new JSONData(q.x)); a.Add(new JSONData(q.y)); a.Add(new JSONData(q.z)); a.Add(new JSONData(q.w)); return a; }
        static JSONArray Color(Color c) { var a = new JSONArray(); a.Add(new JSONData(c.r)); a.Add(new JSONData(c.g)); a.Add(new JSONData(c.b)); a.Add(new JSONData(c.a)); return a; }
        static JSONArray Mat(Matrix4x4 m) { var a = new JSONArray(); for (int i = 0; i < 16; i++) a.Add(new JSONData(m[i])); return a; }
        static string Floats(Vector3[] v) { var f = new float[v.Length * 3]; for (int i = 0; i < v.Length; i++) { f[i * 3] = v[i].x; f[i * 3 + 1] = v[i].y; f[i * 3 + 2] = v[i].z; } return B64(f); }
        static string Floats(Vector2[] v) { var f = new float[v.Length * 2]; for (int i = 0; i < v.Length; i++) { f[i * 2] = v[i].x; f[i * 2 + 1] = v[i].y; } return B64(f); }
        static string B64(float[] f) { var b = new byte[f.Length * 4]; Buffer.BlockCopy(f, 0, b, 0, b.Length); return Convert.ToBase64String(b); }
        static string Ints(int[] v) { var b = new byte[v.Length * 4]; Buffer.BlockCopy(v, 0, b, 0, b.Length); return Convert.ToBase64String(b); }
    }

    // Captures any texture (readable or not) by blitting it to a RenderTexture.
    class TextureCache
    {
        readonly Dictionary<Texture, string> cache = new Dictionary<Texture, string>();
        readonly int maxSize; readonly string prefix; int count;
        public TextureCache(int maxSize, string prefix) { this.maxSize = Mathf.Max(64, maxSize); this.prefix = prefix; }
        public string Encode(Texture source, bool linear)
        {
            string done;
            if (cache.TryGetValue(source, out done)) return done;
            int w = source.width, h = source.height;
            float scale = Mathf.Min(1f, (float)maxSize / Mathf.Max(w, h));
            w = Mathf.Max(1, (int)(w * scale)); h = Mathf.Max(1, (int)(h * scale));
            var rt = RenderTexture.GetTemporary(w, h, 0, RenderTextureFormat.ARGB32, linear ? RenderTextureReadWrite.Linear : RenderTextureReadWrite.sRGB);
            var previous = RenderTexture.active;
            try
            {
                Graphics.Blit(source, rt);
                RenderTexture.active = rt;
                var tex = new Texture2D(w, h, TextureFormat.RGBA32, false, linear);
                try
                {
                    tex.ReadPixels(new Rect(0, 0, w, h), 0, 0);
                    string path = prefix + ".tex" + (count++).ToString("000") + ".png";
                    FileManagerSecure.WriteAllBytes(path, tex.EncodeToPNG());
                    done = path.Substring(path.LastIndexOf('/') + 1);   // file name, next to the .qsx.json
                }
                finally { UnityEngine.Object.DestroyImmediate(tex); }   // free now, not at frame end
            }
            catch (Exception) { done = null; }
            finally { RenderTexture.active = previous; RenderTexture.ReleaseTemporary(rt); }
            cache[source] = done;
            return done;
        }
    }

    // Background worker for ModelConverter's fully automatic mode. The converter writes
    // Saves/QuestExport/auto/request.json; this worker spawns a fresh Person in the default pose,
    // applies the requested appearance preset (or loads the scene if no preset is given), waits for
    // VaM to finish loading, exports to the requested .qsx.json, writes a .done/.error marker and
    // quits VaM if asked. It writes a heartbeat so the converter knows the worker is running.
    class AutoWorker
    {
        public const string Folder = "Saves/QuestExport/auto";
        readonly MVRScript host; float nextPoll, nextBeat; bool busy, beat;
        readonly HashSet<string> handled = new HashSet<string>();
        public AutoWorker(MVRScript script) { host = script; FileManagerSecure.CreateDirectory(Folder); }

        public void Tick()
        {
            // VaM asks the user to confirm every overwrite/delete of an existing file. The worker therefore
            // only creates files: the heartbeat once (the converter deletes it before starting VaM) and
            // never deletes request.json (handled ids are remembered; the converter replaces the file).
            if (!beat && Time.unscaledTime > nextBeat)
            {
                nextBeat = Time.unscaledTime + 2f;
                if (!FileManagerSecure.FileExists(Folder + "/alive.txt")) FileManagerSecure.WriteAllText(Folder + "/alive.txt", System.DateTime.UtcNow.ToString("o"));
                beat = true;
            }
            if (busy || Time.unscaledTime < nextPoll) return;
            nextPoll = Time.unscaledTime + 1f;
            string req = Folder + "/request.json";
            if (!FileManagerSecure.FileExists(req)) return;
            busy = true;
            JSONNode r = JSON.Parse(FileManagerSecure.ReadAllText(req));
            string rid = r != null ? (string)r["id"] : null;
            if (r == null || string.IsNullOrEmpty(rid) || handled.Contains(rid)) { busy = false; return; }
            handled.Add(rid);
            // Only a request the converter wrote moments ago is run. A leftover request from an earlier
            // conversion must never export again and quit VaM when the user starts VaM normally.
            double created, now = (System.DateTime.UtcNow - new System.DateTime(1970, 1, 1, 0, 0, 0, System.DateTimeKind.Utc)).TotalSeconds;
            if (r["created"] == null || !double.TryParse((string)r["created"], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out created) || now - created > 600 || created - now > 120)
            {
                SuperController.LogMessage("QuestExport: ignored an old export request (" + rid + "); VaM keeps running normally.");
                busy = false; return;
            }
            host.StartCoroutine(Run(r));
        }

        IEnumerator Run(JSONNode r)
        {
            string id = r["id"], output = r["output"], preset = r["preset"], scene = r["scene"];
            Atom person = null; string stage = "start";
            System.Exception failure = null;
            var sc = SuperController.singleton;
            // Phase 1: load content (scene, or a new default Person + appearance preset).
            if (!string.IsNullOrEmpty(preset))
            {
                stage = "spawn person";
                string atomId = "QuestExport_" + id;
                yield return host.StartCoroutine(sc.AddAtomByType("Person", atomId));
                person = sc.GetAtomByUid(atomId);
                if (person == null) failure = new System.Exception("could not create a Person atom");
                else
                {
                    stage = "apply appearance preset";
                    var presets = person.GetStorableByID("AppearancePresets");
                    if (presets == null) failure = new System.Exception("AppearancePresets storable not found");
                    else
                    {
                        var url = presets.GetUrlJSONParam("presetBrowsePath");
                        if (url == null) failure = new System.Exception("presetBrowsePath not found");
                        else { url.val = preset; presets.CallAction("LoadPreset"); }
                    }
                }
            }
            else if (!string.IsNullOrEmpty(scene))
            {
                stage = "load scene";
                sc.Load(scene);
            }
            // Phase 2: wait for VaM to finish loading morphs, clothing and hair.
            float settle = Time.unscaledTime + (r["settle_seconds"] != null ? r["settle_seconds"].AsFloat : 8f);
            float giveUp = Time.unscaledTime + 300f;
            while (failure == null && (sc.isLoading || Time.unscaledTime < settle) && Time.unscaledTime < giveUp) yield return null;
            // VaM creates the skin's render materials once the character has been drawn; wait for them
            // (up to 60 s more) so the export is textured.
            float matDeadline = Time.unscaledTime + 60f;
            while (failure == null && person != null && !VaMAccess.HasBodyMaterials(person) && Time.unscaledTime < matDeadline) yield return null;
            // Phase 3: export.
            if (failure == null)
            {
                try
                {
                    stage = "export";
                    if (person == null) foreach (var a in sc.GetAtoms()) if (a.type == "Person") { person = a; break; }
                    if (person == null) throw new System.Exception("no Person atom in the loaded content");
                    string prefix = output.EndsWith(".qsx.json") ? output.Substring(0, output.Length - 9) : output;
                    var doc = QuestExport.Export(person, r["with_base"].AsBool, r["max_texture"] != null ? r["max_texture"].AsInt : 2048, true, true, prefix);
                    if (string.IsNullOrEmpty(preset)) doc["notes"].Add("Exported from a scene: the pose was not reset; the converter warns if bones look posed.");
                    FileManagerSecure.WriteAllText(output, doc.ToString());
                    FileManagerSecure.WriteAllText(Folder + "/" + id + ".done", output);
                }
                catch (System.Exception e) { failure = e; }
            }
            if (failure != null) FileManagerSecure.WriteAllText(Folder + "/" + id + ".error", stage + ": " + failure.Message);
            busy = false;
            if (r["quit"].AsBool) Application.Quit();
        }
    }

    // All VaM-type access is isolated here.
    struct DazMeshInfo { public Component Component; public Mesh Rest, Morphed, BaseMesh; }

    static class VaMAccess
    {
        public static List<Transform> Bones(Atom atom)
        {
            var list = new List<Transform>();
            foreach (var b in atom.GetComponentsInChildren<DAZBone>(true)) list.Add(b.transform);
            return list;
        }

        public static List<DazMeshInfo> Meshes(Atom atom)
        {
            var list = new List<DazMeshInfo>();
            foreach (var m in atom.GetComponentsInChildren<DAZMesh>(false))
            {
                if (!m.isActiveAndEnabled) continue;
                list.Add(new DazMeshInfo { Component = m, Rest = m.uvMappedMesh, Morphed = m.morphedUVMappedMesh, BaseMesh = m.baseMesh });
            }
            return list;
        }

        // Render materials of a DAZMesh. Characters and clothing are drawn by a DAZSkinV2 (GPU skinning)
        // whose GPUmaterials carry the loaded textures; DAZMesh.materials can be empty for those, which
        // exported the first yen character without any material. Prefer the skin's materials.
        public static Material[] Materials(Component c)
        {
            var m = c as DAZMesh;
            if (m == null) return null;
            var atom = m.GetComponentInParent<Atom>();
            if (atom != null)
                foreach (var skin in atom.GetComponentsInChildren<DAZSkinV2>(true))
                    if (skin.dazMesh == m && Any(skin.GPUmaterials)) return skin.GPUmaterials;
            return m.materials;
        }
        public static bool AnyMaterial(Material[] mats) { return Any(mats); }

        public static bool HasBodyMaterials(Atom atom)
        {
            foreach (var dm in Meshes(atom))
                if (Kind(dm.Component, atom) == "body" && Any(Materials(dm.Component))) return true;
            return false;
        }

        // What the exporter saw, for the report when a body has no materials.
        public static string MaterialDiagnostics(Component c)
        {
            var m = c as DAZMesh;
            if (m == null) return "not a DAZMesh";
            int skins = 0, gpu = 0;
            var atom = m.GetComponentInParent<Atom>();
            if (atom != null)
                foreach (var skin in atom.GetComponentsInChildren<DAZSkinV2>(true))
                    if (skin.dazMesh == m) { skins++; if (Any(skin.GPUmaterials)) gpu++; }
            return "skins=" + skins + ", skins with GPU materials=" + gpu + ", mesh materials=" + (m.materials == null ? "null" : m.materials.Length.ToString())
                  ;
        }

        static bool Any(Material[] mats)
        {
            if (mats == null) return false;
            foreach (var x in mats) if (x != null) return true;
            return false;
        }

        public static string Kind(Component c, Atom atom)
        {
            string path = "";
            for (var t = c.transform; t != null && t != atom.transform; t = t.parent) path = t.name.ToLowerInvariant() + "/" + path;
            if (path.Contains("hair")) return "hair";
            if (path.Contains("cloth")) return "clothing";
            if (path.Contains("eyelash") || path.Contains("lashes")) return "lashes";
            return "body";
        }
    }
}
