using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace QuestSandbox {
// Save / load a complete setup (character, physics mode, height, placement, pose, gaze, outfit, hair,
// tints, aging, overlays, morphs, lighting, props) as JSON in persistentDataPath/Scenes/scene<N>.json.
[Serializable] public sealed class SceneData {
    public int version = 1;
    public string model; public string physicsMode; public float scale = 1f;
    public Vector3 position; public float yaw; public string pose = "Rest"; public string gaze = "Neutral";
    public string outfit = "Built-in", hair = "Built-in"; public int skinTone, hairColor; public float aging;
    public List<string> overlays = new List<string>();
    public List<string> morphNames = new List<string>(); public List<float> morphValues = new List<float>();
    public int lightPreset; public float lightExposure = 1f; public bool lightShadows, lightFollow = true;
    public List<PropData> props = new List<PropData>();
}

[Serializable] public sealed class PropData { public string kind; public Vector3 position; public Quaternion rotation; public bool frozen; }

public static class SceneStore {
    public static string Folder => Path.Combine(Application.persistentDataPath, "Scenes");
    public static string PathFor(int slot) => Path.Combine(Folder, $"scene{slot}.json");

    public static void Save(int slot, SceneData data) {
        Directory.CreateDirectory(Folder);
        var tmp = PathFor(slot) + ".tmp";
        File.WriteAllText(tmp, JsonUtility.ToJson(data, true));
        if (File.Exists(PathFor(slot))) File.Delete(PathFor(slot));
        File.Move(tmp, PathFor(slot));
    }

    public static SceneData Load(int slot) {
        var p = PathFor(slot);
        if (!File.Exists(p)) return null;
        var d = JsonUtility.FromJson<SceneData>(File.ReadAllText(p));
        if (d == null || d.version != 1) throw new InvalidDataException("Unsupported scene file");
        return d;
    }

    public static Dictionary<string, float> Morphs(SceneData d) {
        var m = new Dictionary<string, float>();
        for (int i = 0; i < Math.Min(d.morphNames.Count, d.morphValues.Count); i++) m[d.morphNames[i]] = d.morphValues[i];
        return m;
    }

    public static void SetMorphs(SceneData d, Dictionary<string, float> m) {
        d.morphNames.Clear(); d.morphValues.Clear();
        foreach (var kv in m) { d.morphNames.Add(kv.Key); d.morphValues.Add(kv.Value); }
    }
}
}
