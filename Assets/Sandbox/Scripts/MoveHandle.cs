using UnityEngine;

namespace QuestSandbox {
// Grab-to-move for static characters: a ring at the feet. Pinch/grip it and walk: the character
// follows (position on the floor plane, yaw from the ring). Released, the ring returns under the
// character. Not created for physics models (dynamic bodies are never teleported).
public sealed class MoveHandle : MonoBehaviour {
    Transform target; Grabbable grab; System.Func<float> floor; float yawOffset; bool wasHeld;

    public static MoveHandle Create(Transform character, System.Func<float> floorY) {
        var go = GameObject.CreatePrimitive(PrimitiveType.Cylinder);
        go.name = "Move handle";
        go.transform.localScale = new Vector3(.32f, .006f, .32f);
        var r = go.GetComponent<Renderer>(); r.material.color = new Color(.3f, .8f, 1f, 1f);
        var rb = go.AddComponent<Rigidbody>(); rb.isKinematic = true; rb.useGravity = false;
        var g = go.AddComponent<Grabbable>(); g.useGrip = false; g.stayWhereReleased = true; g.displayName = "Move handle";
        var h = go.AddComponent<MoveHandle>(); h.target = character; h.grab = g; h.floor = floorY;
        h.Snap();
        return h;
    }

    void Snap() {
        transform.SetPositionAndRotation(new Vector3(target.position.x, floor() + .004f, target.position.z), Quaternion.Euler(0, target.eulerAngles.y, 0));
        grab.Body.isKinematic = true; grab.Body.position = transform.position; grab.Body.rotation = transform.rotation;
    }

    void LateUpdate() {
        if (!target) { Destroy(gameObject); return; }
        if (grab.Held) {
            if (!wasHeld) yawOffset = target.eulerAngles.y - transform.eulerAngles.y;
            target.position = new Vector3(transform.position.x, target.position.y, transform.position.z); // keep feet-on-floor height
            target.rotation = Quaternion.Euler(0, transform.eulerAngles.y + yawOffset, 0);
        } else if (wasHeld) Snap();
        wasHeld = grab.Held;
    }
}
}
