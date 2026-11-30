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
    public string OutfitFolder=>Path.Combine(Folder,"Outfits");
    public string HairFolder=>Path.Combine(Folder,"Hair");
    public string OverlayFolder=>Path.Combine(Folder,"Overlays");
    public string CurrentPath {get;private set;}
    readonly System.Collections.Generic.List<GltfImport> attachmentImporters=new System.Collections.Generic.List<GltfImport>();
    public string[] ListIn(string folder)=>Glbs(folder);
    // Mipmaps + anisotropic filtering: without them skin/cloth textures shimmer and alias in VR.
    static readonly ImportSettings Import=new ImportSettings{GenerateMipMaps=true,AnisotropicFilterLevel=8};
    public GameObject Current {get;private set;}
    GltfImport importer;
    public bool Busy {get;private set;}
    // Last library problem (folder not readable, sample not writable), shown on the status line.
    public string LastError {get;private set;}
    // Never throws: a failure to extract the sample must not hide GLBs that the transfer tool pushed.
    public string[] List(){
        LastError=null;
        try{Directory.CreateDirectory(Folder);}catch(Exception e){LastError=$"Cannot create {Folder}: {e.Message}";}
        try{var sample=Path.Combine(Folder,"Robot.glb");if(!File.Exists(sample)){var asset=Resources.Load<TextAsset>("Robot");if(asset)File.WriteAllBytes(sample,asset.bytes);}}
        catch(Exception e){LastError=$"Sample robot not written: {e.Message}";}
        return Glbs(Folder);
    }
    // Case-insensitive (.glb/.GLB): Android file systems are case-sensitive, GetFiles("*.glb") is not portable.
    string[] Glbs(string folder){
        try{
            if(!Directory.Exists(folder))Directory.CreateDirectory(folder);
            return Directory.EnumerateFiles(folder).Where(f=>string.Equals(Path.GetExtension(f),".glb",StringComparison.OrdinalIgnoreCase))
                .OrderBy(f=>f,StringComparer.OrdinalIgnoreCase).ToArray();
        }catch(Exception e){LastError=$"Cannot read {folder}: {e.Message}";return new string[0];}
    }
    // Accept self-contained binary glTF only: no external URI, executable content or remote asset fetch.
    public static void Check(byte[] bytes){
        if(bytes.Length<20 || BitConverter.ToUInt32(bytes,0)!=0x46546C67 || BitConverter.ToUInt32(bytes,4)!=2 || BitConverter.ToUInt32(bytes,8)!=bytes.Length)throw new InvalidDataException("Invalid GLB v2 header");
        uint len=BitConverter.ToUInt32(bytes,12); if(len>bytes.Length-20 || len>16*1024*1024 || BitConverter.ToUInt32(bytes,16)!=0x4E4F534A)throw new InvalidDataException("Invalid GLB JSON chunk");
        var json=JObject.Parse(Encoding.UTF8.GetString(bytes,20,(int)len).TrimEnd('\0',' '));
        foreach(var p in json.Descendants().OfType<JProperty>())if(p.Name=="uri" && !(p.Value.Type==JTokenType.String && p.Value.ToString().StartsWith("data:",StringComparison.Ordinal)))throw new InvalidDataException("External URI blocked; export a self-contained GLB.");
    }
    // ModelConverter metadata (asset.extras.quest_sandbox): converter version and rig contract.
    // Contract 1 (converter 0.7+) = body skin bound only to deform bones, eyes move only the eyeballs,
    // even skin tone baked in. Older converter files may tear when the character moves: re-convert them.
    public static (bool fromConverter,int contract,string version) ConverterInfo(byte[] bytes){
        try{
            uint len=BitConverter.ToUInt32(bytes,12);
            var json=JObject.Parse(Encoding.UTF8.GetString(bytes,20,(int)len).TrimEnd('\0',' '));
            var qs=json.SelectToken("asset.extras.quest_sandbox") as JObject;
            if(qs==null)return (false,0,null);
            return (true,(int?)qs["rig_contract"]??0,(string)qs["converter"]);
        }catch(Exception){return (false,0,null);}
    }
    public const int RigContract=1;
    public int Triangles {get;private set;}
    public int SecondaryJoints {get;private set;}
    public async Task<string> Load(string path,Vector3 position,Quaternion rotation,PhysicsMode mode,float scale=1f){
        if(Busy)return "Import in progress"; Busy=true; GltfImport next=null;GameObject candidate=null;
        try{
            var data=ReadValidated(path,Folder);var info=ConverterInfo(data);
            next=new GltfImport(); if(!await next.LoadGltfBinary(data,null,Import))throw new InvalidDataException("glTFast could not read the file");
            candidate=new GameObject(Path.GetFileNameWithoutExtension(path));candidate.transform.SetPositionAndRotation(position,rotation);candidate.transform.localScale=Vector3.one*Mathf.Clamp(scale,SandboxSettings.MinScale,SandboxSettings.MaxScale);
            if(!await next.InstantiateMainSceneAsync(candidate.transform))throw new InvalidDataException("Scene instantiation failed");
            int dupes=SkinShading.HideOverlappingBodyMeshes(candidate);
            int skinMats=SkinShading.Apply(candidate);
            var rs=candidate.GetComponentsInChildren<Renderer>(); if(rs.Length==0)throw new InvalidDataException("No renderers in imported scene");
            Bounds b=rs[0].bounds;foreach(var r in rs)b.Encapsulate(r.bounds);
            if(b.size.y<.001f||b.size.y>10)throw new InvalidDataException("Unexpected model scale; export in metres");
            candidate.transform.position+=new Vector3(0,position.y-b.min.y,0);
            int tris=0;foreach(var mf in candidate.GetComponentsInChildren<MeshFilter>())if(mf.sharedMesh)tris+=CountTriangles(mf.sharedMesh);
            foreach(var sm in candidate.GetComponentsInChildren<SkinnedMeshRenderer>())if(sm.sharedMesh)tris+=CountTriangles(sm.sharedMesh);
            string note="Static display. Choose a physics mode and reload for supported rigs.";
            bool overBudget=tris>SandboxSettings.MaxImportTriangles;
            if(overBudget)note=$"{tris} triangles exceeds the {SandboxSettings.MaxImportTriangles} mobile budget: static display only.";
            else if(mode!=PhysicsMode.Static)RigPhysics.TryAttach(candidate,out note,mode);
            var rig=candidate.GetComponent<RagdollController>();
            if(rig){float minY=float.MaxValue;foreach(var col in candidate.GetComponentsInChildren<Collider>())minY=Mathf.Min(minY,col.bounds.min.y);
                if(minY<position.y+.005f)rig.Lift(position.y+.005f-minY);}
            if(skinMats>0)note+=$"\nRealistic skin shading on {skinMats} material(s).";
            if(info.fromConverter&&info.contract<RigContract)note+=$"\nMade with ModelConverter {info.version??"0.6 or older"}: re-convert it with 0.7+ for correct skin (no stretching) and an even skin tone.";
            if(dupes>0)note+=$"\nHid {dupes} duplicate body mesh(es) lying on the skin (re-convert to remove).";
            int springs=0;
            if(!overBudget){
                var ragdoll=candidate.GetComponent<RagdollController>();
                var map=ragdoll?ragdoll.Map:HumanoidMap.Build(candidate);
                var fits=ragdoll?ragdoll.Capsules:(map.Complete?ColliderFitter.Fit(candidate,map,out _):null);
                var secondary=candidate.AddComponent<SecondaryMotion>();springs=secondary.Setup(map,fits);
                if(springs==0)Destroy(secondary);else note+=$"\nHair/cloth secondary motion: {springs} joints.";
            }
            var custom=candidate.AddComponent<CharacterCustomizer>();custom.Setup();custom.ScanOverlays(OverlayFolder);
            if(!candidate.GetComponent<RagdollController>()||candidate.GetComponent<RagdollController>().Driven)candidate.AddComponent<IdleLife>();
            Clear(); Current=candidate;CurrentPath=path;importer=next;Triangles=tris;SecondaryJoints=springs;candidate=null;next=null;return Path.GetFileName(path)+$" ({tris} tris, height x{scale:F2})\n"+note;
        }catch(Exception e){if(candidate)Destroy(candidate);next?.Dispose();return "Import failed: "+e.Message;}finally{Busy=false;}
    }
    static int CountTriangles(Mesh m){long n=0;for(int i=0;i<m.subMeshCount;i++)if(m.GetTopology(i)==MeshTopology.Triangles)n+=m.GetIndexCount(i)/3;return (int)n;}
    public void Clear(){if(Current){Current.SetActive(false);Destroy(Current);}Current=null;CurrentPath=null;Triangles=0;SecondaryJoints=0;importer?.Dispose();importer=null;foreach(var a in attachmentImporters)a?.Dispose();attachmentImporters.Clear();}
    static byte[] ReadValidated(string path,string folder){
        if(!string.Equals(Path.GetDirectoryName(Path.GetFullPath(path)),Path.GetFullPath(folder),StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Model must be in the local library");
        var info=new FileInfo(path);if(info.Length>100*1024*1024)throw new InvalidDataException("GLB exceeds prototype 100 MB limit");
        var data=File.ReadAllBytes(path);Check(data);return data;
    }
    // Outfit / hair GLB for the current character: instantiated at the character's root pose and
    // scale, then bound to its skeleton by CharacterCustomizer.Attach.
    public async Task<string> LoadAttachment(string path,string kind){
        if(Busy)return "Import in progress";if(!Current)return "Load a character first.";
        Busy=true;GltfImport next=null;GameObject garment=null;
        try{
            var data=ReadValidated(path,kind=="hair"?HairFolder:OutfitFolder);
            next=new GltfImport();if(!await next.LoadGltfBinary(data,null,Import))throw new InvalidDataException("glTFast could not read the file");
            garment=new GameObject(Path.GetFileNameWithoutExtension(path));
            garment.transform.SetPositionAndRotation(Current.transform.position,Current.transform.rotation);garment.transform.localScale=Current.transform.localScale;
            if(!await next.InstantiateMainSceneAsync(garment.transform))throw new InvalidDataException("Scene instantiation failed");
            var msg=Current.GetComponent<CharacterCustomizer>().Attach(garment,kind,Path.GetFileNameWithoutExtension(path));
            attachmentImporters.Add(next);next=null;garment=null;return msg;
        }catch(Exception e){if(garment)Destroy(garment);next?.Dispose();return "Import failed: "+e.Message;}finally{Busy=false;}
    }
    void OnDestroy()=>Clear();
}
}
