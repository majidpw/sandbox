"""Hub downloads: resume after a dropped connection, no leftover .part files, clean-up of old ones."""
import io, os, pathlib, sys, tempfile, threading, time, unittest, zipfile
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / 'Converter'))
from vam import hub  # noqa: E402


def package_bytes():
    buf = io.BytesIO()
    with zipfile.ZipFile(buf, 'w', zipfile.ZIP_STORED) as z:
        z.writestr('meta.json', '{}'); z.writestr('Custom/big.bin', os.urandom(300_000))
    return buf.getvalue()


DATA = package_bytes()


class Flaky(BaseHTTPRequestHandler):
    """First response is cut after 100 kB; later requests honour Range."""
    requests = []
    cut = True

    def do_GET(self):
        rng = self.headers.get('Range')
        Flaky.requests.append(rng)
        start = int(rng.split('=')[1].split('-')[0]) if rng and Flaky.ranges else 0
        body = DATA[start:]
        self.send_response(206 if start else 200)
        self.send_header('Content-Type', 'application/octet-stream')
        self.send_header('Content-Length', str(len(body))); self.end_headers()
        if Flaky.cut:
            Flaky.cut = False
            self.wfile.write(body[:100_000]); self.wfile.flush()
            self.connection.shutdown(2)   # drop mid-transfer
            return
        self.wfile.write(body)

    def log_message(self, *a):
        pass


class DownloadTests(unittest.TestCase):
    def run_download(self, ranges):
        Flaky.requests = []; Flaky.cut = True; Flaky.ranges = ranges
        srv = ThreadingHTTPServer(('127.0.0.1', 0), Flaky)
        threading.Thread(target=srv.serve_forever, daemon=True).start()
        base = f'http://127.0.0.1:{srv.server_port}'
        try:
            c = hub.HubClient(base_url=base, consent=True, timeout=10, proxy='')
            c.backoff = 0.01
            with tempfile.TemporaryDirectory() as d:
                info = {'filename': 'a.b.1.var', 'downloadUrl': base + '/get/a.b.1.var', 'file_size': str(len(DATA))}
                f = c.download(info, d)
                self.assertEqual(f.read_bytes(), DATA)
                self.assertEqual(list(pathlib.Path(d).glob('*.part')), [])
        finally:
            srv.shutdown()

    def test_resumes_with_range(self):
        self.run_download(ranges=True)
        self.assertEqual(Flaky.requests[0], None)
        self.assertTrue(Flaky.requests[1].startswith('bytes='))

    def test_restarts_when_range_ignored(self):
        self.run_download(ranges=False)

    def test_old_partials_removed(self):
        with tempfile.TemporaryDirectory() as d:
            old = pathlib.Path(d) / 'tmpabc.part'; old.write_bytes(b'')
            os.utime(old, (time.time() - 3600, time.time() - 3600))
            fresh = pathlib.Path(d) / 'tmpnew.part'; fresh.write_bytes(b'')
            hub.clean_partials(d)
            self.assertFalse(old.exists()); self.assertTrue(fresh.exists())


if __name__ == '__main__':
    unittest.main()
