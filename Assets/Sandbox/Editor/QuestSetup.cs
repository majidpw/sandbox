using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEditor.XR.OpenXR.Features;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Management;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
using UnityEngine.XR.OpenXR.Features.MetaQuestSupport;

namespace QuestSandbox.Editor {
// Configures the project for standalone Quest 3/3S without manual Project Settings
// clicks, so CI (GameCI batch mode) and a fresh clone produce the same build.
// API names were checked against com.unity.xr.management 4.5.0 and com.unity.xr.openxr 1.14.3 sources.
public static class QuestSetup {
    const string OpenXRLoaderType = "UnityEngine.XR.OpenXR.OpenXRLoader";
    // Feature class names (verified in package sources). Enabled for Android.
    static readonly string[] RequiredFeatures = {
        "MetaQuestFeature",            // com.unity.xr.openxr  - Meta Quest Support
        "ARSessionFeature",            // com.unity.xr.meta-openxr - Meta Quest: Session
        "ARCameraFeature",             // com.unity.xr.meta-openxr - Meta Quest: Camera (Passthrough)
        "HandTracking",                // com.unity.xr.hands   - Hand Tracking Subsystem
        "MetaHandTrackingAim",         // com.unity.xr.hands   - Meta Hand Tracking Aim
        "OculusTouchControllerProfile" // com.unity.xr.openxr  - Oculus Touch Controller Profile
    };
    static readonly string[] OptionalFeatures = { "MetaQuestTouchPlusControllerProfile", "HandInteractionProfile", "ARPlaneFeature" };  // planes: room calibration
    // Specular-glossiness is a deprecated glTF extension; converter and samples use metallic-roughness.
    static readonly string[] GltfShaders = { "glTF/PbrMetallicRoughness", "glTF/Unlit", "Sprites/Default" };  // Sprites/Default: overlay compositing
    static readonly string[] DroppedShaders = { "glTF/PbrSpecularGlossiness" };
    public const string Defines = "GLTFAST_KEEP_MESH_DATA;GLTFAST_SAFE";

    [MenuItem("Quest Sandbox/Configure Project for Quest")]
    public static void ConfigureMenu() { foreach (var line in Configure()) Debug.Log(line); }

    public static List<string> Configure(bool applyDefines = true) {
        var log = new List<string>();
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            log.Add("Switch build target to Android: " + EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android));
        ConfigurePlayer(log, applyDefines);
        ConfigureLoader(log);
        ConfigureOpenXR(log);
        ConfigureShaders(log);
        AssetDatabase.SaveAssets();
        return log;
    }

    static void ConfigurePlayer(List<string> log, bool applyDefines) {
        var android = NamedBuildTarget.Android;
        PlayerSettings.companyName = "Local Sandbox";
        PlayerSettings.productName = "Quest Character Sandbox";
        PlayerSettings.SetApplicationIdentifier(android, "com.localsandbox.questcharacter");
        PlayerSettings.bundleVersion = "0.5.0";
        PlayerSettings.Android.bundleVersionCode = 5;
        PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
        PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
        PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel32;
        PlayerSettings.Android.targetSdkVersion = AndroidSdkVersions.AndroidApiLevelAuto;
        PlayerSettings.Android.forceInternetPermission = false;
        PlayerSettings.colorSpace = ColorSpace.Linear;
        PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
        PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
        PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
        PlayerSettings.SetManagedStrippingLevel(android, ManagedStrippingLevel.Minimal);
        // "Faster (smaller) builds": less generated C++ for IL2CPP to compile; runtime impact is negligible here.
        PlayerSettings.SetIl2CppCodeGeneration(android, Il2CppCodeGeneration.OptimizeSize);
        EditorUserBuildSettings.buildAppBundle = false;
        var defines = PlayerSettings.GetScriptingDefineSymbols(android).Split(';').Where(s => s.Length > 0).ToList();
        foreach (var d in Defines.Split(';')) if (!defines.Contains(d)) defines.Add(d);
        // Changing defines schedules a script recompile; tests skip it to avoid a domain reload mid-run.
        if (applyDefines) PlayerSettings.SetScriptingDefineSymbols(android, string.Join(";", defines));
        // OpenXR requires the Input System backend; "Both" keeps UnityEngine.XR.InputDevices working too.
        var playerSettings = Unsupported.GetSerializedAssetInterfaceSingleton("PlayerSettings");
        if (playerSettings != null) {
            var so = new SerializedObject(playerSettings);
            var handler = so.FindProperty("activeInputHandler");
            if (handler != null && handler.intValue != 2) { handler.intValue = 2; so.ApplyModifiedPropertiesWithoutUndo(); log.Add("Active input handling set to Both."); }
        }
        log.Add("Player: IL2CPP ARM64, Vulkan, Linear, minSdk 32, defines " + string.Join(";", defines));
    }

    static void ConfigureLoader(List<string> log) {
        EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget);
        if (perTarget == null) {
            var found = AssetDatabase.FindAssets("t:XRGeneralSettingsPerBuildTarget");
            if (found.Length > 0) perTarget = AssetDatabase.LoadAssetAtPath<XRGeneralSettingsPerBuildTarget>(AssetDatabase.GUIDToAssetPath(found[0]));
        }
        if (perTarget == null) {
            Directory.CreateDirectory("Assets/XR");
            perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
            AssetDatabase.CreateAsset(perTarget, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
            AssetDatabase.SaveAssets();
            log.Add("Created Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
        }
        EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
        if (!perTarget.HasManagerSettingsForBuildTarget(BuildTargetGroup.Android)) perTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);
        var general = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
        general.InitManagerOnStart = true;
        var manager = general.Manager;
        bool assigned = manager.activeLoaders.Any(l => l && l.GetType().FullName == OpenXRLoaderType) ||
                        XRPackageMetadataStore.AssignLoader(manager, OpenXRLoaderType, BuildTargetGroup.Android);
        if (!assigned) throw new BuildFailedException("Could not assign the OpenXR loader for Android.");
        EditorUtility.SetDirty(general); EditorUtility.SetDirty(manager); EditorUtility.SetDirty(perTarget);
        log.Add("XR Plug-in Management: Android OpenXR loader active, initialize on startup.");
    }

    static void ConfigureOpenXR(List<string> log) {
        FeatureHelpers.RefreshFeatures(BuildTargetGroup.Android);
        var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
        if (settings == null) throw new BuildFailedException("OpenXR settings for Android were not created.");
        settings.renderMode = OpenXRSettings.RenderMode.SinglePassInstanced;
        var features = settings.GetFeatures<OpenXRFeature>();
        foreach (var name in RequiredFeatures.Concat(OptionalFeatures)) {
            var matches = features.Where(f => f.GetType().Name == name).ToArray();
            if (matches.Length == 0) {
                if (RequiredFeatures.Contains(name)) throw new BuildFailedException("Required OpenXR feature not found: " + name + ". Check Packages/manifest.json.");
                log.Add("Optional OpenXR feature unavailable: " + name); continue;
            }
            foreach (var f in matches) { f.enabled = true; EditorUtility.SetDirty(f); }
        }
        foreach (var f in features) if (f is MetaQuestFeature quest) { quest.ForceRemoveInternetPermission = true; EditorUtility.SetDirty(quest); }
        EditorUtility.SetDirty(settings);
        log.Add("Enabled OpenXR features: " + string.Join(", ", features.Where(f => f.enabled).Select(f => f.GetType().Name)));
    }

    static void ConfigureShaders(List<string> log) {
        // Runtime glTF import on the Built-in pipeline needs glTFast shaders in the player.
        var asset = GraphicsSettings.GetGraphicsSettings();
        if (asset == null) { log.Add("GraphicsSettings asset not found; glTF shaders not added."); return; }
        var so = new SerializedObject(asset);
        var list = so.FindProperty("m_AlwaysIncludedShaders");
        var current = new HashSet<Shader>();
        for (int i = 0; i < list.arraySize; i++) if (list.GetArrayElementAtIndex(i).objectReferenceValue is Shader s) current.Add(s);
        foreach (var name in GltfShaders) {
            var shader = Shader.Find(name);
            if (!shader) throw new BuildFailedException("glTFast shader missing: " + name);
            if (current.Contains(shader)) continue;
            list.InsertArrayElementAtIndex(list.arraySize);
            list.GetArrayElementAtIndex(list.arraySize - 1).objectReferenceValue = shader;
        }
        for (int i = list.arraySize - 1; i >= 0; i--)
            if (list.GetArrayElementAtIndex(i).objectReferenceValue is Shader s && DroppedShaders.Contains(s.name)) list.DeleteArrayElementAtIndex(i);
        // The scene uses no fog and no lightmaps: strip those variants (Always-Included shaders otherwise
        // compile every combination; the first CI build spent most of its time on glTF variants).
        void Set(string name, int value) {
            var p = so.FindProperty(name); if (p == null) return;
            if (p.propertyType == SerializedPropertyType.Boolean) p.boolValue = value != 0; else p.intValue = value;  // keep-flags are bools
        }
        Set("m_LightmapStripping", 1); Set("m_FogStripping", 1);
        foreach (var keep in new[] { "m_LightmapKeepPlain", "m_LightmapKeepDirCombined", "m_LightmapKeepDynamicPlain", "m_LightmapKeepDynamicDirCombined",
                                     "m_LightmapKeepShadowMask", "m_LightmapKeepSubtractive", "m_FogKeepLinear", "m_FogKeepExp", "m_FogKeepExp2" }) Set(keep, 0);
        so.ApplyModifiedPropertiesWithoutUndo();
        log.Add("Always-included shaders: " + string.Join(", ", GltfShaders) + " (fog/lightmap variants stripped)");
    }

    // Read-only validation used by the build and the verification report.
    public static List<string> Validate() {
        var problems = new List<string>();
        var general = XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Android);
        if (general == null || general.Manager == null || !general.Manager.activeLoaders.Any(l => l && l.GetType().FullName == OpenXRLoaderType)) problems.Add("Android OpenXR loader not active");
        else if (!general.InitManagerOnStart) problems.Add("Initialize XR on Startup disabled");
        var settings = OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);
        if (settings == null) problems.Add("Android OpenXR settings missing");
        else foreach (var name in RequiredFeatures)
            if (!settings.GetFeatures<OpenXRFeature>().Any(f => f.enabled && f.GetType().Name == name)) problems.Add("OpenXR feature disabled: " + name);
        if (PlayerSettings.GetScriptingBackend(NamedBuildTarget.Android) != ScriptingImplementation.IL2CPP) problems.Add("Scripting backend is not IL2CPP");
        if (PlayerSettings.Android.targetArchitectures != AndroidArchitecture.ARM64) problems.Add("Target architecture is not ARM64 only");
        return problems;
    }
}
}
