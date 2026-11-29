using UnityEngine;

namespace QuestSandbox {
// Rest pose snapshot in model-root space plus a skeleton-derived body frame,
// so poses do not depend on the importer's forward-axis convention.
public sealed class RestPose {
    public readonly Quaternion[] RootRotation = new Quaternion[HumanoidMap.BodyCount];
    public readonly Quaternion[] Local = new Quaternion[HumanoidMap.BodyCount];
    public readonly Vector3[] RootDirection = new Vector3[HumanoidMap.BodyCount];
    public Vector3 Right, Up, Forward; // root space

    public static RestPose Capture(Transform root, HumanoidMap map) {
        var r = new RestPose();
        var inv = Quaternion.Inverse(root.rotation);
        for (int i = 0; i < HumanoidMap.BodyCount; i++) {
            var t = map.Bones[i]; if (!t) continue;
            r.RootRotation[i] = inv * t.rotation;
            r.Local[i] = t.localRotation;
            ColliderFitter.GetSegment(map, i, out var a, out var b);
            r.RootDirection[i] = inv * (b - a).normalized;
        }
        BodyFrame(map, root, out r.Right, out r.Up, out r.Forward);
        return r;
    }

    // right: left side -> right side; up: hips -> chest; forward = right x up (Unity left-handed => facing direction).
    public static bool BodyFrame(HumanoidMap map, Transform root, out Vector3 right, out Vector3 up, out Vector3 forward) {
        var inv = Quaternion.Inverse(root.rotation);
        right = Vector3.right; up = Vector3.up; forward = Vector3.forward;
        var la = map[Body.LeftUpperArm] ? map[Body.LeftUpperArm] : map[Body.LeftThigh];
        var ra = map[Body.RightUpperArm] ? map[Body.RightUpperArm] : map[Body.RightThigh];
        if (!la || !ra || !map[Body.Hips]) return false;
        right = inv * (ra.position - la.position);
        var top = map[Body.Chest] ? map[Body.Chest] : map[Body.Head];
        if (top) up = inv * (top.position - map[Body.Hips].position);
        right.Normalize();
        up = Vector3.ProjectOnPlane(up, right).normalized;
        if (up.sqrMagnitude < .5f) up = Vector3.up;
        forward = Vector3.Cross(right, up).normalized;
        return true;
    }

    public Vector3 WorldForward(Transform root) => root.rotation * Forward;
}

public static class PoseLibrary {
    public static readonly string[] Names = { "Rest", "T-pose", "A-pose", "Arms forward", "Wave" };

    // Returns desired local rotations for the four arm bodies (null = keep rest).
    public static Quaternion?[] Compute(RestPose rest, string pose) {
        var result = new Quaternion?[HumanoidMap.BodyCount];
        Vector3 L = -rest.Right, R = rest.Right, U = rest.Up, F = rest.Forward;
        Vector3 lu, lf, ru, rf;
        switch (pose) {
            case "T-pose": lu = lf = L; ru = rf = R; break;
            case "A-pose": lu = lf = (L - U).normalized; ru = rf = (R - U).normalized; break;
            case "Arms forward": lu = lf = ru = rf = F; break;
            case "Wave": lu = lf = (L * .25f - U).normalized; ru = R; rf = (U + R * .15f).normalized; break;
            default: for (int i = 0; i < result.Length; i++) result[i] = rest.Local[i]; return result;
        }
        Arm(rest, (int)Body.LeftUpperArm, (int)Body.LeftForearm, lu, lf, result);
        Arm(rest, (int)Body.RightUpperArm, (int)Body.RightForearm, ru, rf, result);
        return result;
    }

    static void Arm(RestPose rest, int upper, int lower, Vector3 upperDir, Vector3 lowerDir, Quaternion?[] result) {
        var upperRest = rest.RootRotation[upper];
        var upperParent = upperRest * Quaternion.Inverse(rest.Local[upper]);
        var swingU = Quaternion.FromToRotation(rest.RootDirection[upper], upperDir);
        var upperDesired = swingU * upperRest;
        result[upper] = Quaternion.Inverse(upperParent) * upperDesired;
        // Forearm: follow the new upper-arm frame, then swing to its own target direction.
        var carry = upperDesired * Quaternion.Inverse(upperRest);
        var lowerRest = rest.RootRotation[lower];
        var lowerParentRest = lowerRest * Quaternion.Inverse(rest.Local[lower]);
        var lowerParentDesired = carry * lowerParentRest;
        var carriedDir = carry * rest.RootDirection[lower];
        var lowerDesired = Quaternion.FromToRotation(carriedDir, lowerDir) * carry * lowerRest;
        result[lower] = Quaternion.Inverse(lowerParentDesired) * lowerDesired;
    }
}
}
