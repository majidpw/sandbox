using UnityEngine;

namespace QuestSandbox {
// Analytic two-bone IK (law of cosines) with a pole hint. Handedness-independent:
// the elbow position is constructed explicitly, then each bone is aimed with FromToRotation.
public static class TwoBoneIK {
    public static bool Solve(Transform upper, Transform lower, Transform end, Vector3 target, Vector3 pole, float weight = 1f) {
        if (!upper || !lower || !end || weight <= 0) return false;
        Vector3 a = upper.position, b = lower.position, c = end.position;
        float lab = Vector3.Distance(a, b), lbc = Vector3.Distance(b, c);
        if (lab < 1e-4f || lbc < 1e-4f) return false;
        var toTarget = target - a;
        float lat = Mathf.Clamp(toTarget.magnitude, Mathf.Abs(lab - lbc) + 1e-3f, lab + lbc - 1e-3f);
        var dir = toTarget.sqrMagnitude > 1e-8f ? toTarget.normalized : (c - a).normalized;
        var p = pole - a;
        var perp = p - dir * Vector3.Dot(p, dir);
        if (perp.sqrMagnitude < 1e-8f) { perp = (b - a) - dir * Vector3.Dot(b - a, dir); if (perp.sqrMagnitude < 1e-8f) perp = Vector3.Cross(dir, Vector3.right); }
        perp.Normalize();
        float cosA = Mathf.Clamp((lab * lab + lat * lat - lbc * lbc) / (2 * lab * lat), -1, 1);
        float sinA = Mathf.Sqrt(1 - cosA * cosA);
        var elbow = a + dir * (cosA * lab) + perp * (sinA * lab);
        var goal = a + dir * lat;
        var upperStart = upper.rotation; var lowerStart = lower.rotation;
        upper.rotation = Quaternion.FromToRotation(b - a, elbow - a) * upper.rotation;
        var c2 = end.position; var b2 = lower.position;
        lower.rotation = Quaternion.FromToRotation(c2 - b2, goal - b2) * lower.rotation;
        if (weight < 1) {
            var upperSolved = upper.rotation; var lowerSolved = lower.rotation;
            upper.rotation = Quaternion.Slerp(upperStart, upperSolved, weight);
            lower.rotation = Quaternion.Slerp(lowerStart, lowerSolved, weight);
        }
        return true;
    }
}
}
