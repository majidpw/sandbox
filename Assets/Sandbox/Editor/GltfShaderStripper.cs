using System.Collections.Generic;
using UnityEditor.Build;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace QuestSandbox.Editor {
// Removes glTF shader passes the Quest app never renders: additional per-pixel lights (one
// directional light only), shadow casters (shadows are off), deferred and lightmap-baking passes
// (forward rendering, no lightmaps). Cuts the always-included variant count and build time.
public sealed class GltfShaderStripper : IPreprocessShaders {
    public int callbackOrder => 0;
    static readonly HashSet<PassType> Unused = new HashSet<PassType> { PassType.ForwardAdd, PassType.ShadowCaster, PassType.Deferred, PassType.Meta };
    public void OnProcessShader(Shader shader, ShaderSnippetData snippet, IList<ShaderCompilerData> data) {
        if (shader == null || !shader.name.StartsWith("glTF/")) return;
        if (Unused.Contains(snippet.passType)) data.Clear();
    }
}
}
