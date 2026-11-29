using System.Collections.Generic;
using UnityEngine;

namespace QuestSandbox {
// Subtle "alive" behaviour, very low cost:
//  - Blinking through blend shapes named like blink / eyes closed / eyelids (if the model has them).
//  - Breathing: tiny chest/spine scale-free rotation on static models; a "breath" blend shape if present.
//  - Eye micro-movements (saccades) when gaze is neutral, on eye bones.
// Never moves dynamic rigidbodies: on physics models only blend shapes and eye bones are touched.
public sealed class IdleLife : MonoBehaviour {
    readonly List<(SkinnedMeshRenderer r, int i)> blink = new List<(SkinnedMeshRenderer, int)>(), breath = new List<(SkinnedMeshRenderer, int)>();
    HumanoidMap map; Transform chest, leftEye, rightEye; Quaternion chestRest, leftRest, rightRest;
    bool staticModel; float nextBlink, blinkT = -1, nextSaccade; Vector2 saccade, saccadeTarget;
    CharacterDirection direction;

    void Start() {
        map = HumanoidMap.Build(gameObject);
        staticModel = GetComponentsInChildren<Rigidbody>().Length == 0;
        chest = map[Body.Chest]; leftEye = map.LeftEye; rightEye = map.RightEye;
        if (chest) chestRest = chest.localRotation;
        if (leftEye) leftRest = leftEye.localRotation;
        if (rightEye) rightRest = rightEye.localRotation;
        foreach (var r in GetComponentsInChildren<SkinnedMeshRenderer>(true)) {
            if (!r.sharedMesh) continue;
            for (int i = 0; i < r.sharedMesh.blendShapeCount; i++) {
                var n = r.sharedMesh.GetBlendShapeName(i).ToLowerInvariant().Replace(" ", "");
                if (n.Contains("blink") || n.Contains("eyesclosed") || n.Contains("eyeclose") || n.Contains("eyelidsclose")) blink.Add((r, i));
                else if (n.Contains("breath")) breath.Add((r, i));
            }
        }
        nextBlink = Time.time + Random.Range(2f, 5f);
    }

    void LateUpdate() {
        if (!SandboxSettings.IdleLife) return;
        float t = Time.time;
        // Blink: 0.12 s close, 0.15 s open, every 2-6 s.
        if (blink.Count > 0) {
            if (blinkT < 0 && t >= nextBlink) blinkT = 0;
            if (blinkT >= 0) {
                blinkT += Time.deltaTime;
                float w = blinkT < .12f ? blinkT / .12f : Mathf.Clamp01(1 - (blinkT - .12f) / .15f);
                foreach (var (r, i) in blink) r.SetBlendShapeWeight(i, w * 100f);
                if (blinkT > .27f) { blinkT = -1; nextBlink = t + Random.Range(2f, 6f); }
            }
        }
        float breathe = (Mathf.Sin(t * 2f * Mathf.PI / 4.2f) + 1) * .5f; // ~14 breaths per minute
        foreach (var (r, i) in breath) r.SetBlendShapeWeight(i, breathe * 35f);
        if (staticModel && chest) chest.localRotation = chestRest * Quaternion.Euler(-breathe * 1.2f, 0, 0);
        // Saccades only while gaze is neutral (CharacterDirection owns eyes otherwise).
        if (!direction) direction = GetComponent<CharacterDirection>();
        bool gazeFree = !direction || direction.Gaze == CharacterDirection.GazeMode.Neutral;
        if (gazeFree && (leftEye || rightEye)) {
            if (t >= nextSaccade) { saccadeTarget = Random.insideUnitCircle * 4f; nextSaccade = t + Random.Range(.6f, 2.2f); }
            saccade = Vector2.Lerp(saccade, saccadeTarget, 1 - Mathf.Exp(-25f * Time.deltaTime));
            var q = Quaternion.Euler(saccade.y, saccade.x, 0);
            if (leftEye) leftEye.localRotation = leftRest * q;
            if (rightEye) rightEye.localRotation = rightRest * q;
        }
    }
}
}
