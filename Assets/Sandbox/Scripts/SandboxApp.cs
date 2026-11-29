using System.Collections.Generic;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.ARFoundation;
using Unity.XR.CoreUtils;
using TrackedPoseDriver = UnityEngine.InputSystem.XR.TrackedPoseDriver;
using CommonUsages = UnityEngine.XR.CommonUsages; // InputSystem also defines CommonUsages
namespace QuestSandbox {
public sealed class SandboxApp:MonoBehaviour {
    enum Page{Main,Character,Physics}
    Camera cam;Transform trackingSpace; ARCameraManager arCamera; LocalModels models; TextMesh status;GameObject panel;GameObject demo;
    readonly HandContacts[] hands=new HandContacts[2]; LightingRig lighting;
    bool passthrough=true;PhysicsMode mode=PhysicsMode.PoseSprings;int index;string message="Starting XR...";string[] files=System.Array.Empty<string>();
    float originCheck; float avgFrame=1f/72; float worstFrame; float worstReset; int morphIndex; float morphWeight; bool lastMenu; Page page; int poseIndex;
    readonly List<XRInputSubsystem> inputs=new();
    static Font font; // TextMesh created from code has no font/material unless assigned (Unity 6 built-in: LegacyRuntime.ttf)

    void Start(){
        Application.targetFrameRate=SandboxSettings.TargetFrameRate;Time.fixedDeltaTime=1f/SandboxSettings.TargetFrameRate;QualitySettings.vSyncCount=0;
        var root=new GameObject("XR Origin");var offset=new GameObject("Tracking Space");offset.transform.SetParent(root.transform,false);trackingSpace=offset.transform;
        var eye=new GameObject("Main Camera");eye.tag="MainCamera";eye.transform.SetParent(trackingSpace,false);eye.transform.localPosition=new Vector3(0,1.65f,0);
        cam=eye.AddComponent<Camera>();cam.nearClipPlane=.03f;cam.farClipPlane=40;cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=Color.clear;eye.AddComponent<AudioListener>();
        // Head tracking through the Input System (required by Meta OpenXR scene setup).
        var tpd=eye.AddComponent<TrackedPoseDriver>();
        tpd.trackingType=TrackedPoseDriver.TrackingType.RotationAndPosition;tpd.updateType=TrackedPoseDriver.UpdateType.UpdateAndBeforeRender;tpd.ignoreTrackingState=true;
        tpd.positionInput=new InputActionProperty(new InputAction("HMD Position",InputActionType.Value,"<XRHMD>/centerEyePosition",expectedControlType:"Vector3"));
        tpd.rotationInput=new InputActionProperty(new InputAction("HMD Rotation",InputActionType.Value,"<XRHMD>/centerEyeRotation",expectedControlType:"Quaternion"));
        var origin=root.AddComponent<XROrigin>();origin.Camera=cam;origin.CameraFloorOffsetObject=offset;origin.RequestedTrackingOriginMode=XROrigin.TrackingOriginMode.Floor;
        arCamera=eye.AddComponent<ARCameraManager>();new GameObject("AR Session").AddComponent<ARSession>();
        for(int i=0;i<2;i++){var hand=new GameObject(i==0?"Left contacts":"Right contacts").AddComponent<HandContacts>();hand.left=i==0;hand.trackingSpace=trackingSpace;hands[i]=hand;}
        lighting=new GameObject("Character lighting").AddComponent<LightingRig>();lighting.Init(cam.transform);
        var floor=new GameObject("Virtual collision floor");floor.transform.position=new Vector3(0,-.06f,0);var box=floor.AddComponent<BoxCollider>();box.size=new Vector3(12,.12f,12);
        models=gameObject.AddComponent<LocalModels>();Refresh();CreatePanel();SpawnDemo();message="Touch a button or pinch near an object. Controller: grip to grab, trigger to select.";
    }

    void Update(){
        if(!cam)return;
        avgFrame=Mathf.Lerp(avgFrame,Time.unscaledDeltaTime,.05f);
        worstFrame=Mathf.Max(worstFrame,Time.unscaledDeltaTime);if(Time.unscaledTime>worstReset){worstReset=Time.unscaledTime+5;worstFrame=Time.unscaledDeltaTime;}
        var controller=InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);controller.TryGetFeatureValue(CommonUsages.menuButton,out bool menu);if(menu&&!lastMenu)RecenterPanel();lastMenu=menu;
        if(Time.unscaledTime>originCheck){originCheck=Time.unscaledTime+2;inputs.Clear();SubsystemManager.GetSubsystems(inputs);foreach(var sub in inputs)if(sub.running&&sub.GetTrackingOriginMode()!=TrackingOriginModeFlags.Floor)sub.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor);}
        if(status){
            string handState=$"L:{HandState(hands[0])} R:{HandState(hands[1])}";
            string physics=mode switch{PhysicsMode.Static=>"OFF",PhysicsMode.PoseSprings=>"POSE",PhysicsMode.ActiveRagdoll=>"ACTIVE",_=>"RAGDOLL"};
            status.text=$"{(passthrough?"MR":"Opaque")} | Physics {physics} | Muscle {SandboxSettings.MuscleStrength*100:F0}% | {1f/Mathf.Max(.001f,avgFrame):F0} fps (min {1f/Mathf.Max(.001f,worstFrame):F0}) | {handState}\n{(files.Length>0?System.IO.Path.GetFileName(files[index]):"No GLB in Models folder")}\n{message}";
        }
    }
    static string HandState(HandContacts h)=>!h?"-":h.Tracked?"hand":h.ControllerActive?"ctrl":"-";

    Vector3 Ahead(float d){var v=cam.transform.forward;v.y=0;if(v.sqrMagnitude<.001f)v=Vector3.forward;return cam.transform.position+v.normalized*d;}
    void Refresh(){try{files=models.List();index=Mathf.Clamp(index,0,Mathf.Max(0,files.Length-1));}catch(System.Exception e){message=e.Message;}}

    void CreatePanel(){
        panel=new GameObject("Control panel");panel.transform.position=new Vector3(0,1.35f,.8f);panel.transform.rotation=Quaternion.identity;
        status=Label(panel.transform,"",new Vector3(0,.27f,-.03f),.024f,TextAnchor.MiddleCenter);status.color=Color.white;
        switch(page){
        case Page.Character:
            MakeButton("Face me",-.21f,.08f,()=>Direct(c=>c.Turn(0)));MakeButton("Face away",.21f,.08f,()=>Direct(c=>c.Turn(180)));
            MakeButton("Turn left",-.21f,-.045f,()=>Direct(c=>c.Turn(-90)));MakeButton("Turn right",.21f,-.045f,()=>Direct(c=>c.Turn(90)));
            MakeButton("Follow gaze",-.21f,-.17f,()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.FollowViewer)));MakeButton("Avert gaze",.21f,-.17f,()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.Away)));
            MakeButton("Neutral gaze",-.21f,-.295f,()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.Neutral)));MakeButton("Original pose",.21f,-.295f,()=>Direct(c=>c.Neutral()));
            MakeButton("T calibration",-.21f,-.42f,()=>Direct(c=>c.Calibration()));MakeButton("Next pose",.21f,-.42f,NextPose);
            MakeButton("Reach prop",-.21f,-.545f,()=>Direct(c=>c.SetReach(CharacterDirection.ReachMode.NearestProp)));MakeButton("Reach my hand",.21f,-.545f,()=>Direct(c=>c.SetReach(CharacterDirection.ReachMode.ViewerHand)));
            MakeButton("Stop reach",-.21f,-.67f,()=>Direct(c=>c.SetReach(CharacterDirection.ReachMode.None)));MakeButton("Main menu",.21f,-.67f,()=>SwitchPage(Page.Main));
            break;
        case Page.Physics:
            MakeButton("Physics mode",-.21f,.08f,CycleMode);MakeButton("Reload model",.21f,.08f,LoadSelected);
            MakeButton("Muscle -",-.21f,-.045f,()=>Muscle(-.1f));MakeButton("Muscle +",.21f,-.045f,()=>Muscle(.1f));
            MakeButton("Recover / get up",-.21f,-.17f,Recover);MakeButton("Auto recover",.21f,-.17f,()=>{SandboxSettings.AutoRecover=!SandboxSettings.AutoRecover;message="Auto recover "+(SandboxSettings.AutoRecover?"ON":"OFF");});
            MakeButton("Hair/cloth motion",-.21f,-.295f,()=>{SandboxSettings.SecondaryMotion=!SandboxSettings.SecondaryMotion;message=$"Secondary motion {(SandboxSettings.SecondaryMotion?"ON":"OFF")} ({models.SecondaryJoints} joints in current model)";});
            MakeButton("Hand proxies",.21f,-.295f,()=>{SandboxSettings.ShowHandProxies=!SandboxSettings.ShowHandProxies;message="Hand proxy spheres "+(SandboxSettings.ShowHandProxies?"visible":"hidden")+" (collision unchanged)";});
            MakeButton("Next pose",-.21f,-.42f,NextPose);MakeButton("Rest pose",.21f,-.42f,()=>Direct(c=>c.Neutral()));
            MakeButton("Lighting preset",-.21f,-.545f,()=>message=lighting.NextPreset());MakeButton("Shadows",.21f,-.545f,()=>message=lighting.ToggleShadows());
            MakeButton("Light -",-.21f,-.67f,()=>message=lighting.Brighter(-.15f));MakeButton("Light +",.21f,-.67f,()=>message=lighting.Brighter(.15f));
            MakeButton("Light follows me",-.21f,-.795f,()=>message=lighting.ToggleFollow());MakeButton("Main menu",.21f,-.795f,()=>SwitchPage(Page.Main));
            break;
        default:
            MakeButton("Previous",-.21f,.08f,()=>{if(files.Length>0)index=(index+files.Length-1)%files.Length;});
            MakeButton("Next",.21f,.08f,()=>{if(files.Length>0)index=(index+1)%files.Length;});
            MakeButton("Load GLB",-.21f,-.045f,LoadSelected);MakeButton("Refresh",.21f,-.045f,Refresh);
            MakeButton("Passthrough",-.21f,-.17f,()=>{passthrough=!passthrough;arCamera.enabled=passthrough;cam.backgroundColor=passthrough?Color.clear:new Color(.07f,.1f,.15f,1);});
            MakeButton("Physics mode",.21f,-.17f,CycleMode);
            MakeButton("Remove",-.21f,-.295f,()=>{if(!models.Busy)models.Clear();});MakeButton("Reset demo",.21f,-.295f,SpawnDemo);
            MakeButton("Recenter menu",-.21f,-.42f,RecenterPanel);MakeButton("Reset character",.21f,-.42f,LoadSelected);
            MakeButton("Next morph",-.21f,-.545f,NextMorph);MakeButton("Morph +25%",.21f,-.545f,ChangeMorph);
            MakeButton("Character controls",-.21f,-.67f,()=>SwitchPage(Page.Character));MakeButton("Physics & pose",.21f,-.67f,()=>SwitchPage(Page.Physics));
            break;
        }
        RecenterPanel();
    }

    void SwitchPage(Page next){page=next;if(panel){panel.SetActive(false);Destroy(panel);}CreatePanel();}
    void CycleMode(){mode=mode switch{PhysicsMode.Static=>PhysicsMode.PoseSprings,PhysicsMode.PoseSprings=>PhysicsMode.ActiveRagdoll,PhysicsMode.ActiveRagdoll=>PhysicsMode.PassiveRagdoll,_=>PhysicsMode.Static};message="Reload model to apply physics mode "+mode+".";}
    void Muscle(float delta){SandboxSettings.MuscleStrength=Mathf.Round((SandboxSettings.MuscleStrength+delta)*10)/10f;message=$"Muscle strength {SandboxSettings.MuscleStrength*100:F0}% (pose springs / active ragdoll).";}
    void Recover(){if(!models.Current){message="Load a character first.";return;}var r=models.Current.GetComponent<RagdollController>();if(!r){message="Static model: nothing to recover.";return;}r.Recover();message="Recovering to rest pose.";}
    void NextPose(){poseIndex=(poseIndex+1)%PoseLibrary.Names.Length;var name=PoseLibrary.Names[poseIndex];Direct(c=>c.ApplyPose(name));}

    // Orientation/IK are static-only inside CharacterDirection; pose and gaze use joint drives on driven rigs.
    void Direct(System.Func<CharacterDirection,string> action){
        if(models.Busy||!models.Current){message="Load a character first.";return;}
        var c=models.Current.GetComponent<CharacterDirection>();
        if(!c){c=models.Current.AddComponent<CharacterDirection>();c.Setup(cam.transform,()=>hands[1]?hands[1].PalmPosition:null);}
        message=action(c);
    }

    void NextMorph(){var list=GetMorphs();if(list.Count==0){message="No blend shapes in current model";return;}morphIndex=(morphIndex+1)%list.Count;morphWeight=list[morphIndex].Item1.GetBlendShapeWeight(list[morphIndex].Item2);message=list[morphIndex].Item1.sharedMesh.GetBlendShapeName(list[morphIndex].Item2)+$" {morphWeight:F0}%";}
    List<(SkinnedMeshRenderer,int)> GetMorphs(){var list=new List<(SkinnedMeshRenderer,int)>();if(!models.Current)return list;foreach(var r in models.Current.GetComponentsInChildren<SkinnedMeshRenderer>()){if(!r.sharedMesh)continue;for(int i=0;i<r.sharedMesh.blendShapeCount;i++)list.Add((r,i));}return list;}
    void ChangeMorph(){var list=GetMorphs();if(list.Count==0){message="No blend shapes in current model";return;}morphIndex=Mathf.Clamp(morphIndex,0,list.Count-1);var (r,i)=list[morphIndex];morphWeight=(r.GetBlendShapeWeight(i)+25)%125;r.SetBlendShapeWeight(i,morphWeight);message=r.sharedMesh.GetBlendShapeName(i)+$" {morphWeight:F0}% (visual only)";}
    void RecenterPanel(){if(!panel||!cam)return;var p=Ahead(.8f);p.y=cam.transform.position.y-.22f;panel.transform.position=p;var direction=p-cam.transform.position;direction.y=0;if(direction.sqrMagnitude>.001f)panel.transform.rotation=Quaternion.LookRotation(direction);}
    TextMesh Label(Transform parent,string words,Vector3 position,float size,TextAnchor anchor){var go=new GameObject("Label");go.transform.SetParent(parent,false);go.transform.localPosition=position;var t=go.AddComponent<TextMesh>();if(!font)font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");if(font){t.font=font;go.GetComponent<MeshRenderer>().sharedMaterial=font.material;}t.text=words;t.anchor=anchor;t.alignment=TextAlignment.Center;t.characterSize=size;t.fontSize=48;t.color=Color.white;return t;}
    void MakeButton(string caption,float x,float y,System.Action action){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=caption;go.transform.SetParent(panel.transform,false);go.transform.localPosition=new Vector3(x,y,0);go.transform.localScale=new Vector3(.37f,.09f,.035f);go.GetComponent<Renderer>().material.color=new Color(.1f,.3f,.42f);go.GetComponent<Collider>().isTrigger=true;go.AddComponent<WorldButton>().action=action;Label(panel.transform,caption,new Vector3(x,y,-.025f),.03f,TextAnchor.MiddleCenter);}
    async void LoadSelected(){if(models.Busy||files.Length==0)return;message="Importing...";morphIndex=0;morphWeight=0;Vector3 p=Ahead(1.5f);p.y=0;var forward=cam.transform.position-p;forward.y=0;message=await models.Load(files[index],p,Quaternion.LookRotation(forward.sqrMagnitude>.001f?forward:Vector3.forward),mode);}
    void SpawnDemo(){if(demo){demo.SetActive(false);Destroy(demo);}demo=new GameObject("Physics test objects");var p=Ahead(1.2f);p.y=.85f;
        for(int i=0;i<3;i++){var o=GameObject.CreatePrimitive(i==1?PrimitiveType.Sphere:PrimitiveType.Cube);o.transform.SetParent(demo.transform);o.transform.position=p+new Vector3((i-1)*.22f,i*.09f,0);o.transform.localScale=Vector3.one*.12f;o.GetComponent<Renderer>().material.color=new Color(.3f+i*.2f,.7f-i*.15f,.9f);var r=o.AddComponent<Rigidbody>();r.mass=.25f;r.maxDepenetrationVelocity=2f;r.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;}
        // Fixed virtual table; touch and grab the props without a real furniture assumption.
        var table=GameObject.CreatePrimitive(PrimitiveType.Cube);table.transform.SetParent(demo.transform);table.transform.position=p-Vector3.up*.17f;table.transform.localScale=new Vector3(.8f,.06f,.45f);table.GetComponent<Renderer>().material.color=new Color(.16f,.2f,.23f);
    }
}
}
