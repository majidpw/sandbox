using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.ARFoundation;
using UnityEngine.XR.ARSubsystems;

namespace QuestSandbox {
// Finds the real floor, walls, tables and play boundary so characters and props line up with the room.
// Sources, best first:
//  1. Meta scene planes (Space Setup) via AR Foundation plane detection: Floor / WallFace / Table.
//     Needs the "com.oculus.permission.USE_SCENE" permission (requested at start).
//  2. Guardian/stage boundary points from the XR input subsystem (floor = tracking floor y).
//  3. Manual: touch the floor with a fingertip or controller for 3 seconds.
// Walls and tables become invisible colliders (props stay inside the room and can rest on a real
// table). The calibrated floor height is saved and reused on the next start.
public sealed class RoomCalibration : MonoBehaviour {
    public const float EdgeMargin = .4f;
    public float FloorY { get; private set; }
    public string Source { get; private set; } = "tracking floor";
    public int Walls { get; private set; }
    public int Tables { get; private set; }
    public bool Touching => touchUntil > Time.time;
    ARPlaneManager planes; Transform floorCollider; Transform roomColliders;
    readonly List<Vector3> boundary = new List<Vector3>();
    readonly List<XRInputSubsystem> inputs = new List<XRInputSubsystem>();
    float touchUntil, touchMin; System.Func<Vector3?> lowestPoint;
    System.Action<float> onFloorChanged;

    public void Init(GameObject xrOrigin, Transform floor, System.Func<Vector3?> lowestTrackedPoint, System.Action<float> floorChanged) {
        floorCollider = floor; lowestPoint = lowestTrackedPoint; onFloorChanged = floorChanged;
        planes = xrOrigin.AddComponent<ARPlaneManager>();
        planes.requestedDetectionMode = PlaneDetectionMode.Horizontal | PlaneDetectionMode.Vertical;
        roomColliders = new GameObject("Room colliders").transform;
        RequestScenePermission();
        float saved = SandboxSettings.FloorHeight;
        if (!float.IsNaN(saved)) { SetFloor(saved, "saved calibration"); }
        else SetFloor(0, "tracking floor");
    }

    static void RequestScenePermission() {
#if UNITY_ANDROID && !UNITY_EDITOR
        const string scene = "com.oculus.permission.USE_SCENE";
        if (!UnityEngine.Android.Permission.HasUserAuthorizedPermission(scene)) UnityEngine.Android.Permission.RequestUserPermission(scene);
#endif
    }

    void SetFloor(float y, string source) {
        FloorY = y; Source = source;
        if (floorCollider) floorCollider.position = new Vector3(floorCollider.position.x, y - .06f, floorCollider.position.z);
        onFloorChanged?.Invoke(y);
    }

    // Automatic calibration from scene planes, then the boundary. Returns a status line.
    public string Calibrate() {
        foreach (Transform c in roomColliders) Destroy(c.gameObject);
        Walls = Tables = 0;
        float? floor = null;
        if (planes && planes.enabled) {
            foreach (var p in planes.trackables) {
                var cls = p.classifications;
                if ((cls & PlaneClassifications.Floor) != 0) floor = floor.HasValue ? Mathf.Min(floor.Value, p.center.y) : p.center.y;
                else if ((cls & (PlaneClassifications.WallFace | PlaneClassifications.InvisibleWallFace)) != 0) { AddBox(p, "Wall", .06f); Walls++; }
                else if ((cls & PlaneClassifications.Table) != 0) { AddBox(p, "Table", .03f); Tables++; }
            }
        }
        ReadBoundary();
        if (floor.HasValue) SetFloor(floor.Value, "room scan floor");
        else if (boundary.Count >= 3) SetFloor(0, "guardian boundary (tracking floor)");
        else return Status() + "\nNo room scan found. Run Space Setup in Quest settings, or use Touch floor.";
        SandboxSettings.FloorHeight = FloorY;
        return Status();
    }

    void AddBox(ARPlane p, string label, float thickness) {
        var go = new GameObject(label + " collider"); go.transform.SetParent(roomColliders, false);
        go.transform.SetPositionAndRotation(p.center - p.normal * thickness * .5f, p.transform.rotation);
        var box = go.AddComponent<BoxCollider>(); box.size = new Vector3(p.size.x, thickness, p.size.y);
    }

    void ReadBoundary() {
        boundary.Clear(); inputs.Clear(); SubsystemManager.GetSubsystems(inputs);
        foreach (var s in inputs) if (s.running && s.TryGetBoundaryPoints(boundary) && boundary.Count >= 3) break;
    }

    // Manual floor: keep a fingertip/controller on the floor for 3 seconds.
    public string StartTouchFloor() { touchUntil = Time.time + 3f; touchMin = float.MaxValue; return "Touch the floor with a fingertip or controller and hold for 3 seconds…"; }

    void Update() {
        if (touchUntil <= 0) return;
        var p = lowestPoint?.Invoke();
        if (p.HasValue) touchMin = Mathf.Min(touchMin, p.Value.y);
        if (Time.time >= touchUntil) {
            touchUntil = 0;
            if (touchMin < float.MaxValue) { SetFloor(touchMin - .01f, "manual touch"); SandboxSettings.FloorHeight = FloorY; }
        }
    }

    public string Status() => $"Floor {FloorY:+0.00;-0.00} m ({Source}); walls {Walls}, tables {Tables}, boundary points {boundary.Count}";

    // Keeps a placement point inside the play boundary (with a margin) when one is known.
    public Vector3 ClampInside(Vector3 p) {
        p.y = FloorY;
        if (boundary.Count < 3) return p;
        var c = Vector3.zero; foreach (var b in boundary) c += b; c /= boundary.Count; c.y = FloorY;
        for (int i = 0; i < 20 && !InsideWithMargin(p); i++) p = Vector3.Lerp(p, c, .2f);
        return p;
    }

    bool InsideWithMargin(Vector3 p) {
        bool inside = false; float minEdge = float.MaxValue;
        for (int i = 0, j = boundary.Count - 1; i < boundary.Count; j = i++) {
            Vector2 a = new Vector2(boundary[i].x, boundary[i].z), b = new Vector2(boundary[j].x, boundary[j].z), q = new Vector2(p.x, p.z);
            if ((a.y > q.y) != (b.y > q.y) && q.x < (b.x - a.x) * (q.y - a.y) / (b.y - a.y) + a.x) inside = !inside;
            var ab = b - a; float t = Mathf.Clamp01(Vector2.Dot(q - a, ab) / Mathf.Max(ab.sqrMagnitude, 1e-6f));
            minEdge = Mathf.Min(minEdge, Vector2.Distance(q, a + ab * t));
        }
        return inside && minEdge >= EdgeMargin;
    }

    // Pure helper used by tests: floor estimate from touch samples (lowest sample minus fingertip radius).
    public static float FloorFromSamples(IEnumerable<float> heights) { float m = float.MaxValue; foreach (var h in heights) m = Mathf.Min(m, h); return m - .01f; }
}
}
