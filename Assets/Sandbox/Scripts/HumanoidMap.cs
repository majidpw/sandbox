using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace QuestSandbox {
// Shared, name-based humanoid bone discovery used by physics, pose, gaze and IK.
// Supports common Mixamo, Blender/Rigify-export, DAZ-style and VRM-style names.
public enum Body { Hips, Spine, Chest, Head, LeftUpperArm, LeftForearm, RightUpperArm, RightForearm, LeftThigh, LeftShin, RightThigh, RightShin }

public sealed class HumanoidMap {
    public const int BodyCount = 12;
    static readonly string[][] Aliases = {
        new[]{"hips","hip","pelvis","root_pelvis","jhips"}, // DAZ/VaM: "hip" is the root that carries both pelvis and abdomen
        new[]{"spine","abdomen","spine01","spinelower","abdomenlower","jspine"},
        new[]{"chest","spine1","spine2","spine02","abdomen2","abdomenupper","chestlower","upperchest","jchest"},
        new[]{"head","jhead"},
        new[]{"leftarm","lshldr","leftupperarm","upperarml","larm","lshldrbend","upperarmleft","jbipcleftupperarm"},
        new[]{"leftforearm","lforearm","leftlowerarm","forearml","lowerarml","lforearmbend","forearmleft"},
        new[]{"rightarm","rshldr","rightupperarm","upperarmr","rarm","rshldrbend","upperarmright","jbipcrightupperarm"},
        new[]{"rightforearm","rforearm","rightlowerarm","forearmr","lowerarmr","rforearmbend","forearmright"},
        new[]{"leftupleg","lthigh","leftupperleg","thighl","lthighbend","thighleft","leftthigh"},
        new[]{"leftleg","lshin","leftlowerleg","shinl","calfl","lshin","shinleft","leftshin","leftknee"},
        new[]{"rightupleg","rthigh","rightupperleg","thighr","rthighbend","thighright","rightthigh"},
        new[]{"rightleg","rshin","rightlowerleg","shinr","calfr","rshin","shinright","rightshin","rightknee"},
    };
    public static readonly int[] Parent = {-1,0,1,2,2,4,2,6,0,8,0,10};
    public static readonly int[] End = {1,2,3,-1,5,-1,7,-1,9,-1,11,-1};
    static readonly string[] NeckAliases = {"neck","neck1","neck01","neckupper","neckLower","jneck"};
    static readonly string[] LeftEyeAliases = {"lefteye","eyel","leye","eyeleft","lefteyeball"};
    static readonly string[] RightEyeAliases = {"righteye","eyer","reye","eyeright","righteyeball"};
    static readonly string[] LeftHandAliases = {"lefthand","lhand","handl","handleft"};
    static readonly string[] RightHandAliases = {"righthand","rhand","handr","handright"};

    public readonly Transform[] Bones = new Transform[BodyCount];
    public Transform Neck, LeftEye, RightEye, LeftHand, RightHand;
    public Transform[] AllBones { get; private set; } = System.Array.Empty<Transform>();
    public bool Complete => Bones.All(b => b) && Bones.Distinct().Count() == BodyCount;
    public Transform this[Body b] => Bones[(int)b];

    public static string Norm(string name) {
        var s = new string(name.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray());
        foreach (var prefix in new[]{"mixamorig","bip01","bip001","characterbase","armature","def"})
            if (s.StartsWith(prefix) && s.Length > prefix.Length) s = s.Substring(prefix.Length);
        return s;
    }

    public static HumanoidMap Build(GameObject root) {
        var map = new HumanoidMap();
        var bones = root.GetComponentsInChildren<SkinnedMeshRenderer>(true).SelectMany(r => r.bones).Where(b => b).Distinct().ToArray();
        map.AllBones = bones;
        if (bones.Length == 0) return map;
        var byName = new Dictionary<string, Transform>();
        foreach (var b in bones) { var k = Norm(b.name); if (!byName.ContainsKey(k)) byName[k] = b; }
        Transform Find(IEnumerable<string> aliases) { foreach (var a in aliases) if (byName.TryGetValue(Norm(a), out var t)) return t; return null; }
        for (int i = 0; i < BodyCount; i++) map.Bones[i] = Find(Aliases[i]);
        map.Neck = Find(NeckAliases);
        map.LeftEye = Find(LeftEyeAliases); map.RightEye = Find(RightEyeAliases);
        map.LeftHand = Find(LeftHandAliases); map.RightHand = Find(RightHandAliases);
        return map;
    }

    public string Describe() {
        var missing = Enumerable.Range(0, BodyCount).Where(i => !Bones[i]).Select(i => ((Body)i).ToString()).ToArray();
        return missing.Length == 0 ? "All 12 core bones recognized." : "Missing bones: " + string.Join(", ", missing);
    }
}
}
