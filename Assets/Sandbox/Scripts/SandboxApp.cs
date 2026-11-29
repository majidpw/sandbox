using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.ARFoundation;
using Unity.XR.CoreUtils;
namespace QuestSandbox {
public sealed class SandboxApp:MonoBehaviour {
    Camera cam;Transform trackingSpace; ARCameraManager arCamera; LocalModels models; TextMesh status;GameObject panel;GameObject demo; bool passthrough=true,ragdoll=true,active=true;int index;string message="Starting XR...";string[] files=System.Array.Empty<string>();float originCheck; float avgFrame=1f/72; int morphIndex; float morphWeight; bool lastMenu; bool characterPage; readonly List<XRInputSubsystem> inputs=new();
    void Start(){
        Application.targetFrameRate=72;Time.fixedDeltaTime=1f/72;QualitySettings.vSyncCount=0;
        var root=new GameObject("XR Origin");var offset=new GameObject("Tracking Space");offset.transform.SetParent(root.transform,false);trackingSpace=offset.transform;
        var eye=new GameObject("Main Camera");eye.tag="MainCamera";eye.transform.SetParent(trackingSpace,false);eye.transform.localPosition=new Vector3(0,1.65f,0);
        cam=eye.AddComponent<Camera>();cam.nearClipPlane=.03f;cam.farClipPlane=40;cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=Color.clear;eye.AddComponent<AudioListener>();
        var origin=root.AddComponent<XROrigin>();origin.Camera=cam;origin.CameraFloorOffsetObject=offset;origin.RequestedTrackingOriginMode=XROrigin.TrackingOriginMode.Floor;
        arCamera=eye.AddComponent<ARCameraManager>();new GameObject("AR Session").AddComponent<ARSession>();
        for(int i=0;i<2;i++){var hand=new GameObject(i==0?"Left contacts":"Right contacts").AddComponent<HandContacts>();hand.left=i==0;hand.trackingSpace=trackingSpace;}
        var light=new GameObject("Key light").AddComponent<Light>();light.type=LightType.Directional;light.intensity=1.15f;light.transform.rotation=Quaternion.Euler(50,-35,0);
        RenderSettings.ambientLight=new Color(.55f,.55f,.55f);
        var floor=new GameObject("Virtual collision floor");floor.transform.position=new Vector3(0,-.06f,0);var box=floor.AddComponent<BoxCollider>();box.size=new Vector3(12,.12f,12);
        models=gameObject.AddComponent<LocalModels>();Refresh();CreatePanel();SpawnDemo();message="Touch a button or pinch near an object. Controller: grip to grab, trigger to select.";
    }
    void Update(){
        if(!cam)return;
        avgFrame=Mathf.Lerp(avgFrame,Time.unscaledDeltaTime,.05f);
        var controller=InputDevices.GetDeviceAtXRNode(XRNode.LeftHand);controller.TryGetFeatureValue(CommonUsages.menuButton,out bool menu);if(menu&&!lastMenu)RecenterPanel();lastMenu=menu;
        var head=InputDevices.GetDeviceAtXRNode(XRNode.CenterEye);
        if(head.TryGetFeatureValue(CommonUsages.devicePosition,out Vector3 p))cam.transform.localPosition=p;
        if(head.TryGetFeatureValue(CommonUsages.deviceRotation,out Quaternion q))cam.transform.localRotation=q;
        if(Time.unscaledTime>originCheck){originCheck=Time.unscaledTime+2;inputs.Clear();SubsystemManager.GetSubsystems(inputs);foreach(var sub in inputs)if(sub.running&&sub.GetTrackingOriginMode()!=TrackingOriginModeFlags.Floor)sub.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor);}
        if(status)status.text=$"{(passthrough?"MR":"Opaque")} | Physics {(ragdoll?(active?"POSE":"RAGDOLL"):"OFF")} | {1f/Mathf.Max(.001f,avgFrame):F0} fps | {files.Length} file(s)\n{(files.Length>0?System.IO.Path.GetFileName(files[index]):"No GLB in Models folder")}\n{message}";
    }
    Vector3 Ahead(float d){var v=cam.transform.forward;v.y=0;if(v.sqrMagnitude<.001f)v=Vector3.forward;return cam.transform.position+v.normalized*d;}
    void Refresh(){try{files=models.List();index=Mathf.Clamp(index,0,Mathf.Max(0,files.Length-1));}catch(System.Exception e){message=e.Message;}}
    void CreatePanel(){
        panel=new GameObject("Control panel");panel.transform.position=new Vector3(0,1.35f,.8f);panel.transform.rotation=Quaternion.identity;
        status=Label(panel.transform,"",new Vector3(0,.27f,-.03f),.026f,TextAnchor.MiddleCenter);status.color=Color.white;
        if(characterPage){
            MakeButton("Face me",-.21f,.08f,()=>Direct(c=>c.Turn(0)));MakeButton("Face away",.21f,.08f,()=>Direct(c=>c.Turn(180)));
            MakeButton("Turn left",-.21f,-.045f,()=>Direct(c=>c.Turn(-90)));MakeButton("Turn right",.21f,-.045f,()=>Direct(c=>c.Turn(90)));
            MakeButton("Follow gaze",-.21f,-.17f,()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.FollowViewer)));MakeButton("Avert gaze",.21f,-.17f,()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.Away)));
            MakeButton("Neutral gaze",-.21f,-.295f,()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.Neutral)));MakeButton("Original pose",.21f,-.295f,()=>Direct(c=>c.Neutral()));
            MakeButton("T calibration",-.21f,-.42f,()=>Direct(c=>c.Calibration()));MakeButton("Main menu",.21f,-.42f,SwitchPage);
            RecenterPanel();return;
        }
        MakeButton("Previous",-.21f,.08f,()=>{if(files.Length>0)index=(index+files.Length-1)%files.Length;});
        MakeButton("Next",.21f,.08f,()=>{if(files.Length>0)index=(index+1)%files.Length;});
        MakeButton("Load GLB",-.21f,-.045f,LoadSelected);MakeButton("Refresh",.21f,-.045f,Refresh);
        MakeButton("Passthrough",-.21f,-.17f,()=>{passthrough=!passthrough;arCamera.enabled=passthrough;cam.backgroundColor=passthrough?Color.clear:new Color(.07f,.1f,.15f,1);});
        MakeButton("Physics mode",.21f,-.17f,()=>{if(!ragdoll){ragdoll=true;active=true;}else if(active)active=false;else ragdoll=false;message="Reload model to apply physics mode.";});
        MakeButton("Remove",-.21f,-.295f,()=>{if(!models.Busy)models.Clear();});MakeButton("Reset demo",.21f,-.295f,SpawnDemo);
        MakeButton("Recenter menu",-.21f,-.42f,RecenterPanel);MakeButton("Reset character",.21f,-.42f,LoadSelected);
        MakeButton("Next morph",-.21f,-.545f,NextMorph);MakeButton("Morph +25%",.21f,-.545f,ChangeMorph);
        MakeButton("Character controls",0,-.67f,SwitchPage);
        RecenterPanel();
    }
    void SwitchPage(){characterPage=!characterPage;if(panel){panel.SetActive(false);Destroy(panel);}CreatePanel();}
    void Direct(System.Func<CharacterDirection,string> action){
        if(models.Busy||!models.Current){message="Load a character first.";return;}
        if(models.Current.GetComponentsInChildren<Rigidbody>().Length>0){message="Select Physics OFF and reload before direction/pose editing.";return;}
        var c=models.Current.GetComponent<CharacterDirection>();if(!c){c=models.Current.AddComponent<CharacterDirection>();c.Setup(cam.transform);}
        message=action(c);
    }
    void NextMorph(){var list=GetMorphs();if(list.Count==0){message="No blend shapes in current model";return;}morphIndex=(morphIndex+1)%list.Count;morphWeight=list[morphIndex].Item1.GetBlendShapeWeight(list[morphIndex].Item2);message=list[morphIndex].Item1.sharedMesh.GetBlendShapeName(list[morphIndex].Item2)+$" {morphWeight:F0}%";}
    List<(SkinnedMeshRenderer,int)> GetMorphs(){var list=new List<(SkinnedMeshRenderer,int)>();if(!models.Current)return list;foreach(var r in models.Current.GetComponentsInChildren<SkinnedMeshRenderer>()){if(!r.sharedMesh)continue;for(int i=0;i<r.sharedMesh.blendShapeCount;i++)list.Add((r,i));}return list;}
    void ChangeMorph(){var list=GetMorphs();if(list.Count==0){message="No blend shapes in current model";return;}morphIndex=Mathf.Clamp(morphIndex,0,list.Count-1);var (r,i)=list[morphIndex];morphWeight=(r.GetBlendShapeWeight(i)+25)%125;r.SetBlendShapeWeight(i,morphWeight);message=r.sharedMesh.GetBlendShapeName(i)+$" {morphWeight:F0}% (visual only)";}
    void RecenterPanel(){if(!panel||!cam)return;var p=Ahead(.8f);p.y=cam.transform.position.y-.22f;panel.transform.position=p;var direction=p-cam.transform.position;direction.y=0;if(direction.sqrMagnitude>.001f)panel.transform.rotation=Quaternion.LookRotation(direction);}
    TextMesh Label(Transform parent,string words,Vector3 position,float size,TextAnchor anchor){var go=new GameObject("Label");go.transform.SetParent(parent,false);go.transform.localPosition=position;var t=go.AddComponent<TextMesh>();t.text=words;t.anchor=anchor;t.alignment=TextAlignment.Center;t.characterSize=size;t.fontSize=48;t.color=Color.white;return t;}
    void MakeButton(string caption,float x,float y,System.Action action){var go=GameObject.CreatePrimitive(PrimitiveType.Cube);go.name=caption;go.transform.SetParent(panel.transform,false);go.transform.localPosition=new Vector3(x,y,0);go.transform.localScale=new Vector3(.37f,.09f,.035f);go.GetComponent<Renderer>().material.color=new Color(.1f,.3f,.42f);go.GetComponent<Collider>().isTrigger=true;go.AddComponent<WorldButton>().action=action;Label(panel.transform,caption,new Vector3(x,y,-.025f),.033f,TextAnchor.MiddleCenter);}
    async void LoadSelected(){if(models.Busy||files.Length==0)return;message="Importing...";morphIndex=0;morphWeight=0;Vector3 p=Ahead(1.5f);p.y=0;var forward=cam.transform.position-p;forward.y=0;message=await models.Load(files[index],p,Quaternion.LookRotation(forward.sqrMagnitude>.001f?forward:Vector3.forward),ragdoll,active);}
    void SpawnDemo(){if(demo){demo.SetActive(false);Destroy(demo);}demo=new GameObject("Physics test objects");var p=Ahead(1.2f);p.y=.85f;
        for(int i=0;i<3;i++){var o=GameObject.CreatePrimitive(i==1?PrimitiveType.Sphere:PrimitiveType.Cube);o.transform.SetParent(demo.transform);o.transform.position=p+new Vector3((i-1)*.22f,i*.09f,0);o.transform.localScale=Vector3.one*.12f;o.GetComponent<Renderer>().material.color=new Color(.3f+i*.2f,.7f-i*.15f,.9f);var r=o.AddComponent<Rigidbody>();r.mass=.25f;r.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;}
        // Fixed virtual table; touch and grab the props without a real furniture assumption.
        var table=GameObject.CreatePrimitive(PrimitiveType.Cube);table.transform.SetParent(demo.transform);table.transform.position=p-Vector3.up*.17f;table.transform.localScale=new Vector3(.8f,.06f,.45f);table.GetComponent<Renderer>().material.color=new Color(.16f,.2f,.23f);
    }
}
}
