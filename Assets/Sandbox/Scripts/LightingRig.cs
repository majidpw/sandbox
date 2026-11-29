using UnityEngine;
using UnityEngine.Rendering;

namespace QuestSandbox {
// Character lighting for mixed reality on Quest (Built-in pipeline, forward rendering):
//  - Key light: directional, per-pixel (normal maps, specular), optional soft shadows.
//  - Fill + rim: directional "Not Important" lights, evaluated per-vertex/SH in the base pass,
//    so no ForwardAdd shader pass (and its variants/draw calls) is needed.
//  - Trilight ambient (sky / equator / ground) instead of flat grey.
//  - A small generated reflection cubemap so PBR skin, eyes and hair get specular highlights
//    (passthrough has no skybox, so the default reflection would be black).
// Presets approximate common rooms; "follow" keeps the key light coming from behind the viewer.
public sealed class LightingRig : MonoBehaviour {
    public struct Preset {
        public string Name; public Color Key, Fill, Rim, Sky, Equator, Ground; public float KeyIntensity, FillIntensity, RimIntensity, KeyPitch, KeyYaw;
    }
    public static readonly Preset[] Presets = {
        new Preset{Name="Studio", Key=new Color(1f,.97f,.92f), Fill=new Color(.75f,.82f,1f), Rim=new Color(1f,.95f,.9f), Sky=new Color(.55f,.58f,.62f), Equator=new Color(.42f,.41f,.40f), Ground=new Color(.22f,.2f,.19f), KeyIntensity=1.15f, FillIntensity=.45f, RimIntensity=.7f, KeyPitch=35, KeyYaw=-30},
        new Preset{Name="Warm room", Key=new Color(1f,.86f,.7f), Fill=new Color(.9f,.8f,.72f), Rim=new Color(1f,.8f,.6f), Sky=new Color(.5f,.45f,.4f), Equator=new Color(.45f,.38f,.32f), Ground=new Color(.25f,.2f,.16f), KeyIntensity=1.0f, FillIntensity=.4f, RimIntensity=.45f, KeyPitch=40, KeyYaw=-45},
        new Preset{Name="Daylight", Key=new Color(1f,.98f,.95f), Fill=new Color(.7f,.8f,1f), Rim=new Color(.9f,.95f,1f), Sky=new Color(.62f,.7f,.8f), Equator=new Color(.5f,.52f,.55f), Ground=new Color(.3f,.29f,.27f), KeyIntensity=1.35f, FillIntensity=.5f, RimIntensity=.5f, KeyPitch=55, KeyYaw=-20},
        new Preset{Name="Dim", Key=new Color(1f,.9f,.8f), Fill=new Color(.6f,.65f,.8f), Rim=new Color(.8f,.85f,1f), Sky=new Color(.25f,.26f,.3f), Equator=new Color(.2f,.2f,.22f), Ground=new Color(.1f,.1f,.1f), KeyIntensity=.7f, FillIntensity=.25f, RimIntensity=.4f, KeyPitch=30, KeyYaw=-60},
    };
    Light key, fill, rim; Transform viewer; int preset; float exposure = 1f; bool follow = true, shadows;
    Cubemap reflection;
    public string Status => $"{Presets[preset].Name}, {exposure * 100:F0}%{(shadows ? ", shadows" : "")}{(follow ? ", follows you" : "")}";

    public void Init(Transform viewerCamera) {
        viewer = viewerCamera;
        key = MakeLight("Key light", LightRenderMode.ForcePixel);
        fill = MakeLight("Fill light", LightRenderMode.ForceVertex);
        rim = MakeLight("Rim light", LightRenderMode.ForceVertex);
        QualitySettings.pixelLightCount = 1;        // key light; raised while hand-held flashlights are on
        QualitySettings.shadowDistance = 4f;        // character-scale shadows, cheap on Quest
        QualitySettings.shadowCascades = 1;
        QualitySettings.shadowResolution = ShadowResolution.Medium;
        QualitySettings.shadowProjection = ShadowProjection.StableFit;
        RenderSettings.ambientMode = AmbientMode.Trilight;
        RenderSettings.fog = false;
        reflection = BuildReflection();
        RenderSettings.defaultReflectionMode = DefaultReflectionMode.Custom;
        RenderSettings.customReflectionTexture = reflection;
        RenderSettings.reflectionIntensity = .8f;
        preset = Mathf.Clamp(PlayerPrefs.GetInt("light_preset", 0), 0, Presets.Length - 1);
        exposure = Mathf.Clamp(PlayerPrefs.GetFloat("light_exposure", 1f), .3f, 2f);
        shadows = PlayerPrefs.GetInt("light_shadows", 0) == 1;
        follow = PlayerPrefs.GetInt("light_follow", 1) == 1;
        Apply();
    }

    Light MakeLight(string name, LightRenderMode mode) {
        var l = new GameObject(name).AddComponent<Light>();
        l.transform.SetParent(transform, false); l.type = LightType.Directional; l.renderMode = mode; l.shadows = LightShadows.None;
        return l;
    }

    public int PresetIndex => preset; public float Exposure => exposure; public bool Shadows => shadows; public bool Follow => follow;
    public void SetState(int p, float e, bool sh, bool f) { preset = Mathf.Clamp(p, 0, Presets.Length - 1); exposure = Mathf.Clamp(e, .3f, 2f); shadows = sh; follow = f; Save(); Apply(); }
    public string NextPreset() { preset = (preset + 1) % Presets.Length; Save(); Apply(); return "Lighting: " + Status; }
    public string Brighter(float step) { exposure = Mathf.Clamp(exposure + step, .3f, 2f); Save(); Apply(); return "Lighting: " + Status; }
    public string ToggleShadows() { shadows = !shadows; Save(); Apply(); return "Lighting: " + Status + (shadows ? " (costs GPU time)" : ""); }
    public string ToggleFollow() { follow = !follow; Save(); Apply(); return "Lighting: " + Status; }

    void Save() {
        PlayerPrefs.SetInt("light_preset", preset); PlayerPrefs.SetFloat("light_exposure", exposure);
        PlayerPrefs.SetInt("light_shadows", shadows ? 1 : 0); PlayerPrefs.SetInt("light_follow", follow ? 1 : 0); PlayerPrefs.Save();
    }

    void Apply() {
        var p = Presets[preset];
        key.color = p.Key; key.intensity = p.KeyIntensity * exposure;
        fill.color = p.Fill; fill.intensity = p.FillIntensity * exposure;
        rim.color = p.Rim; rim.intensity = p.RimIntensity * exposure;
        key.shadows = shadows ? LightShadows.Soft : LightShadows.None; key.shadowStrength = .7f; key.shadowBias = .03f; key.shadowNormalBias = .25f;
        QualitySettings.shadows = shadows ? ShadowQuality.All : ShadowQuality.Disable;
        RenderSettings.ambientSkyColor = p.Sky * exposure; RenderSettings.ambientEquatorColor = p.Equator * exposure; RenderSettings.ambientGroundColor = p.Ground * exposure;
        Orient();
    }

    void LateUpdate() {
        if (follow) Orient();
        // Key light + switched-on flashlights are per-pixel; cap at 3 for Quest frame time.
        int on = 0; foreach (var h in HandLight.Active) if (h && h.On) on++;
        QualitySettings.pixelLightCount = Mathf.Min(3, 1 + on);
    }

    // Key from above and to one side of the viewer, fill from the opposite side, rim from behind the subject.
    void Orient() {
        var p = Presets[preset];
        float yaw = 0;
        if (follow && viewer) { var f = viewer.forward; f.y = 0; if (f.sqrMagnitude > 1e-4f) yaw = Quaternion.LookRotation(f).eulerAngles.y; }
        key.transform.rotation = Quaternion.Euler(p.KeyPitch, yaw + p.KeyYaw, 0);
        fill.transform.rotation = Quaternion.Euler(15, yaw - p.KeyYaw * 1.5f, 0);
        rim.transform.rotation = Quaternion.Euler(25, yaw + 180 + p.KeyYaw * .3f, 0);
    }

    // Neutral studio-like gradient cubemap: bright soft top, mid horizon, dark floor.
    static Cubemap BuildReflection() {
        const int size = 16;
        var cube = new Cubemap(size, TextureFormat.RGBA32, false) { name = "Generated reflection" };
        var top = new Color(.85f, .86f, .88f); var mid = new Color(.45f, .45f, .46f); var bottom = new Color(.12f, .11f, .1f);
        var pixels = new Color[size * size];
        foreach (CubemapFace face in new[] { CubemapFace.PositiveX, CubemapFace.NegativeX, CubemapFace.PositiveY, CubemapFace.NegativeY, CubemapFace.PositiveZ, CubemapFace.NegativeZ }) {
            for (int y = 0; y < size; y++) for (int x = 0; x < size; x++) {
                float u = (x + .5f) / size * 2 - 1, v = (y + .5f) / size * 2 - 1;
                Vector3 d = face switch {
                    CubemapFace.PositiveX => new Vector3(1, -v, -u), CubemapFace.NegativeX => new Vector3(-1, -v, u),
                    CubemapFace.PositiveY => new Vector3(u, 1, v), CubemapFace.NegativeY => new Vector3(u, -1, -v),
                    CubemapFace.PositiveZ => new Vector3(u, -v, 1), _ => new Vector3(-u, -v, -1) };
                float h = d.normalized.y;
                pixels[y * size + x] = h >= 0 ? Color.Lerp(mid, top, Mathf.SmoothStep(0, 1, h)) : Color.Lerp(mid, bottom, Mathf.SmoothStep(0, 1, -h));
            }
            cube.SetPixels(pixels, face);
        }
        cube.Apply(false, true);
        return cube;
    }
}
}
