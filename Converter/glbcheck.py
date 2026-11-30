"""Validate local self-contained GLB framing and report model complexity."""
import json, struct, pathlib
LIMIT=100*1024*1024

def check(path):
    """Validate and summarize; malformed structures raise ValueError (never KeyError/IndexError)."""
    try:
        return _check(path)
    except (KeyError, IndexError, TypeError, struct.error, UnicodeDecodeError, json.JSONDecodeError) as e:
        raise ValueError(f'Malformed GLB: {type(e).__name__}: {e}') from e

def _check(path):
    p=pathlib.Path(path)
    if not p.is_file() or p.stat().st_size>LIMIT: raise ValueError('Missing GLB or exceeds 100 MiB')
    data=p.read_bytes()
    if len(data)<20 or struct.unpack_from('<III',data)!=(0x46546c67,2,len(data)): raise ValueError('Invalid GLB header')
    size,kind=struct.unpack_from('<II',data,12)
    if kind!=0x4e4f534a or size>16*1024*1024 or 20+size>len(data) or size%4: raise ValueError('Invalid JSON chunk')
    doc=json.loads(data[20:20+size].decode('utf-8').rstrip(' \0'))
    if not isinstance(doc,dict) or doc.get('asset',{}).get('version')!='2.0': raise ValueError('Expected glTF 2.0')
    def walk(o):
        if isinstance(o,dict):
            for k,v in o.items():
                if k=='uri' and (not isinstance(v,str) or not v.startswith('data:')): raise ValueError('External URI forbidden')
                walk(v)
        elif isinstance(o,list):
            for v in o: walk(v)
    walk(doc)
    pos=20+size; bin_size=0
    while pos<len(data):
        if pos+8>len(data): raise ValueError('Truncated chunk')
        n,t=struct.unpack_from('<II',data,pos);pos+=8
        if n%4 or pos+n>len(data): raise ValueError('Invalid chunk size')
        if t==0x004e4942: bin_size=n
        pos+=n
    for v in doc.get('bufferViews',[]):
        if v.get('buffer',0)==0 and doc.get('buffers',[{}])[0].get('uri') is None:
            if v.get('byteOffset',0)<0 or v['byteLength']<0 or v.get('byteOffset',0)+v['byteLength']>bin_size: raise ValueError('Buffer view exceeds binary chunk')
    meshes=doc.get('meshes',[]); accessors=doc.get('accessors',[]); verts=0; tris=0; morphs=0
    for m in meshes:
        for prim in m.get('primitives',[]):
            a=prim.get('attributes',{}); count=accessors[a['POSITION']]['count'] if 'POSITION' in a else 0;verts+=count
            if prim.get('mode',4)==4:tris+=(accessors[prim['indices']]['count'] if 'indices' in prim else count)//3
            morphs+=len(prim.get('targets',[]))
    if not verts: raise ValueError('No mesh vertices')
    warnings=[]
    if tris>100000:warnings.append('Over 100k triangles; profile on Quest')
    if len(doc.get('materials',[]))>12:warnings.append('Over 12 materials; consider atlas')
    if not doc.get('skins'):warnings.append('No skin; static display only')
    return dict(bytes=len(data),vertices=verts,triangles=tris,skins=len(doc.get('skins',[])),materials=len(doc.get('materials',[])),morph_targets=morphs,animations=len(doc.get('animations',[])),warnings=warnings)
