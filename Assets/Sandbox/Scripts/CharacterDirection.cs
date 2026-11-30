using System;
using UnityEngine;
namespace QuestSandbox {
// General-purpose orientation, pose, gaze and reach controls.
//  - Static models: transforms are edited directly in LateUpdate.
//  - Driven physics models (pose springs / active ragdoll): pose and gaze become joint-drive
//    targets via RagdollController; the model is never teleported. Turning and IK reach stay static-only.
//  - Passive ragdolls: only eye direction (visual bones) is changed.
public sealed class CharacterDirection : MonoBehaviour {
    public enum GazeMode { Neutral, FollowViewer, Away }
    public enum ReachMode { None, NearestProp, ViewerHand }
    Transform viewer; Func<Vector3?> viewerHand;
    HumanoidMap map; RestPose rest; RagdollController ragdoll;
    Quaternion headRest, neckRest, leftEyeRest, rightEyeRest;
    Quaternion[] posedLocal; // static arm pose base (before IK)
    GazeMode gaze; ReachMode reach; float reachWeight; Rigidbody reachProp;
    bool ready;
    public const float HeadLimit = 50f, EyeLimit = 25f, ReachDistance = 1.1f;

    bool isStatic;
    public bool IsStatic => isStatic;
    public bool IsDriven => ragdoll && ragdoll.Driven;
    public GazeMode Gaze => gaze;

    public void Setup(Transform target, Func<Vector3?> hand = null){
        viewer=target; viewerHand=hand;
        ragdoll=GetComponent<RagdollController>();
        isStatic=!ragdoll&&GetComponentsInChildren<Rigidbody>().Length==0;
        map=ragdoll?ragdoll.Map:HumanoidMap.Build(gameObject);
        if(!ragdoll){foreach(var a in GetComponentsInChildren<Animator>())a.enabled=false;foreach(var a in GetComponentsInChildren<Animation>())a.enabled=false;}
        rest=ragdoll&&ragdoll.Rest!=null?ragdoll.Rest:RestPose.Capture(transform,map);
        if(map[Body.Head])headRest=map[Body.Head].localRotation;
        if(map.Neck)neckRest=map.Neck.localRotation;
        if(map.LeftEye)leftEyeRest=map.LeftEye.localRotation;
        if(map.RightEye)rightEyeRest=map.RightEye.localRotation;
        posedLocal=new Quaternion[HumanoidMap.BodyCount];
        for(int i=0;i<posedLocal.Length;i++)if(map.Bones[i])posedLocal[i]=map.Bones[i].localRotation;
        gaze=GazeMode.Neutral;ready=true;
    }

    public string SetGaze(GazeMode mode){
        if(!map[Body.Head]&&!map.LeftEye)return "Head/eye bones not recognized in this rig.";
        if(ragdoll&&!ragdoll.Driven&&!map.LeftEye)return "Passive ragdoll: gaze needs eye bones or a driven mode.";
        gaze=mode;if(mode==GazeMode.Neutral&&ragdoll)ragdoll.SetHeadOverride(null);
        return "Gaze: "+mode+(map.LeftEye?" (head + eyes)":" (head)")+", bounded to "+HeadLimit+"°.";
    }

    public System.Func<float> Floor;   // room floor height (set by the app)
    bool lyingStatic;
    public string Turn(float degrees){
        if(!IsStatic&&!(ragdoll&&ragdoll.Mode==PhysicsMode.PoseSprings))return "Turning needs Static or Pose physics mode.";
        if(!viewer)return "Viewer unavailable.";
        Vector3 d=viewer.position-transform.position;d.y=0;
        if(d.sqrMagnitude<.0001f)return "Move away slightly before turning.";
        var desired=Quaternion.Euler(0,degrees,0)*d.normalized;
        var current=rest.WorldForward(transform);current.y=0;
        if(current.sqrMagnitude<1e-6f)current=transform.forward;
        float angle=Vector3.SignedAngle(current,desired,Vector3.up);
        if(!IsStatic){ragdoll.MoveAnchor(Vector3.zero,angle);return "Turning (whole body).";}
        transform.rotation=Quaternion.AngleAxis(angle,Vector3.up)*transform.rotation;
        return "Orientation updated (skeleton-derived facing).";
    }

    public string ApplyPose(string pose){
        if(!map.Complete)return "Pose requires a recognized humanoid skeleton.";
        var targets=PoseLibrary.Compute(rest,pose,out var place);
        bool lie=place==PoseLibrary.Placement.Lie;float floor=Floor!=null?Floor():0f;
        if(ragdoll){
            if(!ragdoll.Driven)return "Passive ragdoll has no muscles. Use Pose springs or Active mode.";
            ragdoll.SetPose(targets);
            bool placed=ragdoll.SetLying(lie);
            ragdoll.GroundFor(place==PoseLibrary.Placement.Stand?2f:3f,floor);
            return "Pose: "+pose+(lie&&!placed?" (lying down needs Pose physics mode)":"")+".";
        }
        for(int i=1;i<HumanoidMap.BodyCount;i++)if(targets[i].HasValue){posedLocal[i]=targets[i].Value;map.Bones[i].localRotation=targets[i].Value;}
        if(lie!=lyingStatic){var hips=map[Body.Hips];transform.RotateAround(hips.position,transform.rotation*rest.Right,lie?-90f:90f);lyingStatic=lie;}
        GroundStatic(floor);
        return "Pose: "+pose+".";
    }

    // Puts the lowest point of the posed skin on the floor (static rigs): bakes the body mesh once.
    void GroundStatic(float floor){
        SkinnedMeshRenderer body=null;int most=0;
        foreach(var r in GetComponentsInChildren<SkinnedMeshRenderer>())if(r.sharedMesh&&r.sharedMesh.vertexCount>most&&!r.name.StartsWith("cloth:")&&!r.name.StartsWith("hair:")){most=r.sharedMesh.vertexCount;body=r;}
        if(!body)return;
        var baked=new Mesh();body.BakeMesh(baked,true);
        float min=float.MaxValue;var t=body.transform;
        foreach(var v in baked.vertices)min=Mathf.Min(min,(t.position+t.rotation*v).y);
        Destroy(baked);
        if(min<float.MaxValue)transform.position+=Vector3.up*(floor-min);
    }

    // Pose made by hand (pose editor / controller drag) becomes the pose this component re-applies.
    public void CommitPose(){if(!IsStatic)return;for(int i=1;i<posedLocal.Length;i++)if(map.Bones[i])posedLocal[i]=map.Bones[i].localRotation;}
    // Puts the character back on the floor (after carrying it with the grip).
    public void Settle(){float floor=Floor!=null?Floor():transform.position.y;if(ragdoll)ragdoll.GroundFor(2f,floor);else GroundStatic(floor);}
    public string Neutral(){
        reach=ReachMode.None;reachWeight=0;gaze=GazeMode.Neutral;
        if(ragdoll){ragdoll.ResetPose();ragdoll.SetLying(false);ragdoll.GroundFor(2f,Floor!=null?Floor():0f);return "Rest pose targets and neutral gaze restored.";}
        if(lyingStatic){transform.RotateAround(map[Body.Hips].position,transform.rotation*rest.Right,90f);lyingStatic=false;}
        for(int i=0;i<posedLocal.Length;i++)if(map.Bones[i]){posedLocal[i]=rest.Local[i];map.Bones[i].localRotation=rest.Local[i];}
        if(map[Body.Head])map[Body.Head].localRotation=headRest;if(map.Neck)map.Neck.localRotation=neckRest;
        GroundStatic(Floor!=null?Floor():transform.position.y);
        return "Original pose and neutral gaze restored.";
    }

    public string Calibration()=>ApplyPose("T-pose").Replace("Pose: T-pose","Upper-arm T calibration applied; inspect rig alignment");

    public string SetReach(ReachMode mode){
        if(mode!=ReachMode.None&&!IsStatic)return "IK reach is static-only. Select Physics OFF and reload.";
        if(!map[Body.RightUpperArm]||!map[Body.RightForearm]||!map.RightHand)return "Reach requires right upper arm, forearm and hand bones.";
        reach=mode;reachProp=null;
        return mode==ReachMode.None?"Reach off.":mode==ReachMode.NearestProp?"Right hand reaches for the nearest test prop.":"Right hand reaches toward your right hand.";
    }

    void LateUpdate(){
        if(!ready)return;
        UpdateReach();
        UpdateGaze();
    }

    void UpdateReach(){
        bool active=false;Vector3 target=default;
        if(reach!=ReachMode.None&&IsStatic){
            var shoulder=map[Body.RightUpperArm].position;
            if(reach==ReachMode.ViewerHand){var h=viewerHand?.Invoke();if(h.HasValue){target=h.Value;active=true;}}
            else{
                if(!reachProp||Vector3.Distance(reachProp.position,shoulder)>ReachDistance*1.5f)reachProp=FindProp(shoulder);
                if(reachProp){target=reachProp.position;active=true;}
            }
            if(active&&Vector3.Distance(target,shoulder)>ReachDistance)active=false;
        }
        reachWeight=Mathf.MoveTowards(reachWeight,active?1:0,Time.deltaTime*2f);
        if(!IsStatic)return;
        var up=map[Body.RightUpperArm];var lo=map[Body.RightForearm];
        up.localRotation=posedLocal[(int)Body.RightUpperArm];lo.localRotation=posedLocal[(int)Body.RightForearm];
        if(reachWeight<=0)return;
        if(!active)target=map.RightHand.position;
        var pole=up.position+transform.rotation*(-rest.Up*.4f-rest.Forward*.3f+rest.Right*.2f);
        TwoBoneIK.Solve(up,lo,map.RightHand,target,pole,reachWeight);
    }

    Rigidbody FindProp(Vector3 shoulder){
        Rigidbody best=null;float bestD=ReachDistance;
        foreach(var c in Physics.OverlapSphere(shoulder,ReachDistance,~(1<<8),QueryTriggerInteraction.Ignore)){
            var rb=c.attachedRigidbody;if(!rb||rb.isKinematic||rb.transform.IsChildOf(transform))continue;
            float d=Vector3.Distance(rb.position,shoulder);if(d<bestD){bestD=d;best=rb;}
        }
        return best;
    }

    void UpdateGaze(){
        var head=map[Body.Head];
        Vector3? lookAt=null;
        if(viewer&&gaze!=GazeMode.Neutral&&head){
            var dirToViewer=viewer.position-head.position;
            lookAt=gaze==GazeMode.FollowViewer?viewer.position:head.position-dirToViewer;
        }
        var faceForward=rest.WorldForward(transform);
        if(head&&head.parent){
            Quaternion restWorld=head.parent.rotation*headRest;
            Quaternion target=restWorld;
            if(lookAt.HasValue){
                // Facing direction of the head at rest, expressed through the rest head rotation.
                var currentFacing=restWorld*HeadLocalForward();
                var desired=(lookAt.Value-head.position).normalized;
                var delta=Quaternion.FromToRotation(currentFacing,desired);
                target=Quaternion.RotateTowards(Quaternion.identity,delta,HeadLimit)*restWorld;
            }
            if(IsStatic){
                head.rotation=Quaternion.Slerp(head.rotation,target,1f-Mathf.Exp(-8f*Time.deltaTime));
            }else if(IsDriven){
                ragdoll.SetHeadOverride(lookAt.HasValue?Quaternion.Inverse(head.parent.rotation)*target:(Quaternion?)null);
            }
        }
        // Eyes are visual-only bones: safe to aim in every mode.
        if(!lookAt.HasValue&&SandboxSettings.IdleLife&&GetComponent<IdleLife>())return; // IdleLife owns eyes while gaze is neutral
        AimEye(map.LeftEye,leftEyeRest,lookAt,faceForward);
        AimEye(map.RightEye,rightEyeRest,lookAt,faceForward);
    }

    Vector3 HeadLocalForward()=>Quaternion.Inverse(rest.RootRotation[(int)Body.Head])*rest.Forward;

    void AimEye(Transform eye,Quaternion restLocal,Vector3? lookAt,Vector3 faceForward){
        if(!eye||!eye.parent)return;
        var restWorld=eye.parent.rotation*restLocal;
        var target=restWorld;
        if(lookAt.HasValue){
            var headFacing=map[Body.Head]?map[Body.Head].rotation*HeadLocalForward():faceForward;
            var delta=Quaternion.FromToRotation(headFacing,(lookAt.Value-eye.position).normalized);
            target=Quaternion.RotateTowards(Quaternion.identity,delta,EyeLimit)*restWorld;
        }
        eye.rotation=Quaternion.Slerp(eye.rotation,target,1f-Mathf.Exp(-14f*Time.deltaTime));
    }
}
}
