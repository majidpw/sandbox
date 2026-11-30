import unittest, tempfile, zipfile, pathlib, sys, json, struct
ROOT=pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0,str(ROOT/'Converter'))
from glbcheck import check
from convert import inspect_var,extract_glb
class ConverterTest(unittest.TestCase):
    def test_sample(self):
        r=check(ROOT/'Samples/Robot.glb');self.assertEqual(r['skins'],1);self.assertGreater(r['triangles'],0)
        self.assertEqual((ROOT/'Samples/Robot.glb').read_bytes(),(ROOT/'Assets/Resources/Robot.bytes').read_bytes())
    def test_var_roundtrip(self):
        with tempfile.TemporaryDirectory() as d:
            d=pathlib.Path(d);z=d/'example.var';out=d/'out.glb'
            with zipfile.ZipFile(z,'w') as f:
                f.write(ROOT/'Samples/Robot.glb','../robot.glb');f.writestr('meta.json','{"dependencies":{}}');f.writestr('foo.vap','{}')
            self.assertEqual(inspect_var(z)['assets']['meshes'],['../robot.glb'])
            extract_glb(z,'../robot.glb',out);self.assertTrue(out.exists());self.assertFalse((d.parent/'robot.glb').exists());self.assertEqual(check(out)['skins'],1)
    def test_corrupt(self):
        with tempfile.TemporaryDirectory() as d:
            p=pathlib.Path(d)/'x.glb';p.write_bytes(b'bad');self.assertRaises(ValueError,check,p)
    def test_external_uri(self):
        with tempfile.TemporaryDirectory() as d:
            p=pathlib.Path(d)/'x.glb';j=json.dumps({'asset':{'version':'2.0'},'images':[{'uri':'https://example.com/x.png'}]}).encode();j+=b' '*(-len(j)%4);p.write_bytes(struct.pack('<IIIII',0x46546c67,2,20+len(j),len(j),0x4e4f534a)+j);self.assertRaisesRegex(ValueError,'External URI',check,p)
    def test_failed_extraction_keeps_output(self):
        with tempfile.TemporaryDirectory() as d:
            d=pathlib.Path(d);z=d/'x.var';out=d/'old.glb';out.write_bytes(b'old')
            with zipfile.ZipFile(z,'w') as f:f.writestr('bad.glb','not glb')
            self.assertRaises(ValueError,extract_glb,z,'bad.glb',out);self.assertEqual(out.read_bytes(),b'old')
if __name__=='__main__':unittest.main()
