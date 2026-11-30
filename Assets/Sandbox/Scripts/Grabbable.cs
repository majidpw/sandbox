using UnityEngine;

namespace QuestSandbox {
// Hand-held object behaviour used by HandContacts:
//  - Grip: on grab the object snaps so its grip point/orientation sits in the hand (tools feel
//    held correctly instead of glued wherever they were touched). Set useGrip=false for free grabs.
//  - StayWhereReleased: on release the object freezes in place (kinematic) instead of falling;
//    grabbing it again makes it dynamic while held. Toggle globally with SandboxSettings.PropsStay.
// Collisions still work while frozen (kinematic colliders), so frozen props can be touched.
[RequireComponent(typeof(Rigidbody))]
public sealed class Grabbable : MonoBehaviour {
    public Vector3 gripPosition;                       // local grip point
    public Quaternion gripRotation = Quaternion.identity; // local rotation aligned with the hand
    public bool useGrip = true;
    public bool stayWhereReleased = true;
    public bool alwaysStay;                            // pose handles: stay even when props are set to fall
    public string displayName = "Prop";
    public bool Held { get; private set; }
    Rigidbody body;

    public Rigidbody Body => body ? body : body = GetComponent<Rigidbody>();
    public bool Frozen => Body.isKinematic && !Held;

    // Pose the object should take so that its grip matches the hand anchor pose.
    public void SnapTo(Vector3 handPosition, Quaternion handRotation) {
        if (!useGrip) return;
        var rotation = handRotation * Quaternion.Inverse(gripRotation);
        var position = handPosition - rotation * Vector3.Scale(gripPosition, transform.lossyScale);
        Body.position = position; Body.rotation = rotation;
        transform.SetPositionAndRotation(position, rotation);
    }

    public void OnGrabbed() {
        Held = true;
        Body.isKinematic = false;
        Body.linearVelocity = Vector3.zero; Body.angularVelocity = Vector3.zero;
    }

    // Returns true when the object froze in place (so the caller must not apply throw velocity).
    public bool OnReleased() {
        Held = false;
        if (!(alwaysStay || (stayWhereReleased && SandboxSettings.PropsStay))) return false;
        Body.linearVelocity = Vector3.zero; Body.angularVelocity = Vector3.zero;
        Body.isKinematic = true;
        return true;
    }

    public void Drop() { Held = false; Body.isKinematic = false; }
}
}
