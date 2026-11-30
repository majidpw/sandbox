using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.XR;
using InputDevice = UnityEngine.XR.InputDevice;

namespace QuestSandbox {
// Controller input through the Input System (the path OpenXR on Quest feeds reliably; head tracking
// already uses it via TrackedPoseDriver). The legacy UnityEngine.XR.InputDevices path delivered no
// controller data on device: no ray, no trigger. Each value falls back to the legacy API when the
// Input System has no bound control, so either path works.
// Bindings use usages ({Trigger}, {Grip}, {Primary2DAxis}, {MenuButton}) plus the OpenXR control
// names, so Touch, Touch Plus and Touch Pro layouts all resolve.
public static class XRInput {
    sealed class Hand {
        public InputAction position, rotation, aimPosition, aimRotation, trigger, grip, stick, menu, primary, secondary, tracked;
        public Hand(string side) {
            string c = "<XRController>{" + side + "}/";
            position = Make("Vector3", c + "devicePosition");
            rotation = Make("Quaternion", c + "deviceRotation");
            aimPosition = Make("Vector3", c + "pointerPosition");
            aimRotation = Make("Quaternion", c + "pointerRotation");
            trigger = Make("Axis", c + "{Trigger}", c + "trigger");
            grip = Make("Axis", c + "{Grip}", c + "grip");
            stick = Make("Vector2", c + "{Primary2DAxis}", c + "thumbstick");
            menu = Make("Button", c + "{MenuButton}", c + "menu", c + "menuButton");
            tracked = Make("Button", c + "isTracked");
            primary = Make("Button", c + "{PrimaryButton}", c + "primaryButton");
            secondary = Make("Button", c + "{SecondaryButton}", c + "secondaryButton");
        }
        static InputAction Make(string type, params string[] bindings) {
            var a = new InputAction(type: InputActionType.PassThrough, expectedControlType: type);
            foreach (var b in bindings) a.AddBinding(b);
            a.Enable();
            return a;
        }
    }
    static Hand left, right;
    static Hand Get(bool isLeft) {
        if (left == null) { left = new Hand("LeftHand"); right = new Hand("RightHand"); }
        return isLeft ? left : right;
    }
    static InputDevice Legacy(bool isLeft) => InputDevices.GetDeviceAtXRNode(isLeft ? XRNode.LeftHand : XRNode.RightHand);
    static bool Bound(InputAction a) => a.controls.Count > 0;

    // Grip pose in tracking space. False when the controller is not present or not tracked.
    public static bool TryPose(bool isLeft, out Vector3 pos, out Quaternion rot) {
        var h = Get(isLeft);
        if (Bound(h.position) && Bound(h.rotation)) {
            pos = h.position.ReadValue<Vector3>(); rot = h.rotation.ReadValue<Quaternion>();
            bool trackedFlag = !Bound(h.tracked) || h.tracked.ReadValue<float>() > .5f;
            if (trackedFlag && Valid(rot)) return true;
        }
        var d = Legacy(isLeft);
        if (d.isValid && d.TryGetFeatureValue(UnityEngine.XR.CommonUsages.devicePosition, out pos) && d.TryGetFeatureValue(UnityEngine.XR.CommonUsages.deviceRotation, out rot) && Valid(rot)) return true;
        pos = Vector3.zero; rot = Quaternion.identity; return false;
    }

    // Aim (pointer) pose in tracking space, if the runtime exposes one.
    public static bool TryAim(bool isLeft, out Vector3 pos, out Quaternion rot) {
        var h = Get(isLeft);
        if (Bound(h.aimPosition) && Bound(h.aimRotation)) {
            pos = h.aimPosition.ReadValue<Vector3>(); rot = h.aimRotation.ReadValue<Quaternion>();
            if (Valid(rot)) return true;
        }
        pos = Vector3.zero; rot = Quaternion.identity; return false;
    }

    public static float Trigger(bool isLeft) {
        var h = Get(isLeft);
        if (Bound(h.trigger)) return h.trigger.ReadValue<float>();
        return Legacy(isLeft).TryGetFeatureValue(UnityEngine.XR.CommonUsages.trigger, out float v) ? v : 0f;
    }
    public static float Grip(bool isLeft) {
        var h = Get(isLeft);
        if (Bound(h.grip)) return h.grip.ReadValue<float>();
        return Legacy(isLeft).TryGetFeatureValue(UnityEngine.XR.CommonUsages.grip, out float v) ? v : 0f;
    }
    public static Vector2 Stick(bool isLeft) {
        var h = Get(isLeft);
        if (Bound(h.stick)) return h.stick.ReadValue<Vector2>();
        return Legacy(isLeft).TryGetFeatureValue(UnityEngine.XR.CommonUsages.primary2DAxis, out Vector2 v) ? v : Vector2.zero;
    }
    public static bool Menu(bool isLeft) {
        var h = Get(isLeft);
        if (Bound(h.menu)) return h.menu.ReadValue<float>() > .5f;
        return Legacy(isLeft).TryGetFeatureValue(UnityEngine.XR.CommonUsages.menuButton, out bool v) && v;
    }

    // X (left) / A (right).
    public static bool Primary(bool isLeft) {
        var h = Get(isLeft);
        if (Bound(h.primary)) return h.primary.ReadValue<float>() > .5f;
        return Legacy(isLeft).TryGetFeatureValue(UnityEngine.XR.CommonUsages.primaryButton, out bool v) && v;
    }

    // Y (left) / B (right).
    public static bool Secondary(bool isLeft) {
        var h = Get(isLeft);
        if (Bound(h.secondary)) return h.secondary.ReadValue<float>() > .5f;
        return Legacy(isLeft).TryGetFeatureValue(UnityEngine.XR.CommonUsages.secondaryButton, out bool v) && v;
    }
    // Aim ray in tracking space (pointer pose, or grip pose when there is none).
    public static bool TryRay(bool isLeft, out Vector3 pos, out Quaternion rot) => TryAim(isLeft, out pos, out rot) || TryPose(isLeft, out pos, out rot);

    // Short device summary for the on-headset status line.
    public static string Describe(bool isLeft) {
        var h = Get(isLeft);
        if (Bound(h.position)) return h.position.controls[0].device.displayName;
        var d = Legacy(isLeft);
        return d.isValid ? d.name + " (legacy)" : "none";
    }

    // Short vibration on a controller (Meta guidance: confirm every hover/selection with haptics + sound).
    public static void Haptic(bool isLeft, float amplitude, float seconds) {
        var d = Legacy(isLeft);
        if (d.isValid && d.TryGetHapticCapabilities(out HapticCapabilities caps) && caps.supportsImpulse)
            d.SendHapticImpulse(0, Mathf.Clamp01(amplitude), Mathf.Max(.005f, seconds));
    }

    static bool Valid(Quaternion q) => q.x * q.x + q.y * q.y + q.z * q.z + q.w * q.w > .5f;
}
}
