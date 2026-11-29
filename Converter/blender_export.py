import bpy, sys, pathlib
src,dst=map(pathlib.Path,sys.argv[sys.argv.index('--')+1:])
bpy.ops.wm.read_factory_settings(use_empty=True)
ext=src.suffix.lower()
if ext=='.fbx': bpy.ops.import_scene.fbx(filepath=str(src))
elif ext=='.obj': bpy.ops.wm.obj_import(filepath=str(src))
elif ext in ('.gltf','.glb'): bpy.ops.import_scene.gltf(filepath=str(src))
else: raise ValueError('Unsupported format')
meshes=[o for o in bpy.context.scene.objects if o.type=='MESH']
if not meshes: raise RuntimeError('No mesh found')
# Preserve rigging and shape keys; don't destructively decimate or resize textures.
bpy.ops.export_scene.gltf(filepath=str(dst),export_format='GLB',export_skins=True,export_morph=True,export_animations=True)
