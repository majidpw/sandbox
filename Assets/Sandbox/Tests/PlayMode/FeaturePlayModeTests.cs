using System.Collections;
using System.Linq;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace QuestSandbox.Tests {
public class FeaturePlayModeTests {
    GameObject root;
    [TearDown] public void TearDown() { if (root) Object.Destroy(root); SandboxSettings.PropsStay = true; }

    [UnityTest] public IEnumerator ReleasedPropStaysInTheAir() {
        root = new GameObject("Props"); SandboxSettings.PropsStay = true;
        var stick = PropFactory.Spawn("Stick", new Vector3(0, 1.2f, 0), Quaternion.identity, root.transform).GetComponent<Grabbable>();
        stick.OnGrabbed(); stick.OnReleased();
        var start = stick.transform.position;
        for (int i = 0; i < 72; i++) yield return new WaitForFixedUpdate();
        Assert.Less(Vector3.Distance(stick.transform.position, start), 1e-3f, "frozen prop must not fall");
    }

    [UnityTest] public IEnumerator RopeHangsWithoutBreaking() {
        root = new GameObject("Props");
        var rope = PropFactory.Spawn("Rope", new Vector3(0, 1.5f, 0), Quaternion.identity, root.transform);
        for (int i = 0; i < 144; i++) yield return new WaitForFixedUpdate();
        var segs = rope.GetComponentsInChildren<Rigidbody>().OrderBy(r => r.name.Length).ThenBy(r => r.name).ToArray();
        foreach (var r in segs) Assert.IsFalse(float.IsNaN(r.position.x));
        float span = Vector3.Distance(segs.First().position, segs.Last().position);
        Assert.Less(span, 12 * .08f * 1.2f, "rope stretched apart");
        Assert.Greater(span, .3f, "rope collapsed");
    }
}
}
