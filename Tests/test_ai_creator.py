"""AI creator (VaM route): catalog scan, plan cleaning, preset writing, local AI server protocol and the
end-to-end path with a stubbed AI and the fake VaM worker. No real AI or network is used."""
import http.server, json, pathlib, shutil, subprocess, sys, tempfile, threading, unittest
ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'Converter')); sys.path.insert(0, str(ROOT / 'Tools'))
from vam import ai_creator as ai, pipeline  # noqa: E402
import make_vam_sample  # noqa: E402


class AICreatorTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory(); d = pathlib.Path(cls.tmp.name)
        make_vam_sample.main(d / 'sample'); cls.sample = d / 'sample'
        cls.root = d / 'VaM'; (cls.root / 'AddonPackages').mkdir(parents=True)
        shutil.copy(cls.sample / 'SampleVaM' / 'AddonPackages' / 'QuestSandbox.SampleCharacter.1.var', cls.root / 'AddonPackages')
        import zipfile
        with zipfile.ZipFile(cls.root / 'AddonPackages' / 'Test.Wardrobe.1.var', 'w') as z:   # installed clothing/hair items
            z.writestr('meta.json', '{}')
            z.writestr('Custom/Clothing/Female/Test/Dress/Dress.vam', json.dumps({'displayName': 'Summer dress', 'tags': 'dress,summer'}))
            z.writestr('Custom/Clothing/Female/Test/Sandals/Sandals.vam', json.dumps({'displayName': 'Sandals', 'tags': 'shoes'}))
            z.writestr('Custom/Hair/Female/Test/Bob/Bob.vam', json.dumps({'displayName': 'Short bob', 'tags': 'short'}))
        cls.cat = ai.scan(cls.root)

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def test_scan_finds_installed_parts(self):
        s = self.cat.summary()
        self.assertGreaterEqual(s['looks'], 1); self.assertGreaterEqual(s['morphs'], 2)
        self.assertGreaterEqual(s['clothing'], 1); self.assertGreaterEqual(s['hair'], 1)
        self.assertTrue(all(':/' in x['id'] for x in self.cat.morphs))
        self.assertIn('QS Broad Shoulders', {m['name'] for m in self.cat.morphs})

    def raw_plan(self):
        m = next(x for x in self.cat.morphs if x['name'] == 'QS Broad Shoulders')
        return {'name': 'Test Runner!', 'refusal': '', 'base_look': self.cat.looks[0]['id'], 'skin': '',
                'hair': [self.cat.hair[0]['id'], 'Fake.Pkg.1:/Custom/Hair/Female/x.vam'],
                'clothing': [self.cat.clothing[0]['id']], 'notes': 'test',
                'morphs': [{'id': m['id'], 'value': 7}, {'id': 'Nope.Pkg.1:/x.vmi', 'value': .5}]}

    def test_plan_is_restricted_to_catalog(self):
        p = ai.clean_plan(self.raw_plan(), self.cat)
        self.assertEqual(p['name'], 'Test Runner')
        self.assertEqual(len(p['hair']), 1); self.assertEqual(len(p['morphs']), 1)
        self.assertLessEqual(p['morphs'][0]['value'], 1.0)                 # clamped to the morph's range
        self.assertEqual(len(p['dropped']), 2)
        with self.assertRaises(ai.CreatorError):
            ai.clean_plan({**self.raw_plan(), 'refusal': 'real person'}, self.cat)

    def test_preset_is_valid_vam_appearance(self):
        p = ai.clean_plan(self.raw_plan(), self.cat)
        rel = ai.build_preset(p, self.cat, self.root)
        doc = json.loads((self.root / rel).read_text())
        self.assertTrue(rel.startswith('Custom/Atom/Person/Appearance/QuestSandboxAI/'))
        geo = next(s for s in doc['storables'] if s['id'] == 'geometry')
        self.assertEqual([h['id'] for h in geo['hair']], p['hair'])
        self.assertNotIn('SELF:/', json.dumps(doc))                         # package-relative refs rebased
        self.assertTrue(any(m['uid'] == p['morphs'][0]['id'] and float(m['value']) == p['morphs'][0]['value'] for m in geo['morphs']))
        from vam.appearance import parse_appearance
        self.assertEqual(len(parse_appearance(doc).clothing), 1)

    def test_local_server_protocols(self):
        plan = json.dumps(self.raw_plan())
        seen = []

        class H(http.server.BaseHTTPRequestHandler):
            def do_POST(self):
                body = json.loads(self.rfile.read(int(self.headers['Content-Length']))); seen.append((self.path, body))
                out = {'choices': [{'message': {'content': plan}}]} if self.path.startswith('/v1') else {'message': {'content': plan}}
                data = json.dumps(out).encode(); self.send_response(200); self.send_header('Content-Length', str(len(data))); self.end_headers(); self.wfile.write(data)

            def log_message(self, *a):
                pass
        srv = http.server.HTTPServer(('127.0.0.1', 0), H); threading.Thread(target=srv.serve_forever, daemon=True).start()
        try:
            base = f'http://127.0.0.1:{srv.server_port}'
            self.assertEqual(ai.plan_with_local('runner', self.cat, url=base, model='m')['name'], 'Test Runner!')
            self.assertEqual(seen[-1][0], '/api/chat'); self.assertEqual(seen[-1][1]['format'], ai.PLAN_SCHEMA)
            self.assertGreaterEqual(seen[-1][1]['options']['num_ctx'], 16384); self.assertFalse(seen[-1][1]['think'])
            ai.plan_with_local('runner', self.cat, url=base, model='m', image=('QUJD', 'image/jpeg'))
            self.assertEqual(seen[-1][1]['messages'][1]['images'], ['QUJD'])
            ai.plan_with_local('runner', self.cat, url=base + '/v1', model='m')
            self.assertEqual(seen[-1][0], '/v1/chat/completions'); self.assertIn('response_format', seen[-1][1])
        finally:
            srv.shutdown()
        with self.assertRaises(ai.CreatorError):
            ai.plan_with_local('x', self.cat, url='http://127.0.0.1:9', model='m', timeout=2)

    def test_local_server_400_retries_without_think(self):
        plan = json.dumps(self.raw_plan()); bodies = []

        class H(http.server.BaseHTTPRequestHandler):
            def do_POST(self):
                body = json.loads(self.rfile.read(int(self.headers['Content-Length']))); bodies.append(body)
                if 'think' in body:     # like Ollama for a model without a thinking mode
                    data = json.dumps({'error': '"huihui_ai/qwen3-vl" does not support thinking'}).encode(); self.send_response(400)
                else:
                    data = json.dumps({'message': {'content': plan}}).encode(); self.send_response(200)
                self.send_header('Content-Length', str(len(data))); self.end_headers(); self.wfile.write(data)

            def log_message(self, *a):
                pass
        srv = http.server.HTTPServer(('127.0.0.1', 0), H); threading.Thread(target=srv.serve_forever, daemon=True).start()
        try:
            got = ai.plan_with_local('x', self.cat, url=f'http://127.0.0.1:{srv.server_port}', model='m', image=('QUJD', 'image/jpeg'))
            self.assertEqual(got['name'], 'Test Runner!'); self.assertEqual(len(bodies), 2); self.assertNotIn('think', bodies[1])
        finally:
            srv.shutdown()

    def big_catalog(self):
        cat = ai.Catalog()
        cat.morphs = [{'id': f'Creator{i % 50}.MorphPack{i % 7}.3:/Custom/Atom/Person/Morphs/female/Creator/Pack/Very Long Morph Name {i}.vmi',
                       'name': f'Morph {i}', 'group': 'Head/Nose' if i % 3 else 'Body/Torso', 'min': 0, 'max': 1} for i in range(6000)]
        cat.clothing = [{'id': f'Creator.Clothes{i}.1:/Custom/Clothing/Female/Creator/Item{i}/Item{i}.vam', 'name': f'Item {i}', 'tags': 'top'} for i in range(2500)]
        cat.clothing.append({'id': 'Jackaroo.Dress.1:/Custom/Clothing/Female/J/Summer/Summer.vam', 'name': 'Green summer dress', 'tags': 'dress'})
        cat.hair = [{'id': f'H.Hair{i}.1:/Custom/Hair/Female/H/{i}.vam', 'name': f'Hair {i}', 'tags': ''} for i in range(800)]
        cat.looks = [{'id': f'L.Look{i}.1:/Custom/Atom/Person/Appearance/{i}.vap', 'name': f'Look {i}'} for i in range(300)]
        return cat

    def test_catalog_fits_context_and_keeps_matches(self):
        cat = self.big_catalog()
        for budget in (16384 - 5500, 4000):
            text = ai.catalog_text(cat, budget, 'woman in a green summer dress')
            self.assertLessEqual(ai.tokens(ai.SYSTEM + text), budget)
            self.assertIn('Green summer dress', text)
            self.assertNotIn('/Custom/', text)
        code = next(x['sid'] for x in cat.clothing if x['name'] == 'Green summer dress')
        plan = ai.clean_plan({'name': 'x', 'refusal': '', 'picture_kind': 'none', 'base_look': 'l1', 'skin': '', 'hair': ['h2'],
                              'clothing': [code, 'c999999'], 'morphs': [{'id': 'm5', 'value': .5}], 'notes': ''}, cat)
        self.assertTrue(plan['clothing'][0].startswith('Jackaroo.Dress.1:/'))
        self.assertEqual(plan['base_look'], cat.looks[0]['id']); self.assertEqual(plan['morphs'][0]['id'], cat.morphs[4]['id'])
        self.assertIn('c999999', plan['dropped'])

    def serve(self, handler):
        srv = http.server.HTTPServer(('127.0.0.1', 0), handler); threading.Thread(target=srv.serve_forever, daemon=True).start()
        self.addCleanup(srv.shutdown)
        return f'http://127.0.0.1:{srv.server_port}'

    def test_context_too_long_retries_smaller_and_errors_are_clear(self):
        plan = json.dumps(self.raw_plan()); sizes = []

        class H(http.server.BaseHTTPRequestHandler):
            def do_POST(self):
                body = json.loads(self.rfile.read(int(self.headers['Content-Length'])))
                n = len(body['messages'][0]['content']); sizes.append(n)
                if n > 30000:
                    data = json.dumps({'error': f'request ({n // 3} tokens) exceeds the available context size (16384 tokens), try increasing it'}).encode(); self.send_response(400)
                else:
                    data = json.dumps({'message': {'content': 'Here you go:\n```json\n' + plan + '\n```'}}).encode(); self.send_response(200)
                self.send_header('Content-Length', str(len(data))); self.end_headers(); self.wfile.write(data)

            def log_message(self, *a):
                pass
        url = self.serve(H); notes = []
        got = ai.plan_with_local('dress', self.big_catalog(), url=url, model='m', context=32768, progress=notes.append)
        self.assertEqual(got['name'], 'Test Runner!'); self.assertGreater(sizes[0], sizes[-1])
        self.assertTrue(any('smaller' in n for n in notes))

        class Mem(http.server.BaseHTTPRequestHandler):
            def do_POST(self):
                self.rfile.read(int(self.headers['Content-Length']))
                data = json.dumps({'error': 'model requires more system memory (40 GiB) than is available (20 GiB)'}).encode()
                self.send_response(500); self.send_header('Content-Length', str(len(data))); self.end_headers(); self.wfile.write(data)

            def log_message(self, *a):
                pass
        with self.assertRaisesRegex(ai.CreatorError, 'Not enough memory'):
            ai.plan_with_local('x', self.cat, url=self.serve(Mem), model='m')

    def test_end_to_end_with_stub_ai(self):
        launcher = lambda cmd, cwd: subprocess.Popen([sys.executable, str(ROOT / 'Tests' / 'fake_vam.py'), str(self.root), str(self.sample / 'SampleCharacter.qsx.json'), 'ok'])
        opts = pipeline.Options(vam_root=str(self.root), weights='envelope', previews=False)
        r = pipeline.ai_create('a sporty runner', self.root / 'out' / 'AI.glb', opts, planner=lambda d, c: self.raw_plan(), launcher=launcher)
        self.assertEqual(r['status'], 'ok', r.get('error'))
        self.assertEqual(r['ai']['vam_export']['request']['preset'], r['ai']['preset'])
        self.assertIn('## AI creator', pathlib.Path(r['output'] + '.report.md').read_text())

    def picture(self):
        from PIL import Image
        f = pathlib.Path(self.tmp.name) / 'ref.png'; Image.new('RGB', (3000, 2000), (200, 80, 60)).save(f)
        return f

    def test_reference_picture_is_resized_and_sent(self):
        b64, media = ai.load_reference_image(self.picture())
        import base64, io
        from PIL import Image
        self.assertEqual(media, 'image/jpeg'); self.assertLessEqual(max(Image.open(io.BytesIO(base64.b64decode(b64))).size), 1568)
        got = {}
        launcher = lambda cmd, cwd: subprocess.Popen([sys.executable, str(ROOT / 'Tests' / 'fake_vam.py'), str(self.root), str(self.sample / 'SampleCharacter.qsx.json'), 'ok'])
        def planner(d, c, pic=None):
            got['pic'] = pic; return self.raw_plan()
        opts = pipeline.Options(vam_root=str(self.root), weights='envelope', previews=False)
        r = pipeline.ai_create('', self.root / 'out' / 'Pic.glb', opts, planner=planner, launcher=launcher, image=self.picture())
        self.assertEqual(r['status'], 'ok', r.get('error')); self.assertEqual(got['pic'][1], 'image/jpeg')
        self.assertIn('Reference picture', pathlib.Path(r['output'] + '.report.md').read_text())

    def run_pic(self, kind, fictional):
        launcher = lambda cmd, cwd: subprocess.Popen([sys.executable, str(ROOT / 'Tests' / 'fake_vam.py'), str(self.root), str(self.sample / 'SampleCharacter.qsx.json'), 'ok'])
        opts = pipeline.Options(vam_root=str(self.root), weights='envelope', previews=False)
        plan = {**self.raw_plan(), 'picture_kind': kind}
        return pipeline.ai_create('', self.root / 'out' / f'Fit_{kind}_{fictional}.glb', opts, planner=lambda d, c, pic=None: plan,
                                  launcher=launcher, image=self.picture(), fictional=fictional, judge=lambda *a: {'score': 5, 'changes': []})

    def test_fitting_needs_user_confirmation_and_ai_classification(self):
        r = self.run_pic('fictional', False)
        self.assertEqual(r['status'], 'ok', r.get('error')); self.assertIn('tick', r['ai']['fitting'])
        r = self.run_pic('photo', True)
        self.assertIn('real-person photos are style-only', r['ai']['fitting'])
        r = self.run_pic('fictional', True)
        self.assertEqual(r['status'], 'ok', r.get('error'))
        self.assertIsInstance(r['ai']['fitting'], dict)                # fitting ran (sample has no usable face morphs)
        self.assertIn('face', r['ai']['fitting'])

    def test_vision_slot_used_for_pictures(self):
        r = self.run_pic('fictional', False)
        self.assertEqual(r['ai']['ai_slot']['model'], ai.DEFAULT_SLOTS['vision']['model'])

    def test_claude_request_shape(self):
        """The Claude call: structured output schema, fallbacks, catalog in the system prompt (client stubbed)."""
        import anthropic
        captured = {}

        class FakeMessages:
            def create(self, **kw):
                captured.update(kw)
                block = type('B', (), {'type': 'text', 'text': json.dumps(AICreatorTest.raw_plan(self_ref))})()
                return type('R', (), {'stop_reason': 'end_turn', 'content': [block], 'stop_details': None})()
        self_ref = self
        fake = type('C', (), {'beta': type('Beta', (), {'messages': FakeMessages()})()})()
        orig = anthropic.Anthropic
        anthropic.Anthropic = lambda **kw: fake
        try:
            plan = ai.plan_with_claude('runner', self.cat, api_key='test', image=('QUJD', 'image/jpeg'))
        finally:
            anthropic.Anthropic = orig
        self.assertEqual(plan['name'], 'Test Runner!')
        self.assertEqual(captured['model'], 'claude-opus-5-5')
        self.assertEqual(captured['output_config']['format']['schema'], ai.PLAN_SCHEMA)
        self.assertEqual(captured['fallbacks'], 'default')
        self.assertIn('QS Broad Shoulders', captured['system'])
        content = captured['messages'][0]['content']
        self.assertEqual(content[0]['type'], 'image'); self.assertEqual(content[0]['source']['data'], 'QUJD')
        self.assertIn('FICTIONAL character', captured['system'])


if __name__ == '__main__':
    unittest.main()
