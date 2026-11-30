import http.server, io, json, pathlib, subprocess, sys, tempfile, threading, unittest, zipfile
ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'Converter')); sys.path.insert(0, str(ROOT / 'Tools'))
from vam import hub, auto, pipeline, vamfs  # noqa: E402
import make_vam_sample  # noqa: E402


def var_bytes(deps):
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w') as z:
        z.writestr('meta.json', json.dumps({'dependencies': {d: {} for d in deps}}))
    return buf.getvalue()


class FakeHub:
    """Serves the Hub's findPackages JSON shape and package downloads (gated by the consent cookie)."""
    packages = {'Dep.One': ('Dep.One.3.var', ['Dep.Two.latest']), 'Dep.Two': ('Dep.Two.1.var', [])}

    def __init__(self):
        outer = self

        class H(http.server.BaseHTTPRequestHandler):
            def log_message(self, *a): pass

            def do_POST(self):
                q = json.loads(self.rfile.read(int(self.headers['Content-Length'])))['packages'].split(',')
                res = {}
                for name in q:
                    base = '.'.join(name.split('.')[:2])
                    if base in outer.packages:
                        fn, deps = outer.packages[base]
                        res[name] = {'filename': fn, 'file_size': str(len(var_bytes(deps))), 'licenseType': 'CC BY', 'username': 'tester',
                                     'downloadUrl': f'{outer.url}/resources/1/version/1/download?file={fn}'}
                    else:
                        res[name] = {'filename': 'null', 'downloadUrl': 'null'}
                self._send(json.dumps({'packages': res}).encode(), 'application/json')

            def do_GET(self):
                if 'vamhubconsent=yes' not in (self.headers.get('Cookie') or ''):
                    return self._send(b'<html>Adult Content Warning</html>', 'text/html; charset=utf-8')
                fn = self.path.split('file=')[1]
                deps = next(d for f, d in outer.packages.values() if f == fn)
                self._send(var_bytes(deps), 'application/octet-stream')

            def _send(self, body, ctype):
                self.send_response(200); self.send_header('Content-Type', ctype); self.send_header('Content-Length', str(len(body))); self.end_headers(); self.wfile.write(body)

        self.server = http.server.HTTPServer(('127.0.0.1', 0), H)
        self.url = f'http://127.0.0.1:{self.server.server_port}'
        threading.Thread(target=self.server.serve_forever, daemon=True).start()

    def close(self):
        self.server.shutdown()


class HubTest(unittest.TestCase):
    def setUp(self):
        self.hub = FakeHub(); self.tmp = tempfile.TemporaryDirectory(); self.root = pathlib.Path(self.tmp.name) / 'VaM'
        (self.root / 'AddonPackages').mkdir(parents=True)
        self.look = self.root / 'AddonPackages' / 'Me.Look.1.var'; self.look.write_bytes(var_bytes(['Dep.One.latest', 'Paid.Thing.2']))

    def tearDown(self):
        self.hub.close(); self.tmp.cleanup()

    def test_recursive_download_with_consent(self):
        fs = vamfs.VaMFileSystem(self.root)
        r = hub.ensure_dependencies(self.look, fs, hub.HubClient(self.hub.url, consent=True))
        self.assertEqual(sorted(d['file'] for d in r['downloaded']), ['Dep.One.3.var', 'Dep.Two.1.var'])   # Two is a dependency of One
        self.assertEqual([m['package'] for m in r['missing']], ['Paid.Thing.2'])
        self.assertTrue((self.root / 'AddonPackages' / hub.SUBFOLDER / 'Dep.Two.1.var').is_file())
        r2 = hub.ensure_dependencies(self.look, vamfs.VaMFileSystem(self.root), hub.HubClient(self.hub.url, consent=True))
        self.assertEqual(r2['downloaded'], []); self.assertIn('Dep.One.latest', r2['installed'])

    def test_no_download_without_consent(self):
        r = hub.ensure_dependencies(self.look, vamfs.VaMFileSystem(self.root), hub.HubClient(self.hub.url, consent=False))
        self.assertEqual(r['downloaded'], [])
        self.assertTrue(any('confirmation' in m['reason'] for m in r['missing'] if isinstance(m, dict)))
        sub = self.root / 'AddonPackages' / hub.SUBFOLDER
        self.assertEqual([f.name for f in sub.glob('*.var')] if sub.exists() else [], [])

    def test_unavailable_packages_are_remembered(self):
        calls = []
        class Counting(hub.HubClient):
            def find_packages(self, refs):
                calls.append(sorted(refs)); return super().find_packages(refs)
        hub.ensure_dependencies(self.look, vamfs.VaMFileSystem(self.root), Counting(self.hub.url, consent=True))
        self.assertIn('Paid.Thing.2', calls[0])
        calls.clear()
        r = hub.ensure_dependencies(self.look, vamfs.VaMFileSystem(self.root), Counting(self.hub.url, consent=True))
        self.assertEqual(calls, [])                                   # nothing left to ask the Hub
        self.assertEqual([m['package'] for m in r['missing']], ['Paid.Thing.2'])
        self.assertIn('checked earlier', r['missing'][0]['reason'])

    def test_newer_installed_version_satisfies_exact_reference(self):
        (self.root / 'AddonPackages' / 'Paid.Thing.5.var').write_bytes(var_bytes([]))
        r = hub.ensure_dependencies(self.look, vamfs.VaMFileSystem(self.root), hub.HubClient(self.hub.url, consent=True))
        self.assertIn('Paid.Thing.2', r['installed'])
        self.assertEqual(r['substituted'], [{'package': 'Paid.Thing.2', 'using': 'Paid.Thing.5.var'}])

    def test_rejects_unsafe_names_and_foreign_urls(self):
        c = hub.HubClient(self.hub.url, consent=True)
        self.assertRaises(hub.HubError, c.download, {'filename': '../evil.1.var', 'downloadUrl': self.hub.url + '/x', 'file_size': '1'}, self.root)
        self.assertRaises(hub.HubError, c.download, {'filename': 'A.B.1.var', 'downloadUrl': 'https://elsewhere.example/x', 'file_size': '1'}, self.root)


class AutoModeTest(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.tmp = tempfile.TemporaryDirectory(); d = pathlib.Path(cls.tmp.name)
        make_vam_sample.main(d / 'sample'); cls.sample = d / 'sample'
        cls.root = d / 'VaM'; (cls.root / 'AddonPackages').mkdir(parents=True)
        cls.var = cls.sample / 'SampleVaM' / 'AddonPackages' / 'QuestSandbox.SampleCharacter.1.var'

    @classmethod
    def tearDownClass(cls):
        cls.tmp.cleanup()

    def launcher(self, mode):
        return lambda cmd, cwd: subprocess.Popen([sys.executable, str(ROOT / 'Tests' / 'fake_vam.py'), str(self.root), str(self.sample / 'SampleCharacter.qsx.json'), mode])

    def test_one_click_conversion(self):
        opts = pipeline.Options(vam_root=str(self.root), weights='envelope', previews=False)
        r = pipeline.auto_convert(self.var, self.root / 'out' / 'Sample.glb', opts, download_dependencies=False, launcher=self.launcher('ok'))
        self.assertEqual(r['status'], 'ok', r.get('error'))
        self.assertTrue((self.root / 'AddonPackages' / auto.PLUGIN_VAR).is_file())
        req = r['auto']['vam_export']['request']
        self.assertTrue(req['preset'].endswith('Appearance/QuestSandbox/Sample.vap'))   # preset preferred over scene
        self.assertTrue(any((self.root / p).is_file() for p in auto.SESSION_DEFAULTS))
        self.assertIn('Automatic mode', pathlib.Path(r['output'] + '.report.md').read_text())
        # No request is left behind: VaM started normally later must not export again and quit.
        self.assertFalse((self.root / auto.AUTO_DIR / 'request.json').exists())
        self.assertIn('created', req)

    def test_browser_renamed_var_is_fixed(self):
        bad = self.root / 'AddonPackages' / 'QuestSandbox.SampleCharacter.1(1).var'
        bad.write_bytes(self.var.read_bytes())
        opts = pipeline.Options(vam_root=str(self.root), weights='envelope', previews=False)
        r = pipeline.auto_convert(bad, self.root / 'out' / 'R.glb', opts, download_dependencies=False, launcher=self.launcher('ok'))
        self.assertEqual(r['status'], 'ok', r.get('error'))
        self.assertFalse(bad.exists()); self.assertTrue((self.root / 'AddonPackages' / 'QuestSandbox.SampleCharacter.1.var').is_file())
        self.assertTrue(r['auto']['vam_export']['request']['preset'].startswith('QuestSandbox.SampleCharacter.1:/'))

    def test_worker_error_is_reported(self):
        opts = pipeline.Options(vam_root=str(self.root), previews=False)
        r = pipeline.auto_convert(self.var, self.root / 'out' / 'E.glb', opts, download_dependencies=False, launcher=self.launcher('error'))
        self.assertEqual(r['status'], 'failed'); self.assertIn('presetBrowsePath', r['error'])

    def test_worker_never_starting_gives_one_time_fix(self):
        orig = auto.export_with_vam
        def short(*a, **k):
            k['timeout'] = 4; return orig(*a, **k)
        auto.export_with_vam = short
        try:
            opts = pipeline.Options(vam_root=str(self.root), previews=False)
            r = pipeline.auto_convert(self.var, self.root / 'out' / 'N.glb', opts, download_dependencies=False, launcher=self.launcher('no-worker'))
        finally:
            auto.export_with_vam = orig
        self.assertEqual(r['status'], 'failed'); self.assertIn('Timed out', r['error'])


if __name__ == '__main__':
    unittest.main()
