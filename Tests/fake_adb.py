"""Minimal adb stand-in for tests. Device storage lives under $FAKE_ADB_ROOT; state via $FAKE_ADB_STATE."""
import os, pathlib, shutil, sys
root = pathlib.Path(os.environ['FAKE_ADB_ROOT'])
args = sys.argv[1:]
if args[:1] == ['-s']:
    args = args[2:]
state = os.environ.get('FAKE_ADB_STATE', 'device')
def local(remote): return root / remote.strip("'").lstrip('/')
if args[0] == 'devices':
    print('List of devices attached'); print(f'1WMHFAKE123\t{state}') if state != 'none' else None; sys.exit(0)
if args[0] == 'push':
    dst = local(args[2]); dst.parent.mkdir(parents=True, exist_ok=True); shutil.copyfile(args[1], dst); print('1 file pushed'); sys.exit(0)
if args[0] == 'install':
    print('Success'); sys.exit(0)
if args[0] == 'shell':
    cmd = ' '.join(args[1:])
    if cmd.startswith('pm list packages'):
        print('package:com.localsandbox.questcharacter'); sys.exit(0)
    word, rest = cmd.split(' ', 1)
    if word == 'mkdir':
        local(rest.replace('-p ', '', 1)).mkdir(parents=True, exist_ok=True); sys.exit(0)
    if word == 'stat':
        p = local(rest.split(' ', 2)[2]); print(p.stat().st_size if p.exists() else ''); sys.exit(0 if p.exists() else 1)
    if word == 'rm':
        p = local(rest.replace('-f ', '', 1)); p.unlink(missing_ok=True); sys.exit(0)
    if word == 'ls':
        d = local(rest.replace('-l ', '', 1).split(' 2>')[0])
        for f in sorted(d.glob('*')) if d.exists() else []:
            print(f'-rw-rw---- 1 u0_a1 ext_data_rw {f.stat().st_size} 2026-11-29 12:00 {f.name}')
        sys.exit(0)
print('unsupported fake adb call: ' + ' '.join(args), file=sys.stderr); sys.exit(1)
