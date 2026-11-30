using System.IO;
using System.Linq;
using NUnit.Framework;
using UnityEngine;

namespace QuestSandbox.Tests {
public class FeatureEditModeTests {
    GameObject a, b;
    [TearDown] public void TearDown() { if (a) Object.DestroyImmediate(a); if (b) Object.DestroyImmediate(b); foreach (var g in Object.FindObjectsByType<Grabbable>(FindObjectsSortMode.None)) if (g) Object.DestroyImmediate(g.transform.root.gameObject); }

    static Vector3 Dir(HumanoidMap map, Body from, Body to) => (map[to].position - map[from].position).normalized;

    [Test] public void WholeBodyPosesPointLimbsWhereIntended() {
        a = ProceduralRig.Create(hair: false);
        var map = HumanoidMap.Build(a);
        var rest = RestPose.Capture(a.transform, map);
        var fwd = a.transform.rotation * rest.Forward; var up = a.transform.rotation * rest.Up;
        void Apply(string pose) { var t = PoseLibrary.Compute(rest, pose); for (int i = 1; i < HumanoidMap.BodyCount; i++) if (t[i].HasValue) map.Bones[i].localRotation = t[i].Value; }
        Apply("Sit (chair)");
        Assert.Greater(Vector3.Dot(Dir(map, Body.LeftThigh, Body.LeftShin), fwd), .9f, "thighs forward when seated");
        Apply("Kneel");
        Assert.Less(Vector3.Dot(Dir(map, Body.LeftThigh, Body.LeftShin), up), -.9f, "thighs down when kneeling");
        Apply("Bend over");
        Assert.Greater(Vector3.Dot(Dir(map, Body.Spine, Body.Chest), fwd), .6f, "torso leans forward");
        Apply("Hands up");
        Assert.Greater(Vector3.Dot(Dir(map, Body.RightUpperArm, Body.RightForearm), up), .9f, "arms raised");
        Apply("Rest");
        for (int i = 0; i < HumanoidMap.BodyCount; i++) Assert.Less(Quaternion.Angle(map.Bones[i].localRotation, rest.Local[i]), .1f);
    }

    [Test] public void LyingIsReportedAsPlacement() {
        a = ProceduralRig.Create(hair: false);
        var map = HumanoidMap.Build(a);
        PoseLibrary.Compute(RestPose.Capture(a.transform, map), "Lie down", out var place);
        Assert.AreEqual(PoseLibrary.Placement.Lie, place);
    }

    [Test] public void OverlappingBodyMeshIsHiddenSeparateOneKept() {
        a = new GameObject("char");
        SkinnedMeshRenderer Make(string name, Vector3[] v) {
            var go = new GameObject(name); go.transform.SetParent(a.transform, false);
            var r = go.AddComponent<SkinnedMeshRenderer>(); var m = new Mesh(); m.vertices = v; r.sharedMesh = m; return r;
        }
        var big = new Vector3[2000]; for (int i = 0; i < big.Length; i++) big[i] = new Vector3(i % 40 * .01f, i / 40 * .01f, 0);
        var overlay = new Vector3[100]; for (int i = 0; i < overlay.Length; i++) overlay[i] = big[i * 7] + new Vector3(0, 0, .001f);
        var apart = new Vector3[100]; for (int i = 0; i < apart.Length; i++) apart[i] = big[i * 7] + new Vector3(0, 0, .2f);
        Make("body:main", big); var o = Make("body:main#2", overlay); var p = Make("body:other", apart);
        Assert.AreEqual(1, SkinShading.HideOverlappingBodyMeshes(a));
        Assert.IsFalse(o.enabled); Assert.IsTrue(p.enabled);
    }

    [Test] public void MeshKindComesFromConverterPrefix() {
        a = new GameObject("x"); var r = new GameObject("cloth:Shirt").AddComponent<MeshRenderer>(); r.transform.SetParent(a.transform);
        Assert.AreEqual("cloth", CharacterCustomizer.Kind(r));
        r.gameObject.name = "Genesis2Female"; Assert.AreEqual("body", CharacterCustomizer.Kind(r));
    }

    [Test] public void OutfitBindsToCharacterSkeleton() {
        a = ProceduralRig.Create("Character", hair: false);
        b = ProceduralRig.Create("Garment", hair: false);
        var garmentSkin = b.GetComponentInChildren<SkinnedMeshRenderer>(); garmentSkin.gameObject.name = "cloth:Jacket";
        var custom = a.AddComponent<CharacterCustomizer>(); custom.Setup();
        var msg = custom.Attach(b, "outfit", "Jacket");
        StringAssert.StartsWith("Outfit: Jacket", msg);
        var bound = a.GetComponentsInChildren<SkinnedMeshRenderer>().First(r => r.gameObject.name.Contains("Jacket"));
        Assert.IsTrue(bound.bones.All(x => x && x.IsChildOf(a.transform)), "garment bones must be the character's bones");
        Assert.IsFalse(b, "the garment's own skeleton is removed after binding");
    }

    [Test] public void OutfitWithForeignSkeletonIsRejected() {
        a = ProceduralRig.Create("Character", hair: false);
        b = ProceduralRig.Create("Garment", hair: false);
        foreach (var t in b.GetComponentsInChildren<Transform>()) if (t.name == "head") t.name = "someOtherHead";
        var custom = a.AddComponent<CharacterCustomizer>(); custom.Setup();
        StringAssert.Contains("skeleton mismatch", custom.Attach(b, "outfit", "Foreign"));
    }

    [Test] public void GrabbableStaysWhereReleased() {
        a = new GameObject("prop"); a.AddComponent<Rigidbody>(); var g = a.AddComponent<Grabbable>();
        SandboxSettings.PropsStay = true;
        g.OnGrabbed(); Assert.IsFalse(g.Body.isKinematic);
        Assert.IsTrue(g.OnReleased()); Assert.IsTrue(g.Body.isKinematic); Assert.IsTrue(g.Frozen);
        SandboxSettings.PropsStay = false;
        g.OnGrabbed(); Assert.IsFalse(g.OnReleased()); Assert.IsFalse(g.Body.isKinematic);
        SandboxSettings.PropsStay = true;
    }

    [Test] public void GripSnapPutsGripInHand() {
        a = new GameObject("prop"); a.AddComponent<Rigidbody>(); var g = a.AddComponent<Grabbable>();
        g.gripPosition = new Vector3(0, 0, -.2f);
        var hand = new Vector3(1, 1.2f, .5f); var rot = Quaternion.Euler(0, 90, 0);
        g.SnapTo(hand, rot);
        Assert.Less(Vector3.Distance(a.transform.TransformPoint(g.gripPosition), hand), 1e-4f);
    }

    [Test] public void AllPropKindsSpawnGrabbable() {
        a = new GameObject("Props");
        foreach (var kind in PropFactory.Kinds) {
            var p = PropFactory.Spawn(kind, Vector3.up, Quaternion.identity, a.transform);
            Assert.IsTrue(p.GetComponentInChildren<Grabbable>(), kind + " must be grabbable");
        }
        var rope = a.transform.Find("Rope");
        Assert.AreEqual(12, rope.GetComponentsInChildren<Grabbable>().Length);
        Assert.AreEqual(11, rope.GetComponentsInChildren<CharacterJoint>().Length);
        Assert.AreEqual(1, a.GetComponentsInChildren<HandLight>().Length);
        Assert.AreEqual(LightType.Spot, a.GetComponentInChildren<HandLight>().Spot.type);
    }

    [Test] public void SceneRoundTrip() {
        var d = new SceneData { model = "Robot.glb", physicsMode = "PoseSprings", scale = 1.05f, pose = "Wave", outfit = "Jacket", aging = .4f };
        d.props.Add(new PropData { kind = "Stick", position = new Vector3(1, 2, 3), rotation = Quaternion.Euler(10, 20, 30), frozen = true });
        SceneStore.SetMorphs(d, new System.Collections.Generic.Dictionary<string, float> { { "Smile", 40 } });
        SceneStore.Save(9, d);
        try {
            var r = SceneStore.Load(9);
            Assert.AreEqual("Robot.glb", r.model); Assert.AreEqual(1.05f, r.scale, 1e-5f); Assert.AreEqual("Wave", r.pose);
            Assert.AreEqual("Jacket", r.outfit); Assert.AreEqual(40f, SceneStore.Morphs(r)["Smile"]);
            Assert.AreEqual("Stick", r.props[0].kind); Assert.IsTrue(r.props[0].frozen);
        } finally { File.Delete(SceneStore.PathFor(9)); }
    }

    [Test] public void FloorFromTouchSamples() {
        Assert.AreEqual(-.03f, RoomCalibration.FloorFromSamples(new[] { .2f, -.02f, .05f }), 1e-5f);
    }

    [Test] public void AgingNeverGoesBelowOriginal() {
        a = ProceduralRig.Create(hair: false); var c = a.AddComponent<CharacterCustomizer>(); c.Setup();
        c.Age(-.5f); Assert.AreEqual(0f, c.Aging);
        c.Age(.4f); Assert.AreEqual(.4f, c.Aging, 1e-5f);
    }
}
}
