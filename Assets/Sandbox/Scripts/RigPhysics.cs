using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
namespace QuestSandbox {
// Conservative rig adapter for common humanoid bone names. No VaM soft-body solver.
public static class RigPhysics {
    static string Norm(string n)=>new string(n.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray()).Replace("mixamorig", "");
    static readonly string[][] names={new[]{"hips","pelvis","hip"},new[]{"spine","abdomen","spine01"},new[]{"chest","spine1","spine2","abdomen2"},new[]{"head"},new[]{"leftarm","lshldr","leftupperarm"},new[]{"leftforearm","lforearm","leftlowerarm"},new[]{"rightarm","rshldr","rightupperarm"},new[]{"rightforearm","rforearm","rightlowerarm"},new[]{"leftupleg","lthigh","leftupperleg"},new[]{"leftleg","lshin","leftlowerleg"},new[]{"rightupleg","rthigh","rightupperleg"},new[]{"rightleg","rshin","rightlowerleg"}};
    static readonly int[] parent={-1,0,1,2,2,4,2,6,0,8,0,10};
    static readonly int[] end={1,2,3,-1,5,-1,7,-1,9,-1,11,-1};
    static readonly float[] radii={.11f,.095f,.12f,.09f,.045f,.038f,.045f,.038f,.07f,.045f,.07f,.045f};
    public static bool TryAttach(GameObject root,out string note,bool active=false){
        var skins=root.GetComponentsInChildren<SkinnedMeshRenderer>(); var bones=skins.SelectMany(s=>s.bones).Where(b=>b).Distinct().ToArray();
        if(bones.Length==0){note="No skin rig; imported as a static model.";return false;}
        var map=names.Select(a=>bones.FirstOrDefault(b=>a.Contains(Norm(b.name)))).ToArray();
        if(map.Any(b=>!b)||map.Distinct().Count()!=map.Length){note="Unsupported or incomplete skeleton; no ragdoll created.";return false;}
        foreach(var a in root.GetComponentsInChildren<Animator>())a.enabled=false;
        foreach(var a in root.GetComponentsInChildren<Animation>())a.enabled=false;
        var rb=new Rigidbody[map.Length]; var cs=new Collider[map.Length];
        for(int i=0;i<map.Length;i++){
            var t=map[i]; rb[i]=t.gameObject.AddComponent<Rigidbody>(); rb[i].mass=i<3?5:i==3?2:1.5f;rb[i].linearDamping=.4f;rb[i].angularDamping=1;rb[i].maxAngularVelocity=7;rb[i].solverIterations=12;rb[i].solverVelocityIterations=4;rb[i].collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;rb[i].interpolation=RigidbodyInterpolation.Interpolate;
            var child=end[i]>=0?map[end[i]]:t.Cast<Transform>().OrderByDescending(c=>Vector3.Distance(c.position,t.position)).FirstOrDefault();
            Vector3 v=child?t.InverseTransformPoint(child.position):Vector3.up*.13f/Mathf.Max(.001f,t.lossyScale.y);
            var shape=new GameObject("Physics capsule");shape.transform.SetParent(t,false);shape.transform.localPosition=v*.5f;shape.transform.localRotation=Quaternion.FromToRotation(Vector3.up,v.sqrMagnitude>.000001f?v.normalized:Vector3.up);
            float scale=Mathf.Max(.001f,Mathf.Abs(t.lossyScale.y));var capsule=shape.AddComponent<CapsuleCollider>();capsule.radius=radii[i]/scale;capsule.height=Mathf.Max(2*capsule.radius,v.magnitude+capsule.radius);cs[i]=capsule;
        }
        for(int i=1;i<map.Length;i++){
            var j=map[i].gameObject.AddComponent<ConfigurableJoint>();j.connectedBody=rb[parent[i]];j.enableCollision=false;
            j.xMotion=j.yMotion=j.zMotion=ConfigurableJointMotion.Locked;
            j.angularXMotion=j.angularYMotion=j.angularZMotion=ConfigurableJointMotion.Limited;
            j.lowAngularXLimit=new SoftJointLimit{limit=-35};j.highAngularXLimit=new SoftJointLimit{limit=35};j.angularYLimit=new SoftJointLimit{limit=50};j.angularZLimit=new SoftJointLimit{limit=40};
            j.projectionMode=JointProjectionMode.PositionAndRotation;j.projectionDistance=.05f;j.projectionAngle=15;
            if(active){j.rotationDriveMode=RotationDriveMode.Slerp;j.targetRotation=Quaternion.identity;j.slerpDrive=new JointDrive{positionSpring=45,positionDamper=9,maximumForce=80};}
        }
        for(int i=0;i<cs.Length;i++)for(int k=i+1;k<cs.Length;k++)Physics.IgnoreCollision(cs[i],cs[k]);
        foreach(var s in skins)s.updateWhenOffscreen=true;
        if(active){rb[0].isKinematic=true;rb[0].collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative;}
        note=active?"Experimental anchored pose springs; generic joint limits.":"Experimental 12-body passive ragdoll; generic joint limits.";return true;
    }
}
}
