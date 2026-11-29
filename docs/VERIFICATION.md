# Verification record: v0.5 development session

This file records only what was **actually executed** while v0.5 was written, in a Linux cloud container with no Unity license and no Quest headset. CI regenerates a fuller report for every run: the `Verification-Report` artifact.

Status: **PASS** = executed and passed; **NOT RUN** = not executed here; **BLOCKED** = cannot run without something missing.

## Environment and versions

| Item | Version / source |
|---|---|
| Unity target | 6000.0.66f2 (`ProjectSettings/ProjectVersion.txt`); GameCI image `unityci/editor:ubuntu-6000.0.66f2-android-3` |
| Unity managed assemblies used for the type-check | extracted from that GameCI image (UnityEngine/UnityEditor module DLLs) |
| Packages (pinned, `Packages/manifest.json`) | xr.management 4.5.0, xr.openxr 1.14.3, xr.meta-openxr 2.1.0, xr.arfoundation 6.1.0, xr.hands 1.5.0, xr.core-utils 2.5.1, inputsystem 1.11.2 (added), cloud.gltfast 6.12.1, nuget.newtonsoft-json 3.2.1, test-framework 1.4.5 (added), ugui 2.0.0 (added) |
| Package dependency consistency | meta-openxr 2.1.0 requires openxr ≥1.14.0, arfoundation 6.1.0, core-utils 2.5.1: satisfied |
| Python | 3.13.18 |
| Blender | 4.0.2 (Ubuntu package) |
| .NET SDK (type-check) | 8.0.134 |

## Package API verification

The package sources for the exact pinned versions were inspected (Unity registry mirror). These names were confirmed:
- `XRGeneralSettings.k_SettingsKey`, `XRGeneralSettingsPerBuildTarget.{HasManagerSettingsForBuildTarget, CreateDefaultManagerSettingsForBuildTarget, SettingsForBuildTarget, XRGeneralSettingsForBuildTarget}`, and `XRPackageMetadataStore.AssignLoader`.
- `FeatureHelpers.RefreshFeatures`, `OpenXRSettings.{GetSettingsForBuildTargetGroup, renderMode, GetFeatures<T>}`, `OpenXRFeature.enabled`, and `MetaQuestFeature.ForceRemoveInternetPermission`.
  - Quest 3 (`eureka`) and Quest 3S target devices are enabled by default.
- Feature classes: `MetaQuestFeature`, `ARSessionFeature`, `ARCameraFeature`, `HandTracking`, `MetaHandTrackingAim`, `OculusTouchControllerProfile`, `MetaQuestTouchPlusControllerProfile`, `HandInteractionProfile`.
- OpenXR rules that can fail a build were checked and are satisfied by `QuestSetup`:
  - an interaction profile is present;
  - ARM64 only;
  - Landscape Left;
  - single-pass instanced rendering with Vulkan;
  - legacy foveation on the Built-in pipeline;
  - Session feature enabled together with Camera.
- `XRHandSubsystem.leftHand/rightHand`, `XRHand.isTracked/GetJoint`, `XRHandJoint.TryGetPose`; glTFast `LoadGltfBinary(byte[],…)` / `InstantiateMainSceneAsync(Transform,…)`; `XROrigin` properties.
  - `TrackedPoseDriver.positionInput/rotationInput` setters bind and enable actions at runtime.
- Meta OpenXR passthrough on the Built-in pipeline requires Clear Flags = Solid Color with alpha 0, which the app uses. Scene setup requires a TrackedPoseDriver on the camera; this was added.
- glTFast Built-in shaders `glTF/PbrMetallicRoughness`, `glTF/PbrSpecularGlossiness`, `glTF/Unlit` → always included. `GLTFAST_KEEP_MESH_DATA` is needed for collider fitting from mesh data.

## Executed checks

| Check | Command | Result |
|---|---|---|
| C# type-check of all Assets C# (runtime, editor, EditMode and PlayMode tests) against the real Unity 6000.0.66f2 assemblies; package APIs via signature stubs | `python Tools/typecheck/typecheck.py <Unity>/Editor/Data/Managed/UnityEngine` | **PASS**: build succeeded, 0 errors, 0 warnings |
| Python suite (15 tests) | `python -m unittest discover -s Tests -v` | **PASS**: 15/15 |
| ↳ original converter tests (5) | | PASS |
| ↳ transfer utility with fake adb: push/list/delete, invalid GLB never sent, unsafe names, unauthorized device, CLI | | PASS |
| ↳ VAR dependency flattening, plugin-script flagging, local resolution (exact/latest/minN) | | PASS |
| ↳ **Real Blender 4.0.2** export: Robot.glb → Quest GLB keeps 1 skin and 144 triangles | | PASS |
| ↳ **Real Blender 4.0.2**: decimate 0.3 + max texture 512 on a mesh with a shape key → morph kept, mesh skipped | | PASS |
| Verification report generator dry run | `python Tools/make_verification.py …` | PASS |

## Not executed here

| Check | Status | Reason / where it runs |
|---|---|---|
| Unity package restore, real compile, EditMode (12) and PlayMode (4) tests | NOT RUN | no Unity license here → CI job `unity-tests` |
| APK build, ARM64/IL2CPP check, signature, permissions | NOT RUN | no Unity license here → CI job `apk` |
| `RigPhysics.HingeFlexSign` (knee/elbow direction) | NOT RUN | verified by `KneeFlexesBackwardOnly` in CI; flip the constant if that test fails |
| Windows EXE packaging and smoke test | NOT RUN here | CI job `windows` (windows-latest) |
| Any Quest 3/3S on-device behaviour (passthrough, tracking, hands, physics feel, 72 FPS, thermals, offline restart) | NOT RUN | no headset attached; fill in the checklist in the CI report |
| Native VaM appearance-preset conversion | BLOCKED / not implemented | needs licensed base mesh, exact morph topology, rig and material references |
