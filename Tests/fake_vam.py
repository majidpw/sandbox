"""Stand-in for VaM.exe + QuestExport session worker (tests). argv: <vam_root> <sample.qsx.json> <mode>"""
import json, pathlib, shutil, sys, time
root, sample, mode = pathlib.Path(sys.argv[1]), sys.argv[2], sys.argv[3]
auto = root / 'Saves/QuestExport/auto'
if mode == 'no-worker':
    time.sleep(30); sys.exit(0)
(auto / 'alive.txt').write_text('alive')
for _ in range(100):
    req = auto / 'request.json'
    if req.exists():
        r = json.loads(req.read_text()); req.unlink()
        if mode == 'error':
            (auto / f"{r['id']}.error").write_text('apply appearance preset: presetBrowsePath not found')
        else:
            shutil.copyfile(sample, root / r['output']); (auto / f"{r['id']}.done").write_text(r['output'])
        sys.exit(0)
    time.sleep(.1)
