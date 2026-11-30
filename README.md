# Quest Character Sandbox — v0.2 source prototype

This package is **Unity source**, not a compiled APK. It targets Quest 3/3S standalone with full-color system passthrough, tracked hand contacts, pinch grabbing, controller fallback, a local GLB library, and a basic optional ragdoll for supported humanoid rigs. No commercial models are bundled. No Internet service is required for the intended runtime. Unity package downloads and initial installation do require Internet.

## 1. Build on Windows

Install Unity Hub and Unity 6000.0.66f2 (or a compatible 6000.0 LTS patch) with Android Build Support, Android SDK & NDK Tools, and OpenJDK. Install Python 3.10+ with tkinter and Blender 4.x/5.x for the converter. Install SideQuest or Android platform-tools. The included manifest pins a proposed Unity package set; if a package is unavailable or incompatible, use Package Manager to select compatible released versions and record the change. This project has not been compiled in the authoring environment.

1. Extract the ZIP. Open the `QuestSandbox` folder in Unity Hub as a project. Let Unity import all packages. Switch build target to Android.
2. Edit > Project Settings > XR Plug-in Management > Android: enable OpenXR and Initialize XR on Startup. Open Android OpenXR settings, enable Meta Quest Support and the Meta Quest feature group, especially Camera (Passthrough) and Session. Enable Hand Tracking Subsystem and Oculus Touch Controller Profile. Use single-pass instanced rendering if supported. Resolve project validation issues before building. If prompted, enable the new Input System and restart the editor.
3. From the Unity menu use Quest Sandbox > Create Scene, then Quest Sandbox > Build Android APK. The build checks for required OpenXR features, sets Android ARM64/IL2CPP and Vulkan, and writes `Builds/QuestSandbox.apk` if successful. If any error occurs, fix and retry; the file is not proof of headset functionality.
4. If glTF materials render pink or disappear in the player, include the glTFast Built-in pipeline shader variants per the package runtime-import documentation. The prototype uses the Built-in pipeline (no URP asset) to minimize setup.
5. Once XR settings have been saved, close Unity and run the same build in batch mode:

```powershell
powershell -ExecutionPolicy Bypass -File .\Tools\build.ps1 -Unity "C:\Program Files\Unity\Hub\Editor\6000.0.66f2\Editor\Unity.exe"
```

Logs: `Builds/unity-build.log`. Install via SideQuest's APK install option or `adb install -r Builds/QuestSandbox.apk`. Enable Quest developer mode, confirm the USB debugging dialog, and open the app from Unknown Sources. No APK was built or signed here.

## 2. Use the sandbox

Start in a clear room with the normal Quest boundary active. Passthrough is enabled initially via ARCameraManager and transparent camera background. The menu is initially in front of the tracking origin; look forward and touch buttons with a tracked hand. Colored joint spheres are debug contact proxies; they are not a rendered hand mesh. Pinch thumb/index near a dynamic object to grab it; unpinch to release. Controllers use grip for nearby objects and trigger for pointing at buttons. The demo table and three rigid bodies provide a first physics test. The floor is virtual, not reconstructed from your room. No real-world occlusion, scene mesh or spatial anchors are implemented. Do not lean on virtual objects.

## 3. Convert and transfer models

Double-click `Converter/launch.bat` to launch the Python/Tkinter desktop interface. Use **Inspect VAR** to see the package metadata, dependencies, presets, morph files, textures and possible mesh files. The conversion function accepts an authorized, already exported FBX, OBJ, glTF or GLB; it invokes Blender headlessly and outputs a self-contained GLB. Export rigged geometry (FBX/glTF) from a lawful source to retain skeleton and supported shape keys. OBJ is geometry only. The tool cannot reconstruct a full VaM/DAZ character from `.vap`, `.vmi`, `.vmb` or scene JSON, and does not apply VaM custom shaders or execute plugins. No desktop VaM physics settings are imported. Preserve asset licenses.

CLI examples:

```powershell
python Converter/convert.py inspect "C:\Models\example.var"
python Converter/convert.py convert "C:\Models\exported.fbx" "C:\Models\character.glb" --blender "C:\Program Files\Blender Foundation\Blender 4.5\blender.exe"
```

Launch the installed app once to create the folder, then connect Quest USB and run:

```powershell
powershell -ExecutionPolicy Bypass -File .\Tools\push-model.ps1 -Model .\Samples\Robot.glb
```

Or use `adb push` to `/sdcard/Android/data/com.localsandbox.questcharacter/files/Models/`. This path is Unity's expected Android persistent data directory for the chosen package ID; confirm from logcat if it differs. ADB access depends on device OS and developer-mode permissions. In the headset choose Refresh, Next/Previous and Load GLB. Import accepts self-contained binary glTF v2 only, up to 100 MB, with no external URI dependencies. Switch ragdoll off before loading a static character. Toggle ragdoll and reload to apply physics. Current model can be removed from scene (file is retained). Original `Samples/Robot.glb` has 12 named bones and is provided only as a test model. Recreate with `python Tools/make_sample.py`.

## 4. Implemented in source vs. unimplemented

- Implemented source: XR camera setup, passthrough toggle, 26 joint collision spheres per hand, simple controller fallback, pinch and fixed-joint grabbing, tracking-loss release, demo rigid objects, local library and world buttons, GLB import, basic 12-body generic rig adapter, Windows converter GUI and APK build script.
- Ragdoll is passive, not active muscle simulation. It disables animations and uses generic angular limits; only a limited set of names is mapped. It does not work for every skeleton. Ragdoll may need per-character collider fitting and joint axis correction; no pose recovery, IK, skinned-surface contact, soft-body deformation, hair or cloth solver, finger articulation, or calibrated force feedback. Physics contact is approximate. There is no tactile sensation with bare hands. No automatic model reduction or texture resizing.
- No full native VaM character/scene import. A licensed base mesh, morph delta/topology mapping, dependency resolution, rig/material reconstruction and reference comparisons are a separate milestone.
- Target 72 fps; no performance measurements, XR tests, Unity compilation or Blender conversion performed here. Test the package versions and API compatibility before relying on the app.

## 5. Acceptance tests for Claude Code / headset owner

1. Unity package restore and C# compilation, no errors; record exact versions and build log. Verify actual APK exists and install it.
2. Quest launch: stereo passthrough, correct head movement, switch opaque/MR, no black screen. Confirm both controller and optical hand input. Test tracking loss.
3. Touch all demo objects, grab, hold, release. Test both hands, joint break, rapid motion and button debounce. Check objects do not explode or tunnel through colliders.
4. Push Robot.glb; import it with ragdoll OFF and ON. Confirm texture/material rendering, orientation, skin and 12 joints. Test reload and removal. Try an authorized rigged export separately; unsupported rigs should display as static with clear status.
5. Reject corrupt or externally linked GLBs; verify memory usage and no runtime networking. Measure actual FPS/thermal behavior on Quest 3/3S. Test after headset restart without a PC.

## References
- Unity Meta OpenXR passthrough: https://docs.unity.cn/Packages/com.unity.xr.meta-openxr@2.1/manual/features/camera.html
- Unity Meta OpenXR settings: https://docs.unity.cn/Packages/com.unity.xr.meta-openxr@2.1/manual/get-started/project-settings.html
- XR Hands: https://docs.unity.cn/Packages/com.unity.xr.hands@1.5/manual/index.html
- glTFast runtime: https://github.com/Unity-Technologies/com.unity.cloud.gltfast/blob/main/Packages/com.unity.cloud.gltfast/Documentation~/ImportRuntime.md

## v0.3 additions (supersedes conflicting v0.2 details above)

- The original Robot sample is bundled as a TextAsset and copied to the local library if missing. No separate push is needed for first smoke test.
- Physics mode cycles anchored pose springs, passive ragdoll, and static; reload to apply. Pose springs use bounded ConfigurableJoint drives with a kinematic pelvis. This is not a full active balance controller or VaM simulation. Generic joint axes and collider dimensions still need calibration. Morph controls adjust imported visual blendshape weights in 25% steps; physics geometry is not updated to match morphs.
- Menu recenter and character reset, estimated FPS, reduced grab break forces, and tracking disable cleanup are in source. The menu can also recenter via left controller menu button.
- Converter GUI adds Validate GLB and Extract embedded GLB. The latter extracts only a selected complete self-contained GLB, not a reconstructed VaM appearance. CLI `extract-glb file.var member/path.glb output.glb`. Validator checks container framing and external URIs and reports approximate mesh complexity, not complete glTF conformance. Blender outputs are validated before replacing the destination. No automated mesh decimation.
- `Tools/build.ps1` attempts Unity Hub discovery, preserves previous APK, and supports `-Release`. Android OpenXR settings still must be configured; Claude Code must do this and verify the package versions/API names. No Unity project or device tests were run in this environment.
- Start with `START_HERE.txt` and `PROMPT_FOR_CLAUDE.txt`. See `ACCEPTANCE.md` for verification gates. Use `python -m unittest discover -s Tests -v` for Python smoke tests.

## v0.4 — general-purpose character direction controls

Open Character controls in the main world menu. Select Physics mode until OFF and reload your clothed character first. Face me / Face away / Turn left / Turn right set the model's orientation relative to the viewer. Follow gaze / Avert gaze / Neutral gaze change bounded head tracking; this is not eye tracking. Original pose restores the initial upper-arm pose, and T calibration aligns the upper arms to the model's horizontal axis for rig inspection. Rig naming and forward-axis assumptions may require model-specific calibration. These controls deliberately do not edit live ragdolls or active joint drives. Existing physics and passthrough features are unchanged. Use the existing local GLB library to select complete clothed outfit variants. The original demo uses ordinary physics test objects.

C# compilation and Quest tests have not been performed. Native VaM appearance preset reconstruction is still incomplete. The v0.4 additions are source only.

## v0.5: completion pass (supersedes conflicting details above)

**Build and CI.** `.github/workflows/quest-build.yml` (GameCI) compiles the Android ARM64 IL2CPP APK, runs the Unity EditMode/PlayMode tests, type-checks the C# without a license, runs the Python tests with real Blender, builds the Windows EXEs (`converter-windows.yml`), and publishes these artifacts: `QuestSandbox.apk`, `ModelConverter`, `ModelTransfer`, `Installation-Guide`, `Verification-Report`. The Unity jobs need the license secrets in `docs/INSTALL.md` §1. `Quest Sandbox → Configure Project for Quest` (`QuestSetup.cs`) now sets the OpenXR loader, the Meta Quest / Session / Camera / Hand Tracking / Hand Aim features, the Oculus Touch profile, single-pass instanced rendering, Vulkan, Linear color, IL2CPP ARM64, minSdk 32, removal of the internet permission, input handling, the glTFast always-included shaders and the defines `GLTFAST_KEEP_MESH_DATA;GLTFAST_SAFE`. The build runs it automatically, so manual Project Settings steps are no longer required.

**Runtime additions** (`Assets/Sandbox/Scripts`):
- `HandContacts`: 15 phalanx capsules, 5 fingertips and the palm per hand; pinch or whole-hand grip grabbing; throw velocity; tracking-loss release; ignores collisions with the held object.
- Head tracking through the Input System `TrackedPoseDriver`.
- Menu labels now have a font assigned (`LegacyRuntime.ttf`). TextMesh labels created from code were invisible without one.
- `HumanoidMap` / `ColliderFitter`: name-based bone discovery; capsules fitted from skin weights (80th-percentile radius).
- `RigPhysics` / `RagdollController`: anatomical joint axes with hinge limits for elbows and knees, plus physics modes OFF / POSE / ACTIVE / RAGDOLL. ACTIVE adds mass-scaled muscle drives, a bounded balance assist, impact weakening and auto recovery.
- `PoseLibrary`: rest, T-pose, A-pose, arms forward and wave. Static models are posed directly; driven rigs get joint-drive targets.
- `CharacterDirection`: skeleton-derived facing, bounded head and eye gaze, two-bone IK reach to the nearest prop or the viewer's hand (static models).
- `SecondaryMotion`: verlet spring bones for hair and clothing chains found by bone name, with collision against the body capsules, capped at 96 joints.
- `SandboxSettings`: persistent settings and mobile budgets (72 Hz, 300k-triangle limit for physics).

**Desktop tools** (`Converter/`):
- `modelconverter.py` → `ModelConverter.exe`: GUI, or CLI when given arguments.
- Morph-safe optimization: texture downscaling, and decimation only on meshes without shape keys.
- Blender auto-detection; VAR dependency listing and local resolution; embedded-GLB extraction.
- `transfer.py` → `ModelTransfer.exe`: adb-based validate, push, list, delete and APK install.

**Still not implemented:** native VaM appearance-preset reconstruction (blocked by the missing licensed base mesh, morph topology, rig and material references), mesh-level soft-body/cloth simulation, real-world occlusion and scene meshes. Gaze is head/eye-bone aiming, not eye tracking. IK reach and turning are limited to static models by design. Physics contact stays approximate, and there is no haptic feedback with bare hands. See `docs/VERIFICATION.md` (this session) and the CI `Verification-Report` for what was actually compiled and tested. No Quest hardware test has been performed.

## v0.6: characters, props, lighting and room (source; see docs/FEATURES.md)

- **Appearance:** outfit and hair swapping (GLBs bound to the character skeleton), accessory layers, skin tone and hair colour, aging (older only), height, a morph editor, and tattoo/wrinkle/vein overlays.
- **Props and lights:** grip-snapping props (flashlights, stick, prop gun, rope, ball) that stay where released; per-pixel hand-held flashlights.
- **Lighting:** a three-point rig with presets, optional shadows and a generated reflection.
- **Room:** calibration from the Space Setup scan, the Guardian boundary, or a fingertip touch; wall and table colliders; boundary-safe placement.
- **Other:** scene save/load, photo, grab-to-move, idle life (blink, breathing, saccades), fixed foveated rendering and dynamic resolution.
- **Converter:** `--export outfit|hair` and mesh-kind name prefixes (`body:`, `cloth:`, `hair:`, `lashes:`). ModelTransfer can push outfits, hair and overlays.

**Status:**
- These features are type-checked against the Unity 6000.0.66f2 assemblies and covered by new EditMode/PlayMode tests (run in CI).
- None of them have been tested on a headset.
