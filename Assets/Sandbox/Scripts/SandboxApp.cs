using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using UnityEngine.XR.ARFoundation;
using Unity.XR.CoreUtils;
using TrackedPoseDriver = UnityEngine.InputSystem.XR.TrackedPoseDriver;
using CommonUsages = UnityEngine.XR.CommonUsages; // InputSystem also defines CommonUsages
namespace QuestSandbox {
public sealed class SandboxApp:MonoBehaviour {
    enum Page{Main,Character,Physics,Appearance,Props,Room}
    Camera cam;Transform trackingSpace; ARCameraManager arCamera; LocalModels models; TextMesh status;GameObject panel;GameObject demo;
    readonly HandContacts[] hands=new HandContacts[2]; LightingRig lighting; RoomCalibration room; PerformanceGovernor perf; Transform propsRoot; MoveHandle moveHandle;
    bool passthrough=true;PhysicsMode mode=PhysicsMode.PoseSprings;int index;string message="Starting XR...";string[] files=System.Array.Empty<string>();
    float originCheck; float avgFrame=1f/72; float worstFrame; float worstReset; bool lastMenu; Page page; int poseIndex; string poseName="Rest";
    int outfitIndex, hairIndex, accessoryIndex, flashlightIndex, sceneSlot=1;
    readonly List<XRInputSubsystem> inputs=new();
    static Font font; // TextMesh created from code has no font/material unless assigned (Unity 6 built-in: LegacyRuntime.ttf)

    void Start(){
        Application.targetFrameRate=SandboxSettings.TargetFrameRate;Time.fixedDeltaTime=1f/SandboxSettings.TargetFrameRate;QualitySettings.vSyncCount=0;
        // 4x MSAA (edges) and forced anisotropic filtering (textures at an angle): the largest visual gains in VR.
        QualitySettings.antiAliasing=4;QualitySettings.anisotropicFiltering=AnisotropicFiltering.ForceEnable;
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
        perf=gameObject.AddComponent<PerformanceGovernor>();
        var floor=new GameObject("Virtual collision floor");floor.transform.position=new Vector3(0,-.06f,0);var box=floor.AddComponent<BoxCollider>();box.size=new Vector3(12,.12f,12);
        room=gameObject.AddComponent<RoomCalibration>();room.Init(root,floor.transform,LowestHandPoint,OnFloorChanged);
        propsRoot=new GameObject("Props").transform;
        models=gameObject.AddComponent<LocalModels>();
        gameObject.AddComponent<SkinTouch>().Character=()=>models?models.Current:null;Refresh();CreatePanel();SpawnDemo();message="Touch a button or pinch near an object. Controller: grip to grab, trigger to select.";
    }

    void Update(){
        if(!cam)return;
        avgFrame=Mathf.Lerp(avgFrame,Time.unscaledDeltaTime,.05f);
        worstFrame=Mathf.Max(worstFrame,Time.unscaledDeltaTime);if(Time.unscaledTime>worstReset){worstReset=Time.unscaledTime+5;worstFrame=Time.unscaledDeltaTime;}
        bool menu=XRInput.Menu(true);if(menu&&!lastMenu)ToggleMenu();lastMenu=menu;
        UpdateMenuBubble();
        MoveWithSticks();
        if(Time.unscaledTime>originCheck){originCheck=Time.unscaledTime+2;inputs.Clear();SubsystemManager.GetSubsystems(inputs);foreach(var sub in inputs)if(sub.running&&sub.GetTrackingOriginMode()!=TrackingOriginModeFlags.Floor)sub.TrySetTrackingOriginMode(TrackingOriginModeFlags.Floor);}
        if(Time.unscaledTime>nextScan){nextScan=Time.unscaledTime+3;if(!models.Busy)Refresh();}
        if(status){
            string handState=$"L:{HandState(hands[0])} R:{HandState(hands[1])}";
            string physics=mode switch{PhysicsMode.Static=>"OFF",PhysicsMode.PoseSprings=>"POSE",PhysicsMode.ActiveRagdoll=>"ACTIVE",_=>"RAGDOLL"};
            status.text=Visuals.Wrap($"{(passthrough?"MR":"Opaque")} | Physics {physics} | {1f/Mathf.Max(.001f,avgFrame):F0} fps (min {1f/Mathf.Max(.001f,worstFrame):F0}) | {perf.Status()} | {handState}\n{(files.Length>0?$"{Path.GetFileName(files[index])} ({index+1}/{files.Length})":"No GLB in "+models.Folder)}{(libraryError!=null?"\n"+libraryError:"")} | page: {page}\n{(room.Touching?"Touch the floor…":message)}\n{Diagnostics()}",64);
        }
    }
    // Controller sticks: left = move forward/back (and sideways) relative to where you look,
    // right = up/down (and rotate). Static characters move directly; pose/active physics characters
    // move their anchor (never teleported); passive ragdolls are not moved.
    const float MoveSpeed=.8f, LiftSpeed=.5f, TurnSpeed=70f, Deadzone=.2f;
    void MoveWithSticks(){
        if(!models||!models.Current||models.Busy)return;
        Vector2 ls=XRInput.Stick(true),rs=XRInput.Stick(false);
        if(ls.magnitude<Deadzone)ls=Vector2.zero;if(rs.magnitude<Deadzone)rs=Vector2.zero;
        if(ls==Vector2.zero&&rs==Vector2.zero)return;
        var fwd=cam.transform.forward;fwd.y=0;fwd=fwd.sqrMagnitude>1e-4f?fwd.normalized:Vector3.forward;var right=Vector3.Cross(Vector3.up,fwd);
        float dt=Time.deltaTime;
        var delta=(fwd*ls.y+right*ls.x)*MoveSpeed*dt+Vector3.up*rs.y*LiftSpeed*dt;
        float yaw=rs.x*TurnSpeed*dt;
        var t=models.Current.transform;var rag=models.Current.GetComponent<RagdollController>();
        if(rag){if(!rag.MoveAnchor(delta,yaw))message="Passive ragdoll: switch to Pose or Active mode to move it with the sticks.";return;}
        if(models.Current.GetComponentInChildren<Rigidbody>())return;
        t.position+=delta;if(yaw!=0)t.RotateAround(t.position,Vector3.up,yaw);
    }
    static string HandState(HandContacts h)=>!h?"-":h.Tracked?"hand":h.ControllerActive?"ctrl":"-";
    // In-headset diagnostics: the last error/exception (any script) is shown on the status line, since
    // a failing Start/Update otherwise just leaves a static menu with no visible cause.
    static string lastError;static int errorCount;
    void OnEnable(){Application.logMessageReceived+=OnLog;}
    void OnDisable(){Application.logMessageReceived-=OnLog;}
    static void OnLog(string text,string stack,LogType type){
        if(type!=LogType.Error&&type!=LogType.Exception&&type!=LogType.Assert)return;
        errorCount++;var first=string.IsNullOrEmpty(stack)?"":stack.Split('\n')[0];
        lastError=(text.Length>140?text.Substring(0,140):text)+(first.Length>0?" @ "+(first.Length>90?first.Substring(0,90):first):"");
    }
    static string Diagnostics(){
        string dev=$"devices L:{XRInput.Describe(true)} R:{XRInput.Describe(false)}";
        return errorCount==0?dev:$"{dev}\nERRORS {errorCount}: {lastError}";
    }
    Vector3? LowestHandPoint(){Vector3? best=null;foreach(var h in hands){var p=h?h.LowestPoint():null;if(p.HasValue&&(!best.HasValue||p.Value.y<best.Value.y))best=p;}return best;}
    void OnFloorChanged(float y){
        // Static characters are re-grounded immediately; physics characters need a reload (never teleported).
        if(models&&models.Current&&!models.Current.GetComponentInChildren<Rigidbody>()){
            var rs=models.Current.GetComponentsInChildren<Renderer>();if(rs.Length==0)return;
            Bounds b=rs[0].bounds;foreach(var r in rs)b.Encapsulate(r.bounds);
            models.Current.transform.position+=new Vector3(0,y-b.min.y,0);
        }
    }

    Vector3 Ahead(float d){var v=cam.transform.forward;v.y=0;if(v.sqrMagnitude<.001f)v=Vector3.forward;return cam.transform.position+v.normalized*d;}
    // Rescans the library and keeps the current selection by file name, so GLBs pushed while the app
    // is running show up without a restart. Library errors stay visible on the status line.
    void Refresh(){
        string selected=files!=null&&files.Length>0?Path.GetFileName(files[Mathf.Clamp(index,0,files.Length-1)]):null;
        try{files=models.List();}catch(System.Exception e){files=new string[0];libraryError=e.Message;return;}
        libraryError=models.LastError;
        int i=selected==null?-1:System.Array.FindIndex(files,f=>Path.GetFileName(f)==selected);
        index=i>=0?i:Mathf.Clamp(index,0,Mathf.Max(0,files.Length-1));
    }
    string libraryError;float nextScan;

    void CreatePanel(){
        panel=new GameObject("Control panel");panel.transform.position=new Vector3(0,1.35f,.8f);panel.transform.rotation=Quaternion.identity;
        status=Label(panel.transform,"",new Vector3(0,.25f,-.03f),.005f,TextAnchor.MiddleCenter);status.color=Color.white;var sf=status.gameObject.AddComponent<LabelFit>();sf.maxWidth=.8f;sf.maxHeight=.2f;
        var back=Visuals.Primitive(PrimitiveType.Cube);back.name="Status background";Destroy(back.GetComponent<Collider>());back.transform.SetParent(panel.transform,false);back.transform.localPosition=new Vector3(0,.25f,.005f);back.transform.localScale=new Vector3(.82f,.21f,.01f);Visuals.Paint(back,new Color(.05f,.07f,.09f),false);
        MakeButton("Hide menu",.31f,.39f,ToggleMenu,.2f,.055f);
        switch(page){
        case Page.Character:
            MakeButton("Face me",-.21f,.08f,()=>Direct(c=>c.Turn(0)));MakeButton("Face away",.21f,.08f,()=>Direct(c=>c.Turn(180)));
            MakeButton("Turn left",-.21f,-.045f,()=>Direct(c=>c.Turn(-90)));MakeButton("Turn right",.21f,-.045f,()=>Direct(c=>c.Turn(90)));
            MakeButton("Follow gaze",-.21f,-.17f,()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.FollowViewer)));MakeButton("Avert gaze",.21f,-.17f,()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.Away)));
            MakeButton("Neutral gaze",-.21f,-.295f,()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.Neutral)));MakeButton("Original pose",.21f,-.295f,()=>{poseName="Rest";Direct(c=>c.Neutral());});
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
            MakeButton("Next pose",-.21f,-.42f,NextPose);MakeButton("Rest pose",.21f,-.42f,()=>{poseName="Rest";Direct(c=>c.Neutral());});
            MakeButton("Lighting preset",-.21f,-.545f,()=>message=lighting.NextPreset());MakeButton("Shadows",.21f,-.545f,()=>message=lighting.ToggleShadows());
            MakeButton("Light -",-.21f,-.67f,()=>message=lighting.Brighter(-.15f));MakeButton("Light +",.21f,-.67f,()=>message=lighting.Brighter(.15f));
            MakeButton("Light follows me",-.21f,-.795f,()=>message=lighting.ToggleFollow());
            MakeButton("Realistic skin",.21f,-.795f,()=>{SandboxSettings.RealisticSkin=!SandboxSettings.RealisticSkin;message="Realistic skin shading "+(SandboxSettings.RealisticSkin?"ON":"OFF")+" (applies on the next load).";});
            MakeButton("Soft skin touch",-.21f,-.92f,()=>{SandboxSettings.SoftTouch=!SandboxSettings.SoftTouch;message="Soft skin under your fingers "+(SandboxSettings.SoftTouch?"ON":"OFF")+(SandboxSettings.RealisticSkin?"":" (needs Realistic skin ON)");});
            MakeButton("Main menu",.21f,-.92f,()=>SwitchPage(Page.Main));
            break;
        case Page.Appearance:
            MakeButton("Outfits…",-.21f,.08f,()=>OpenAttachmentGallery("outfit"));MakeButton("Hair…",.21f,.08f,()=>OpenAttachmentGallery("hair"));
            MakeButton("Next accessory",-.21f,-.045f,()=>Custom(c=>{accessoryIndex++;var a=c.Accessories();return a.Count==0?"No accessory layers on this outfit.":$"Accessory: {a[accessoryIndex%a.Count].gameObject.name.Split(':').Last()}";}));
            MakeButton("Show/hide accessory",.21f,-.045f,()=>Custom(c=>c.ToggleAccessory(accessoryIndex)));
            MakeButton("Skin tone",-.21f,-.17f,()=>Custom(c=>c.NextSkinTone()));MakeButton("Hair colour",.21f,-.17f,()=>Custom(c=>c.NextHairColor()));
            MakeButton("Older",-.21f,-.295f,()=>Custom(c=>c.Age(.2f)));MakeButton("Less aged",.21f,-.295f,()=>Custom(c=>c.Age(-.2f)));
            MakeButton("Height -",-.21f,-.42f,()=>Height(-.025f));MakeButton("Height +",.21f,-.42f,()=>Height(.025f));
            MakeButton("Prev morph",-.21f,-.545f,()=>Custom(c=>c.SelectMorph(-1)));MakeButton("Next morph",.21f,-.545f,()=>Custom(c=>c.SelectMorph(1)));
            MakeButton("Morph -10%",-.21f,-.67f,()=>Custom(c=>c.ChangeMorph(-10)));MakeButton("Morph +10%",.21f,-.67f,()=>Custom(c=>c.ChangeMorph(10)));
            MakeButton("Next overlay",-.21f,-.795f,()=>Custom(c=>c.NextOverlay()));MakeButton("Overlay on/off",.21f,-.795f,()=>Custom(c=>c.ToggleOverlay()));
            MakeButton("Main menu",0,-.92f,()=>SwitchPage(Page.Main));
            break;
        case Page.Props:
            MakeButton("Flashlight",-.21f,.08f,()=>Spawn("Flashlight"));MakeButton("Stick",.21f,.08f,()=>Spawn("Stick"));
            MakeButton("Prop gun",-.21f,-.045f,()=>Spawn("Prop gun"));MakeButton("Rope",.21f,-.045f,()=>Spawn("Rope"));
            MakeButton("Ball",-.21f,-.17f,()=>Spawn("Ball"));MakeButton("Clear props",.21f,-.17f,()=>{foreach(Transform t in propsRoot)Destroy(t.gameObject);message="Props cleared.";});
            MakeButton("Props stay/fall",-.21f,-.295f,()=>{SandboxSettings.PropsStay=!SandboxSettings.PropsStay;message=SandboxSettings.PropsStay?"Released props stay where you leave them.":"Released props fall and can be thrown.";});
            MakeButton("Select flashlight",.21f,-.295f,()=>Flash(h=>{flashlightIndex++;return h.Describe(flashlightIndex%HandLight.Active.Count);},false));
            MakeButton("Flashlight on/off",-.21f,-.42f,()=>Flash(h=>{h.Toggle();return h.Describe(HandLight.Active.IndexOf(h));}));
            MakeButton("Flashlight colour",.21f,-.42f,()=>Flash(h=>{h.NextColor();return h.Describe(HandLight.Active.IndexOf(h));}));
            MakeButton("Flashlight -",-.21f,-.545f,()=>Flash(h=>{h.Brightness(-.4f);return h.Describe(HandLight.Active.IndexOf(h));}));
            MakeButton("Flashlight +",.21f,-.545f,()=>Flash(h=>{h.Brightness(.4f);return h.Describe(HandLight.Active.IndexOf(h));}));
            MakeButton("Beam narrower",-.21f,-.67f,()=>Flash(h=>{h.Widen(-8);return h.Describe(HandLight.Active.IndexOf(h));}));
            MakeButton("Beam wider",.21f,-.67f,()=>Flash(h=>{h.Widen(8);return h.Describe(HandLight.Active.IndexOf(h));}));
            MakeButton("Main menu",0,-.795f,()=>SwitchPage(Page.Main));
            break;
        case Page.Room:
            MakeButton("Auto calibrate room",-.21f,.08f,()=>{message=room.Calibrate();});MakeButton("Touch floor",.21f,.08f,()=>{message=room.StartTouchFloor();});
            MakeButton("Save scene",-.21f,-.045f,SaveScene);MakeButton("Load scene",.21f,-.045f,LoadScene);
            MakeButton("Scene slot",-.21f,-.17f,()=>{sceneSlot=sceneSlot%3+1;message=$"Scene slot {sceneSlot}{(File.Exists(SceneStore.PathFor(sceneSlot))?" (saved)":" (empty)")}";});
            MakeButton("Photo",.21f,-.17f,Photo);
            MakeButton("Foveation",-.21f,-.295f,()=>{SandboxSettings.Foveation=SandboxSettings.Foveation>=.99f?0f:SandboxSettings.Foveation+.25f;message="Fixed foveated rendering "+(SandboxSettings.Foveation*100).ToString("F0")+"%";});
            MakeButton("Auto resolution",.21f,-.295f,()=>{SandboxSettings.AutoResolution=!SandboxSettings.AutoResolution;message="Dynamic resolution "+(SandboxSettings.AutoResolution?"ON":"OFF");});
            MakeButton("Idle life",-.21f,-.42f,()=>{SandboxSettings.IdleLife=!SandboxSettings.IdleLife;message="Blinking/breathing/eye movement "+(SandboxSettings.IdleLife?"ON":"OFF");});
            MakeButton("Room status",.21f,-.42f,()=>{message=room.Status();});
            MakeButton("Main menu",0,-.545f,()=>SwitchPage(Page.Main));
            break;
        default:
            MakeButton("Previous",-.21f,.08f,()=>{if(files.Length>0)index=(index+files.Length-1)%files.Length;});
            MakeButton("Next",.21f,.08f,()=>{if(files.Length>0)index=(index+1)%files.Length;});
            MakeButton("Load GLB",-.21f,-.045f,LoadSelected);MakeButton("Choose model…",.21f,-.045f,OpenModelGallery);
            MakeButton("Passthrough",-.21f,-.17f,()=>{passthrough=!passthrough;arCamera.enabled=passthrough;cam.backgroundColor=passthrough?Color.clear:new Color(.07f,.1f,.15f,1);});
            MakeButton("Physics mode",.21f,-.17f,CycleMode);
            MakeButton("Remove",-.21f,-.295f,()=>{if(!models.Busy)models.Clear();});MakeButton("Reset demo",.21f,-.295f,SpawnDemo);
            MakeButton("Recenter menu",-.21f,-.42f,RecenterPanel);MakeButton("Reset character",.21f,-.42f,LoadSelected);
            MakeButton("Appearance",-.21f,-.545f,()=>SwitchPage(Page.Appearance));MakeButton("Props & lights",.21f,-.545f,()=>SwitchPage(Page.Props));
            MakeButton("Character controls",-.21f,-.67f,()=>SwitchPage(Page.Character));MakeButton("Physics & lighting",.21f,-.67f,()=>SwitchPage(Page.Physics));
            MakeButton("Room & scene",0,-.795f,()=>SwitchPage(Page.Room));
            break;
        }
        RecenterPanel();
    }

    // ---- menu visibility: left menu button, the "Hide menu" button, or the floating "Menu" bubble
    //      that follows the left hand/controller while the panel is hidden.
    bool menuHidden; GameObject menuBubble;
    void ToggleMenu(){
        menuHidden=!menuHidden;
        if(panel)panel.SetActive(!menuHidden);
        if(menuHidden){if(Gallery.Current)Destroy(Gallery.Current.gameObject);}else RecenterPanel();
        if(!menuBubble){
            menuBubble=Visuals.Primitive(PrimitiveType.Sphere);menuBubble.name="Menu bubble";menuBubble.transform.localScale=Vector3.one*.045f;
            Visuals.Paint(menuBubble,new Color(.25f,.65f,.85f),false);menuBubble.GetComponent<Collider>().isTrigger=true;menuBubble.AddComponent<WorldButton>().action=()=>{if(menuHidden)ToggleMenu();};
            var t=Label(menuBubble.transform,"Menu",new Vector3(0,.9f,0),.06f,TextAnchor.MiddleCenter);t.characterSize=.08f;
        }
        menuBubble.SetActive(menuHidden);
    }
    void UpdateMenuBubble(){
        if(!menuBubble||!menuHidden)return;
        var palm=hands[0]?hands[0].PalmPosition:null;
        var target=palm.HasValue?palm.Value+Vector3.up*.09f:cam.transform.position+cam.transform.forward*.45f-cam.transform.up*.25f;
        menuBubble.transform.position=Vector3.Lerp(menuBubble.transform.position,target,1-Mathf.Exp(-12f*Time.deltaTime));
        var look=menuBubble.transform.position-cam.transform.position;if(look.sqrMagnitude>1e-4f)menuBubble.transform.rotation=Quaternion.LookRotation(look);
    }

    // ---- galleries with previews
    void OpenModelGallery(){
        Refresh();
        var items=files.Select(f=>new Gallery.Item{Label=Path.GetFileNameWithoutExtension(f),File=f}).ToList();
        Gallery.Open("Choose a character",items,i=>{index=i;LoadSelected();},panel.transform,true);
    }
    void OpenAttachmentGallery(string kind){
        if(models.Busy||!models.Current){message="Load a character first.";return;}
        var list=models.ListIn(kind=="hair"?models.HairFolder:models.OutfitFolder);
        var items=new List<Gallery.Item>{new Gallery.Item{Label="Built-in "+kind}};
        items.AddRange(list.Select(f=>new Gallery.Item{Label=Path.GetFileNameWithoutExtension(f),File=f}));
        if(list.Length==0)message=$"No {kind} GLBs yet: send them with ModelTransfer ({(kind=="hair"?"Send hair…":"Send outfit…")}).";
        Gallery.Open(kind=="hair"?"Hair":"Outfits",items,i=>SelectAttachment(kind,i),panel.transform,false);
    }

    void SwitchPage(Page next){if(Gallery.Current)Destroy(Gallery.Current.gameObject);page=next;if(panel){panel.SetActive(false);Destroy(panel);}CreatePanel();}
    void CycleMode(){mode=mode switch{PhysicsMode.Static=>PhysicsMode.PoseSprings,PhysicsMode.PoseSprings=>PhysicsMode.ActiveRagdoll,PhysicsMode.ActiveRagdoll=>PhysicsMode.PassiveRagdoll,_=>PhysicsMode.Static};message="Reload model to apply physics mode "+mode+".";}
    void Muscle(float delta){SandboxSettings.MuscleStrength=Mathf.Round((SandboxSettings.MuscleStrength+delta)*10)/10f;message=$"Muscle strength {SandboxSettings.MuscleStrength*100:F0}% (pose springs / active ragdoll).";}
    void Recover(){if(!models.Current){message="Load a character first.";return;}var r=models.Current.GetComponent<RagdollController>();if(!r){message="Static model: nothing to recover.";return;}r.Recover();message="Recovering to rest pose.";}
    void NextPose(){poseIndex=(poseIndex+1)%PoseLibrary.Names.Length;poseName=PoseLibrary.Names[poseIndex];var name=poseName;Direct(c=>c.ApplyPose(name));}

    // Orientation/IK are static-only inside CharacterDirection; pose and gaze use joint drives on driven rigs.
    void Direct(System.Func<CharacterDirection,string> action){
        if(models.Busy||!models.Current){message="Load a character first.";return;}
        var c=models.Current.GetComponent<CharacterDirection>();
        if(!c){c=models.Current.AddComponent<CharacterDirection>();c.Setup(cam.transform,()=>hands[1]?hands[1].PalmPosition:null);}
        message=action(c);
    }
    void Custom(System.Func<CharacterCustomizer,string> action){
        if(models.Busy||!models.Current){message="Load a character first.";return;}
        var c=models.Current.GetComponent<CharacterCustomizer>();if(!c){message="Customization unavailable for this model.";return;}
        message=action(c);
    }

    // Outfit / hair: index 0 = the character's built-in set, then files in Models/Outfits or Models/Hair.
    void CycleAttachment(string kind,int step){
        if(models.Busy||!models.Current){message="Load a character first.";return;}
        var list=models.ListIn(kind=="hair"?models.HairFolder:models.OutfitFolder);
        int count=list.Length+1;
        SelectAttachment(kind,((kind=="hair"?hairIndex:outfitIndex)+step+count)%count);
    }
    async void SelectAttachment(string kind,int i){
        if(models.Busy||!models.Current){message="Load a character first.";return;}
        var c=models.Current.GetComponent<CharacterCustomizer>();
        var list=models.ListIn(kind=="hair"?models.HairFolder:models.OutfitFolder);
        if(i<0||i>list.Length)return;
        if(kind=="hair")hairIndex=i;else outfitIndex=i;
        if(i==0){message=c.UseBuiltIn(kind);if(list.Length==0)message+=$" (copy {kind} GLBs to Models/{(kind=="hair"?"Hair":"Outfits")})";return;}
        message="Loading "+Path.GetFileName(list[i-1])+"…";
        message=await models.LoadAttachment(list[i-1],kind);
    }

    void Height(float step){
        SandboxSettings.CharacterScale=SandboxSettings.CharacterScale+step;
        float s=SandboxSettings.CharacterScale;
        if(models.Current&&!models.Current.GetComponentInChildren<Rigidbody>()){models.Current.transform.localScale=Vector3.one*s;OnFloorChanged(room.FloorY);message=$"Height x{s:F3}";}
        else message=$"Height x{s:F3}: reload the model to apply to physics characters.";
    }

    void Spawn(string kind){
        var p=Ahead(.45f);p.y=cam.transform.position.y-.25f;
        var face=Quaternion.LookRotation(Vector3.ProjectOnPlane(cam.transform.forward,Vector3.up).sqrMagnitude>1e-4f?Vector3.ProjectOnPlane(cam.transform.forward,Vector3.up):Vector3.forward);
        var go=PropFactory.Spawn(kind,p,face,propsRoot);
        int lights=HandLight.Active.Count;
        message=$"{kind} spawned in front of you. Pinch or grip to take it; it stays where you release it."+(kind=="Flashlight"?$" ({lights} flashlight(s); up to 2 lit at once with the key light)":"");
        if(kind=="Flashlight"&&HandLight.Active.Count(h=>h&&h.On)>2)go.GetComponent<HandLight>().Toggle();
    }
    void Flash(System.Func<HandLight,string> action,bool needSelection=true){
        HandLight.Active.RemoveAll(h=>!h);
        if(HandLight.Active.Count==0){message="Spawn a flashlight first (Props & lights > Flashlight).";return;}
        var h=HandLight.Active[flashlightIndex%HandLight.Active.Count];
        message=action(h);
    }

    void SaveScene(){
        if(!models.Current||models.CurrentPath==null){message="Load a character before saving a scene.";return;}
        var c=models.Current.GetComponent<CharacterCustomizer>();var d=models.Current.GetComponent<CharacterDirection>();
        var data=new SceneData{model=Path.GetFileName(models.CurrentPath),physicsMode=mode.ToString(),scale=models.Current.transform.localScale.x,
            position=models.Current.transform.position,yaw=models.Current.transform.eulerAngles.y,pose=poseName,gaze=d?d.Gaze.ToString():"Neutral",
            lightPreset=lighting.PresetIndex,lightExposure=lighting.Exposure,lightShadows=lighting.Shadows,lightFollow=lighting.Follow};
        if(c){data.outfit=c.Outfit;data.hair=c.Hair;data.skinTone=c.SkinTone;data.hairColor=c.HairColor;data.aging=c.Aging;data.overlays=c.EnabledOverlays.ToList();SceneStore.SetMorphs(data,c.MorphWeights());}
        foreach(Transform t in propsRoot){var g=t.GetComponent<Grabbable>();if(!g)g=t.GetComponentInChildren<Grabbable>();data.props.Add(new PropData{kind=t.name,position=t.position,rotation=t.rotation,frozen=g&&g.Frozen});}
        try{SceneStore.Save(sceneSlot,data);message=$"Scene saved to slot {sceneSlot}.";}catch(System.Exception e){message="Save failed: "+e.Message;}
    }

    async void LoadScene(){
        SceneData d;try{d=SceneStore.Load(sceneSlot);}catch(System.Exception e){message="Load failed: "+e.Message;return;}
        if(d==null){message=$"Scene slot {sceneSlot} is empty.";return;}
        Refresh();int i=System.Array.FindIndex(files,f=>Path.GetFileName(f)==d.model);
        if(i<0){message=$"Model {d.model} is not in the library.";return;}
        index=i;if(System.Enum.TryParse(d.physicsMode,out PhysicsMode m))mode=m;SandboxSettings.CharacterScale=d.scale;
        message=await models.Load(files[index],new Vector3(d.position.x,room.FloorY,d.position.z),Quaternion.Euler(0,d.yaw,0),mode,d.scale);
        if(!models.Current)return;
        AfterLoad();
        var c=models.Current.GetComponent<CharacterCustomizer>();
        if(c){
            if(d.outfit!="Built-in"){var f=models.ListIn(models.OutfitFolder).FirstOrDefault(x=>Path.GetFileNameWithoutExtension(x)==d.outfit);if(f!=null)await models.LoadAttachment(f,"outfit");}
            if(d.hair!="Built-in"){var f=models.ListIn(models.HairFolder).FirstOrDefault(x=>Path.GetFileNameWithoutExtension(x)==d.hair);if(f!=null)await models.LoadAttachment(f,"hair");}
            while(c.SkinTone!=d.skinTone%CharacterCustomizer.SkinTones.Length)c.NextSkinTone();
            while(c.HairColor!=d.hairColor%CharacterCustomizer.HairColors.Length)c.NextHairColor();
            c.Age(d.aging);c.SetOverlays(d.overlays);c.SetMorphWeights(SceneStore.Morphs(d));
        }
        poseName=d.pose;if(poseName!="Rest")Direct(x=>x.ApplyPose(poseName));
        if(System.Enum.TryParse(d.gaze,out CharacterDirection.GazeMode g)&&g!=CharacterDirection.GazeMode.Neutral)Direct(x=>x.SetGaze(g));
        lighting.SetState(d.lightPreset,d.lightExposure,d.lightShadows,d.lightFollow);
        foreach(Transform t in propsRoot)Destroy(t.gameObject);
        foreach(var p in d.props){var go=PropFactory.Spawn(p.kind,p.position,p.rotation,propsRoot);var gr=go.GetComponent<Grabbable>();if(gr&&!p.frozen)gr.Drop();}
        message=$"Scene {sceneSlot} loaded: {d.model}";
    }

    void Photo(){
        try{var dir=Path.Combine(Application.persistentDataPath,"Photos");Directory.CreateDirectory(dir);var f=Path.Combine(dir,$"photo_{System.DateTime.Now:yyyyMMdd_HHmmss}.png");
            ScreenCapture.CaptureScreenshot(f);message="Photo saved to Photos (virtual content only; for passthrough in the picture use the Quest's own capture: Meta button + trigger).";}
        catch(System.Exception e){message="Photo failed: "+e.Message;}
    }

    void AfterLoad(){
        if(moveHandle)Destroy(moveHandle.gameObject);
        if(models.Current&&!models.Current.GetComponentInChildren<Rigidbody>())moveHandle=MoveHandle.Create(models.Current.transform,()=>room.FloorY);
        outfitIndex=hairIndex=accessoryIndex=0;
    }

    void RecenterPanel(){if(!panel||!cam)return;var p=Ahead(.8f);p.y=cam.transform.position.y-.22f;panel.transform.position=p;var direction=p-cam.transform.position;direction.y=0;if(direction.sqrMagnitude>.001f)panel.transform.rotation=Quaternion.LookRotation(direction);}
    TextMesh Label(Transform parent,string words,Vector3 position,float size,TextAnchor anchor){var go=new GameObject("Label");go.transform.SetParent(parent,false);go.transform.localPosition=position;var t=go.AddComponent<TextMesh>();if(!font)font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");if(font){t.font=font;go.GetComponent<MeshRenderer>().sharedMaterial=font.material;}t.text=words;t.anchor=anchor;t.alignment=TextAlignment.Center;t.characterSize=size;t.fontSize=48;t.color=Color.white;return t;}
    void MakeButton(string caption,float x,float y,System.Action action)=>MakeButton(caption,x,y,action,.37f,.09f);
    void MakeButton(string caption,float x,float y,System.Action action,float w,float h){var go=Visuals.Primitive(PrimitiveType.Cube);go.name=caption;go.transform.SetParent(panel.transform,false);go.transform.localPosition=new Vector3(x,y,0);go.transform.localScale=new Vector3(w,h,.035f);Visuals.Paint(go,new Color(.1f,.3f,.42f),false);go.GetComponent<Collider>().isTrigger=true;go.AddComponent<WorldButton>().action=action;var l=Label(panel.transform,caption,new Vector3(x,y,-.025f),.006f,TextAnchor.MiddleCenter);var fit=l.gameObject.AddComponent<LabelFit>();fit.maxWidth=w*.92f;fit.maxHeight=h*.66f;}
    async void LoadSelected(){
        if(models.Busy||files.Length==0)return;message="Importing...";
        Vector3 p=room.ClampInside(Ahead(1.5f));var forward=cam.transform.position-p;forward.y=0;
        message=await models.Load(files[index],p,Quaternion.LookRotation(forward.sqrMagnitude>.001f?forward:Vector3.forward),mode,SandboxSettings.CharacterScale);
        AfterLoad();
    }
    void SpawnDemo(){if(demo){demo.SetActive(false);Destroy(demo);}demo=new GameObject("Physics test objects");var p=Ahead(1.2f);p.y=room.FloorY+.85f;
        for(int i=0;i<3;i++){var o=Visuals.Primitive(i==1?PrimitiveType.Sphere:PrimitiveType.Cube);o.transform.SetParent(demo.transform);o.transform.position=p+new Vector3((i-1)*.22f,i*.09f,0);o.transform.localScale=Vector3.one*.12f;Visuals.Paint(o,new Color(.3f+i*.2f,.7f-i*.15f,.9f));var r=o.AddComponent<Rigidbody>();r.mass=.25f;r.maxDepenetrationVelocity=2f;r.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;}
        // Fixed virtual table; touch and grab the props without a real furniture assumption.
        var table=Visuals.Primitive(PrimitiveType.Cube);table.transform.SetParent(demo.transform);table.transform.position=p-Vector3.up*.17f;table.transform.localScale=new Vector3(.8f,.06f,.45f);Visuals.Paint(table,new Color(.16f,.2f,.23f));
    }
}
}
