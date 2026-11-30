"""Face/body fitting maths on the sample character with synthetic morphs and synthetic detections
(MediaPipe itself is exercised only when installed, in test_mediapipe_runs)."""
import pathlib, sys, tempfile, unittest
import numpy as np
from PIL import Image
ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'Converter')); sys.path.insert(0, str(ROOT / 'Tools'))
from vam import fitting, pipeline, qsx  # noqa: E402
import make_vam_sample  # noqa: E402


class FittingTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory(); d = pathlib.Path(cls.tmp.name)
        make_vam_sample.main(d)
        cls.ch = qsx.load(d / 'SampleCharacter.qsx.json'); b = cls.ch.body
        R, q, t, _ = pipeline.facing_transform(cls.ch.bones, b.vertices)
        cls.V0 = b.vertices @ R.T + t
        cls.head = np.asarray(cls.ch.bones[pipeline.find_bone(cls.ch.bones, pipeline.CORE_ALIASES['Head'])].position) @ R.T + t
        sel = fitting.face_region(cls.V0, cls.head)
        rng = np.random.default_rng(1)
        cls.basis = []
        for k in range(4):   # smooth synthetic face morphs
            c = cls.head + rng.normal(scale=.04, size=3); dirv = rng.normal(size=3); dirv /= np.linalg.norm(dirv)
            D = np.zeros_like(cls.V0); w = np.exp(-np.linalg.norm(cls.V0 - c, axis=1) ** 2 / .002) * sel
            D[:] = w[:, None] * dirv * .02
            cls.basis.append(({'id': f'm{k}', 'name': f'Morph {k}', 'min': 0, 'max': 1, 'value': 0.0}, D))
        cls.sel = sel

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def test_bounded_ridge_respects_bounds(self):
        A = np.eye(3); dw = fitting.bounded_ridge(A, np.array([2., -1, .5]), np.zeros(3), np.zeros(3), np.zeros(3), np.ones(3), 1e-9)
        np.testing.assert_allclose(dw, [1, 0, .5], atol=1e-6)

    def test_face_landmark_fit_recovers_target(self):
        truth = np.array([.6, .3, 0, .8])
        Vt = self.V0 + sum(truth[i] * self.basis[i][1] for i in range(4))
        idx = np.where(self.sel)[0]
        lo, hi = self.V0[self.sel].min(0) - .01, self.V0[self.sel].max(0) + .01
        cam = fitting.Camera(lo, hi, (512, 512))
        # Stand-in landmarks: front-surface vertices at least 9 px apart (like MediaPipe's spread-out points).
        P = cam.project(self.V0); verts = []
        for v in idx[np.argsort(-self.V0[idx, 2])]:
            if self.V0[v, 2] > self.head[2] and all(np.linalg.norm(P[v] - P[u]) > 9 for u in verts):
                verts.append(v)
        verts = np.array(verts); self.assertGreater(len(verts), 40)
        ang = .2; Rm = np.array([[np.cos(ang), -np.sin(ang)], [np.sin(ang), np.cos(ang)]])
        ref_pts = (1.7 * (Rm @ cam.project(Vt[verts]).T)).T + [40, -25]   # picture: other scale, rotation, position
        ref_img = Image.new('RGB', (64, 64))
        orig = fitting.detect_face
        fitting.detect_face = lambda img, progress=None: ref_pts if img is ref_img else cam.project(self.V0[verts])
        try:
            res = fitting.fit_face_landmarks(self.ch.body, self.V0, self.basis, self.ch.materials, self.head, ref_img, effort='best')
        finally:
            fitting.detect_face = orig
        self.assertLess(res['error_after'], res['error_before'] * .5)
        got = np.array([res['values'].get(f'm{i}', 0.0) for i in range(4)])
        self.assertLess(np.abs(got - truth).max(), .25, got)

    def test_body_fit_moves_towards_target(self):
        b = self.ch.body; R, q, t, _ = pipeline.facing_transform(self.ch.bones, b.vertices)
        pos = lambda al: (lambda i: None if i is None else np.asarray(self.ch.bones[i].position) @ R.T + t)(pipeline.find_bone(self.ch.bones, al))
        joints = pipeline._body_joints(self.ch, R, t, pos)
        rng = np.random.default_rng(2)
        basis = []
        sh, hp, kn = joints['shoulder'], joints['hip'], joints['knee']
        for k, y in enumerate((sh + .25 * (hp - sh), sh + .62 * (hp - sh), hp + .05 * (kn - hp), hp + .35 * (kn - hp))):
            D = np.zeros_like(self.V0); band = np.exp(-(self.V0[:, 1] - y) ** 2 / .003)
            D[:, 0] = self.V0[:, 0] * band * .3
            basis.append(({'id': f'b{k}', 'name': f'Body {k}', 'min': 0, 'max': 1, 'value': 0.0}, D))
        truth = np.array([.5, .2, .7, .4])
        Vt = self.V0 + sum(truth[i] * basis[i][1] for i in range(4))
        target = fitting.body_measures_model(Vt, joints)
        self.assertEqual(len(target), 4)
        orig = fitting.body_measures_ref
        fitting.body_measures_ref = lambda img, progress=None: target
        try:
            res = fitting.fit_body(self.V0, basis, joints, Image.new('RGB', (8, 8)), effort='best')
        finally:
            fitting.body_measures_ref = orig
        self.assertLess(res['error_after'], res['error_before'] * .5)

    def test_vision_judge_keeps_best_round(self):
        calls = []
        def ask(system, text, images, schema):
            calls.append(len(images))
            return {'score': 3 + len(calls), 'changes': [{'index': 0, 'value': .1 * len(calls)}]}
        res = fitting.fit_face_judge(self.ch.body, self.V0, self.basis, self.ch.materials, self.head, Image.new('RGB', (64, 64)), ask, effort='quick')
        self.assertEqual(calls, [2] * fitting.EFFORT['quick']['judge_rounds'])     # picture + render each round
        self.assertEqual(res['score_best'], 3 + len(calls))

    def test_candidate_filter_excludes_expressions(self):
        cat = [{'id': 'a', 'name': 'Nose Width', 'group': 'Head/Nose'}, {'id': 'b', 'name': 'Smile', 'group': 'Pose/Expressions'},
               {'id': 'c', 'name': 'Waist', 'group': 'Body/Torso'}]
        self.assertEqual([m['id'] for m in fitting.candidate_morphs(cat, 'face')], ['a'])
        self.assertEqual([m['id'] for m in fitting.candidate_morphs(cat, 'body')], ['c'])

    @unittest.skipUnless(pathlib.Path(fitting.MODEL_FILES['face'][0]).name and __import__('importlib').util.find_spec('mediapipe'), 'mediapipe not installed')
    def test_mediapipe_runs(self):
        try:
            self.assertIsNone(fitting.detect_face(Image.new('RGB', (256, 256), (90, 90, 90))))   # no face in a blank image
        except fitting.FitError as e:
            self.skipTest(str(e))


if __name__ == '__main__':
    unittest.main()
