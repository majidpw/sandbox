using System.Collections.Generic;
using UnityEngine;

namespace QuestSandbox {
// Spawnable hand-held props built from primitives (no third-party assets).
// All props are Grabbable: they snap into the hand at their grip and stay where released.
public static class PropFactory {
    public static readonly string[] Kinds = { "Flashlight", "Stick", "Prop gun", "Rope", "Ball" };
    static Material lit;

    static Material Mat(Color c) {
        if (!lit) lit = new Material(Shader.Find("Standard"));
        var m = new Material(lit) { color = c };
        return m;
    }

    static GameObject Part(PrimitiveType type, Transform parent, Vector3 pos, Vector3 scale, Color color, Quaternion? rot = null) {
        var go = GameObject.CreatePrimitive(type);
        go.transform.SetParent(parent, false); go.transform.localPosition = pos; go.transform.localScale = scale;
        go.transform.localRotation = rot ?? Quaternion.identity;
        go.GetComponent<Renderer>().sharedMaterial = Mat(color);
        return go;
    }

    static Grabbable Body(GameObject root, float mass, string name, Vector3 grip, Quaternion gripRot) {
        root.name = name;
        var rb = root.AddComponent<Rigidbody>(); rb.mass = mass; rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative;
        rb.maxDepenetrationVelocity = 2f; rb.interpolation = RigidbodyInterpolation.Interpolate;
        var g = root.AddComponent<Grabbable>(); g.displayName = name; g.gripPosition = grip; g.gripRotation = gripRot;
        rb.isKinematic = true; // spawned floating in front of the user, stays until grabbed
        return g;
    }

    public static GameObject Spawn(string kind, Vector3 position, Quaternion facing, Transform parent) {
        var root = new GameObject(kind); root.transform.SetParent(parent, false);
        root.transform.SetPositionAndRotation(position, facing);
        switch (kind) {
            case "Flashlight": {
                // Body along +Z (beam direction); grip at the handle, beam leaves the front.
                Part(PrimitiveType.Cylinder, root.transform, new Vector3(0, 0, 0), new Vector3(.035f, .08f, .035f), new Color(.15f, .15f, .17f), Quaternion.Euler(90, 0, 0));
                Part(PrimitiveType.Cylinder, root.transform, new Vector3(0, 0, .09f), new Vector3(.05f, .015f, .05f), new Color(.85f, .85f, .8f), Quaternion.Euler(90, 0, 0));
                Body(root, .25f, "Flashlight", new Vector3(0, 0, -.03f), Quaternion.identity);
                var lamp = new GameObject("Beam"); lamp.transform.SetParent(root.transform, false); lamp.transform.localPosition = new Vector3(0, 0, .1f);
                root.AddComponent<HandLight>().Init(lamp.AddComponent<Light>());
                break;
            }
            case "Stick":
                Part(PrimitiveType.Capsule, root.transform, Vector3.zero, new Vector3(.03f, .4f, .03f), new Color(.45f, .3f, .18f), Quaternion.Euler(90, 0, 0));
                Body(root, .3f, "Stick", new Vector3(0, 0, -.25f), Quaternion.identity);
                break;
            case "Prop gun":
                // Non-functional prop: grip, body, barrel. No firing, projectiles or damage.
                Part(PrimitiveType.Cube, root.transform, new Vector3(0, -.05f, -.02f), new Vector3(.03f, .1f, .04f), new Color(.2f, .2f, .22f), Quaternion.Euler(-15, 0, 0));
                Part(PrimitiveType.Cube, root.transform, new Vector3(0, .015f, .03f), new Vector3(.035f, .045f, .16f), new Color(.28f, .28f, .3f));
                Part(PrimitiveType.Cylinder, root.transform, new Vector3(0, .02f, .13f), new Vector3(.018f, .04f, .018f), new Color(.1f, .1f, .1f), Quaternion.Euler(90, 0, 0));
                Body(root, .6f, "Prop gun", new Vector3(0, -.05f, -.02f), Quaternion.Euler(-15, 0, 0));
                break;
            case "Ball":
                Part(PrimitiveType.Sphere, root.transform, Vector3.zero, Vector3.one * .12f, new Color(.9f, .35f, .25f));
                var b = Body(root, .2f, "Ball", Vector3.zero, Quaternion.identity); b.useGrip = false;
                break;
            case "Rope":
                BuildRope(root.transform);
                return root;
        }
        return root;
    }

    // Free physics rope: segments linked by CharacterJoints; every segment can be grabbed and the
    // grabbed segment stays where released while the rest hangs. Not attachable to characters.
    static void BuildRope(Transform root, int segments = 12, float length = .08f) {
        Rigidbody prev = null;
        var color = new Color(.75f, .65f, .45f);
        for (int i = 0; i < segments; i++) {
            var seg = new GameObject("Rope segment " + i); seg.transform.SetParent(root, false);
            seg.transform.localPosition = new Vector3(0, -i * length, 0);
            Part(PrimitiveType.Capsule, seg.transform, Vector3.zero, new Vector3(.02f, length * .55f, .02f), color);
            var rb = seg.AddComponent<Rigidbody>(); rb.mass = .05f; rb.linearDamping = .2f; rb.angularDamping = .5f; rb.solverIterations = 12;
            rb.collisionDetectionMode = CollisionDetectionMode.ContinuousSpeculative; rb.interpolation = RigidbodyInterpolation.Interpolate;
            var g = seg.AddComponent<Grabbable>(); g.useGrip = false; g.displayName = "Rope";
            if (prev) {
                var j = seg.AddComponent<CharacterJoint>(); j.connectedBody = prev; j.anchor = new Vector3(0, length * .5f, 0);
                j.swing1Limit = new SoftJointLimit { limit = 60 }; j.swing2Limit = new SoftJointLimit { limit = 60 };
                j.lowTwistLimit = new SoftJointLimit { limit = -30 }; j.highTwistLimit = new SoftJointLimit { limit = 30 };
                j.enableProjection = true;
            } else rb.isKinematic = true; // top end starts pinned in the air
            prev = rb;
        }
    }

    public static List<Grabbable> All(Transform parent) => new List<Grabbable>(parent.GetComponentsInChildren<Grabbable>());
}

// Hand-held spot light. Switch on/off and cycle brightness, colour and beam angle from the menu.
// Rendered per-pixel (ForwardAdd), no shadows; LightingRig caps the number of active pixel lights.
public sealed class HandLight : MonoBehaviour {
    public static readonly List<HandLight> Active = new List<HandLight>();
    public static readonly Color[] Colors = { new Color(1f, .96f, .88f), new Color(1f, .8f, .6f), new Color(.75f, .85f, 1f), new Color(1f, .6f, .7f) };
    Light beam; int colorIndex; public bool On => beam && beam.enabled;
    public Light Spot => beam;

    public void Init(Light light) {
        beam = light; beam.type = LightType.Spot; beam.renderMode = LightRenderMode.ForcePixel; beam.shadows = LightShadows.None;
        beam.range = 4f; beam.spotAngle = 38f; beam.innerSpotAngle = 22f; beam.intensity = 2.2f; beam.color = Colors[0];
        Active.Add(this);
    }
    void OnDestroy() => Active.Remove(this);
    public void Toggle() { beam.enabled = !beam.enabled; }
    public void Brightness(float step) { beam.intensity = Mathf.Clamp(beam.intensity + step, .3f, 6f); }
    public void NextColor() { colorIndex = (colorIndex + 1) % Colors.Length; beam.color = Colors[colorIndex]; }
    public void Widen(float step) { beam.spotAngle = Mathf.Clamp(beam.spotAngle + step, 15f, 80f); beam.innerSpotAngle = beam.spotAngle * .6f; }
    public string Describe(int index) => $"Flashlight {index + 1}: {(On ? "on" : "off")}, {beam.intensity:F1}, beam {beam.spotAngle:F0}°";
}
}
