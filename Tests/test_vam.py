import json, pathlib, re, struct, sys, tempfile, unittest, zipfile

import numpy as np

ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'Converter')); sys.path.insert(0, str(ROOT / 'Tools'))
from vam import vamfs, appearance, morphs, gltf_io, pipeline, qsx, weights  # noqa: E402
from glbcheck import check  # noqa: E402
import make_vam_sample  # noqa: E402


def make_var(path, files):
    with zipfile.ZipFile(path, 'w') as z:
        for name, data in files.items():
            z.writestr(name, data)


class VaMFileSystemTest(unittest.TestCase):
    def setUp(self):
        self.tmp = tempfile.TemporaryDirectory(); r = pathlib.Path(self.tmp.name)
        (r / 'AddonPackages' / 'sub').mkdir(parents=True); (r / 'Custom' / 'Atom').mkdir(parents=True)
        (r / 'Custom' / 'Atom' / 'loose.png').write_bytes(b'loose')
        make_var(r / 'AddonPackages' / 'Me.Pack.1.var', {'Custom/a.txt': 'v1'})
        make_var(r / 'AddonPackages' / 'sub' / 'Me.Pack.3.var', {'Custom/A.txt': 'v3'})
        make_var(r / 'AddonPackages' / 'Me.Pack.4.var', {'Custom/a.txt': 'v4'})
        (r / 'AddonPackages' / 'Me.Pack.4.var.disabled').write_text('')
        self.fs = vamfs.VaMFileSystem(r); self.root = r

    def tearDown(self):
        self.fs.close(); self.tmp.cleanup()

    def test_versions_latest_min_disabled(self):
        self.assertEqual(self.fs.resolve('Me.Pack.1:/Custom/a.txt').data, b'v1')
        self.assertEqual(self.fs.resolve('Me.Pack.latest:/Custom/a.txt').data, b'v3')   # 4 is disabled
        self.assertEqual(self.fs.resolve('me.pack.min2:/custom/A.TXT').data, b'v3')       # case-insensitive
        self.assertRaises(vamfs.ResolveError, self.fs.resolve, 'Me.Pack.min5:/Custom/a.txt')

    def test_self_loose_and_escape(self):
        pkg = self.fs.find_package('Me', 'Pack', 1)
        self.assertEqual(self.fs.resolve('SELF:/Custom/a.txt', pkg).data, b'v1')
        self.assertRaises(vamfs.ResolveError, self.fs.resolve, 'SELF:/Custom/nope.txt', pkg)
        self.assertEqual(self.fs.resolve('Custom/Atom/loose.png').data, b'loose')
        (self.root.parent / 'secret.txt').write_text('x')
        self.assertRaises(vamfs.ResolveError, self.fs.resolve, '../secret.txt')


class AppearanceMorphTest(unittest.TestCase):
    def test_parse_preset_and_scene(self):
        preset = {'storables': [{'id': 'geometry', 'character': 'Female 1', 'morphs': [{'uid': 'A', 'name': 'A', 'value': '0.5'}, {'uid': 'x.vmi', 'name': 'B', 'value': 1}],
                                 'clothing': [{'id': 'p.1:/Custom/Clothing/x.vam', 'enabled': 'false'}], 'hair': [{'id': 'Short', 'enabled': 'true'}]},
                                {'id': 'textures', 'faceDiffuseUrl': 'f.png', 'limbsNormalUrl': 'n.png'},
                                {'id': 'PluginManager', 'plugins': {'plugin#0': 'Custom/Scripts/x.cs'}}]}
        a = appearance.parse_appearance(json.dumps(preset))
        self.assertEqual(len(a.morphs), 2); self.assertTrue(a.morphs[1].is_custom)
        self.assertFalse(a.clothing[0].enabled); self.assertEqual(a.textures['face']['diffuse'], 'f.png'); self.assertEqual(a.textures['limbs']['normal'], 'n.png')
        self.assertEqual(a.plugins, ['Custom/Scripts/x.cs'])
        scene = {'atoms': [{'id': 'Cube', 'type': 'Cube'}, {'id': 'Person', 'type': 'Person', 'storables': preset['storables']}]}
        self.assertEqual(appearance.parse_appearance(json.dumps(scene)).character, 'Female 1')
        self.assertRaises(ValueError, appearance.parse_appearance, '{"atoms": []}')

    def test_vmb_roundtrip_and_validation(self):
        idx = np.array([0, 5, 9]); d = np.array([[1, 2, 3], [4, 5, 6], [7, 8, 9]], np.float32)
        data = morphs.write_vmb(idx, d)
        self.assertEqual(len(data), 4 + 3 * 16)
        i2, d2 = morphs.read_vmb(data)
        np.testing.assert_array_equal(i2, idx); np.testing.assert_array_equal(d2, d)
        self.assertRaises(ValueError, morphs.read_vmb, data[:-4])

    def test_formulas_and_topology_rejection(self):
        a = morphs.Morph('A', indices=np.array([0]), deltas=np.array([[1, 0, 0]], np.float32), formulas=[{'targetType': 'MorphValue', 'target': 'B', 'multiplier': 0.5}, {'targetType': 'BoneCenterX', 'target': 'lShldr'}])
        b = morphs.Morph('B', indices=np.array([1]), deltas=np.array([[0, 2, 0]], np.float32))
        bad = morphs.Morph('Bad', indices=np.array([99]), deltas=np.zeros((1, 3), np.float32))
        values, notes = morphs.resolve_values({'A': 1.0, 'Bad': 1.0}, {'A': a, 'B': b, 'Bad': bad})
        self.assertAlmostEqual(values['B'], 0.5); self.assertEqual(len(notes), 1)
        out, rows = morphs.apply_morphs(np.zeros((3, 3), np.float32), {'A': a, 'B': b, 'Bad': bad}, values)
        np.testing.assert_allclose(out[0], [1, 0, 0]); np.testing.assert_allclose(out[1], [0, 1, 0])
        self.assertEqual([r['status'] for r in rows if r['morph'] == 'Bad'], ['rejected'])


class GltfWriterTest(unittest.TestCase):
    def test_skinned_roundtrip_and_bone_world_positions(self):
        bones = [gltf_io.WBone('hip', -1, np.array([0.1, 1.0, 0.2]), np.array([0, 0.3826834, 0, 0.9238795])),
                 gltf_io.WBone('head', 0, np.array([0.1, 1.6, 0.3]), np.array([0.1305262, 0, 0, 0.9914449]))]
        v = np.array([[0, 0, 0], [0.2, 0, 0], [0, 0.3, 0.1], [0.1, 0.5, -0.2]], np.float32)
        mesh = gltf_io.WMesh('m', v, np.tile([0, 0, 1.0], (4, 1)), np.zeros((4, 2), np.float32), [(0, np.array([[0, 1, 2], [1, 3, 2]]))],
                             np.zeros((4, 4), np.int64), np.tile([1, 0, 0, 0.0], (4, 1)), [('smile', np.full((4, 3), 0.01, np.float32))])
        with tempfile.TemporaryDirectory() as d:
            p = pathlib.Path(d) / 'x.glb'
            gltf_io.write_glb(p, [mesh], bones, [gltf_io.WMaterial('mat')])
            r = check(p); self.assertEqual((r['skins'], r['morph_targets']), (1, 1))
            doc, decoded = gltf_io.unity_meshes(p)
            np.testing.assert_allclose(decoded[0][1], v, atol=1e-6)
            np.testing.assert_array_equal(decoded[0][2], [[0, 1, 2], [1, 3, 2]])     # winding restored after reversal
            # Compose node TRS in glTF space and convert back: must equal the Unity bone world positions.
            n = doc['nodes']
            def world(i, parent_m):
                m = np.eye(4); m[:3, :3] = gltf_io.quat_matrix(n[i]['rotation']); m[:3, 3] = n[i]['translation']
                return parent_m @ m
            hip = world(1, np.eye(4)); head = world(2, hip)
            np.testing.assert_allclose(hip[:3, 3] * gltf_io.FLIP, bones[0].position, atol=1e-6)
            np.testing.assert_allclose(head[:3, 3] * gltf_io.FLIP, bones[1].position, atol=1e-6)


class PipelineTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory(); cls.dir = pathlib.Path(cls.tmp.name)
        make_vam_sample.main(cls.dir)
        cls.qsx = cls.dir / 'SampleCharacter.qsx.json'; cls.vam = cls.dir / 'SampleVaM'
        cls.var = cls.vam / 'AddonPackages' / 'QuestSandbox.SampleCharacter.1.var'
        smile = 'QuestSandbox.SampleCharacter.1:/Custom/Atom/Person/Morphs/female/QuestSandbox/QS Smile.vmi'
        cls.report = pipeline.convert(cls.qsx, cls.dir / 'out' / 'Sample.glb', pipeline.Options(vam_root=str(cls.vam), weights='envelope', expression_morphs=[smile]))

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def test_export_conversion_fidelity(self):
        r = self.report
        self.assertEqual(r['status'], 'ok', r.get('error'))
        v = r['validation']
        self.assertEqual(v['max_position_roundtrip_error_m'], 0.0)
        self.assertGreater(v['silhouette_iou_front'], 0.98); self.assertGreater(v['silhouette_iou_side'], 0.98)
        self.assertTrue(v['weights_normalized']); self.assertGreater(v['secondary_motion_bones'], 0)
        self.assertTrue(r['skeleton']['apk_physics_compatible'])
        self.assertEqual(r['skeleton']['core_mapped']['Hips'], 'hip')
        self.assertEqual(r['skeleton']['extra_mapped']['LeftEye'], 'lEye')
        self.assertEqual(r['expressions']['morph_targets'], ['QS Smile'])
        self.assertGreaterEqual(next(c for c in r['clothing_fit'] if c['mesh'] == 'Shirt')['vertices_pushed_outside_body'], 10)
        self.assertEqual({m['material']: m['alpha_mode'] for m in r['materials']}['Cornea'], 'BLEND')
        self.assertEqual({m['material']: m['alpha_mode'] for m in r['materials']}['Hair'], 'MASK')
        self.assertTrue(pathlib.Path(r['preview']).is_file())
        self.assertTrue(pathlib.Path(r['thumbnail']).is_file())
        self.assertIn('Measured results', pathlib.Path(r['output'] + '.report.md').read_text())

    def test_character_faces_plus_z_on_floor(self):
        doc, decoded = gltf_io.unity_meshes(self.report['output'])
        body = next(p for p in decoded if p[0].startswith('body:Genesis2'))
        self.assertAlmostEqual(float(body[1][:, 1].min()), 0.0, places=4)
        n = doc['nodes']; names = [x['name'] for x in n]
        self.assertTrue(any(x.startswith('hair_auto_') for x in names))
        parent = {c: i for i, x in enumerate(n) for c in x.get('children', [])}
        def world(i):
            m = np.eye(4); m[:3, :3] = gltf_io.quat_matrix(n[i].get('rotation', [0, 0, 0, 1])); m[:3, 3] = n[i].get('translation', [0, 0, 0])
            return world(parent[i]) @ m if i in parent else m
        pos = lambda name: world(names.index(name))[:3, 3] * gltf_io.FLIP   # back to Unity space
        head, leye = pos('head'), pos('lEye')
        self.assertGreater(leye[2] - head[2], 0.05)   # eyes in front: character faces +Z
        self.assertLess(leye[0], 0)                   # its left side is -X
        self.assertAlmostEqual(float(pos('hip')[0]), 0.0, places=4)

    def test_direct_preset_matches_plugin_export(self):
        report = {}
        direct = pipeline.DirectInput(self.var, pipeline.Options(vam_root=str(self.vam), base_qsx=str(self.qsx)), pipeline.Log(None), report)
        ch, app = direct.build()
        exported = qsx.load(self.qsx).body.vertices
        self.assertLess(float(np.abs(ch.body.vertices - exported).max()), 1e-5)   # same morph value -> same geometry
        self.assertEqual([m['morph'] for m in report['morphs']['applied']], ['QS Broad Shoulders'])
        self.assertEqual([u['morph'] for u in report['morphs']['unresolved']], ['Body Tone'])
        statuses = {(t['region'], t['kind']): t['status'] for t in report['preset_textures']}
        self.assertEqual(statuses[('face', 'diffuse')], 'resolved'); self.assertEqual(statuses[('face', 'normal')], 'missing')
        self.assertEqual(statuses[('limbs', 'diffuse')], 'resolved')

    def test_outfit_only_export_keeps_skeleton(self):
        r = pipeline.convert(self.qsx, self.dir / 'out' / 'Outfit.glb', pipeline.Options(weights='envelope', previews=False, export='outfit'))
        self.assertEqual(r['status'], 'ok', r.get('error'))
        doc, decoded = gltf_io.unity_meshes(r['output'])
        self.assertEqual(sorted({n for n, *_ in decoded}), ['cloth:Shirt', 'cloth:Skirt'])
        self.assertEqual(len(doc['skins'][0]['joints']), len(qsx.load(self.qsx).bones) + 12)   # body bones + hair chains
        names = {n['name'] for n in doc['nodes']}
        self.assertIn('hip', names)   # same skeleton names as the character, so the APK can bind it

    def test_mesh_names_carry_kind(self):
        doc, decoded = gltf_io.unity_meshes(self.report['output'])
        kinds = {n.split(':')[0] for n, *_ in decoded}
        self.assertEqual(kinds, {'body', 'cloth', 'hair', 'lashes'})

    def test_preset_without_base_fails_clearly(self):
        r = pipeline.convert(self.var, self.dir / 'out' / 'nobase.glb', pipeline.Options(vam_root=str(self.vam)))
        self.assertEqual(r['status'], 'failed'); self.assertIn('neutral base mesh', r['error'])
        self.assertFalse((self.dir / 'out' / 'nobase.glb').exists())

    def test_dependency_inspection(self):
        d = pipeline.inspect_dependencies(self.var, str(self.vam))
        rows = {(t, ref): status for t, ref, status, _ in d['rows']}
        self.assertEqual(rows[('morph', 'QS Broad Shoulders')], 'resolved'); self.assertEqual(rows[('morph', 'Body Tone')], 'built-in')
        self.assertEqual(rows[('texture', 'face normal')], 'missing')

    def test_inverted_winding_is_corrected(self):
        ch = qsx.load(self.qsx)
        ch.body.submeshes = [(mi, t[:, [0, 2, 1]]) for mi, t in ch.body.submeshes]
        p = self.dir / 'flipped.qsx.json'; p.write_bytes(qsx.dump(ch))
        r = pipeline.convert(p, self.dir / 'out' / 'flipped.glb', pipeline.Options(weights='envelope', previews=False))
        self.assertEqual(r['status'], 'ok'); self.assertTrue(any('winding was inverted' in w for w in r['warnings']))

    def test_duplicate_mesh_names(self):
        # Real yen export: two meshes named like the body (24759 and 1712 vertices) broke validation.
        from copy import deepcopy
        ch = qsx.load(self.qsx)
        extra = deepcopy(ch.body); keep = 50
        extra.vertices = extra.vertices[:keep]; extra.uv = extra.uv[:keep]
        extra.normals = None if extra.normals is None else extra.normals[:keep]
        extra.submeshes = [(extra.submeshes[0][0], np.array([[0, 1, 2]]))]
        extra.base_neutral = extra.base_morphed = extra.uv_neutral = None; extra.morph_targets = []
        extra.kind = 'body'; extra.name = ch.body.name   # same GLB name 'body:<name>'
        extra.vertices = extra.vertices + np.array([0, 0, .05], np.float32)   # separate surface (not an overlay)
        ch.meshes.append(extra)
        p = self.dir / 'dupe.qsx.json'; p.write_bytes(qsx.dump(ch))
        r = pipeline.convert(p, self.dir / 'out' / 'dupe.glb', pipeline.Options(weights='envelope', previews=False))
        self.assertEqual(r['status'], 'ok', r.get('error'))
        self.assertEqual(r['validation']['max_position_roundtrip_error_m'] < 1e-4, True)

    def test_overlapping_body_mesh_is_removed(self):
        from copy import deepcopy
        ch = qsx.load(self.qsx)
        extra = deepcopy(ch.body); keep = np.arange(0, len(extra.vertices), 7)
        extra.vertices = extra.vertices[keep] + 1e-4; extra.uv = extra.uv[keep]; extra.normals = None
        extra.submeshes = [(extra.submeshes[0][0], np.array([[0, 1, 2]]))]
        extra.base_neutral = extra.base_morphed = extra.uv_neutral = None; extra.morph_targets = []; extra.name = 'overlay'
        ch.meshes.append(extra)
        self.assertEqual(len(pipeline.drop_overlapping_body_meshes(ch, ch.body)), 1)
        self.assertNotIn(extra, ch.meshes)

    def test_duplicate_materials_are_merged(self):
        from copy import deepcopy
        ch = qsx.load(self.qsx)
        n = len(ch.materials)
        ch.materials += [deepcopy(m) for m in ch.materials]          # second identical skin set
        extra = deepcopy(ch.body); extra.name = 'Copy'; extra.kind = 'clothing'
        extra.base_neutral = extra.base_morphed = extra.uv_neutral = None; extra.morph_targets = []
        extra.submeshes = [(mi + n, t) for mi, t in extra.submeshes]  # uses the duplicates
        ch.meshes.append(extra)
        self.assertEqual(pipeline.dedupe_materials(ch), n)
        self.assertEqual(len(ch.materials), n)
        self.assertEqual([mi for mi, _ in extra.submeshes], [mi for mi, _ in ch.body.submeshes])

    def test_unity_alias_parity(self):
        cs = (ROOT / 'Assets/Sandbox/Scripts/HumanoidMap.cs').read_text()
        block = cs[cs.index('static readonly string[][] Aliases'):cs.index('public static readonly int[] Parent')]
        arrays = [re.findall(r'"([^"]+)"', line) for line in block.splitlines() if 'new[]{' in line]
        self.assertEqual(len(arrays), 12)
        for (role, aliases), cs_aliases in zip(pipeline.CORE_ALIASES.items(), arrays):
            self.assertEqual(aliases[:3], [pipeline.norm(a) for a in cs_aliases][:3], role)


class WeightsTest(unittest.TestCase):
    def test_transfer_and_push_out(self):
        body = np.array([[0, 0, 0], [1, 0, 0], [0, 1, 0]], np.float64)
        bj = np.array([[1, 0, 0, 0], [2, 0, 0, 0], [3, 0, 0, 0]]); bw = np.tile([1, 0, 0, 0.0], (3, 1)).astype(np.float32)
        j, w, _ = weights.transfer_weights(np.array([[0.99, 0.01, 0]]), body, bj, bw)
        self.assertEqual(int(j[0, 0]), 2); self.assertAlmostEqual(float(w[0].sum()), 1.0, places=5)
        normals = np.tile([0, 0, 1.0], (3, 1)).astype(np.float32)
        out, moved = weights.push_out(np.array([[0, 0, -0.01], [1, 0, 0.02]]), body, normals, offset=0.002)
        self.assertEqual(moved, 1); self.assertAlmostEqual(float(out[0, 2]), 0.002, places=6)


if __name__ == '__main__':
    unittest.main()
