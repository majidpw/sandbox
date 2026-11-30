using System.IO;
using System.Linq;
using System.Text;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using QuestSandbox.Editor;

namespace QuestSandbox.Tests {
public class SandboxEditModeTests {
    GameObject rig;
    [TearDown] public void TearDown() { if (rig) Object.DestroyImmediate(rig); Physics.simulationMode = SimulationMode.FixedUpdate; }

    [Test] public void HumanoidMapRecognizesMannequin() {
        rig = ProceduralRig.Create();
        var map = HumanoidMap.Build(rig);
        Assert.IsTrue(map.Complete, map.Describe());
        Assert.AreEqual("leftforearm", HumanoidMap.Norm("mixamorig:LeftForeArm"));
        Assert.AreEqual("hips", HumanoidMap.Norm("mixamorig:Hips"));
    }

    [Test] public void BodyFrameIsDerivedFromSkeleton() {
        rig = ProceduralRig.Create();
        rig.transform.rotation = Quaternion.Euler(0, 90, 0); // frame is root-relative, so rotation must not matter
        var rest = RestPose.Capture(rig.transform, HumanoidMap.Build(rig));
        Assert.Greater(Vector3.Dot(rest.Forward, Vector3.forward), .99f);
        Assert.Greater(Vector3.Dot(rest.Right, Vector3.right), .99f);
        Assert.Greater(Vector3.Dot(rest.WorldForward(rig.transform), Vector3.right), .99f);
    }

    [Test] public void CollidersAreFittedToSkin() {
        rig = ProceduralRig.Create();
        var map = HumanoidMap.Build(rig);
        var fits = ColliderFitter.Fit(rig, map, out var note);
        Assert.AreEqual(12, fits.Count(f => f.Fitted), note);
        var head = fits[(int)Body.Head];
        Assert.That(head.Radius, Is.InRange(.06f, .2f));
        var shin = fits[(int)Body.LeftShin];
        Assert.That(shin.Radius, Is.InRange(.04f, .12f));
        Assert.Greater(shin.Length, .3f, "leaf capsule should extend over the lower leg skin");
    }

    [Test] public void TPoseAlignsArmsWithBodyRight() {
        rig = ProceduralRig.Create();
        var map = HumanoidMap.Build(rig);
        // Start from an A-pose so the T-pose has work to do.
        map[Body.LeftUpperArm].localRotation = Quaternion.Euler(0, 0, 40);
        map[Body.RightUpperArm].localRotation = Quaternion.Euler(0, 0, -40);
        var rest = RestPose.Capture(rig.transform, map);
        var pose = PoseLibrary.Compute(rest, "T-pose");
        foreach (var b in new[] { Body.LeftUpperArm, Body.LeftForearm, Body.RightUpperArm, Body.RightForearm }) map[b].localRotation = pose[(int)b].Value;
        var left = (map[Body.LeftForearm].position - map[Body.LeftUpperArm].position).normalized;
        var right = (map[Body.RightForearm].position - map[Body.RightUpperArm].position).normalized;
        Assert.Greater(Vector3.Dot(left, Vector3.left), .99f);
        Assert.Greater(Vector3.Dot(right, Vector3.right), .99f);
    }

    [Test] public void TwoBoneIKReachesTarget() {
        rig = ProceduralRig.Create(hair: false);
        var map = HumanoidMap.Build(rig);
        var hand = new GameObject("righthand").transform; hand.SetParent(map[Body.RightForearm], false); hand.position = new Vector3(.68f, 1.33f, 0);
        var target = new Vector3(.3f, 1.2f, .35f);
        Assert.IsTrue(TwoBoneIK.Solve(map[Body.RightUpperArm], map[Body.RightForearm], hand, target, new Vector3(.4f, .8f, -.3f)));
        Assert.Less(Vector3.Distance(hand.position, target), .01f);
    }

    [Test] public void SecondaryBoneNameFilter() {
        Assert.IsTrue(SecondaryMotion.IsSecondaryBone("Hair_01"));
        Assert.IsTrue(SecondaryMotion.IsSecondaryBone("Skirt.L.001"));
        Assert.IsTrue(SecondaryMotion.IsSecondaryBone("J_Sec_Ponytail2"));
        Assert.IsFalse(SecondaryMotion.IsSecondaryBone("Spine1"));
        Assert.IsFalse(SecondaryMotion.IsSecondaryBone("LeftBreast"));
    }

    [Test] public void SecondaryMotionFindsHairChain() {
        rig = ProceduralRig.Create();
        var map = HumanoidMap.Build(rig);
        var motion = rig.AddComponent<SecondaryMotion>();
        Assert.AreEqual(3, motion.Setup(map, ColliderFitter.Fit(rig, map, out _)));
    }

    [Test] public void BundledRobotPassesGlbCheck() {
        var robot = Resources.Load<TextAsset>("Robot");
        Assert.IsNotNull(robot, "Assets/Resources/Robot.bytes missing");
        Assert.DoesNotThrow(() => LocalModels.Check(robot.bytes));
        Assert.Greater(robot.bytes.Length, 1000);
    }

    [Test] public void GlbCheckRejectsExternalUriAndBadHeader() {
        Assert.Throws<InvalidDataException>(() => LocalModels.Check(Encoding.ASCII.GetBytes("not a glb at all.......")));
        var json = Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"images\":[{\"uri\":\"https://example.com/x.png\"}]}  ");
        int pad = (4 - json.Length % 4) % 4; json = json.Concat(Enumerable.Repeat((byte)' ', pad)).ToArray();
        var glb = new byte[20 + json.Length];
        System.BitConverter.GetBytes(0x46546C67u).CopyTo(glb, 0); System.BitConverter.GetBytes(2u).CopyTo(glb, 4);
        System.BitConverter.GetBytes((uint)glb.Length).CopyTo(glb, 8); System.BitConverter.GetBytes((uint)json.Length).CopyTo(glb, 12);
        System.BitConverter.GetBytes(0x4E4F534Au).CopyTo(glb, 16); json.CopyTo(glb, 20);
        Assert.Throws<InvalidDataException>(() => LocalModels.Check(glb));
    }

    // Verifies RigPhysics.HingeFlexSign: a backward torque on the shin must flex the knee,
    // a forward torque must be stopped by the hyperextension limit.
    [TestCase(1f, true)]
    [TestCase(-1f, false)]
    public void KneeFlexesBackwardOnly(float torqueSign, bool expectFlex) {
        rig = ProceduralRig.Create(hair: false);
        Assert.IsTrue(RigPhysics.TryAttach(rig, out var note, PhysicsMode.PassiveRagdoll), note);
        var map = rig.GetComponent<RagdollController>().Map;
        foreach (var rb in rig.GetComponentsInChildren<Rigidbody>()) { rb.useGravity = false; rb.isKinematic = rb.transform != map[Body.LeftShin]; }
        Physics.simulationMode = SimulationMode.Script;
        var shin = map[Body.LeftShin].GetComponent<Rigidbody>();
        // Rotating -Y (shin direction) about +X moves the foot toward -Z (behind a +Z-facing body): flexion.
        for (int i = 0; i < 90; i++) { shin.AddTorque(Vector3.right * 40f * torqueSign); Physics.Simulate(1f / 72); }
        var thighDir = (map[Body.LeftShin].position - map[Body.LeftThigh].position).normalized;
        float angle = Vector3.Angle(thighDir, shin.transform.rotation * Vector3.down); // mannequin bones start with identity rotation
        if (expectFlex) Assert.Greater(angle, 30f, "Knee did not flex backward; flip RigPhysics.HingeFlexSign");
        else Assert.Less(angle, 12f, "Knee hyperextended forward; flip RigPhysics.HingeFlexSign");
    }

    [Test] public void QuestProjectConfigurationIsValid() {
        if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android) Assert.Ignore("Run with -buildTarget Android to validate XR configuration.");
        QuestSetup.Configure(applyDefines: false);
        var problems = QuestSetup.Validate();
        Assert.IsEmpty(problems, string.Join("; ", problems));
    }
}
}
