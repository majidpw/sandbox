# QSX character export format (v1)

`*.qsx.json` is written by the QuestExport VaM plugin (`VaMPlugin/Custom/Scripts/QuestSandbox/QuestExport.cs`) and read by `Converter/vam/qsx.py`. It is one UTF-8 JSON document. Binary arrays are base64-encoded little-endian `float32` or `int32`.

- **Space:** Unity world: left-handed, +Y up, metres.
- **Pose:** the pose current at export. The plugin asks you to **reset the pose** first, so this is the bind pose.

```jsonc
{
  "format": "qsx", "version": 1, "exporter": "QuestExport 1.0", "atom": "Person",
  "units": "meters", "space": "unity-world",
  "notes": ["..."],
  "bones": [ { "name": "hip", "parent": -1, "position": [x,y,z], "rotation": [x,y,z,w] } ],
  "materials": [ {
      "name": "Face", "shader": "Custom/Subsurface/...", "render_queue": 2000,
      "color": [r,g,b,a], "gloss": 6.0, "alpha_adjust": -0.8,
      "textures_png_base64": { "diffuse": "...", "normal": "...", "specular": "...", "gloss": "...", "alpha": "...", "decal": "..." },
      "texture_urls": { }                       // optional: VaM URLs resolved by the converter instead
  } ],
  "meshes": [ {
      "name": "Genesis2Female.Shape", "kind": "body|clothing|hair|lashes",
      "vertices": "<float32 M*3, world>", "normals": "<float32 M*3>", "uv": "<float32 M*2>",
      "submeshes": [ { "material": 0, "triangles": "<int32 K*3>" } ],
      // body only:
      "base_vertices_morphed": "<float32 N*3, mesh-local, all morphs applied>",
      "base_vertices_neutral": "<float32 N*3, mesh-local, no morphs>",      // "+ neutral base mesh" export
      "uv_vertices_neutral":   "<float32 M*3, mesh-local, no morphs>",
      "to_world": [16 floats, Unity Matrix4x4 index order (column-major)],
      // optional:
      "joints": "<int32 M*4>", "weights": "<float32 M*4>",
      "morph_targets": [ { "name": "...", "indices": "<int32>", "deltas": "<float32 *3>" } ]
  } ]
}
```

## How the converter uses each field

- **Render (UV) vertices vs base vertices.**
  - Render vertices (M) duplicate base vertices (N) along UV seams.
  - VaM morph deltas (`.vmb`) index base vertices.
  - The converter maps every render vertex to its base vertex by position, in mesh-local space (tolerance 0.2 mm). This mapping is how offline morphs and expressions are expanded onto the render mesh.
- **Neutral base.** Required for the direct VAR/VAP conversion path:
  - The preset's morph deltas are applied to `base_vertices_neutral`.
  - The result is carried to the render vertices and transformed with `to_world`.
- **Textures.** The plugin captures each material texture *as VaM displays it*: it blits to a RenderTexture, so non-readable textures work too.
  - Captured textures are stored as PNG.
  - The converter resizes them for the selected mode and compresses them: JPEG for opaque colour, PNG for alpha and normal maps.
- **Weights.** VaM's DAZ TriAx skinning data is not reachable from the restricted plugin API (no reflection, no System.IO).
  - Export files therefore normally have no `joints`/`weights` arrays.
  - The converter regenerates body weights with Blender bone-heat, or falls back to bone envelopes.
  - It then transfers body weights to clothing, hair and lashes.

## Safety

- The plugin writes only through `FileManagerSecure` under `Saves/QuestExport/`. It has no network access.
- The converter treats the file as data:
  - it validates every index range;
  - it never executes anything referenced by a preset.
