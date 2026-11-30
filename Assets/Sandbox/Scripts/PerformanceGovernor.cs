using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR;

namespace QuestSandbox {
// Keeps the app at 72 Hz on Quest:
//  - Fixed foveated rendering level (lower resolution in the periphery; large GPU saving).
//  - Dynamic resolution: lowers XRSettings.renderViewportScale in 5% steps (min 70%) when frames run
//    long for 1.5 s, and restores it after 3 s of headroom. No texture reallocation, so no hitches.
public sealed class PerformanceGovernor : MonoBehaviour {
    const float Target = 1f / SandboxSettings.TargetFrameRate;
    public float Scale { get; private set; } = 1f;
    float avg = Target, slowFor, fastFor, nextFoveation;
    readonly List<XRDisplaySubsystem> displays = new List<XRDisplaySubsystem>();

    void Update() {
        float dt = Time.unscaledDeltaTime;
        avg = Mathf.Lerp(avg, dt, .05f);
        if (Time.unscaledTime > nextFoveation) { nextFoveation = Time.unscaledTime + 1f; ApplyFoveation(); }
        if (!SandboxSettings.AutoResolution) { SetScale(1f); return; }
        if (avg > Target * 1.08f) { slowFor += dt; fastFor = 0; } else if (avg < Target * .85f) { fastFor += dt; slowFor = 0; } else { slowFor = fastFor = 0; }
        if (slowFor > 1.5f) { SetScale(Scale - .05f); slowFor = 0; }
        if (fastFor > 3f) { SetScale(Scale + .05f); fastFor = 0; }
    }

    void SetScale(float s) {
        s = Mathf.Clamp(s, .8f, 1f);   // below 80% the image turns visibly soft
        if (Mathf.Approximately(s, Scale)) return;
        Scale = s; XRSettings.renderViewportScale = s;
    }

    void ApplyFoveation() {
        displays.Clear(); SubsystemManager.GetSubsystems(displays);
        foreach (var d in displays) if (d.running) d.foveatedRenderingLevel = SandboxSettings.Foveation;
    }

    public string Status() => $"res {Scale * 100:F0}%{(SandboxSettings.AutoResolution ? " auto" : "")}, foveation {SandboxSettings.Foveation * 100:F0}%";
}
}
