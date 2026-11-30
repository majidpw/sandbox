# VaM character to Quest: installation and conversion guide

Convert **authorized, clothed** VaM characters you are licensed to use into GLB models for the Quest Sandbox APK. All processing is local and offline.

## Why a VaM plugin is part of the pipeline

A VAR package or a `.vap` appearance preset does **not** contain a character's geometry:

- It stores morph *values*, references to clothing/hair items and textures, and custom morph deltas (`.vmi`/`.vmb`).
- The Genesis 2 base mesh, the built-in morphs, the clothing/hair geometry and the skinning live inside VaM itself.

Extracting files from a package is not a character conversion. For the original appearance, the resolved character is exported from your own running VaM by the **QuestExport** plugin, then converted on the PC.

| Path | Input | Fidelity |
|---|---|---|
| **A. Plugin export (recommended)** | `Saves/QuestExport/<atom>/<atom>.qsx.json` | Everything VaM displays: all morphs (built-in and custom), body shape and face, skin/eye/lash textures as rendered, clothing and mesh hair as fitted, skeleton |
| **B. Direct preset (offline)** | `.var`, `.vap`, appearance/scene `.json`, plus a neutral base export (once) | Custom `.vmi`/`.vmb` morphs and preset textures resolved from your VaM folder and applied to the base mesh. Built-in morphs, clothing and hair geometry are reported as unresolved |

## 1. Install

1. Download the artifacts **ModelConverter**, **VaM-Export-Plugin** and **ModelTransfer** from the GitHub Actions run.
2. Copy `QuestSandbox.QuestExport.5.var` into `VaM\AddonPackages\`. Alternatively, copy `QuestExport.cs` to `VaM\Custom\Scripts\QuestSandbox\`.
3. Optional but recommended: install **Blender 4.x or newer**. It generates better skin weights (bone-heat); without it the converter uses bone-envelope weights.
4. Run `ModelConverter.exe`. numpy, Pillow and drag-and-drop support are bundled.

## 2. Export from VaM (path A)

1. Load your character (a scene or appearance preset) with its clothing and hair.
2. Select the Person atom, then go to **Control** → **Reset pose** (the export expects the bind pose).
3. Go to **Plugins** → **Add plugin** → `QuestSandbox/QuestExport.cs` (or pick it from the package).
4. In the plugin UI, set the maximum texture size and the clothing/hair toggles, then press:
   - **Export character**, to convert this character; or
   - **Export character + neutral base mesh**, which also writes the unmorphed base for path B (do this once per base character type).
5. The file is written to `VaM\Saves\QuestExport\<atom>\<atom>.qsx.json`.

**If the plugin fails to compile in your VaM version**, the VaM error log names the member.

- All VaM-specific calls are in the `VaMAccess` class and a handful of `MVRScript` UI calls.
- They were type-checked offline against stubs only (see the fidelity report). Real VaM runs are still unverified.

## 3. Convert (Windows GUI)

1. Open the **VaM character** tab and drag in the `.qsx.json`, `.var`, `.vap` or `.json` file, or use **Browse**.
2. Set the **VaM folder** (the one containing `AddonPackages` and `Custom`). It is remembered.
3. For path B, set **Neutral base mesh** to a `+ neutral base mesh` export.
4. **Check dependencies** lists every morph, texture, clothing and hair reference:
   - **resolved**, **missing**, **built-in** (needs path A), or **not run** for plugins (scripts are never executed).
5. Choose a quality mode and options:
   - **Quest-optimized**: textures at most 2048 px for the body and 1024 px for others; at most 16 expression blend shapes.
   - **High fidelity**: textures at most 4096 / 2048 px; at most 64 blend shapes.
   - **Texture size**: an explicit cap that overrides the mode default.
   - **Hair spring bones**: generates `hair_auto_*` chains so the APK's secondary motion moves mesh hair.
   - **Fit clothing to body**: pushes clothing vertices that sit inside the body back out.
   - **Expression morphs**: `.vmi` files (VaM URLs or file paths) baked as blend shapes, e.g. smile or blink morphs from your packages.
6. Press **Convert**. The progress bar runs through each stage.
7. When it finishes:
   - the source and converted previews appear side by side;
   - the detailed report is shown, and saved next to the GLB as `.report.md` / `.report.json` along with `.preview.png`.
8. To install on the headset, connect the Quest by USB and press **Send to Quest (USB)**. Then, in the app: **Refresh** → **Load GLB**.

CLI equivalent (from `ModelConverterCLI.exe`):

```bash
ModelConverterCLI.exe vam "D:\VaM\Saves\QuestExport\Person\Person.qsx.json" Person.glb --vam-root "D:\VaM" --mode quest --expression "Creator.Pkg.1:/Custom/Atom/Person/Morphs/female/Creator/Smile.vmi"
```

```bash
ModelConverterCLI.exe vam "D:\VaM\AddonPackages\Creator.Look.3.var" Look.glb --vam-root "D:\VaM" --base Person_base.qsx.json
```

```bash
ModelConverterCLI.exe vam-deps "D:\VaM\AddonPackages\Creator.Look.3.var" --vam-root "D:\VaM"
```

## 4. In the Quest Sandbox APK

| Feature | How the converted model supports it |
|---|---|
| Physics, ragdoll, pose, IK | DAZ bone names map to the APK's 12 core bodies (hip, abdomen, chest, head, lShldr/lForeArm, lThigh/lShin and the right-side equivalents). Colliders are fitted from the skin. The importer maps DAZ `hip` first |
| Hand interaction | Through those capsules in POSE, ACTIVE and RAGDOLL modes |
| Head and gaze | `head`, `neck`, `lEye`/`rEye` bones (head plus eyes) |
| Facial expressions | Blend shapes. In the app: **Next morph** / **Morph +25%** |
| Hair and clothing motion | Bone chains named hair, skirt and similar, including the generated `hair_auto_*` chains |
| Passthrough | Independent of the model |

Large characters can exceed the APK's 300k-triangle physics budget. In that case the model loads as a static display; the report warns about this.

## 5. Limits (also listed per conversion in the report)

- **Skin weights:** DAZ TriAx weights are not exposed to plugins, so weights are regenerated. Bends at the shoulders, hips and fingers can differ from VaM.
- **Hair:** VaM's simulated strand hair is not exported as geometry. Only mesh hair items are converted.
- **Shaders:** VaM skin shading (subsurface scattering, specular and gloss maps, detail maps) is approximated with glTF metallic-roughness on the Quest.
- **Physics:** cloth and soft-body simulation and VaM physics settings are not converted. The APK uses its own bone-level motion.
- **Path B:** built-in morphs, morph formulas that move joints (approximated), and clothing/hair geometry need path A.

## Proxy for Hub downloads
ModelConverter (VaM tab) has an optional **Proxy** field; the CLI has `vam-auto --proxy http://host:port`.
Hub lookups and downloads then go through that HTTP(S) proxy (`host:port`, `http://host:port` or
`http://user:password@host:port`). Default: none, or the `QS_HUB_PROXY` environment variable if set
(`setx QS_HUB_PROXY http://host:port`); edit or clear the field at any time (your value is remembered; empty = system proxy settings, CLI `--proxy ''`). A proxy containing a password is
not saved to the settings file, and passwords are masked in reports. Use only a proxy you are
permitted to use, in line with the law where you are.

## AI creator (describe a character)
ModelConverter > **AI creator** tab (CLI: `ai-create "description" out.glb --vam-root <VaM> [--backend claude|local]`).

1. **Scan my VaM** lists the appearance presets, skin presets, hair, clothing and custom morphs installed in
   your VaM (`AddonPackages` and loose `Custom/` files).
2. Type a description and press **Create character**. The AI chooses a starting look, skin, hair, clothing and
   morph values **only from that list**; anything it names that is not installed is skipped and reported.
3. The converter writes a normal VaM preset to `Custom/Atom/Person/Appearance/QuestSandboxAI/<Name>.vap`
   (open it in VaM to fine-tune), exports it with VaM in the background and converts it to `<Name>.quest.glb`
   with a thumbnail. **Send to Quest** copies both to the headset.

AI choices:
- **Claude** (internet): paste your Anthropic API key (console.anthropic.com). Your description and the names
  of your installed parts are sent to the Claude API; nothing else. Model: `claude-opus-5-5` (change in *Model*).
  The key is saved only if *Remember on this PC* is ticked (in `%APPDATA%\QuestSandbox\converter.json`).
  CLI: set `ANTHROPIC_API_KEY` in the environment.
- **Local AI** (private, free): run Ollama (`http://127.0.0.1:11434`, e.g. `ollama pull llama3.1`) or LM Studio
  (`http://127.0.0.1:1234/v1`). Small local models see a shorter morph list and make simpler choices.

Limits: built-in VaM morphs are not listed (only morph files from packages / Custom); hair colour and skin
tone come from the chosen presets. Characters are adults, and real people's likenesses are refused.

**Reference picture** (AI creator > *Reference picture…*, CLI `--image`): fictional characters (illustration, anime,
game, CGI, AI-generated) are matched as closely as your installed face morphs allow, plus hair, outfit, colours and
body. Photos of real people are used as a style reference only. Characters must be adults. Needs a vision-capable
model: Claude, or a local vision model such as qwen3-vl (text-only local models ignore the picture).

### Two AI slots
*Text AI* is used when there is no picture (default: local Ollama `qwen36:latest`), *Vision AI* when a picture is
attached (default: `huihui_ai/qwen3-vl-abliterated:30b`). Each slot has its own type (`local` or `claude`), server
and model, editable in the tab and remembered. CLI: `--backend`, `--model`, `--vision-model`, `--local-url`.

### Fit to picture (face and body, fictional characters only)
Runs after the first VaM export when a picture is attached, **"This is a fictional character"** is ticked
(CLI `--fictional`) **and** the AI also classified the picture as fictional. Real-person photos are never fitted.
- Face, realistic/CGI: MediaPipe finds 468 face points on the picture and on an offline render of the exported
  face; the installed face morphs (eyes, nose, lips, jaw, cheeks, brows...) are solved to match the points (scale,
  rotation and position of the picture are ignored). Front-facing pictures work best.
- Face, anime/stylised (no face detected): the Vision AI compares the picture with the render for 6/12/24
  rounds (Effort quick/normal/best) and moves the face sliders; the best-scored round is kept.
- Body (picture shows head to feet): silhouette widths at chest, waist, hips and thighs relative to height are
  matched with the installed body morphs. Loose clothing in the picture makes this approximate.
Every value stays inside the morph's range with a gentle pull towards the starting look. Results: fitted values
in the VaM preset, `<Name>.quest.fit.png` (reference / before / after) and the before/after error in the report.
Face-only changes are applied directly; body changes trigger a second VaM export so clothing follows the shape.
How close it gets depends on the face/body morph packs installed in VaM.

## 0.7.0: realistic skinning and skin tone (re-convert older models)
- **Rig contract 1.** Body skin is bound only to deform bones (spine, neck, head, limbs, hands, feet).
  Eye, tongue, jaw, face, breast/glute physics and hair/ponytail bones carry no body skin; only the
  eyeball vertices (within 16 mm of an eye bone) follow the eyes. Older files bound the face to the eye
  bones and the chest to breast/hair bones, so the face and chest tore when the eyes or hair moved.
- **Weights.** Blender bone-heat now runs on deform bones only. Without Blender, the anatomical
  fallback (nearest deform bone, blended only at joints, smoothed along the surface with seams welded)
  replaces the old distance-envelope weights.
- **Even skin tone.** Face, torso, limbs and other skin regions are colour-matched to the torso and the
  correction is baked into the textures (report: `skin_balance`).
- **Robustness.** Morph targets made for another mesh are skipped with a warning; error messages name
  the file and line.
- GLBs record `asset.extras.quest_sandbox` (`converter`, `rig_contract`, `weights`). The Quest app asks
  you to re-convert files made by older converters.
