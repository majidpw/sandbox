using System;
using System.Linq;
using UnityEngine;
namespace QuestSandbox {
// General-purpose display and rig calibration controls. Only static models are
// edited: never teleport a dynamic articulated rig or override its joint solver.
public sealed class CharacterDirection : MonoBehaviour {
    public enum GazeMode { Neutral, FollowViewer, Away }
    Transform viewer, head, leftArm, rightArm, leftForearm, rightForearm;
    Quaternion headRest, leftRest, rightRest; GazeMode gaze;
    bool ready;
    static string Key(string s)=>new string(s.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()).Replace("mixamorig", "");
    static Transform Find(Transform[] bones,params string[] aliases)=>bones.FirstOrDefault(t=>aliases.Contains(Key(t.name)));
    public void Setup(Transform target){
        viewer=target;
        var bones=GetComponentsInChildren<SkinnedMeshRenderer>().SelectMany(r=>r.bones).Where(b=>b).Distinct().ToArray();
        head=Find(bones,"head"); leftArm=Find(bones,"leftarm","lshldr","leftupperarm");rightArm=Find(bones,"rightarm","rshldr","rightupperarm");
        leftForearm=Find(bones,"leftforearm","lforearm","leftlowerarm");rightForearm=Find(bones,"rightforearm","rforearm","rightlowerarm");
        // Capture the initial pose after disabling animation so it remains stable.
        foreach(var a in GetComponentsInChildren<Animator>())a.enabled=false;
        foreach(var a in GetComponentsInChildren<Animation>())a.enabled=false;
        if(head)headRest=head.localRotation;if(leftArm)leftRest=leftArm.localRotation;if(rightArm)rightRest=rightArm.localRotation;
        gaze=GazeMode.Neutral;ready=true;
    }
    public string SetGaze(GazeMode mode){if(!head)return "Head bone not recognized in this rig.";gaze=mode;return "Head gaze: "+mode+" (rig-dependent).";}
    public string Turn(float degrees){
        if(!viewer)return "Viewer unavailable.";
        Vector3 d=viewer.position-transform.position;d.y=0;
        if(d.sqrMagnitude<.0001f)return "Move away slightly before turning.";
        transform.rotation=Quaternion.LookRotation(d)*Quaternion.Euler(0,degrees,0);
        return "Character orientation updated. Model forward axis may vary.";
    }
    public string Neutral(){if(leftArm)leftArm.localRotation=leftRest;if(rightArm)rightArm.localRotation=rightRest;gaze=GazeMode.Neutral;return "Original arm pose and neutral gaze restored.";}
    public string Calibration(){
        if(!leftArm||!rightArm||!leftForearm||!rightForearm)return "Calibration requires recognized upper arm and forearm bones.";
        leftArm.localRotation=leftRest;rightArm.localRotation=rightRest;
        Aim(leftArm,leftForearm,-transform.right);Aim(rightArm,rightForearm,transform.right);
        return "Upper-arm T calibration applied; inspect rig alignment.";
    }
    static void Aim(Transform arm,Transform next,Vector3 target){var current=next.position-arm.position;if(current.sqrMagnitude>.00001f)arm.rotation=Quaternion.FromToRotation(current,target)*arm.rotation;}
    void LateUpdate(){
        if(!ready||!head||!head.parent)return;
        Quaternion restWorld=head.parent.rotation*headRest;
        Quaternion target=restWorld;
        if(viewer&&gaze!=GazeMode.Neutral){
            Vector3 direction=viewer.position-head.position;if(gaze==GazeMode.Away)direction=-direction;
            if(direction.sqrMagnitude>.0001f){
                // Model-local forward is an assumption; bounded rotation avoids neck flips.
                var delta=Quaternion.FromToRotation(transform.forward,direction.normalized);
                target=Quaternion.RotateTowards(Quaternion.identity,delta,45f)*restWorld;
            }
        }
        head.rotation=Quaternion.Slerp(head.rotation,target,1f-Mathf.Exp(-8f*Time.deltaTime));
    }
}
}
