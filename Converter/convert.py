"""Local asset inspection and conversion. Does not reconstruct VaM presets."""
import argparse, json, pathlib, zipfile, subprocess, shutil, os, tempfile
from glbcheck import check, LIMIT
P=pathlib.Path

def inspect_var(path):
    with zipfile.ZipFile(path) as z:
        entries=z.infolist()
        if len(entries)>50000: raise ValueError('Archive has too many entries')
        meta={}
        if 'meta.json' in z.namelist():
            i=z.getinfo('meta.json')
            if i.file_size <= 2_000_000:
                meta=json.loads(z.read(i))
        groups={k:[] for k in ('presets','textures','morphs','meshes','bundles')}
        mapping={'.vap':'presets','.json':'presets','.jpg':'textures','.jpeg':'textures','.png':'textures','.dds':'textures','.vmi':'morphs','.vmb':'morphs','.obj':'meshes','.fbx':'meshes','.glb':'meshes','.gltf':'meshes','.assetbundle':'bundles'}
        for entry in entries:
            if not entry.is_dir():
                kind=mapping.get(P(entry.filename).suffix.lower())
                if kind: groups[kind].append(entry.filename)
        return {'package':str(path),'metadata':meta,'assets':groups,'note':'Inspection only. Presets and morph deltas are not complete rigged characters.'}

def extract_glb(source, member, output):
    """Copy a selected, already self-contained GLB; never extract archive paths."""
    output=P(output)
    if output.suffix.lower()!='.glb': raise ValueError('Output must be GLB')
    if output.resolve()==P(source).resolve(): raise ValueError('Input and output must differ')
    output.parent.mkdir(parents=True,exist_ok=True)
    with zipfile.ZipFile(source) as z:
        matches=[i for i in z.infolist() if i.filename==member]
        if len(matches)!=1: raise ValueError('Member must uniquely identify one archive entry')
        info=matches[0]
        if not member.lower().endswith('.glb') or info.is_dir() or info.file_size>LIMIT: raise ValueError('Choose an embedded GLB under 100 MiB')
        with tempfile.TemporaryDirectory(dir=output.parent) as tmp:
            candidate=P(tmp)/'candidate.glb'
            with z.open(info) as src,candidate.open('wb') as dst:
                data=src.read(LIMIT+1)
                if len(data)>LIMIT: raise ValueError('Archive member too large')
                dst.write(data)
            report=check(candidate)
            os.replace(candidate,output)
    return report

def main():
    p=argparse.ArgumentParser(description=__doc__); s=p.add_subparsers(dest='cmd',required=True)
    a=s.add_parser('inspect'); a.add_argument('var',type=P)
    b=s.add_parser('convert'); b.add_argument('source',type=P); b.add_argument('output',type=P); b.add_argument('--blender',default=os.environ.get('BLENDER','blender'))
    c=s.add_parser('validate');c.add_argument('glb',type=P)
    d=s.add_parser('extract-glb');d.add_argument('var',type=P);d.add_argument('member');d.add_argument('output',type=P)
    args=p.parse_args()
    if args.cmd=='validate': print(json.dumps(check(args.glb),indent=2));return
    if args.cmd=='extract-glb': print(json.dumps(extract_glb(args.var,args.member,args.output),indent=2));return
    if args.cmd=='inspect': print(json.dumps(inspect_var(args.var),indent=2)); return
    if args.source.suffix.lower() not in ('.obj','.fbx','.gltf','.glb'): p.error('Export a licensed mesh first: FBX, OBJ, GLTF or GLB. VAR is not a complete mesh.')
    if not args.source.is_file(): p.error('Input file missing')
    if args.output.suffix.lower()!='.glb': p.error('Output must end in .glb')
    if args.source.resolve()==args.output.resolve(): p.error('Use a separate output file')
    exe=shutil.which(args.blender) or (args.blender if P(args.blender).is_file() else None)
    if not exe: p.error('Blender not found. Use --blender with the full executable path.')
    args.output.parent.mkdir(parents=True,exist_ok=True)
    with tempfile.TemporaryDirectory(dir=args.output.parent) as tmp:
        candidate=P(tmp)/'converted.glb'
        subprocess.run([str(exe),'--background','--factory-startup','--disable-autoexec','--python-exit-code','1','--python',str(P(__file__).with_name('blender_export.py')),'--',str(args.source.resolve()),str(candidate.resolve())],check=True)
        print(json.dumps(check(candidate),indent=2))
        os.replace(candidate,args.output)
    print('GLB created:',args.output)
if __name__=='__main__': main()
