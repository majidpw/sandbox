// Signature stubs of the VaM / SimpleJSON API surface used by QuestExport.cs, for an offline C#
// syntax and Unity-API check only. They are written from VaM's public plugin API as commonly used
// by community plugins and are NOT authoritative: only loading the plugin in VaM proves them.
#pragma warning disable
using System.Collections.Generic;
using UnityEngine;
namespace SimpleJSON {
  public class JSONNode { public virtual JSONNode this[string k] { get { return null; } set { } } public virtual int Count { get { return 0; } }
    public virtual int AsInt { get; set; } public virtual float AsFloat { get; set; } public virtual void Add(JSONNode n) { }
    public static implicit operator JSONNode(string s) { return null; } public static implicit operator string(JSONNode n) { return null; } public virtual bool AsBool { get; set; } }
  public class JSONClass : JSONNode { }
  public static class JSON { public static JSONNode Parse(string s) { return null; } }
  public class JSONArray : JSONNode { }
  public class JSONData : JSONNode { public JSONData(float f) { } public JSONData(string s) { } public JSONData(int i) { } }
}
namespace MVR.FileManagementSecure { public static class FileManagerSecure { public static void CreateDirectory(string p) { } public static void WriteAllText(string p, string t) { } public static bool FileExists(string p) { return false; } public static string ReadAllText(string p) { return null; } public static void DeleteFile(string p) { } public static void WriteAllBytes(string p, byte[] b) { } } }
public class JSONStorableUrl : JSONStorableParam { public string val; }
public class JSONStorable : MonoBehaviour { public JSONStorableUrl GetUrlJSONParam(string n) { return null; } public void CallAction(string n) { } }
public class Atom : MonoBehaviour { public string type; public string uid; public JSONStorable GetStorableByID(string id) { return null; } }
public class SuperController : MonoBehaviour { public static SuperController singleton; public bool isLoading; public static void LogMessage(string s) { } public static void LogError(string s) { }
  public System.Collections.IEnumerator AddAtomByType(string type, string id) { return null; } public Atom GetAtomByUid(string uid) { return null; } public List<Atom> GetAtoms() { return null; } public void Load(string path) { } }
public class JSONStorableParam { }
public class JSONStorableString : JSONStorableParam { public JSONStorableString(string n, string v) { } public string val; }
public class JSONStorableFloat : JSONStorableParam { public JSONStorableFloat(string n, float v, float min, float max, bool constrain = true, bool interactable = true) { } public float val; }
public class JSONStorableBool : JSONStorableParam { public JSONStorableBool(string n, bool v) { } public bool val; }
public class ButtonClickedEvent { public void AddListener(UnityEngine.Events.UnityAction a) { } }
public class StubButton { public ButtonClickedEvent onClick = new ButtonClickedEvent(); }
public class UIDynamic : MonoBehaviour { }
public class UIDynamicButton : UIDynamic { public StubButton button; }  // UnityEngine.UI.Button in VaM
public class MVRScript : MonoBehaviour {
  public Atom containingAtom; public virtual void Init() { }
  public UIDynamicButton CreateButton(string label, bool rightSide = false) { return null; }
  public UIDynamic CreateTextField(JSONStorableString s, bool rightSide = false) { return null; }
  public UIDynamic CreateSlider(JSONStorableFloat s, bool rightSide = false) { return null; }
  public UIDynamic CreateToggle(JSONStorableBool s, bool rightSide = false) { return null; } }
public class DAZBone : MonoBehaviour { }
public class DAZMesh : MonoBehaviour { public Material[] materials; public Mesh baseMesh, uvMappedMesh, morphedUVMappedMesh; }  // confirmed by VaM 1.22 compiler output (no morphedBaseMesh)
public class DAZSkinV2 : MonoBehaviour { public DAZMesh dazMesh; public Material[] GPUmaterials; }  // NOT yet confirmed on VaM 1.22
