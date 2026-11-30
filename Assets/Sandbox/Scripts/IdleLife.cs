using System.Collections.Generic;
using UnityEngine;

namespace QuestSandbox {
// Subtle "alive" behaviour, very low cost:
//  - Blinking through blend shapes named like blink / eyes closed / eyelids (if the model has them).
//  - Breathing: tiny chest/spine scale-free rotation on static models; a "breath" blend shape if present.
//  - Eye micro-movements (saccades) when gaze is neutral, on eye bones.
//  - Body idle: breathing in spine/chest, slow weight shift, relaxed arm sway, head drift and an
//    occasional glance. Physics rigs get it as small additive joint-drive targets
//    (RagdollController.SetIdle); static rigs get the same offsets on the bones (undone each frame,
//    so poses set by other components are kept).
// Never moves dynamic rigidbodies directly.
public sealed class IdleLife : MonoBehaviour {
    readonly List<(SkinnedMeshRenderer r, int i)> blink = new List<(SkinnedMeshRenderer, int)>(), breath = new List<(SkinnedMeshRenderer, int)>();
    HumanoidMap map; Transform chest, leftEye, rightEye; Quaternion chestRest, leftRest, rightRest;
    bool staticModel; float nextBlink, blinkT = -1, nextSaccade; Vector2 saccade, saccadeTarget;
    CharacterDirection direction; RagdollController rag;
    readonly Quaternion[] applied = new Quaternion[HumanoidMap.BodyCount];
    bool cleared; float seed, nextGlance, glanceEnd; Vector2 glance, glanceNow, glanceTarget;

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
        rag = GetComponent<RagdollController>(); seed = Random.Range(0f, 100f); nextGlance = Time.time + Random.Range(4f, 9f);
        for (int i = 0; i < applied.Length; i++) applied[i] = Quaternion.identity;
    }

    void LateUpdate() {
        if (!SandboxSettings.IdleLife) {
            if (!cleared) { for (int i = 0; i < applied.Length; i++) Set((Body)i, Quaternion.identity); cleared = true; }
            return;
        }
        cleared = false;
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
        BodyIdle(t, breathe);
        // Saccades only while gaze is neutral (CharacterDirection owns eyes otherwise).
        if (!direction) direction = GetComponent<CharacterDirection>();
        bool gazeFree = !direction || direction.Gaze == CharacterDirection.GazeMode.Neutral;
        if (gazeFree && (leftEye || rightEye)) {
            if (t >= nextSaccade) { saccadeTarget = Random.insideUnitCircle * 4f; nextSaccade = t + Random.Range(.6f, 2.2f); }
            saccade = Vector2.Lerp(saccade, saccadeTarget, 1 - Mathf.Exp(-25f * Time.deltaTime));
            // Eyes lead a gaze shift, the head follows (head-eye coordination): the eyes jump to the new
            // target at once and recentre as the slower head catches up.
            var lead = Vector2.ClampMagnitude(glanceTarget - glanceNow, 12f);
            var q = Quaternion.Euler(saccade.y + lead.y * .8f, saccade.x + lead.x * .8f, 0);
            if (leftEye) leftEye.localRotation = leftRest * q;
            if (rightEye) rightEye.localRotation = rightRest * q;
        }
    }


    // Slow, low-amplitude motion from Perlin noise: reads as a person standing, not a looping animation.
    float N(float t, float k) => Mathf.PerlinNoise(seed + k, t) * 2f - 1f;

    void BodyIdle(float t, float breathe) {
        bool gazeFree = !direction || direction.Gaze == CharacterDirection.GazeMode.Neutral;
        if (t >= nextGlance) {
            glance = new Vector2(Random.Range(-25f, 25f), Random.Range(-8f, 6f)); glanceEnd = t + Random.Range(1.2f, 2.5f); nextGlance = t + Random.Range(5f, 11f);
            if (blink.Count > 0 && blinkT < 0 && Random.value < .6f) blinkT = 0;   // people often blink with a large gaze shift
        }
        var g = t < glanceEnd ? glance : Vector2.zero;
        // A hand coming close to the face draws a look (bounded, eased; gaze modes still take priority).
        var head = map != null ? map[Body.Head] : null;
        if (head) {
            Vector3? near = null; float best = .7f;
            foreach (var h in HandContacts.All) { var p = h ? h.PalmPosition : null; if (p.HasValue) { float d = Vector3.Distance(p.Value, head.position); if (d < best) { best = d; near = p; } } }
            if (near.HasValue) {
                var local = transform.InverseTransformDirection(near.Value - head.position);
                float yaw = Mathf.Clamp(Mathf.Atan2(local.x, local.z) * Mathf.Rad2Deg, -35f, 35f);
                float pitch = Mathf.Clamp(-Mathf.Asin(Mathf.Clamp(local.normalized.y, -1f, 1f)) * Mathf.Rad2Deg, -20f, 20f);
                if (local.z > -.05f) g = new Vector2(yaw, pitch);
            }
        }
        glanceTarget = g;
        glanceNow = Vector2.Lerp(glanceNow, g, 1 - Mathf.Exp(-2.5f * Time.deltaTime));
        float slow = t * .08f, mid = t * .23f, fast = t * .5f;
        // Weight shift: the body sways over one leg, that knee straightens and the other bends a little.
        float shift = N(slow, 1);                                        // -1 .. 1: left .. right
        float softL = Mathf.Max(0, shift) * 7f + 1.5f, softR = Mathf.Max(0, -shift) * 7f + 1.5f;
        Set(Body.Hips, Quaternion.Euler(N(slow, 2) * 2f, N(slow, 3) * 3f, shift * 3.5f));
        Set(Body.Spine, Quaternion.Euler(-breathe * 2.4f + N(mid, 4) * 1.2f, N(slow, 5) * 2.5f, -shift * 2.5f));
        Set(Body.Chest, Quaternion.Euler(-breathe * 3.6f, N(mid, 6) * 2f, -shift * 1.2f));
        if (gazeFree) Set(Body.Head, Quaternion.Euler(glanceNow.y + N(mid, 7) * 4f, glanceNow.x + N(mid, 8) * 7f, N(slow, 9) * 3f + shift * 2f));
        Set(Body.LeftThigh, Quaternion.Euler(-softL * .5f, 0, 0));
        Set(Body.LeftShin, Quaternion.Euler(softL, 0, 0));
        Set(Body.RightThigh, Quaternion.Euler(-softR * .5f, 0, 0));
        Set(Body.RightShin, Quaternion.Euler(softR, 0, 0));
        // Arms: relaxed swing that follows breathing and the weight shift, plus small fidgets.
        Set(Body.LeftUpperArm, Quaternion.Euler(N(mid, 10) * 5f + shift * 2f, N(fast, 16) * 1.5f, N(mid, 11) * 3.5f + breathe * 1.5f));
        Set(Body.RightUpperArm, Quaternion.Euler(N(mid, 12) * 5f - shift * 2f, N(fast, 17) * 1.5f, -N(mid, 13) * 3.5f - breathe * 1.5f));
        Set(Body.LeftForearm, Quaternion.Euler(N(mid, 14) * 6f + 3f, 0, 0));
        Set(Body.RightForearm, Quaternion.Euler(N(mid, 15) * 6f + 3f, 0, 0));
    }

    void Set(Body b, Quaternion offset) {
        int i = (int)b;
        if (rag) { if (rag.Driven) rag.SetIdle(b, offset); return; }
        if (!staticModel || map == null) return;
        var bone = map[b]; if (!bone) return;
        bone.localRotation = bone.localRotation * Quaternion.Inverse(applied[i]) * offset;   // replace last frame's offset only
        applied[i] = offset;
    }
}
}
