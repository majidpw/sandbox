"""Headless Blender export: authorized FBX/OBJ/glTF/GLB -> self-contained Quest GLB.

Run by convert.py as: blender --background --factory-startup --python blender_export.py -- SRC DST [OPTIONS_JSON]
Options (all morph-safe):
  max_texture   int  downscale images whose largest side exceeds this (0 = keep)
  decimate      float ratio 0..1 applied ONLY to meshes without shape keys (1 = off)
  animations    bool export animations (default true)
Never executes scripts embedded in the source file (--disable-autoexec is passed by the caller).
"""
import bpy, sys, json, pathlib

argv = sys.argv[sys.argv.index('--') + 1:]
src, dst = pathlib.Path(argv[0]), pathlib.Path(argv[1])
opts = json.loads(argv[2]) if len(argv) > 2 else {}
max_texture = int(opts.get('max_texture', 0) or 0)
decimate = float(opts.get('decimate', 1.0) or 1.0)
animations = bool(opts.get('animations', True))

bpy.ops.wm.read_factory_settings(use_empty=True)
ext = src.suffix.lower()
if ext == '.fbx':
    bpy.ops.import_scene.fbx(filepath=str(src))
elif ext == '.obj':
    bpy.ops.wm.obj_import(filepath=str(src))
elif ext in ('.gltf', '.glb'):
    bpy.ops.import_scene.gltf(filepath=str(src))
else:
    raise ValueError('Unsupported format')

# Ignore helper meshes used only as bone display shapes (the glTF importer creates one).
bone_shapes = {pb.custom_shape for o in bpy.data.objects if o.type == 'ARMATURE' for pb in o.pose.bones if pb.custom_shape}
meshes = [o for o in bpy.context.scene.objects if o.type == 'MESH' and o not in bone_shapes]
if not meshes:
    raise RuntimeError('No mesh found')

report = {'meshes': len(meshes), 'decimated': [], 'skipped_with_shape_keys': [], 'resized_images': []}

if 0 < decimate < 1:
    for obj in meshes:
        keys = obj.data.shape_keys
        if keys and len(keys.key_blocks) > 0:
            report['skipped_with_shape_keys'].append(obj.name)  # decimation would destroy morph targets
            continue
        mod = obj.modifiers.new(name='QuestDecimate', type='DECIMATE')
        mod.ratio = decimate
        bpy.context.view_layer.objects.active = obj
        obj.select_set(True)
        with bpy.context.temp_override(object=obj, active_object=obj):
            bpy.ops.object.modifier_apply(modifier=mod.name)
        report['decimated'].append(obj.name)

if max_texture > 0:
    for img in bpy.data.images:
        if img.size[0] == 0 or img.size[1] == 0:
            continue
        largest = max(img.size[0], img.size[1])
        if largest > max_texture:
            scale = max_texture / largest
            img.scale(max(1, int(img.size[0] * scale)), max(1, int(img.size[1] * scale)))
            img.pack()
            report['resized_images'].append(img.name)

# Preserve rigging and shape keys; textures are embedded in the GLB.
bpy.ops.export_scene.gltf(filepath=str(dst), export_format='GLB', export_skins=True, export_morph=True,
                          export_animations=animations, export_apply=False, export_yup=True)
print('QUEST_EXPORT_REPORT ' + json.dumps(report))
