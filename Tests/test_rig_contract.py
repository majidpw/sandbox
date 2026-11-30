"""Rig contract shared by the converter and the Quest app: body skin only on deform bones,
eyeball vertices follow the eye, face / breast / hair helpers carry nothing; even skin tone."""
import pathlib, sys, unittest
import numpy as np
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / 'Converter'))
from vam import weights as wt, textures as tx  # noqa: E402


class B:
    def __init__(self, name, parent, pos):
        self.name, self.parent, self.position = name, parent, np.array(pos, float)


def skeleton():
    return [B('hip', -1, (0, 1.0, 0)), B('chest', 0, (0, 1.3, 0)), B('neck', 1, (0, 1.5, 0)), B('head', 2, (0, 1.6, 0)),
            B('lEye', 3, (.03, 1.68, .08)), B('lPectoral', 1, (.08, 1.3, .08)), B('Ponytail08', 3, (0, 1.6, -.1)),
            B('tongue03', 3, (0, 1.62, .05)), B('lowerJaw', 3, (0, 1.6, .06))]


class RigContract(unittest.TestCase):
    def test_deform_rules(self):
        k = dict(zip([b.name for b in skeleton()], wt.deform_bones(skeleton())))
        self.assertTrue(k['hip'] and k['chest'] and k['head'])
        for n in ('lEye', 'lPectoral', 'Ponytail08', 'tongue03', 'lowerJaw'):
            self.assertFalse(k[n], n)
        self.assertTrue(wt.deform_bones([B('lForeArm', -1, (0, 0, 0))])[0])   # "ear" inside "forearm" is not an ear

    def test_contract_moves_helper_weights_to_deform_parents(self):
        bones = skeleton()
        v = np.array([[.03, 1.68, .085],    # on the eyeball -> lEye
                      [0, 1.62, .09],       # face bound to the eye by bad weights -> head
                      [.08, 1.3, .1],       # breast skin on lPectoral -> chest
                      [0, 1.35, .1],        # chest skin bound to a hair bone -> head
                      [0, 1.62, .05]])      # mouth on the tongue -> head
        j = np.array([[4, 0, 0, 0], [4, 0, 0, 0], [5, 0, 0, 0], [6, 0, 0, 0], [7, 0, 0, 0]])
        w = np.array([[1, 0, 0, 0]] * 5, np.float32)
        j2, w2 = wt.apply_rig_contract(v, j, w, bones)
        self.assertEqual(int(j2[0, 0]), 4)
        self.assertEqual([int(x) for x in j2[1:, 0]], [3, 1, 3, 3])
        np.testing.assert_allclose(w2.sum(1), 1, atol=1e-5)

    def test_anatomical_weights_use_only_deform_bones(self):
        bones = skeleton()
        rng = np.random.default_rng(1)
        v = np.c_[rng.uniform(-.1, .1, 400), rng.uniform(1.0, 1.7, 400), rng.uniform(-.05, .1, 400)]
        tris = np.array([[i, i + 1, i + 2] for i in range(0, 396, 3)])
        j, w = wt.anatomical_weights(v, tris, bones)
        j, w = wt.apply_rig_contract(v, j, w, bones)
        deform = wt.deform_bones(bones)
        used = set(int(x) for x in j[w > 0])
        self.assertTrue(all(deform[u] or bones[u].name == 'lEye' for u in used), used)

    def test_components(self):
        labels = wt.components(7, np.array([[0, 1, 2], [2, 3, 0], [4, 5, 6]]))
        self.assertEqual(len(set(labels[:4])), 1); self.assertEqual(len(set(labels[4:])), 1)
        self.assertNotEqual(labels[0], labels[4])

    def test_weld_ids_join_seam_duplicates(self):
        ids = wt.weld_ids(np.array([[0, 0, 0], [1, 0, 0], [0, 0, 0]], float))
        self.assertEqual(ids[0], ids[2]); self.assertNotEqual(ids[0], ids[1])

    def test_quest_app_uses_the_same_lists(self):
        # The app reads the contract version from the GLB; the converter constant must match it.
        src = (pathlib.Path(__file__).resolve().parents[1] / 'Assets/Sandbox/Scripts/LocalModels.cs').read_text()
        self.assertIn(f'public const int RigContract={wt.RIG_CONTRACT};', src)


class BlenderWeights(unittest.TestCase):
    """Real Blender bone-heat through the converter (on Windows this caught the out.npz file lock that
    made every Blender run fall back to anatomical weights)."""
    def test_bone_heat_round_trip(self):
        import convert
        blender = convert.find_blender()
        if not blender:
            self.skipTest('Blender not installed')
        from vam import pipeline
        # closed cylinder along +y, two bones
        ring, rows = 12, 8
        ang = np.linspace(0, 2 * np.pi, ring, endpoint=False)
        v = np.array([[.05 * np.cos(a), y, .05 * np.sin(a)] for y in np.linspace(0, .6, rows) for a in ang])
        v = np.vstack([v, [[0, 0, 0], [0, .6, 0]]])
        tris = []
        for r in range(rows - 1):
            for k in range(ring):
                a, b, c, d = r * ring + k, r * ring + (k + 1) % ring, (r + 1) * ring + k, (r + 1) * ring + (k + 1) % ring
                tris += [[a, c, b], [b, c, d]]
        bot, top = len(v) - 2, len(v) - 1
        for k in range(ring):
            tris += [[bot, k, (k + 1) % ring], [top, (rows - 1) * ring + (k + 1) % ring, (rows - 1) * ring + k]]
        bones = [B('lThigh', -1, (0, 0, 0)), B('lShin', 0, (0, .3, 0))]
        j, w, unweighted = pipeline.run_blender_weights(v.astype(np.float32), np.array(tris), bones, blender)
        self.assertEqual(j.shape, (len(v), 4))
        self.assertLess(unweighted, len(v))
        np.testing.assert_allclose(w[w.sum(1) > 0].sum(1), 1, atol=1e-4)
        # VaM-style render mesh split at seams (here: every triangle has its own vertices) must still work.
        tris = np.array(tris); soup = v[tris.ravel()].astype(np.float32); soup_tris = np.arange(len(soup)).reshape(-1, 3)
        j2, w2, unweighted2 = pipeline.run_blender_weights(soup, soup_tris, bones, blender)
        self.assertLess(unweighted2, len(soup) // 10, 'bone-heat failed on a seam-split mesh')


class DuplicateBodies(unittest.TestCase):
    def test_vam_merged_body_is_dropped(self):
        from vam import pipeline, qsx
        def M(name, v):   # the real mesh type (its == compared arrays and crashed on VaM's merged body)
            return qsx.QMesh(name, 'body', np.asarray(v, np.float32), np.zeros((len(v), 2), np.float32))
        rng = np.random.default_rng(3)
        body = M('body', rng.uniform(-.3, .3, (500, 3)))
        graft = M('graft', rng.uniform(1, 1.1, (60, 3)))                     # a separate part, not on the body
        merged = M('merged', np.vstack([body.vertices, graft.vertices]))     # VaM merged mesh = body + graft
        class Ch: pass
        ch = Ch(); ch.meshes = [graft, body, merged]
        dropped = pipeline.drop_overlapping_body_meshes(ch, body)
        self.assertEqual(sorted(m.name for m in ch.meshes), ['body', 'graft'])
        self.assertEqual(len(dropped), 1)


class NormalMaps(unittest.TestCase):
    def _packed(self, x, y):
        from PIL import Image
        n = 16
        a = np.zeros((n, n, 4), np.uint8)
        a[..., 0] = 255; a[..., 1] = int((y * .5 + .5) * 255); a[..., 2] = int((y * .5 + .5) * 255); a[..., 3] = int((x * .5 + .5) * 255)
        a[0, 0, 3] = 120   # some variation, as in a real map
        return Image.fromarray(a, 'RGBA')

    def test_vam_packed_normal_map_is_unpacked(self):
        out = np.asarray(tx.normal_map(self._packed(.2, -.1)), np.float32) / 255 * 2 - 1
        self.assertAlmostEqual(float(np.median(out[..., 0])), .2, delta=.02)
        self.assertAlmostEqual(float(np.median(out[..., 1])), -.1, delta=.02)
        self.assertGreater(float(out[..., 2].mean()), .9)          # facing outwards: no black skin

    def test_standard_normal_map_kept_and_broken_one_rejected(self):
        from PIL import Image
        flat = Image.new('RGB', (8, 8), (128, 128, 255))
        self.assertEqual(np.asarray(tx.normal_map(flat)).tolist(), np.asarray(flat).tolist())
        self.assertIsNone(tx.normal_map(Image.new('RGBA', (8, 8), (255, 128, 128, 255))))   # packed, alpha lost


class UnusedMaterials(unittest.TestCase):
    def test_pruned_and_renumbered(self):
        from vam import pipeline, qsx
        class Ch: pass
        ch = Ch(); ch.materials = ['a', 'b', 'c', 'd']
        m = qsx.QMesh('m', 'body', np.zeros((3, 3), np.float32), np.zeros((3, 2), np.float32))
        m.submeshes = [(1, np.array([[0, 1, 2]])), (3, np.array([[0, 2, 1]]))]
        ch.meshes = [m]
        self.assertEqual(pipeline.prune_unused_materials(ch), 2)
        self.assertEqual(ch.materials, ['b', 'd'])
        self.assertEqual([mi for mi, _ in m.submeshes], [0, 1])


class SkinTone(unittest.TestCase):
    def test_regions_match_torso(self):
        from PIL import Image
        face = Image.new('RGB', (32, 32), (150, 100, 80)); torso = Image.new('RGB', (32, 32), (180, 130, 105))
        g = tx.skin_balance({0: ('Face', face, (1, 1, 1, 1)), 1: ('Torso', torso, (1, 1, 1, 1))})
        f = np.array(tx.apply_gain(face, g[0]).getpixel((0, 0))[:3]); t = np.array(tx.apply_gain(torso, g[1]).getpixel((0, 0))[:3])
        self.assertLess(np.abs(f - t).max(), 3)

    def test_non_skin_materials_are_left_alone(self):
        for n in ('Irises', 'Eyelashes', 'Teeth', 'Fingernails', 'Cornea'):
            self.assertFalse(tx.is_skin_material(n), n)
        for n in ('Face', 'Torso', 'Limbs', 'Lips', 'Ears', 'Genitalia'):
            self.assertTrue(tx.is_skin_material(n), n)


if __name__ == '__main__':
    unittest.main()
