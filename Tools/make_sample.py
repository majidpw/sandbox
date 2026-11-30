"""Generate an original, simple skinned robot mannequin for physics smoke tests."""
import json, struct, pathlib
out=pathlib.Path(__file__).resolve().parent.parent/'Samples'/'Robot.glb';out.parent.mkdir(exist_ok=True)
names=['hips','spine','chest','head','leftarm','leftforearm','rightarm','rightforearm','leftupleg','leftleg','rightupleg','rightleg']
positions=[(0,.85,0),(0,1.04,0),(0,1.24,0),(0,1.58,0),(.22,1.33,0),(.46,1.33,0),(-.22,1.33,0),(-.46,1.33,0),(.12,.8,0),(.12,.42,0),(-.12,.8,0),(-.12,.42,0)]
parents=[-1,0,1,2,2,4,2,6,0,8,0,10]
boxes=[((0,.87,0),(.32,.19,.20)),((0,1.05,0),(.24,.20,.18)),((0,1.27,0),(.38,.24,.22)),((0,1.62,0),(.19,.23,.19)),((.34,1.33,0),(.24,.1,.1)),((.57,1.33,0),(.23,.09,.09)),((-.34,1.33,0),(.24,.1,.1)),((-.57,1.33,0),(.23,.09,.09)),((.12,.61,0),(.13,.36,.14)),((.12,.22,0),(.11,.38,.14)),((-.12,.61,0),(.13,.36,.14)),((-.12,.22,0),(.11,.38,.14))]
vertices=[];normals=[];joints=[];weights=[];indices=[]
faces=[((0,0,-1),[0,3,2,1]),((0,0,1),[4,5,6,7]),((-1,0,0),[0,4,7,3]),((1,0,0),[1,2,6,5]),((0,-1,0),[0,1,5,4]),((0,1,0),[3,7,6,2])]
corners=[(-1,-1,-1),(1,-1,-1),(1,1,-1),(-1,1,-1),(-1,-1,1),(1,-1,1),(1,1,1),(-1,1,1)]
for k,(center,size) in enumerate(boxes):
    for normal,face in faces:
        base=len(vertices)
        for idx in face:
            vertices.append(tuple(center[a]+corners[idx][a]*size[a]/2 for a in range(3)));normals.append(normal);joints.append((k,0,0,0));weights.append((1,0,0,0))
        indices.extend([base,base+1,base+2,base,base+2,base+3])
buf=bytearray(); views=[];acc=[]
def data(rows,fmt,ctype,kind,target=None,minmax=False):
    while len(buf)%4:buf.append(0)
    offset=len(buf)
    for r in rows:buf.extend(struct.pack('<'+fmt,*r))
    v={'buffer':0,'byteOffset':offset,'byteLength':len(buf)-offset};
    if target:v['target']=target
    views.append(v);a={'bufferView':len(views)-1,'componentType':ctype,'count':len(rows),'type':kind}
    if minmax:a.update(min=[min(r[i] for r in rows) for i in range(len(rows[0]))],max=[max(r[i] for r in rows) for i in range(len(rows[0]))])
    acc.append(a);return len(acc)-1
p=data(vertices,'3f',5126,'VEC3',34962,True);n=data(normals,'3f',5126,'VEC3',34962);j=data(joints,'4H',5123,'VEC4',34962);w=data(weights,'4f',5126,'VEC4',34962);i=data([(x,) for x in indices],'H',5123,'SCALAR',34963)
ib=data([(1,0,0,0,0,1,0,0,0,0,1,0,-x,-y,-z,1) for x,y,z in positions],'16f',5126,'MAT4')
nodes=[]
for k,name in enumerate(names):
    parent=parents[k];pos=positions[k];local=[pos[a]-(positions[parent][a] if parent>=0 else 0) for a in range(3)];node={'name':name,'translation':local};children=[idx for idx,pa in enumerate(parents) if pa==k];
    if children:node['children']=children
    nodes.append(node)
nodes.append({'name':'Robot mesh','mesh':0,'skin':0})
g={'asset':{'version':'2.0','generator':'Quest Sandbox original robot generator'},'scene':0,'scenes':[{'nodes':[0,12]}],'nodes':nodes,'meshes':[{'primitives':[{'attributes':{'POSITION':p,'NORMAL':n,'JOINTS_0':j,'WEIGHTS_0':w},'indices':i,'material':0}]}],'materials':[{'pbrMetallicRoughness':{'baseColorFactor':[.25,.62,.8,1],'metallicFactor':.2,'roughnessFactor':.65}}],'skins':[{'inverseBindMatrices':ib,'joints':list(range(12)),'skeleton':0}],'buffers':[{'byteLength':len(buf)}],'bufferViews':views,'accessors':acc}
js=json.dumps(g,separators=(',',':')).encode();js+=b' '*(-len(js)%4);buf+=b'\0'*(-len(buf)%4);out.write_bytes(struct.pack('<III',0x46546c67,2,12+8+len(js)+8+len(buf))+struct.pack('<II',len(js),0x4e4f534a)+js+struct.pack('<II',len(buf),0x004e4942)+buf);print(out)
