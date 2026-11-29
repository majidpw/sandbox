using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Hands;

namespace QuestSandbox {
public sealed class HandContacts : MonoBehaviour {
    static readonly XRHandJointID[] joints = { XRHandJointID.Palm, XRHandJointID.Wrist,
        XRHandJointID.ThumbMetacarpal, XRHandJointID.ThumbProximal, XRHandJointID.ThumbDistal, XRHandJointID.ThumbTip,
        XRHandJointID.IndexMetacarpal, XRHandJointID.IndexProximal, XRHandJointID.IndexIntermediate, XRHandJointID.IndexDistal, XRHandJointID.IndexTip,
        XRHandJointID.MiddleMetacarpal, XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate, XRHandJointID.MiddleDistal, XRHandJointID.MiddleTip,
        XRHandJointID.RingMetacarpal, XRHandJointID.RingProximal, XRHandJointID.RingIntermediate, XRHandJointID.RingDistal, XRHandJointID.RingTip,
        XRHandJointID.LittleMetacarpal, XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate, XRHandJointID.LittleDistal, XRHandJointID.LittleTip };
    public Transform trackingSpace;
    public bool left;
    readonly List<XRHandSubsystem> subsystems = new();
    readonly List<Rigidbody> bodies = new();
    readonly List<Collider> colliders = new();
    readonly List<Renderer> renderers = new();
    readonly Pose[] poses = new Pose[joints.Length];
    readonly bool[] valid = new bool[joints.Length];
    readonly Collider[] nearby = new Collider[32];
    Rigidbody anchor; FixedJoint held; bool wasPinched; bool tracked;
    void Start() {
        Physics.IgnoreLayerCollision(8,8,true);
        for(int i=0;i<joints.Length;i++) {
            var go=GameObject.CreatePrimitive(PrimitiveType.Sphere); go.name=(left?"L ":"R ")+joints[i]; go.transform.SetParent(transform,false); go.layer=8;
            go.transform.localScale=Vector3.one*(i==0?.065f:i==1?.04f:.018f);
            var c=go.GetComponent<Collider>(); c.enabled=false; colliders.Add(c);
            var r=go.GetComponent<Renderer>(); r.material.color=left?new Color(.2f,.75f,1):new Color(1,.65f,.2f); r.enabled=false; renderers.Add(r);
            var b=go.AddComponent<Rigidbody>(); b.isKinematic=true; b.useGravity=false; b.collisionDetectionMode=CollisionDetectionMode.ContinuousSpeculative; bodies.Add(b);
        }
        var a=new GameObject("Grab anchor"); a.transform.SetParent(transform,false); anchor=a.AddComponent<Rigidbody>(); anchor.isKinematic=true; anchor.useGravity=false;
    }
    void Update() {
        if(!anchor) return;
        subsystems.Clear(); SubsystemManager.GetSubsystems(subsystems);
        XRHandSubsystem sub=subsystems.Find(s=>s.running);
        System.Array.Clear(valid,0,valid.Length); tracked=false;
        if(sub!=null) {
            var hand=left?sub.leftHand:sub.rightHand;
            if(hand.isTracked) for(int i=0;i<joints.Length;i++) {
                if(hand.GetJoint(joints[i]).TryGetPose(out var p)) { poses[i]=World(p); valid[i]=true; tracked=true; }
            }
        }
        bool pinch=false; Vector3 point=Vector3.zero; Quaternion rotation=Quaternion.identity;
        if(tracked && valid[5] && valid[10]) {
            point=(poses[5].position+poses[10].position)*.5f; rotation=valid[0]?poses[0].rotation:poses[10].rotation;
            pinch=Vector3.Distance(poses[5].position,poses[10].position)<(wasPinched?.04f:.025f);
        } else if(!tracked) {
            var device=InputDevices.GetDeviceAtXRNode(left?XRNode.LeftHand:XRNode.RightHand);
            if(device.TryGetFeatureValue(CommonUsages.devicePosition,out Vector3 pos) && device.TryGetFeatureValue(CommonUsages.deviceRotation,out Quaternion rot)) {
                poses[0]=World(new Pose(pos,rot)); valid[0]=true; point=poses[0].position; rotation=poses[0].rotation;
                device.TryGetFeatureValue(CommonUsages.grip,out float grip); pinch=grip>(wasPinched?.4f:.7f);
                device.TryGetFeatureValue(CommonUsages.triggerButton,out bool trigger);
                if(trigger && !lastTrigger && Physics.Raycast(point,rotation*Vector3.forward,out var hit,3,~(1<<8))) hit.collider.GetComponentInParent<WorldButton>()?.Press();
                lastTrigger=trigger;
            } else lastTrigger=false;
        }
        if(pinch) { targetPoint=point; targetRotation=rotation; }
        if(pinch && !wasPinched) {
            anchor.position=point; anchor.rotation=rotation;
            int n=Physics.OverlapSphereNonAlloc(point,.055f,nearby,~(1<<8),QueryTriggerInteraction.Collide);
            Rigidbody best=null; float distance=float.MaxValue;
            for(int i=0;i<n;i++) {
                var c=nearby[i]; var button=c.GetComponentInParent<WorldButton>(); if(button){button.Press(); best=null; break;}
                var rb=c.attachedRigidbody; if(!rb || rb.isKinematic || GrabRegistry.held.Contains(rb))continue;
                float d=(c.ClosestPoint(point)-point).sqrMagnitude; if(d<distance){best=rb;distance=d;}
            }
            if(best) { held=anchor.gameObject.AddComponent<FixedJoint>(); held.connectedBody=best; held.breakForce=180; held.breakTorque=45; held.enableCollision=false; grabbed=best; GrabRegistry.held.Add(best); }
        }
        if(!pinch || (grabbed && !held)) Release();
        wasPinched=pinch;
    }
    bool lastTrigger; Vector3 targetPoint; Quaternion targetRotation; Rigidbody grabbed;
    Pose World(Pose p)=>new Pose(trackingSpace.TransformPoint(p.position),trackingSpace.rotation*p.rotation);
    void FixedUpdate(){
        if(!anchor)return;
        for(int i=0;i<bodies.Count;i++) {
            bool active=valid[i]; bool was=colliders[i].enabled;
            if(active){if(!was || Vector3.Distance(bodies[i].position,poses[i].position)>.25f){bodies[i].position=poses[i].position;bodies[i].rotation=poses[i].rotation;}else{bodies[i].MovePosition(poses[i].position);bodies[i].MoveRotation(poses[i].rotation);}}
            colliders[i].enabled=active; renderers[i].enabled=active;
        }
        if(wasPinched){anchor.MovePosition(targetPoint);anchor.MoveRotation(targetRotation);}
    }
    void Release(){if(held)Destroy(held); held=null; if(grabbed)GrabRegistry.held.Remove(grabbed); grabbed=null;}
    void OnDisable(){Release();wasPinched=false;foreach(var c in colliders)if(c)c.enabled=false;foreach(var r in renderers)if(r)r.enabled=false;}
}
static class GrabRegistry {public static readonly HashSet<Rigidbody> held=new();}
}
