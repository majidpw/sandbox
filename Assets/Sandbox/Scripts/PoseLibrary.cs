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
    public enum Placement { Stand, Seat, Floor, Lie }
    public static readonly string[] Names = { "Rest", "T-pose", "A-pose", "Arms forward", "Wave", "Hands on hips", "Arms crossed",
        "Hands up", "Thinking", "Bend over", "Sit (chair)", "Sit (floor)", "Kneel", "Lie down" };

    // Desired local rotations for all 12 bodies (whole-body poses; arm-only poses keep the rest legs).
    public static Quaternion?[] Compute(RestPose rest, string pose) => Compute(rest, pose, out _);

    public static Quaternion?[] Compute(RestPose rest, string pose, out Placement placement) {
        var dir = Directions(rest, pose, out placement);
        return Solve(rest, dir);
    }

    // Per-body target directions in model-root space (body frame: R right, U up, F facing).
    static Vector3?[] Directions(RestPose rest, string pose, out Placement placement) {
        Vector3 R = rest.Right, L = -rest.Right, U = rest.Up, F = rest.Forward;
        var d = new Vector3?[HumanoidMap.BodyCount];
        placement = Placement.Stand;
        void Arms(Vector3 lu, Vector3 lf, Vector3 ru, Vector3 rf) {
            d[(int)Body.LeftUpperArm] = lu.normalized; d[(int)Body.LeftForearm] = lf.normalized;
            d[(int)Body.RightUpperArm] = ru.normalized; d[(int)Body.RightForearm] = rf.normalized;
        }
        void Legs(Vector3 lt, Vector3 ls, Vector3 rt, Vector3 rs) {
            d[(int)Body.LeftThigh] = lt.normalized; d[(int)Body.LeftShin] = ls.normalized;
            d[(int)Body.RightThigh] = rt.normalized; d[(int)Body.RightShin] = rs.normalized;
        }
        switch (pose) {
            case "T-pose": Arms(L, L, R, R); break;
            case "A-pose": Arms(L - U, L - U, R - U, R - U); break;
            case "Arms forward": Arms(F, F, F, F); break;
            case "Wave": Arms(L * .25f - U, L * .25f - U, R, U + R * .15f); break;
            case "Hands on hips": Arms(L * .7f - U * .6f - F * .25f, R * .75f - U * .3f + F * .35f, R * .7f - U * .6f - F * .25f, L * .75f - U * .3f + F * .35f); break;
            case "Arms crossed": Arms(-U * .8f + F * .45f + L * .1f, R * .95f + U * .1f + F * .2f, -U * .8f + F * .45f + R * .1f, L * .95f + U * .18f + F * .25f); break;
            case "Hands up": Arms(U + L * .2f, U + L * .1f, U + R * .2f, U + R * .1f); break;
            case "Thinking": Arms(-U * .8f + F * .45f + L * .1f, R * .9f + F * .3f, -U * .7f + F * .55f + R * .1f, U * .9f + L * .25f + F * .15f); break;
            case "Bend over":
                d[(int)Body.Spine] = (U * .5f + F * .85f).normalized; d[(int)Body.Chest] = (U * .2f + F).normalized; d[(int)Body.Head] = (F - U * .15f).normalized;
                Arms(-U, -U, -U, -U); Legs(-U, -U, -U, -U); break;
            case "Sit (chair)":
                placement = Placement.Seat;
                Legs(F - U * .1f + L * .08f, -U + F * .05f, F - U * .1f + R * .08f, -U + F * .05f);
                Arms(-U * .9f + F * .3f, F * .85f - U * .35f, -U * .9f + F * .3f, F * .85f - U * .35f); break;
            case "Sit (floor)":
                placement = Placement.Floor;
                d[(int)Body.Spine] = (U - F * .12f).normalized;
                Legs(F + L * .12f, F - U * .15f + L * .05f, F + R * .12f, F - U * .15f + R * .05f);
                Arms(-U * .8f - F * .4f + L * .2f, -U * .9f - F * .3f, -U * .8f - F * .4f + R * .2f, -U * .9f - F * .3f); break;
            case "Kneel":
                placement = Placement.Floor;
                Legs(-U + F * .05f, -F - U * .05f, -U + F * .05f, -F - U * .05f);
                Arms(-U * .9f + F * .2f, -U * .5f + F * .8f, -U * .9f + F * .2f, -U * .5f + F * .8f); break;
            case "Lie down":
                placement = Placement.Lie;
                Arms(L * .35f - U, L * .35f - U, R * .35f - U, R * .35f - U); break;
        }
        return d;
    }

    // Hierarchical solve: each body is carried by its parent's change, then swung to its own target
    // direction. Works whatever extra bones (collars, abdomen2...) sit between the mapped bodies.
    static Quaternion?[] Solve(RestPose rest, Vector3?[] dir) {
        var carry = new Quaternion[HumanoidMap.BodyCount];
        var result = new Quaternion?[HumanoidMap.BodyCount];
        for (int i = 0; i < HumanoidMap.BodyCount; i++) {
            int p = HumanoidMap.Parent[i];
            var pc = p < 0 ? Quaternion.identity : carry[p];
            var restRoot = rest.RootRotation[i];
            var parentDesired = pc * restRoot * Quaternion.Inverse(rest.Local[i]);
            var desired = pc * restRoot;
            if (dir[i].HasValue && rest.RootDirection[i].sqrMagnitude > .5f)
                desired = Quaternion.FromToRotation(pc * rest.RootDirection[i], dir[i].Value) * desired;
            carry[i] = desired * Quaternion.Inverse(restRoot);
            result[i] = Quaternion.Inverse(parentDesired) * desired;
        }
        return result;
    }
}
}
