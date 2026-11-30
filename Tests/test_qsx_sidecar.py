"""QuestExport 1.3+ writes textures as PNG files next to the .qsx.json (textures_png_files)."""
import base64, json, pathlib, sys, tempfile, unittest
import numpy as np

sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / 'Converter'))
from vam import qsx  # noqa: E402

PNG = b'\x89PNG\r\n\x1a\nfake'


def doc(files):
    tri = {'name': 'b', 'kind': 'body', 'vertices': base64.b64encode(np.array([0, 0, 0, 1, 0, 0, 0, 1, 0], '<f4').tobytes()).decode(),
           'submeshes': [{'material': 0, 'triangles': base64.b64encode(np.array([0, 1, 2], '<i4').tobytes()).decode()}]}
    return {'format': 'qsx', 'version': 1, 'bones': [], 'meshes': [tri],
            'materials': [{'name': 'Torso', 'shader': 's', 'textures_png_files': files}]}


class SidecarTests(unittest.TestCase):
    def test_reads_png_next_to_export(self):
        with tempfile.TemporaryDirectory() as d:
            d = pathlib.Path(d)
            (d / 'x.tex000.png').write_bytes(PNG)
            (d / 'x.qsx.json').write_text(json.dumps(doc({'diffuse': 'x.tex000.png'})))
            ch = qsx.load(d / 'x.qsx.json')
            self.assertEqual(ch.materials[0].textures['diffuse'], PNG)

    def test_numbers_written_as_strings(self):
        # VaM's SimpleJSON serialises numbers as strings; the first real export with materials did this.
        d = doc({})
        d['version'] = '1'
        d['materials'][0].update({'color': ['1', '0.9', '0.8', '1'], 'gloss': '0.5', 'alpha_adjust': '-0.2', 'render_queue': '2450'})
        d['meshes'][0]['submeshes'][0]['material'] = '0'
        d['meshes'][0]['to_world'] = [str(x) for x in (1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1)]
        d['bones'] = [{'name': 'hip', 'parent': '-1', 'position': ['0', '1', '0'], 'rotation': ['0', '0', '0', '1']}]
        ch = qsx.load(json.dumps(d).encode())
        m = ch.materials[0]
        self.assertEqual((m.color, m.gloss, m.alpha_adjust, m.render_queue), ((1.0, 0.9, 0.8, 1.0), 0.5, -0.2, 2450))
        self.assertEqual(1 + m.alpha_adjust, 0.8)

    def test_rejects_paths_and_missing_files(self):
        with tempfile.TemporaryDirectory() as d:
            d = pathlib.Path(d)
            for bad in ('../evil.png', 'sub/x.png', 'C:\\\\x.png', 'x.exe'):
                (d / 'a.qsx.json').write_text(json.dumps(doc({'diffuse': bad})))
                with self.assertRaises(ValueError):
                    qsx.load(d / 'a.qsx.json')
            (d / 'b.qsx.json').write_text(json.dumps(doc({'diffuse': 'missing.png'})))
            with self.assertRaises(ValueError):
                qsx.load(d / 'b.qsx.json')


if __name__ == '__main__':
    unittest.main()
