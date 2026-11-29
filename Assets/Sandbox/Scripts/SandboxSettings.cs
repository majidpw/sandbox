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
    public static bool ShowHandProxies {
        get => proxies ??= PlayerPrefs.GetInt("proxies", 1) == 1;
        set { proxies = value; PlayerPrefs.SetInt("proxies", value ? 1 : 0); PlayerPrefs.Save(); }
    }
}
}
