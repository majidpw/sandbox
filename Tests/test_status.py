"""Step detection and ETA of the AI creator status window."""
import pathlib, sys, unittest
sys.path.insert(0, str(pathlib.Path(__file__).resolve().parents[1] / 'Converter'))
from vam.status import classify, remaining  # noqa: E402


class StatusTest(unittest.TestCase):
    def test_messages_map_to_phases(self):
        for m, p in [('Scanning your VaM folder', 'scan'), ('AI catalog: 300 of 9600 items', 'ai'), ('Wrote VaM preset x', 'ai'),
                     ('Starting VaM in the background to export x', 'export'), ('Face fitting 2/6: landmark error', 'fit'),
                     ('Vision AI round 3/12', 'fit'), ('Writing GLB', 'convert'), ('Done', 'convert')]:
            self.assertEqual(classify(m), p, m)

    def test_eta(self):
        exp = {'scan': 15, 'ai': 90, 'export': 75, 'fit': 120, 'convert': 40}
        order = ['scan', 'ai', 'export', 'convert']
        self.assertEqual(remaining(exp, order, None, 0), 220)
        self.assertEqual(remaining(exp, order, 'ai', 30), 60 + 75 + 40)
        self.assertEqual(remaining(exp, order, 'ai', 500), 5 + 75 + 40)        # overrunning step: never below 5 s


if __name__ == '__main__':
    unittest.main()
