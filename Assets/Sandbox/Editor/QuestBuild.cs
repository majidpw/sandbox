using System;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEditor.Build.Reporting;
using UnityEditor.XR.Management;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;
namespace QuestSandbox.Editor {
public static class QuestBuild {
    const string Scene="Assets/Sandbox/QuestSandbox.unity";
    [MenuItem("Quest Sandbox/Create Scene")]
    public static void CreateScene(){var s=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);new GameObject("Sandbox").AddComponent<SandboxApp>();EditorSceneManager.SaveScene(s,Scene);EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(Scene,true)};AssetDatabase.SaveAssets();}
    [MenuItem("Quest Sandbox/Build Android APK")]
    public static void Build(){
        var xr=XRGeneralSettingsPerBuildTarget.XRGeneralSettingsForBuildTarget(BuildTargetGroup.Android);
        if(xr==null||xr.Manager==null||!xr.Manager.activeLoaders.Any(l=>l.GetType().Name=="OpenXRLoader"))throw new Exception("Enable Android OpenXR in Project Settings > XR Plug-in Management, per README.");
        var open=OpenXRSettings.GetSettingsForBuildTargetGroup(BuildTargetGroup.Android);if(open==null)throw new Exception("Configure Android OpenXR settings first.");
        var enabled=open.GetFeatures<OpenXRFeature>().Where(f=>f.enabled).Select(f=>f.GetType().Name).ToArray();
        Debug.Log("Enabled OpenXR features: "+string.Join(", ",enabled));
        foreach(var feature in new[]{"MetaQuestFeature","ARCameraFeature","ARSessionFeature","HandTracking"})if(!enabled.Any(f=>f.IndexOf(feature,StringComparison.OrdinalIgnoreCase)>=0))throw new Exception("Required OpenXR feature not detected: "+feature+". Enable Meta Quest Support, Camera, Session and Hand Tracking Subsystem; inspect package feature class names if changed.");
        if(!File.Exists(Scene))CreateScene();
        PlayerSettings.bundleVersion="0.3.0";PlayerSettings.Android.bundleVersionCode=3;
        PlayerSettings.companyName="Local Sandbox";PlayerSettings.productName="Quest Character Sandbox";PlayerSettings.SetApplicationIdentifier(BuildTargetGroup.Android,"com.localsandbox.questcharacter");
        PlayerSettings.SetScriptingBackend(UnityEditor.Build.NamedBuildTarget.Android,ScriptingImplementation.IL2CPP);PlayerSettings.Android.targetArchitectures=AndroidArchitecture.ARM64;PlayerSettings.Android.minSdkVersion=AndroidSdkVersions.AndroidApiLevel29;PlayerSettings.Android.targetSdkVersion=AndroidSdkVersions.AndroidApiLevelAuto;PlayerSettings.Android.forceInternetPermission=false;
        PlayerSettings.colorSpace=ColorSpace.Linear;PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android,false);PlayerSettings.SetGraphicsAPIs(BuildTarget.Android,new[]{GraphicsDeviceType.Vulkan});EditorUserBuildSettings.buildAppBundle=false;
        Directory.CreateDirectory("Builds");AssetDatabase.SaveAssets();
        var report=BuildPipeline.BuildPlayer(new BuildPlayerOptions{scenes=new[]{Scene},locationPathName="Builds/QuestSandbox.apk",target=BuildTarget.Android,options=Environment.GetEnvironmentVariable("QUEST_RELEASE")=="1"?BuildOptions.None:BuildOptions.Development});
        if(report.summary.result!=BuildResult.Succeeded)throw new Exception("APK build failed: "+report.summary.result);Debug.Log("APK built: "+Path.GetFullPath("Builds/QuestSandbox.apk"));
    }
}
}
