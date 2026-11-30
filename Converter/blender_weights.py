"""Headless Blender: bone-heat (automatic) skin weights for a mesh + skeleton.

blender --background --factory-startup --disable-autoexec --python blender_weights.py -- IN.npz OUT.npz
IN.npz:  vertices (N,3) float, triangles (K,3) int, heads (B,3), tails (B,3), parents (B,) int
OUT.npz: joints (N,4) int, weights (N,4) float, unweighted (int count)
Vertex order is preserved (mesh built with from_pydata, no merging).
"""
import sys
import bpy
import numpy as np

argv = sys.argv[sys.argv.index('--') + 1:]
d = np.load(argv[0])
verts, tris = d['vertices'].tolist(), d['triangles'].tolist()
heads, tails, parents = d['heads'], d['tails'], d['parents']
deform = d['deform'] if 'deform' in d.files else np.ones(len(heads), bool)

bpy.ops.wm.read_factory_settings(use_empty=True)
mesh = bpy.data.meshes.new('body'); mesh.from_pydata(verts, [], tris); mesh.update()
obj = bpy.data.objects.new('body', mesh); bpy.context.scene.collection.objects.link(obj)
arm_data = bpy.data.armatures.new('rig'); arm = bpy.data.objects.new('rig', arm_data)
bpy.context.scene.collection.objects.link(arm)
bpy.context.view_layer.objects.active = arm
bpy.ops.object.mode_set(mode='EDIT')
ebones = []
for i in range(len(heads)):
    b = arm_data.edit_bones.new(f'b{i}')
    b.head = heads[i].tolist(); t = tails[i]
    if np.linalg.norm(t - heads[i]) < 1e-4:
        t = heads[i] + np.array([0, 0.02, 0])
    b.tail = t.tolist(); b.use_deform = bool(deform[i]); ebones.append(b)
for i, p in enumerate(parents):
    if p >= 0:
        ebones[i].parent = ebones[int(p)]
bpy.ops.object.mode_set(mode='OBJECT')
bpy.ops.object.select_all(action='DESELECT')
obj.select_set(True); arm.select_set(True); bpy.context.view_layer.objects.active = arm
bpy.ops.object.parent_set(type='ARMATURE_AUTO')

n = len(verts)
joints = np.zeros((n, 4), np.int64); weights = np.zeros((n, 4), np.float32)
index = {g.index: int(g.name[1:]) for g in obj.vertex_groups}
unweighted = 0
for v in mesh.vertices:
    gs = sorted(((g.weight, index[g.group]) for g in v.groups if g.weight > 1e-4), reverse=True)[:4]
    if not gs:
        unweighted += 1; continue
    s = sum(w for w, _ in gs)
    for c, (w, j) in enumerate(gs):
        joints[v.index, c] = j; weights[v.index, c] = w / s
np.savez(argv[1], joints=joints, weights=weights, unweighted=np.array(unweighted))
print('QUEST_WEIGHTS unweighted=%d of %d' % (unweighted, n))
