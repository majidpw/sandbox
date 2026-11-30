using System.Collections.Generic;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace QuestSandbox.Editor {
// Keeps the always-included glTF shaders to the variants this app can use, which bounds APK build time:
//  - Passes: deferred and lightmap-baking (Meta) are never rendered (forward rendering, no lightmaps).
//    ForwardAdd (hand-held flashlights) and ShadowCaster (optional key-light shadows) are kept.
//  - Keywords the VaM converter never emits: texture transforms, occlusion maps and packed
//    metallic-roughness maps, plus the editor-only visualization keyword. A third-party GLB that
//    uses those features still renders, just without that feature.
public sealed class GltfShaderStripper : IPreprocessShaders {
    public int callbackOrder => 0;
    static readonly HashSet<PassType> UnusedPasses = new HashSet<PassType> { PassType.Deferred, PassType.Meta };
    static readonly string[] UnusedKeywords = { "_TEXTURE_TRANSFORM", "_OCCLUSION", "_METALLICGLOSSMAP", "EDITOR_VISUALIZATION" };
    public int Removed { get; private set; }

    public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data) {
        if (shader == null || !shader.name.StartsWith("glTF/")) return;
        if (UnusedPasses.Contains(snippet.passType)) { Removed += data.Count; data.Clear(); return; }
        for (int i = data.Count - 1; i >= 0; i--) {
            var set = data[i].shaderKeywordSet;
            foreach (var name in UnusedKeywords) {
                if (set.IsEnabled(new ShaderKeyword(shader, name))) { data.RemoveAt(i); Removed++; break; }
            }
        }
    }
}
}
