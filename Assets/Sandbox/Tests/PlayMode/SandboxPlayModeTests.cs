using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace QuestSandbox.Tests {
// Desktop physics stability checks (no XR device). These do not replace headset tests.
public class SandboxPlayModeTests {
    GameObject rig, floor;
    [SetUp] public void SetUp() {
        Time.fixedDeltaTime = 1f / 72;
        floor = GameObject.CreatePrimitive(PrimitiveType.Cube); floor.transform.position = new Vector3(0, -.06f, 0); floor.transform.localScale = new Vector3(10, .12f, 10);
    }
    [TearDown] public void TearDown() { if (rig) Object.Destroy(rig); if (floor) Object.Destroy(floor); }

    static void AssertFinite(GameObject root) {
        foreach (var rb in root.GetComponentsInChildren<Rigidbody>()) {
            Assert.IsFalse(float.IsNaN(rb.position.x) || float.IsInfinity(rb.position.x), rb.name + " position invalid");
            Assert.Less(rb.linearVelocity.magnitude, 8f, rb.name + " is moving explosively");
        }
    }

    [UnityTest] public IEnumerator ActiveRagdollStaysUpright() {
        rig = ProceduralRig.Create();
        SandboxSettings.MuscleStrength = .6f;
        Assert.IsTrue(RigPhysics.TryAttach(rig, out var note, PhysicsMode.ActiveRagdoll), note);
        var hips = rig.GetComponent<RagdollController>().Map[Body.Hips];
        float start = hips.position.y;
        for (float t = 0; t < 3f; t += Time.fixedDeltaTime) yield return new WaitForFixedUpdate();
        AssertFinite(rig);
        Assert.Greater(hips.position.y, start * .6f, "Active ragdoll collapsed with default muscle strength");
    }

    [UnityTest] public IEnumerator PassiveRagdollSettlesWithoutExploding() {
        rig = ProceduralRig.Create();
        Assert.IsTrue(RigPhysics.TryAttach(rig, out var note, PhysicsMode.PassiveRagdoll), note);
        for (float t = 0; t < 4f; t += Time.fixedDeltaTime) yield return new WaitForFixedUpdate();
        AssertFinite(rig);
        var bodies = rig.GetComponentsInChildren<Rigidbody>();
        Assert.IsTrue(bodies.All(b => b.position.y > -.2f), "A body tunneled through the floor");
        Assert.IsTrue(bodies.All(b => Vector3.Distance(b.position, rig.transform.position) < 2.5f), "Bodies drifted apart");
    }

    [UnityTest] public IEnumerator ActiveRagdollRecoversAfterFall() {
        rig = ProceduralRig.Create();
        SandboxSettings.MuscleStrength = .6f;
        Assert.IsTrue(RigPhysics.TryAttach(rig, out var note, PhysicsMode.ActiveRagdoll), note);
        var controller = rig.GetComponent<RagdollController>();
        var hips = controller.Map[Body.Hips];
        float start = hips.position.y;
        controller.OnImpact(50f, 10f); // limp
        hips.GetComponent<Rigidbody>().AddForce(Vector3.forward * 150f, ForceMode.Impulse);
        for (float t = 0; t < 1.5f; t += Time.fixedDeltaTime) yield return new WaitForFixedUpdate();
        controller.Recover();
        for (float t = 0; t < 2.5f; t += Time.fixedDeltaTime) yield return new WaitForFixedUpdate();
        AssertFinite(rig);
        Assert.Greater(hips.position.y, start * .8f, "Recovery did not restore pelvis height");
    }

    [UnityTest] public IEnumerator HairChainStaysBounded() {
        rig = ProceduralRig.Create();
        var map = HumanoidMap.Build(rig);
        var motion = rig.AddComponent<SecondaryMotion>();
        Assert.AreEqual(3, motion.Setup(map, ColliderFitter.Fit(rig, map, out _)));
        SandboxSettings.SecondaryMotion = true;
        var hair = map.AllBones.Where(b => b.name.StartsWith("hair_")).ToArray();
        var lengths = hair.Skip(1).Select((b, i) => Vector3.Distance(b.position, hair[i].position)).ToArray();
        for (int f = 0; f < 120; f++) {
            map[Body.Head].localRotation = Quaternion.Euler(0, Mathf.Sin(f * .2f) * 40f, 0);
            yield return null;
        }
        for (int i = 1; i < hair.Length; i++) {
            Assert.IsFalse(float.IsNaN(hair[i].position.x));
            Assert.AreEqual(lengths[i - 1], Vector3.Distance(hair[i].position, hair[i - 1].position), .002f, "Bone length must be preserved");
        }
    }
}
}
