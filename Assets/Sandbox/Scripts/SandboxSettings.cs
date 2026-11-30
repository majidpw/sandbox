using UnityEngine;

namespace QuestSandbox {
// Persistent user settings and mobile performance budgets (Quest 3/3S, 72 Hz target).
public static class SandboxSettings {
    public const int TargetFrameRate = 72;
    public const int MaxSpringJoints = 96;      // hair/cloth secondary-motion particles across the model
    public const int MaxImportTriangles = 300000; // above this, physics/secondary motion stay off
    public const int SolverIterations = 10;
    public const float MaxModelMegabytes = 100;

    static float? muscle; static bool? secondary, autoRecover, proxies;
    public static float MuscleStrength {
        get => muscle ??= PlayerPrefs.GetFloat("muscle", .6f);
        set { muscle = Mathf.Clamp01(value); PlayerPrefs.SetFloat("muscle", muscle.Value); PlayerPrefs.Save(); }
    }
    public static bool SecondaryMotion {
        get => secondary ??= PlayerPrefs.GetInt("secondary", 1) == 1;
        set { secondary = value; PlayerPrefs.SetInt("secondary", value ? 1 : 0); PlayerPrefs.Save(); }
    }
    public static bool AutoRecover {
        get => autoRecover ??= PlayerPrefs.GetInt("autorecover", 1) == 1;
        set { autoRecover = value; PlayerPrefs.SetInt("autorecover", value ? 1 : 0); PlayerPrefs.Save(); }
    }
    // Generic persisted values for the v0.6 features.
    static bool B(string k, bool d) { try { return PlayerPrefs.GetInt(k, d ? 1 : 0) == 1; } catch { return d; } }
    static void B(string k, bool v, bool _) { PlayerPrefs.SetInt(k, v ? 1 : 0); PlayerPrefs.Save(); }
    static float F(string k, float d) { try { return PlayerPrefs.GetFloat(k, d); } catch { return d; } }
    static void F(string k, float v, bool _) { PlayerPrefs.SetFloat(k, v); PlayerPrefs.Save(); }
    public const float MinScale = .85f, MaxScale = 1.15f;
    public static bool PropsStay { get => B("props_stay", true); set => B("props_stay", value, true); }
    public static bool IdleLife { get => B("idle_life", true); set => B("idle_life", value, true); }
    public static bool SoftTouch { get => B("soft_touch", true); set => B("soft_touch", value, true); }
    public static bool RealisticSkin { get => B("realistic_skin", true); set => B("realistic_skin", value, true); }
    public static bool AutoResolution { get => B("auto_res", true); set => B("auto_res", value, true); }
    public static float Foveation { get => F("foveation", .25f); set => F("foveation", Mathf.Clamp01(value), true); }
    public static float CharacterScale { get => F("char_scale", 1f); set => F("char_scale", Mathf.Clamp(value, MinScale, MaxScale), true); }
    // Calibrated floor height in tracking space (metres); NaN = not calibrated (use tracking floor y=0).
    public static float FloorHeight { get => F("floor_y", float.NaN); set => F("floor_y", value, true); }

    public static bool ShowHandProxies {
        get => proxies ??= PlayerPrefs.GetInt("proxies", 1) == 1;
        set { proxies = value; PlayerPrefs.SetInt("proxies", value ? 1 : 0); PlayerPrefs.Save(); }
    }
}
}
