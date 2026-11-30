using System.Collections.Generic;
using UnityEngine;

namespace QuestSandbox {
// Soft skin under touch. Feeds up to 8 contact points (fingertips or controller tips that are on/near
// the current character's skin) to QuestSandbox/Skin, which dents the skin around each point in the
// vertex shader and lets it spring back with a small damped wobble after release. Purely visual: no
// physics bodies are moved by this component.
public sealed class SkinTouch : MonoBehaviour {
    const int Slots = 8;
    const float TipRadius = .011f;          // fingertip
    const float Spread = .035f;             // how far around the tip the skin follows
    static readonly int PointsId = Shader.PropertyToID("_TouchPoints"), ParamsId = Shader.PropertyToID("_TouchParams"), CountId = Shader.PropertyToID("_TouchCount");
    readonly Vector4[] points = new Vector4[Slots], parms = new Vector4[Slots];
    struct Slot { public Vector3 pos; public float held, released, residual; public bool active; }
    readonly Slot[] slots = new Slot[Slots];
    readonly List<Vector3> tips = new List<Vector3>();
    readonly List<Bounds> skin = new List<Bounds>();
    public System.Func<GameObject> Character;

    void LateUpdate() {
        int count = 0;
        if (SandboxSettings.SoftTouch && Character != null) {
            var c = Character();
            skin.Clear();
            if (c) foreach (var r in c.GetComponentsInChildren<SkinnedMeshRenderer>()) {
                if (r.gameObject.name.StartsWith("cloth:") || r.gameObject.name.StartsWith("hair:")) continue;
                var b = r.bounds; b.Expand(.03f); skin.Add(b);
            }
            tips.Clear();
            foreach (var h in HandContacts.All) if (h) h.TouchPoints(tips);
            for (int i = 0; i < Slots; i++) slots[i].active = false;
            foreach (var p in tips) {
                bool near = false; foreach (var b in skin) if (b.Contains(p)) { near = true; break; }
                if (!near) continue;
                int best = -1; float bestD = .05f;                          // keep slot identity for the same finger
                for (int i = 0; i < Slots; i++) if (slots[i].held > 0 && !slots[i].active) { float d = Vector3.Distance(slots[i].pos, p); if (d < bestD) { bestD = d; best = i; } }
                if (best < 0) for (int i = 0; i < Slots; i++) if (slots[i].held <= 0 && slots[i].residual <= .0002f) { best = i; break; }
                if (best < 0) continue;
                slots[best].pos = p; slots[best].active = true; slots[best].held += Time.deltaTime; slots[best].released = 0;
            }
            for (int i = 0; i < Slots; i++) {
                ref var s = ref slots[i];
                float wobble = 0;
                if (!s.active && s.held > 0) { s.residual = Mathf.Min(.006f, .002f + s.held * .004f); s.held = 0; s.released = 0; }
                if (!s.active && s.residual > .0002f) {
                    s.released += Time.deltaTime;
                    wobble = s.residual * Mathf.Exp(-s.released * 7f) * Mathf.Cos(s.released * 32f);   // damped spring-back
                    if (s.released > .8f) s.residual = 0;
                }
                if (!s.active && Mathf.Abs(wobble) < 1e-5f) continue;
                points[count] = new Vector4(s.pos.x, s.pos.y, s.pos.z, TipRadius);
                parms[count] = new Vector4(s.active ? 1f : 0f, Spread, wobble, 0);
                count++;
            }
        }
        for (int i = count; i < Slots; i++) { points[i] = Vector4.zero; parms[i] = Vector4.zero; }
        Shader.SetGlobalVectorArray(PointsId, points);
        Shader.SetGlobalVectorArray(ParamsId, parms);
        Shader.SetGlobalInt(CountId, count);
    }
}
}
