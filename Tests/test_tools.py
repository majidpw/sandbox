import json, os, pathlib, shutil, struct, sys, tempfile, unittest, zipfile, io, contextlib
ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'Converter'))
import convert, transfer
from glbcheck import check

FAKE = [sys.executable, str(ROOT / 'Tests' / 'fake_adb.py')]


def morph_glb(path):
    """Original test asset: one box with a single morph target (shape key)."""
    pos = [(-.5, 0, -.5), (.5, 0, -.5), (.5, 1, -.5), (-.5, 1, -.5), (-.5, 0, .5), (.5, 0, .5), (.5, 1, .5), (-.5, 1, .5)]
    delta = [(0, 0, 0)] * 4 + [(0, .3, 0)] * 4
    idx = [0, 2, 1, 0, 3, 2, 4, 5, 6, 4, 6, 7, 0, 1, 5, 0, 5, 4, 3, 7, 6, 3, 6, 2, 0, 4, 7, 0, 7, 3, 1, 2, 6, 1, 6, 5]
    buf = b''.join(struct.pack('<3f', *p) for p in pos) + b''.join(struct.pack('<3f', *d) for d in delta) + b''.join(struct.pack('<H', i) for i in idx)
    buf += b'\0' * (-len(buf) % 4)
    doc = {'asset': {'version': '2.0'}, 'scene': 0, 'scenes': [{'nodes': [0]}], 'nodes': [{'name': 'MorphBox', 'mesh': 0}],
           'meshes': [{'primitives': [{'attributes': {'POSITION': 0}, 'indices': 2, 'targets': [{'POSITION': 1}]}], 'weights': [0], 'extras': {'targetNames': ['Raise']}}],
           'buffers': [{'byteLength': len(buf)}],
           'bufferViews': [{'buffer': 0, 'byteOffset': 0, 'byteLength': 96}, {'buffer': 0, 'byteOffset': 96, 'byteLength': 96}, {'buffer': 0, 'byteOffset': 192, 'byteLength': 72}],
           'accessors': [{'bufferView': 0, 'componentType': 5126, 'count': 8, 'type': 'VEC3', 'min': [-.5, 0, -.5], 'max': [.5, 1, .5]},
                         {'bufferView': 1, 'componentType': 5126, 'count': 8, 'type': 'VEC3', 'min': [0, 0, 0], 'max': [0, .3, 0]},
                         {'bufferView': 2, 'componentType': 5123, 'count': 36, 'type': 'SCALAR'}]}
    js = json.dumps(doc).encode(); js += b' ' * (-len(js) % 4)
    pathlib.Path(path).write_bytes(struct.pack('<III', 0x46546c67, 2, 28 + len(js) + len(buf)) + struct.pack('<II', len(js), 0x4e4f534a) + js + struct.pack('<II', len(buf), 0x004e4942) + buf)


class TransferTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); self.dev = pathlib.Path(self.tmp.name) / 'device'
        os.environ['FAKE_ADB_ROOT'] = str(self.dev); os.environ['FAKE_ADB_STATE'] = 'device'
        self.adb = transfer.Adb(command=FAKE)

    def tearDown(self):
        self.tmp.cleanup()

    def test_push_list_delete(self):
        r = self.adb.push(ROOT / 'Samples/Robot.glb')
        self.assertEqual(r['skins'], 1)
        self.assertTrue((self.dev / transfer.REMOTE.lstrip('/') / 'Robot.glb').is_file())
        self.assertEqual([m['name'] for m in self.adb.list_models()], ['Robot.glb'])
        self.adb.delete('Robot.glb')
        self.assertEqual(self.adb.list_models(), [])

    def test_thumbnail_travels_with_glb(self):
        import shutil
        glb = pathlib.Path(self.tmp.name) / 'Yen.quest.glb'; shutil.copy(ROOT / 'Samples/Robot.glb', glb)
        from PIL import Image
        Image.new('RGB', (8, 8)).save(glb.with_suffix('.thumb.png'))
        r = self.adb.push(glb, 'outfit')
        self.assertTrue((self.dev / transfer.REMOTE.lstrip('/') / 'Outfits' / 'Yen.quest.thumb.png').is_file())
        self.assertTrue(r['thumbnail'].endswith('Outfits/Yen.quest.thumb.png'))

    def test_push_outfit_and_overlay_subfolders(self):
        self.adb.push(ROOT / 'Samples/Robot.glb', 'outfit')
        self.assertTrue((self.dev / transfer.REMOTE.lstrip('/') / 'Outfits' / 'Robot.glb').is_file())
        png = pathlib.Path(self.tmp.name) / 'Body__Tattoo.png'
        from PIL import Image
        Image.new('RGBA', (8, 8), (0, 0, 0, 0)).save(png)
        self.adb.push(png, 'overlay')
        self.assertTrue((self.dev / transfer.REMOTE.lstrip('/') / 'Overlays' / 'Body__Tattoo.png').is_file())
        fake = pathlib.Path(self.tmp.name) / 'x.png'; fake.write_bytes(b'not png')
        self.assertRaises(transfer.TransferError, self.adb.push, fake, 'overlay')

    def test_rejects_invalid_glb_before_transfer(self):
        bad = pathlib.Path(self.tmp.name) / 'bad.glb'; bad.write_bytes(b'not a glb')
        self.assertRaises(ValueError, self.adb.push, bad)
        self.assertFalse(self.dev.exists())

    def test_rejects_unsafe_names(self):
        for name in ['x;rm -rf.glb', "a'b.glb", 'model.fbx', '.hidden.glb', 'x.exe']:
            self.assertRaises(transfer.TransferError, transfer.safe_name, name)
        self.assertEqual(transfer.safe_name('../dir/Robot v2 (1).glb'), 'Robot v2 (1).glb')

    def test_unauthorized_device_message(self):
        os.environ['FAKE_ADB_STATE'] = 'unauthorized'
        with self.assertRaisesRegex(transfer.TransferError, 'Allow USB debugging'):
            self.adb.require_device()

    def test_cli_status_and_install(self):
        out = io.StringIO()
        with contextlib.redirect_stdout(out):
            self.assertEqual(transfer.cli(['status'], command=FAKE), 0)
            self.assertEqual(transfer.cli(['install', str(ROOT / 'README.md')], command=FAKE), 1)
        self.assertIn("'app_installed': True", out.getvalue())


class ConverterExtraTest(unittest.TestCase):
    def test_cli_validate_and_errors(self):
        rc, text = convert.run(['validate', str(ROOT / 'Samples/Robot.glb')])
        self.assertEqual(rc, 0); self.assertEqual(json.loads(text)['skins'], 1)
        rc, text = convert.run(['convert', str(ROOT / 'README.md'), 'out.glb'])
        self.assertEqual(rc, 1); self.assertIn('Export a licensed mesh', text)
        rc, _ = convert.run(['bogus'])
        self.assertEqual(rc, 2)

    def test_morph_glb_is_reported(self):
        with tempfile.TemporaryDirectory() as d:
            p = pathlib.Path(d) / 'm.glb'; morph_glb(p)
            self.assertEqual(check(p)['morph_targets'], 1)

    def test_inspect_flattens_dependencies_and_flags_scripts(self):
        with tempfile.TemporaryDirectory() as d:
            var = pathlib.Path(d) / 'Me.Look.1.var'
            meta = {'dependencies': {'Base.Assets.3': {'dependencies': {'Base.Tex.latest': {}}}, 'Other.Hair.min2': {}}}
            with zipfile.ZipFile(var, 'w') as z:
                z.writestr('meta.json', json.dumps(meta)); z.writestr('Custom/Scripts/x.cs', '//'); z.writestr('Saves/look.vap', '{}')
            info = convert.inspect_var(var)
            self.assertEqual(info['dependencies'], ['Base.Assets.3', 'Base.Tex.latest', 'Other.Hair.min2'])
            self.assertIn('never executed', info['note'])
            pkgs = pathlib.Path(d) / 'AddonPackages'; pkgs.mkdir()
            for n in ['Base.Assets.3', 'Base.Tex.1', 'Base.Tex.4', 'Other.Hair.1']:
                with zipfile.ZipFile(pkgs / f'{n}.var', 'w') as z: z.writestr('meta.json', '{}')
            res = convert.resolve_dependencies(var, pkgs)
            self.assertEqual(sorted(res['resolved']), ['Base.Assets.3', 'Base.Tex.latest'])
            self.assertTrue(res['resolved']['Base.Tex.latest'].endswith('Base.Tex.4.var'))
            self.assertEqual(res['missing'], ['Other.Hair.min2'])


@unittest.skipUnless(convert.find_blender(), 'Blender not installed')
class BlenderConversionTest(unittest.TestCase):
    def test_robot_roundtrip_keeps_skin(self):
        with tempfile.TemporaryDirectory() as d:
            r = convert.convert_model(ROOT / 'Samples/Robot.glb', pathlib.Path(d) / 'robot.quest.glb')
            self.assertEqual(r['skins'], 1); self.assertEqual(r['triangles'], 144)

    def test_decimate_never_touches_shape_keys(self):
        with tempfile.TemporaryDirectory() as d:
            src = pathlib.Path(d) / 'morph.glb'; morph_glb(src)
            r = convert.convert_model(src, pathlib.Path(d) / 'morph.quest.glb', decimate=0.3, max_texture=512)
            self.assertGreaterEqual(r['morph_targets'], 1)
            self.assertIn('MorphBox', r['optimization']['skipped_with_shape_keys'])
            self.assertEqual(r['optimization']['decimated'], [])


if __name__ == '__main__':
    unittest.main()
