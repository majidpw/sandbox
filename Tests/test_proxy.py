"""Hub proxy option: URL validation, password redaction, and requests actually routed via the proxy."""
import json, pathlib, sys, threading, unittest
from http.server import BaseHTTPRequestHandler, HTTPServer

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / 'Converter'))
from vam import hub  # noqa: E402


class RecordingProxy(BaseHTTPRequestHandler):
    seen = []

    def do_POST(self):
        self.rfile.read(int(self.headers.get('Content-Length', 0)))
        RecordingProxy.seen.append(self.path)   # a proxy receives the absolute target URL
        body = json.dumps({'packages': {}}).encode()
        self.send_response(200); self.send_header('Content-Type', 'application/json')
        self.send_header('Content-Length', str(len(body))); self.end_headers(); self.wfile.write(body)

    def log_message(self, *a):
        pass


class ProxyTests(unittest.TestCase):
    def test_normalize(self):
        self.assertIsNone(hub.normalize_proxy(''))
        self.assertIsNone(hub.normalize_proxy(None))
        self.assertEqual(hub.normalize_proxy('10.0.0.5:3128'), 'http://10.0.0.5:3128')
        self.assertEqual(hub.normalize_proxy(' http://p.example:8080 '), 'http://p.example:8080')
        for bad in ('ftp://p:21', 'http://:8080', 'http://p.example:port'):
            with self.assertRaises(hub.HubError):
                hub.normalize_proxy(bad)

    def test_redact(self):
        self.assertEqual(hub.redact('http://me:secret@p.example:8080'), 'http://me:***@p.example:8080')
        self.assertEqual(hub.redact('http://p.example:8080'), 'http://p.example:8080')

    def test_requests_go_through_proxy(self):
        srv = HTTPServer(('127.0.0.1', 0), RecordingProxy)
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        try:
            RecordingProxy.seen.clear()
            c = hub.HubClient(base_url='http://hub.invalid', proxy=f'127.0.0.1:{srv.server_port}', timeout=5)
            self.assertEqual(c.find_packages(['a.b.1']), {'a.b.1': None})
            self.assertEqual(RecordingProxy.seen, ['http://hub.invalid' + hub.API])
        finally:
            srv.shutdown()


if __name__ == '__main__':
    unittest.main()
