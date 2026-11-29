using System;
using System.IO;
using System.Text;
using System.Linq;
using System.Threading.Tasks;
using GLTFast;
using Newtonsoft.Json.Linq;
using UnityEngine;
namespace QuestSandbox {
public sealed class LocalModels : MonoBehaviour {
    public string Folder=>Path.Combine(Application.persistentDataPath,"Models");
    public GameObject Current {get;private set;}
    GltfImport importer;
    public bool Busy {get;private set;}
    public string[] List(){Directory.CreateDirectory(Folder);var sample=Path.Combine(Folder,"Robot.glb");if(!File.Exists(sample)){var asset=Resources.Load<TextAsset>("Robot");if(asset)File.WriteAllBytes(sample,asset.bytes);}return Directory.GetFiles(Folder,"*.glb").OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToArray();}
    // Accept self-contained binary glTF only: no external URI, executable content or remote asset fetch.
    public static void Check(byte[] bytes){
        if(bytes.Length<20 || BitConverter.ToUInt32(bytes,0)!=0x46546C67 || BitConverter.ToUInt32(bytes,4)!=2 || BitConverter.ToUInt32(bytes,8)!=bytes.Length)throw new InvalidDataException("Invalid GLB v2 header");
        uint len=BitConverter.ToUInt32(bytes,12); if(len>bytes.Length-20 || len>16*1024*1024 || BitConverter.ToUInt32(bytes,16)!=0x4E4F534A)throw new InvalidDataException("Invalid GLB JSON chunk");
        var json=JObject.Parse(Encoding.UTF8.GetString(bytes,20,(int)len).TrimEnd('\0',' '));
        foreach(var p in json.Descendants().OfType<JProperty>())if(p.Name=="uri" && !(p.Value.Type==JTokenType.String && p.Value.ToString().StartsWith("data:",StringComparison.Ordinal)))throw new InvalidDataException("External URI blocked; export a self-contained GLB.");
    }
    public async Task<string> Load(string path,Vector3 position,Quaternion rotation,bool ragdoll,bool active=false){
        if(Busy)return "Import in progress"; Busy=true; GltfImport next=null;GameObject candidate=null;
        try{
            if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),Path.GetFullPath(Folder),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Model must be in the local library");
            var info=new FileInfo(path);if(info.Length>100*1024*1024)throw new InvalidDataException("GLB exceeds prototype 100 MB limit");
            var data=File.ReadAllBytes(path);Check(data);
            next=new GltfImport(); if(!await next.LoadGltfBinary(data))throw new InvalidDataException("glTFast could not read the file");
            candidate=new GameObject(Path.GetFileNameWithoutExtension(path));candidate.transform.SetPositionAndRotation(position,rotation);
            if(!await next.InstantiateMainSceneAsync(candidate.transform))throw new InvalidDataException("Scene instantiation failed");
            var rs=candidate.GetComponentsInChildren<Renderer>(); if(rs.Length==0)throw new InvalidDataException("No renderers in imported scene");
            Bounds b=rs[0].bounds;foreach(var r in rs)b.Encapsulate(r.bounds);
            if(b.size.y<.001f||b.size.y>10)throw new InvalidDataException("Unexpected model scale; export in metres");
            candidate.transform.position+=new Vector3(0,position.y-b.min.y,0);
            string note="Static display; enable ragdoll then reload for supported rigs.";
            if(ragdoll)RigPhysics.TryAttach(candidate,out note,active);
            Clear(); Current=candidate;importer=next;candidate=null;next=null;return Path.GetFileName(path)+"\n"+note;
        }catch(Exception e){if(candidate)Destroy(candidate);next?.Dispose();return "Import failed: "+e.Message;}finally{Busy=false;}
    }
    public void Clear(){if(Current){Current.SetActive(false);Destroy(Current);}Current=null;importer?.Dispose();importer=null;}
    void OnDestroy()=>Clear();
}
}
