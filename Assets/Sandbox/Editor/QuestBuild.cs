using System;
using System.IO;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
namespace QuestSandbox.Editor {
public static class QuestBuild {
    const string Scene="Assets/Sandbox/QuestSandbox.unity";
    const string DefaultApk="Builds/QuestSandbox.apk";

    [MenuItem("Quest Sandbox/Create Scene")]
    public static void CreateScene(){
        Directory.CreateDirectory(Path.GetDirectoryName(Scene));
        var s=EditorSceneManager.NewScene(NewSceneSetup.EmptyScene,NewSceneMode.Single);
        new GameObject("Sandbox").AddComponent<SandboxApp>();
        EditorSceneManager.SaveScene(s,Scene);
        EditorBuildSettings.scenes=new[]{new EditorBuildSettingsScene(Scene,true)};
        AssetDatabase.SaveAssets();
    }

    [MenuItem("Quest Sandbox/Build Android APK")]
    public static void Build()=>BuildTo(DefaultApk,Environment.GetEnvironmentVariable("QUEST_RELEASE")=="1");

    // Entry point for GameCI (game-ci/unity-builder buildMethod) and Tools/build.ps1.
    // Honors -customBuildPath from GameCI; falls back to Builds/QuestSandbox.apk.
    public static void BuildCI(){
        var args=Environment.GetCommandLineArgs();
        string path=DefaultApk;
        int i=Array.IndexOf(args,"-customBuildPath");
        if(i>=0&&i+1<args.Length&&!string.IsNullOrWhiteSpace(args[i+1]))path=args[i+1];
        if(Directory.Exists(path)||!path.EndsWith(".apk",StringComparison.OrdinalIgnoreCase))path=Path.Combine(path,"QuestSandbox.apk");
        // Optional release signing (GameCI passes these when the ANDROID_KEYSTORE_* secrets are set);
        // otherwise Unity signs with the Android debug key, which is fine for sideloading.
        string Arg(string name){int k=Array.IndexOf(args,name);return k>=0&&k+1<args.Length?args[k+1]:null;}
        var keystore=Arg("-androidKeystoreName");
        if(!string.IsNullOrEmpty(keystore)&&File.Exists(keystore)){
            PlayerSettings.Android.useCustomKeystore=true;PlayerSettings.Android.keystoreName=Path.GetFullPath(keystore);
            PlayerSettings.Android.keystorePass=Arg("-androidKeystorePass");PlayerSettings.Android.keyaliasName=Arg("-androidKeyaliasName");PlayerSettings.Android.keyaliasPass=Arg("-androidKeyaliasPass");
            Debug.Log("Using custom Android keystore "+keystore);
        }else PlayerSettings.Android.useCustomKeystore=false;
        try{BuildTo(path,Environment.GetEnvironmentVariable("QUEST_RELEASE")=="1");EditorApplication.Exit(0);}
        catch(Exception e){Debug.LogError("QUEST BUILD FAILED: "+e);EditorApplication.Exit(1);}
    }

    // Configure only (no build); useful for a first editor import.
    public static void ConfigureCI(){
        try{foreach(var l in QuestSetup.Configure())Debug.Log("[QuestSetup] "+l);EditorApplication.Exit(0);}
        catch(Exception e){Debug.LogError(e);EditorApplication.Exit(1);}
    }

    static void BuildTo(string apk,bool release){
        var report=new StringBuilder();
        foreach(var l in QuestSetup.Configure()){Debug.Log("[QuestSetup] "+l);report.AppendLine("setup: "+l);}
        var problems=QuestSetup.Validate();
        if(problems.Count>0)throw new Exception("Quest configuration invalid: "+string.Join("; ",problems));
        CreateScene();
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(apk)));
        var result=BuildPipeline.BuildPlayer(new BuildPlayerOptions{scenes=new[]{Scene},locationPathName=apk,target=BuildTarget.Android,targetGroup=BuildTargetGroup.Android,options=release?BuildOptions.None:BuildOptions.Development});
        var s=result.summary;
        report.AppendLine($"unity: {Application.unityVersion}");
        report.AppendLine($"result: {s.result}");
        report.AppendLine($"output: {s.outputPath}");
        report.AppendLine($"size_bytes: {s.totalSize}");
        report.AppendLine($"errors: {s.totalErrors} warnings: {s.totalWarnings}");
        report.AppendLine($"duration: {s.totalTime}");
        report.AppendLine($"development: {!release}");
        foreach(var step in result.steps)foreach(var m in step.messages.Where(m=>m.type==LogType.Error||m.type==LogType.Exception))report.AppendLine("error: "+m.content);
        File.WriteAllText(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(apk)),"unity-build-summary.txt"),report.ToString());
        if(s.result!=BuildResult.Succeeded)throw new Exception("APK build failed: "+s.result);
        Debug.Log("APK built: "+Path.GetFullPath(apk));
    }
}
}
