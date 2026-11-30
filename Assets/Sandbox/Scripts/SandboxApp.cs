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
    enum Page{Main,Character,Poses,Physics,Light,Appearance,Props,Room}
    Camera cam;Transform trackingSpace; ARCameraManager arCamera; LocalModels models; TextMesh status;GameObject panel;GameObject demo;
    readonly HandContacts[] hands=new HandContacts[2]; CharacterGrab grab; GameObject hint; float hintUntil; LightingRig lighting; RoomCalibration room; PerformanceGovernor perf; Transform propsRoot; MoveHandle moveHandle;
    bool passthrough=true;PhysicsMode mode=PhysicsMode.PoseSprings;int index;string message="Starting XR...";string[] files=System.Array.Empty<string>();
    float originCheck; float avgFrame=1f/72; float worstFrame; float worstReset; bool lastMenu,lastX,lastY,lastA,lastB; Page page; int poseIndex; string poseName="Rest";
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
        gameObject.AddComponent<SkinTouch>().Character=()=>models?models.Current:null;
        grab=gameObject.AddComponent<CharacterGrab>();grab.Init(trackingSpace,hands[1],()=>models&&!models.Busy?models.Current:null,()=>room.FloorY,m=>message=m);
        Refresh();CreatePanel();panel.SetActive(false);        // no menu at start: controller buttons open them
        ShowHint();AutoLoad();
        message="Left menu button: menu · X look · Y scene · right A poses · B physics · hold trigger on a body part to move it · hold grip to carry the character.";
    }

    void Update(){
        if(!cam)return;
        avgFrame=Mathf.Lerp(avgFrame,Time.unscaledDeltaTime,.05f);
        worstFrame=Mathf.Max(worstFrame,Time.unscaledDeltaTime);if(Time.unscaledTime>worstReset){worstReset=Time.unscaledTime+5;worstFrame=Time.unscaledDeltaTime;}
        // Controller buttons: left ☰ full menu, X Look, Y Scene; right A Poses, B Physics (press again to close).
        bool menu=XRInput.Menu(true),bx=XRInput.Primary(true),by=XRInput.Secondary(true),ba=XRInput.Primary(false),bb=XRInput.Secondary(false);
        if(menu&&!lastMenu)TogglePage(Page.Main);
        if(bx&&!lastX)TogglePage(Page.Appearance);
        if(by&&!lastY)TogglePage(Page.Light);
        if(ba&&!lastA)TogglePage(Page.Poses);
        if(bb&&!lastB)TogglePage(Page.Physics);
        lastMenu=menu;lastX=bx;lastY=by;lastA=ba;lastB=bb;
        if(hiddenForGallery&&!Gallery.Current){hiddenForGallery=false;if(!menuHidden&&panel)panel.SetActive(true);}
        UpdateMenuBubble();UpdateHint();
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
        if(!models||!models.Current||models.Busy||(grab&&grab.Busy))return;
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

    // ---- menu: rounded panel, tab bar, status card, two-column controls, toggles and sliders (VRUI)
    static readonly (Page page,string name)[] Tabs={(Page.Main,"Home"),(Page.Character,"Character"),(Page.Poses,"Poses"),(Page.Appearance,"Look"),(Page.Physics,"Physics"),(Page.Light,"Scene"),(Page.Props,"Props"),(Page.Room,"Room")};
    void CreatePanel(){
        panel=new GameObject("Control panel");panel.transform.position=new Vector3(0,1.35f,.8f);panel.transform.rotation=Quaternion.identity;
        panel.transform.localScale=Vector3.one*VRUI.MenuScale;
        var P=panel.transform;
        VRUI.Rect(P,new Vector3(0,-.1f,.012f),1f,1.22f,.04f,VRUI.PanelColor,"Background");
        VRUI.Text(P,"Quest Sandbox",new Vector3(-.46f,.455f,-.004f),.007f,.4f,.045f,TextAnchor.MiddleLeft,VRUI.Dim);
        VRUI.Button(P,"Close",new Vector3(.4f,.455f,0),.15f,.05f,HideMenu);
        for(int i=0;i<Tabs.Length;i++){var tab=Tabs[i];bool on=tab.page==page;
            VRUI.Button(P,tab.name,new Vector3(-.4113f+i*.1175f,.385f,0),.112f,.06f,()=>SwitchPage(tab.page),on?VRUI.Accent:VRUI.Card);}
        VRUI.Rect(P,new Vector3(0,.255f,.006f),.94f,.17f,.02f,VRUI.Card,"Status card");
        status=VRUI.Text(P,"",new Vector3(0,.255f,-.004f),.005f,.9f,.15f);
        float y=.125f;
        void Pair(string a,System.Action fa,string b,System.Action fb){if(a!=null)VRUI.Button(P,a,new Vector3(-.237f,y,0),.46f,.072f,fa);if(b!=null)VRUI.Button(P,b,new Vector3(.237f,y,0),.46f,.072f,fb);y-=.086f;}
        void Wide(string a,System.Action fa){VRUI.Button(P,a,new Vector3(0,y,0),.94f,.072f,fa);y-=.086f;}
        void Toggles(string a,System.Func<bool> ga,System.Action fa,string b,System.Func<bool> gb,System.Action fb){VRUI.Toggle(P,a,new Vector3(-.237f,y,0),.46f,.072f,ga,fa);if(b!=null)VRUI.Toggle(P,b,new Vector3(.237f,y,0),.46f,.072f,gb,fb);y-=.086f;}
        void Slide(string a,float mn,float mx,System.Func<float> g,System.Action<float> st,System.Func<float,string> f){y-=.012f;VRUI.Slider(P,a,new Vector3(0,y,0),.88f,mn,mx,g,st,f);y-=.09f;}
        string Pct(float v)=>$"{v*100:F0}%";
        switch(page){
        case Page.Character:
            Pair("Face me",()=>Direct(c=>c.Turn(0)),"Face away",()=>Direct(c=>c.Turn(180)));
            Pair("Turn left",()=>Direct(c=>c.Turn(-90)),"Turn right",()=>Direct(c=>c.Turn(90)));
            Pair("Eye contact",()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.FollowViewer)),"Look away",()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.Away)));
            Pair("Neutral gaze",()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.Neutral)),"Next pose",NextPose);
            Pair("Original pose",()=>{poseName="Rest";Direct(c=>c.Neutral());},"T calibration",()=>Direct(c=>c.Calibration()));
            Pair("Reach for prop",()=>Direct(c=>c.SetReach(CharacterDirection.ReachMode.NearestProp)),"Reach my hand",()=>Direct(c=>c.SetReach(CharacterDirection.ReachMode.ViewerHand)));
            Pair("Stop reaching",()=>Direct(c=>c.SetReach(CharacterDirection.ReachMode.None)),"Recover / get up",Recover);
            Toggles("Idle life",()=>SandboxSettings.IdleLife,()=>{SandboxSettings.IdleLife=!SandboxSettings.IdleLife;},"Edit pose (handles)",()=>Editor()&&Editor().Active,()=>{var e=EnsureEditor();if(e)message=e.Toggle();});
            Pair("Poses menu (A button)",ToggleHandMenu,"My poses…",OpenPoseGallery);
            break;
        case Page.Appearance:
            Pair("Outfits…",()=>OpenAttachmentGallery("outfit"),"Hair…",()=>OpenAttachmentGallery("hair"));
            Pair("Next accessory",()=>Custom(c=>{accessoryIndex++;var a=c.Accessories();return a.Count==0?"No accessory layers on this outfit.":$"Accessory: {a[accessoryIndex%a.Count].gameObject.name.Split(':').Last()}";}),"Show/hide accessory",()=>Custom(c=>c.ToggleAccessory(accessoryIndex)));
            Pair("Skin tone",()=>Custom(c=>c.NextSkinTone()),"Hair colour",()=>Custom(c=>c.NextHairColor()));
            Pair("Next overlay",()=>Custom(c=>c.NextOverlay()),"Overlay on/off",()=>Custom(c=>c.ToggleOverlay()));
            Slide("Height",SandboxSettings.MinScale,SandboxSettings.MaxScale,()=>SandboxSettings.CharacterScale,v=>Height(v-SandboxSettings.CharacterScale),v=>$"x{v:F2}");
            Slide("Age",0,1,()=>Customizer()?Customizer().Aging:0,v=>{var c=Customizer();if(c)message=c.Age(v-c.Aging);},Pct);
            Pair("< Morph",()=>Custom(c=>c.SelectMorph(-1)),"Morph >",()=>Custom(c=>c.SelectMorph(1)));
            Slide("Selected morph",0,100,()=>Customizer()?Customizer().SelectedMorphWeight:0,v=>{var c=Customizer();if(c)message=c.ChangeMorph(v-c.SelectedMorphWeight);},v=>$"{v:F0}%");
            break;
        case Page.Physics:
            Pair("Physics mode",CycleMode,"Reload model",LoadSelected);
            Slide("Muscle strength",0,1,()=>SandboxSettings.MuscleStrength,v=>{SandboxSettings.MuscleStrength=v;},Pct);
            Pair("Recover / get up",Recover,"Next pose",NextPose);
            Toggles("Auto recover",()=>SandboxSettings.AutoRecover,()=>{SandboxSettings.AutoRecover=!SandboxSettings.AutoRecover;},
                    "Hair/cloth motion",()=>SandboxSettings.SecondaryMotion,()=>{SandboxSettings.SecondaryMotion=!SandboxSettings.SecondaryMotion;});
            Toggles("Soft skin touch",()=>SandboxSettings.SoftTouch,()=>{SandboxSettings.SoftTouch=!SandboxSettings.SoftTouch;},
                    "Hand spheres",()=>SandboxSettings.ShowHandProxies,()=>{SandboxSettings.ShowHandProxies=!SandboxSettings.ShowHandProxies;});
            Toggles("Props stay put",()=>SandboxSettings.PropsStay,()=>{SandboxSettings.PropsStay=!SandboxSettings.PropsStay;},null,null,null);
            break;
        case Page.Poses:
            {string[] poses={"Rest","Bend over","Hands on hips","Arms crossed","Hands up","Wave","Thinking","Sit (chair)","Sit (floor)","Kneel","Lie down","T-pose"};
            for(int i=0;i<poses.Length;i+=3){
                for(int k=0;k<3&&i+k<poses.Length;k++){var name=poses[i+k];
                    VRUI.Button(P,name=="Rest"?"Stand":name,new Vector3(-.316f+k*.316f,y,0),.305f,.072f,()=>ApplyPreset(name));}
                y-=.086f;}}
            Pair("Eye contact",()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.FollowViewer)),"Look away",()=>Direct(c=>c.SetGaze(CharacterDirection.GazeMode.Away)));
            Pair("Face me",()=>Direct(c=>c.Turn(0)),"Turn away",()=>Direct(c=>c.Turn(180)));
            Toggles("Edit pose (handles)",()=>Editor()&&Editor().Active,()=>{var e=EnsureEditor();if(e)message=e.Toggle();},null,null,null);
            Pair("Release handles",()=>{var e=Editor();message=e?e.ReleasePins():"Pose editor is off.";},"Save pose",()=>{var e=EnsureEditor();if(e)message=e.Save($"Pose {System.DateTime.Now:MMdd-HHmmss}");});
            Wide("My poses…",OpenPoseGallery);
            break;
        case Page.Light:
            Pair("Lighting preset",()=>message=lighting.NextPreset(),"Passthrough",TogglePassthrough);
            Pair("Photo",Photo,"Recenter menu",RecenterPanel);
            Slide("Brightness",.3f,2f,()=>lighting.Exposure,v=>message=lighting.Brighter(v-lighting.Exposure),Pct);
            Toggles("Shadows",()=>lighting.Shadows,()=>message=lighting.ToggleShadows(),"Light follows me",()=>lighting.Follow,()=>message=lighting.ToggleFollow());
            Toggles("Realistic skin",()=>SandboxSettings.RealisticSkin,()=>{SandboxSettings.RealisticSkin=!SandboxSettings.RealisticSkin;message="Realistic skin applies on the next load.";},
                    "Auto resolution",()=>SandboxSettings.AutoResolution,()=>{SandboxSettings.AutoResolution=!SandboxSettings.AutoResolution;});
            Slide("Foveation (edge detail saving)",0,1,()=>SandboxSettings.Foveation,v=>{SandboxSettings.Foveation=Mathf.Round(v*4)/4;},Pct);
            break;
        case Page.Props:
            Pair("Flashlight",()=>Spawn("Flashlight"),"Stick",()=>Spawn("Stick"));
            Pair("Prop gun",()=>Spawn("Prop gun"),"Rope",()=>Spawn("Rope"));
            Pair("Ball",()=>Spawn("Ball"),"Clear props",()=>{foreach(Transform t in propsRoot)Destroy(t.gameObject);message="Props cleared.";});
            Pair("Select flashlight",()=>Flash(h=>{flashlightIndex++;return h.Describe(flashlightIndex%HandLight.Active.Count);},false),"Flashlight on/off",()=>Flash(h=>{h.Toggle();return h.Describe(HandLight.Active.IndexOf(h));}));
            Pair("Flashlight colour",()=>Flash(h=>{h.NextColor();return h.Describe(HandLight.Active.IndexOf(h));}),null,null);
            Slide("Flashlight brightness",.3f,6f,()=>SelectedLight()?SelectedLight().Spot.intensity:0,v=>Flash(h=>{h.Brightness(v-h.Spot.intensity);return h.Describe(HandLight.Active.IndexOf(h));}),v=>$"{v:F1}");
            Slide("Beam width",15f,80f,()=>SelectedLight()?SelectedLight().Spot.spotAngle:0,v=>Flash(h=>{h.Widen(v-h.Spot.spotAngle);return h.Describe(HandLight.Active.IndexOf(h));}),v=>$"{v:F0}°");
            break;
        case Page.Room:
            Pair("Auto calibrate room",()=>{message=room.Calibrate();},"Touch the floor",()=>{message=room.StartTouchFloor();});
            Pair("Save scene",SaveScene,"Load scene",LoadScene);
            Pair("Scene slot",()=>{sceneSlot=sceneSlot%3+1;message=$"Scene slot {sceneSlot}{(File.Exists(SceneStore.PathFor(sceneSlot))?" (saved)":" (empty)")}";},"Photo",Photo);
            Pair("Room status",()=>{message=room.Status();},"Recenter menu",RecenterPanel);
            break;
        default:
            Wide("Choose character…",OpenModelGallery);
            Pair("< Previous",()=>{if(files.Length>0)index=(index+files.Length-1)%files.Length;},"Next >",()=>{if(files.Length>0)index=(index+1)%files.Length;});
            Pair("Load selected",LoadSelected,"Reset character",LoadSelected);
            Pair("Physics mode",CycleMode,"Passthrough",TogglePassthrough);
            Pair("Remove character",()=>{if(!models.Busy)models.Clear();},"Reset demo objects",SpawnDemo);
            Pair("Recenter menu",RecenterPanel,"Photo",Photo);
            break;
        }
        RecenterPanel();
    }
    CharacterCustomizer Customizer()=>models&&models.Current?models.Current.GetComponent<CharacterCustomizer>():null;
    HandLight SelectedLight()=>HandLight.Active.Count==0?null:HandLight.Active[flashlightIndex%HandLight.Active.Count];
    void TogglePassthrough(){passthrough=!passthrough;arCamera.enabled=passthrough;cam.backgroundColor=passthrough?Color.clear:new Color(.07f,.1f,.15f,1);message="Passthrough "+(passthrough?"ON":"OFF");}

    void ToggleHandMenu()=>TogglePage(Page.Poses);
    // Preset poses replace any hand-made pose (pose editor pins are released first).
    void ApplyPreset(string name){var e=Editor();if(e)e.Hide();poseName=name;Direct(c=>name=="Rest"?c.Neutral():c.ApplyPose(name));}
    PoseEditor Editor()=>models&&models.Current?models.Current.GetComponent<PoseEditor>():null;
    PoseEditor EnsureEditor(){if(!models||!models.Current){message="Load a character first.";return null;}return Editor()??models.Current.AddComponent<PoseEditor>();}
    void OpenPoseGallery(){
        var files=PoseEditor.SavedPoses();
        var items=files.Select(f=>new Gallery.Item{Label=Path.GetFileNameWithoutExtension(f)}).ToList();
        if(items.Count==0){message="No saved poses yet: pose the character, then Save pose.";return;}
        OpenGallery("My poses",items,i=>{var e=EnsureEditor();if(e)message=e.Load(files[i]);},true);
    }
    // ---- menus: nothing is shown at start. Left ☰ = full menu, X = Look, Y = Scene, right A = Poses,
    //      B = Physics; pressing the same button again closes it. One menu at a time; a gallery replaces
    //      the menu while open. With hand tracking only, a small quick bar follows the left hand.
    bool menuHidden=true, hiddenForGallery; GameObject menuBubble;
    void TogglePage(Page p){if(!menuHidden&&panel&&(panel.activeSelf||hiddenForGallery)&&page==p){HideMenu();return;}ShowPage(p);}
    void ShowPage(Page p){if(Gallery.Current)Destroy(Gallery.Current.gameObject);hiddenForGallery=false;menuHidden=false;SwitchPage(p);}
    void HideMenu(){menuHidden=true;hiddenForGallery=false;if(panel)panel.SetActive(false);if(Gallery.Current)Destroy(Gallery.Current.gameObject);}
    void ToggleMenu(){if(menuHidden)ShowPage(Page.Main);else HideMenu();}
    void OpenGallery(string title,List<Gallery.Item> items,System.Action<int> pick,bool closeOnPick){
        if(!panel)return;var at=panel.transform;
        Gallery.Open(title,items,pick,at,closeOnPick);hiddenForGallery=true;panel.SetActive(false);
    }
    void EnsureQuickBar(){
        if(menuBubble)return;
        menuBubble=new GameObject("Quick menu");var Q=menuBubble.transform;Q.localScale=Vector3.one*VRUI.MenuScale;
        VRUI.Rect(Q,new Vector3(0,0,.006f),.57f,.075f,.03f,VRUI.PanelColor,"Background");
        VRUI.Button(Q,"Menu",new Vector3(-.22f,0,0),.1f,.055f,()=>ShowPage(Page.Main),VRUI.Accent);
        VRUI.Button(Q,"Poses",new Vector3(-.11f,0,0),.1f,.055f,()=>TogglePage(Page.Poses));
        VRUI.Button(Q,"Physics",new Vector3(0,0,0),.1f,.055f,()=>TogglePage(Page.Physics));
        VRUI.Button(Q,"Look",new Vector3(.11f,0,0),.1f,.055f,()=>TogglePage(Page.Appearance));
        VRUI.Button(Q,"Scene",new Vector3(.22f,0,0),.1f,.055f,()=>TogglePage(Page.Light));
    }
    void UpdateMenuBubble(){
        // Quick bar only for hand tracking (no controllers to press buttons on) while no menu is open.
        bool handsOnly=hands[0]&&hands[0].Tracked&&!(hands[1]&&hands[1].ControllerActive);
        bool show=menuHidden&&handsOnly&&!Gallery.Current;
        if(show)EnsureQuickBar();
        if(menuBubble&&menuBubble.activeSelf!=show)menuBubble.SetActive(show);
        if(!show)return;
        var palm=hands[0]?hands[0].PalmPosition:null;
        var target=palm.HasValue?palm.Value+Vector3.up*.11f:cam.transform.position+cam.transform.forward*.45f-cam.transform.up*.25f;
        menuBubble.transform.position=Vector3.Lerp(menuBubble.transform.position,target,1-Mathf.Exp(-12f*Time.deltaTime));
        var look=menuBubble.transform.position-cam.transform.position;if(look.sqrMagnitude>1e-4f)menuBubble.transform.rotation=Quaternion.LookRotation(look);
    }

    // ---- galleries with previews
    void OpenModelGallery(){
        Refresh();
        var items=files.Select(f=>new Gallery.Item{Label=Path.GetFileNameWithoutExtension(f),File=f}).ToList();
        OpenGallery("Choose a character",items,i=>{index=i;LoadSelected();},true);
    }
    void OpenAttachmentGallery(string kind){
        if(models.Busy||!models.Current){message="Load a character first.";return;}
        var list=models.ListIn(kind=="hair"?models.HairFolder:models.OutfitFolder);
        var items=new List<Gallery.Item>{new Gallery.Item{Label="Built-in "+kind}};
        items.AddRange(list.Select(f=>new Gallery.Item{Label=Path.GetFileNameWithoutExtension(f),File=f}));
        if(list.Length==0)message=$"No {kind} GLBs yet: send them with ModelTransfer ({(kind=="hair"?"Send hair…":"Send outfit…")}).";
        OpenGallery(kind=="hair"?"Hair":"Outfits",items,i=>SelectAttachment(kind,i),false);
    }

    void SwitchPage(Page next){if(Gallery.Current)Destroy(Gallery.Current.gameObject);hiddenForGallery=false;page=next;if(panel){panel.SetActive(false);Destroy(panel);}CreatePanel();if(menuHidden)panel.SetActive(false);}
    void CycleMode(){mode=mode switch{PhysicsMode.Static=>PhysicsMode.PoseSprings,PhysicsMode.PoseSprings=>PhysicsMode.ActiveRagdoll,PhysicsMode.ActiveRagdoll=>PhysicsMode.PassiveRagdoll,_=>PhysicsMode.Static};message="Reload model to apply physics mode "+mode+".";}
    void Muscle(float delta){SandboxSettings.MuscleStrength=Mathf.Round((SandboxSettings.MuscleStrength+delta)*10)/10f;message=$"Muscle strength {SandboxSettings.MuscleStrength*100:F0}% (pose springs / active ragdoll).";}
    void Recover(){if(!models.Current){message="Load a character first.";return;}var r=models.Current.GetComponent<RagdollController>();if(!r){message="Static model: nothing to recover.";return;}r.Recover();message="Recovering to rest pose.";}
    void NextPose(){poseIndex=(poseIndex+1)%PoseLibrary.Names.Length;poseName=PoseLibrary.Names[poseIndex];var name=poseName;Direct(c=>c.ApplyPose(name));}

    // Orientation/IK are static-only inside CharacterDirection; pose and gaze use joint drives on driven rigs.
    void Direct(System.Func<CharacterDirection,string> action){
        if(models.Busy||!models.Current){message="Load a character first.";return;}
        var c=models.Current.GetComponent<CharacterDirection>();
        if(!c){c=models.Current.AddComponent<CharacterDirection>();c.Setup(cam.transform,()=>hands[1]?hands[1].PalmPosition:null);c.Floor=()=>room.FloorY;}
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

    // Photo: renders the scene from the headset camera into a 1920x1080 picture and writes it as PNG.
    // (ScreenCapture.CaptureScreenshot treats paths as relative on Android and failed on the Quest.)
    void Photo(){
        bool wasOpen=panel&&panel.activeSelf;if(panel)panel.SetActive(false);       // keep menus out of the picture
        RenderTexture rt=null;Texture2D tex=null;var prevTarget=cam.targetTexture;var prevActive=RenderTexture.active;
        try{
            var dir=Path.Combine(Application.persistentDataPath,"Photos");Directory.CreateDirectory(dir);
            var f=Path.Combine(dir,$"photo_{System.DateTime.Now:yyyyMMdd_HHmmss}.png");
            rt=RenderTexture.GetTemporary(1920,1080,24,RenderTextureFormat.ARGB32);rt.antiAliasing=4;
            var bg=cam.backgroundColor;var flags=cam.clearFlags;
            cam.targetTexture=rt;cam.clearFlags=CameraClearFlags.SolidColor;cam.backgroundColor=passthrough?new Color(.08f,.09f,.1f,1):bg;
            cam.Render();cam.backgroundColor=bg;cam.clearFlags=flags;
            RenderTexture.active=rt;tex=new Texture2D(1920,1080,TextureFormat.RGB24,false);tex.ReadPixels(new Rect(0,0,1920,1080),0,0);tex.Apply();
            File.WriteAllBytes(f,tex.EncodeToPNG());
            VRUI.Click(cam.transform.position);
            message=$"Photo saved: {Path.GetFileName(f)} (Android/data/{Application.identifier}/files/Photos). Passthrough is not in app photos: use Meta button > Camera for that.";
        }catch(System.Exception e){message="Photo failed: "+e.Message;}
        finally{cam.targetTexture=prevTarget;RenderTexture.active=prevActive;if(rt)RenderTexture.ReleaseTemporary(rt);if(tex)Destroy(tex);if(wasOpen&&panel)panel.SetActive(true);}
    }

    // ---- start-up: short hint card, then the last character loads standing on the floor with eye contact.
    void ShowHint(){
        hint=new GameObject("Hint");hint.transform.localScale=Vector3.one*VRUI.MenuScale;
        VRUI.Rect(hint.transform,new Vector3(0,0,.006f),.9f,.24f,.03f,VRUI.PanelColor,"Background");
        VRUI.Text(hint.transform,"LEFT: menu button = full menu   ·   X = look   ·   Y = scene\nRIGHT: A = poses   ·   B = physics\nHold trigger on a body part to move it   ·   hold grip on the character to carry it",
                  new Vector3(0,0,-.004f),.006f,.86f,.2f);
        hintUntil=Time.unscaledTime+12f;PlaceInFront(hint.transform,.9f,-.05f);
    }
    void UpdateHint(){
        if(!hint)return;
        bool anyButton=XRInput.Menu(true)||XRInput.Primary(true)||XRInput.Primary(false)||XRInput.Secondary(true)||XRInput.Secondary(false);
        if(Time.unscaledTime>hintUntil||anyButton||!menuHidden){Destroy(hint);hint=null;return;}
        if(Time.unscaledTime<hintUntil-11f)PlaceInFront(hint.transform,.9f,-.05f);   // follow the head for the first second (tracking start-up)
    }
    void PlaceInFront(Transform t,float dist,float dy){var p=Ahead(dist);p.y=cam.transform.position.y+dy;t.position=p;var d=p-cam.transform.position;d.y=0;if(d.sqrMagnitude>1e-4f)t.rotation=Quaternion.LookRotation(d);}

    async void AutoLoad(){
        await System.Threading.Tasks.Task.Delay(1500);                   // let tracking and the floor settle
        if(!this||models.Current||files.Length==0)return;
        string last=PlayerPrefs.GetString("last_model","");
        int i=System.Array.FindIndex(files,f=>Path.GetFileName(f)==last);
        if(i<0)i=System.Array.FindIndex(files,f=>!Path.GetFileName(f).StartsWith("Robot"));
        index=i>=0?i:0;
        LoadSelected();
    }

    void AfterLoad(){
        if(moveHandle)Destroy(moveHandle.gameObject);
        if(models.Current&&!models.Current.GetComponentInChildren<Rigidbody>())moveHandle=MoveHandle.Create(models.Current.transform,()=>room.FloorY);
        if(models.Current)ContactShadow.Attach(models.Current,()=>room.FloorY);
        outfitIndex=hairIndex=accessoryIndex=0;
    }

    void RecenterPanel(){if(!panel||!cam)return;var p=Ahead(.55f);p.y=cam.transform.position.y-.12f;panel.transform.position=p;var direction=p-cam.transform.position;direction.y=0;if(direction.sqrMagnitude>.001f)panel.transform.rotation=Quaternion.LookRotation(direction);}
    TextMesh Label(Transform parent,string words,Vector3 position,float size,TextAnchor anchor){var go=new GameObject("Label");go.transform.SetParent(parent,false);go.transform.localPosition=position;var t=go.AddComponent<TextMesh>();if(!font)font=Resources.GetBuiltinResource<Font>("LegacyRuntime.ttf");if(font){t.font=font;go.GetComponent<MeshRenderer>().sharedMaterial=font.material;}t.text=words;t.anchor=anchor;t.alignment=TextAlignment.Center;t.characterSize=size;t.fontSize=48;t.color=Color.white;return t;}
    void MakeButton(string caption,float x,float y,System.Action action)=>MakeButton(caption,x,y,action,.37f,.09f);
    void MakeButton(string caption,float x,float y,System.Action action,float w,float h){var go=Visuals.Primitive(PrimitiveType.Cube);go.name=caption;go.transform.SetParent(panel.transform,false);go.transform.localPosition=new Vector3(x,y,0);go.transform.localScale=new Vector3(w,h,.035f);Visuals.Paint(go,new Color(.1f,.3f,.42f),false);go.GetComponent<Collider>().isTrigger=true;go.AddComponent<WorldButton>().action=action;var l=Label(panel.transform,caption,new Vector3(x,y,-.025f),.006f,TextAnchor.MiddleCenter);var fit=l.gameObject.AddComponent<LabelFit>();fit.maxWidth=w*.92f;fit.maxHeight=h*.66f;}
    async void LoadSelected(){
        if(models.Busy||files.Length==0)return;message="Importing...";
        Vector3 p=room.ClampInside(Ahead(1.5f));var forward=cam.transform.position-p;forward.y=0;
        message=await models.Load(files[index],p,Quaternion.LookRotation(forward.sqrMagnitude>.001f?forward:Vector3.forward),mode,SandboxSettings.CharacterScale);
        PlayerPrefs.SetString("last_model",Path.GetFileName(files[index]));PlayerPrefs.Save();
        AfterLoad();
        if(models.Current){var loaded=message;Direct(c=>{c.Neutral();return c.SetGaze(CharacterDirection.GazeMode.FollowViewer);});message=loaded;}   // standing on the floor, eye contact
    }
    void SpawnDemo(){if(demo){demo.SetActive(false);Destroy(demo);}demo=new GameObject("Physics test objects");var p=Ahead(1.2f);p.y=room.FloorY+.85f;
        for(int i=0;i<3;i++){var o=Visuals.Primitive(i==1?PrimitiveType.Sphere:PrimitiveType.Cube);o.transform.SetParent(demo.transform);o.transform.position=p+new Vector3((i-1)*.22f,i*.09f,0);o.transform.localScale=Vector3.one*.12f;Visuals.Paint(o,new Color(.3f+i*.2f,.7f-i*.15f,.9f));var r=o.AddComponent<Rigidbody>();r.mass=.25f;r.maxDepenetrationVelocity=2f;r.collisionDetectionMode=CollisionDetectionMode.ContinuousDynamic;}
        // Fixed virtual table; touch and grab the props without a real furniture assumption.
        var table=Visuals.Primitive(PrimitiveType.Cube);table.transform.SetParent(demo.transform);table.transform.position=p-Vector3.up*.17f;table.transform.localScale=new Vector3(.8f,.06f,.45f);Visuals.Paint(table,new Color(.16f,.2f,.23f));
    }
}
}
