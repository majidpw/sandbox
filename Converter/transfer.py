"""Quest Sandbox model transfer utility (USB, adb).

Validates GLBs locally, then copies them into the app's model library on the headset:
  /sdcard/Android/data/com.localsandbox.questcharacter/files/Models/
Also lists/deletes library files and installs the APK. No network services are used.

CLI:  transfer devices | status | list | push FILE.glb [...] | delete NAME.glb | install QuestSandbox.apk
      Options: --adb PATH  --serial SERIAL
No arguments opens the GUI.
"""
import argparse, os, pathlib, re, shutil, subprocess, sys

HERE = pathlib.Path(getattr(sys, '_MEIPASS', pathlib.Path(__file__).resolve().parent))
sys.path.insert(0, str(HERE))
from glbcheck import check  # noqa: E402

PACKAGE = 'com.localsandbox.questcharacter'
REMOTE = f'/sdcard/Android/data/{PACKAGE}/files/Models'
SAFE_NAME = re.compile(r'^[A-Za-z0-9][A-Za-z0-9._ ()-]{0,120}\.(glb|png)$')
KINDS = {'character': '', 'outfit': '/Outfits', 'hair': '/Hair', 'overlay': '/Overlays'}


class TransferError(Exception):
    pass


def find_adb(hint=None):
    """Explicit path, ADB env, PATH, Android SDK, SideQuest's bundled platform-tools."""
    exe = 'adb.exe' if os.name == 'nt' else 'adb'
    for c in [hint, os.environ.get('ADB')]:
        if c and (pathlib.Path(c).is_file() or shutil.which(c)):
            return str(pathlib.Path(c)) if pathlib.Path(c).is_file() else shutil.which(c)
    if shutil.which('adb'):
        return shutil.which('adb')
    roots = [os.environ.get('ANDROID_HOME'), os.environ.get('ANDROID_SDK_ROOT'),
             os.path.join(os.environ.get('LOCALAPPDATA', ''), 'Android', 'Sdk'),
             os.path.join(os.environ.get('APPDATA', ''), 'SideQuest'),
             os.path.join(os.environ.get('LOCALAPPDATA', ''), 'Programs', 'SideQuest', 'resources', 'app.asar.unpacked', 'build'),
             os.path.expanduser('~/Library/Android/sdk'), os.path.expanduser('~/Android/Sdk')]
    for r in roots:
        if r and (pathlib.Path(r) / 'platform-tools' / exe).is_file():
            return str(pathlib.Path(r) / 'platform-tools' / exe)
    return None


def safe_name(name):
    name = pathlib.PurePath(name).name
    if not SAFE_NAME.match(name):
        raise TransferError(f'Unsupported file name "{name}". Use letters, digits, space, . _ - ( ) and .glb (or .png for overlays).')
    return name


class Adb:
    def __init__(self, adb=None, serial=None, command=None):
        """command: explicit argv prefix (used by tests to inject a fake adb)."""
        if command is None:
            path = find_adb(adb)
            if not path:
                raise TransferError('adb not found. Install Android platform-tools (or SideQuest) and enable Quest developer mode.')
            command = [path]
        self.command = list(command) + (['-s', serial] if serial else [])

    def run(self, *args, check_rc=True, timeout=600):
        r = subprocess.run(self.command + list(args), capture_output=True, text=True, errors='replace', timeout=timeout)
        if check_rc and r.returncode != 0:
            raise TransferError((r.stderr or r.stdout).strip() or f'adb {args[0]} failed ({r.returncode})')
        return r.stdout

    def devices(self):
        out = self.run('devices')
        devs = []
        for line in out.splitlines()[1:]:
            parts = line.split()
            if len(parts) >= 2:
                devs.append({'serial': parts[0], 'state': parts[1]})
        return devs

    def require_device(self):
        devs = self.devices()
        ready = [d for d in devs if d['state'] == 'device']
        if not ready:
            if any(d['state'] == 'unauthorized' for d in devs):
                raise TransferError('Headset connected but unauthorized: put it on and accept "Allow USB debugging".')
            raise TransferError('No headset found. Connect the Quest by USB with developer mode enabled.')
        if len(ready) > 1 and '-s' not in self.command:
            raise TransferError('Several devices connected; pass --serial.')
        return ready[0]

    def app_installed(self):
        return f'package:{PACKAGE}' in self.run('shell', 'pm', 'list', 'packages', PACKAGE, check_rc=False)

    def list_models(self):
        out = self.run('shell', f"ls -l '{REMOTE}' 2>/dev/null", check_rc=False)
        items = []
        for line in out.splitlines():
            parts = line.split(None, 7)
            if len(parts) >= 8 and parts[-1].lower().endswith('.glb'):
                items.append({'name': parts[-1], 'bytes': int(parts[4]) if parts[4].isdigit() else None})
        return items

    def push(self, path, kind='character'):
        """kind: character | outfit | hair (GLB) or overlay (PNG tattoo/wrinkle/vein layer)."""
        path = pathlib.Path(path)
        name = safe_name(path.name)
        if kind not in KINDS:
            raise TransferError(f'Unknown kind {kind}')
        if kind == 'overlay':
            if path.suffix.lower() != '.png' or path.read_bytes()[:8] != b'\x89PNG\r\n\x1a\n':
                raise TransferError('Overlays must be PNG images named <Material>__<label>.png')
            report = {'overlay': name, 'bytes': path.stat().st_size}
        else:
            if path.suffix.lower() != '.glb':
                raise TransferError('Characters, outfits and hair must be .glb')
            report = check(path)  # never send invalid or externally linked files
        folder = REMOTE + KINDS[kind]
        self.require_device()
        self.run('shell', f"mkdir -p '{folder}'")
        self.run('push', str(path), f'{folder}/{name}')
        size = self.run('shell', f"stat -c %s '{folder}/{name}'", check_rc=False).strip()
        if size != str(path.stat().st_size):
            raise TransferError(f'Size check failed for {name} (device reports {size or "nothing"}).')
        report['remote'] = f'{folder}/{name}'
        thumb = path.with_suffix('.thumb.png')   # gallery picture written by the converter
        if kind != 'overlay' and thumb.is_file() and thumb.stat().st_size < 8 * 1024 * 1024:
            tname = safe_name(pathlib.Path(name).with_suffix('.thumb.png').name)
            self.run('push', str(thumb), f'{folder}/{tname}', check_rc=False)
            report['thumbnail'] = f'{folder}/{tname}'
        return report

    def delete(self, name):
        name = safe_name(name)
        self.require_device()
        self.run('shell', f"rm -f '{REMOTE}/{name}'")
        return {'deleted': f'{REMOTE}/{name}'}

    def save_log(self, out=None):
        """Saves the app's recent Unity log lines (errors, exceptions, XR start-up) from the headset."""
        self.require_device()
        text = self.run('logcat', '-d', '-v', 'time', '-s', 'Unity:V', 'OpenXR:V', 'AndroidRuntime:E', 'CRASH:V', timeout=60)
        out = pathlib.Path(out or (pathlib.Path.home() / 'Desktop' / 'QuestSandbox-headset-log.txt'))
        out.parent.mkdir(parents=True, exist_ok=True)
        out.write_text(text, encoding='utf-8', errors='replace')
        errors = sum(1 for line in text.splitlines() if 'Exception' in line or ' E/' in line)
        return {'saved': str(out), 'lines': len(text.splitlines()), 'error_lines': errors}

    def install(self, apk):
        apk = pathlib.Path(apk)
        if apk.suffix.lower() != '.apk' or not apk.is_file():
            raise TransferError('Select QuestSandbox.apk')
        self.require_device()
        return {'install': self.run('install', '-r', str(apk), timeout=900).strip()}


def cli(argv, command=None):
    p = argparse.ArgumentParser(prog='ModelTransfer', description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('--adb'); p.add_argument('--serial')
    s = p.add_subparsers(dest='cmd', required=True)
    s.add_parser('devices'); s.add_parser('status'); s.add_parser('list')
    a = s.add_parser('push'); a.add_argument('files', nargs='+'); a.add_argument('--kind', choices=list(KINDS), default='character')
    d = s.add_parser('delete'); d.add_argument('name')
    i = s.add_parser('install'); i.add_argument('apk')
    g = s.add_parser('log', help='save the app log from the headset (open the app first)'); g.add_argument('--out')
    args = p.parse_args(argv)
    try:
        adb = Adb(args.adb, args.serial, command)
        if args.cmd == 'devices':
            print(adb.devices())
        elif args.cmd == 'status':
            dev = adb.require_device()
            print({'device': dev['serial'], 'app_installed': adb.app_installed(), 'library': REMOTE, 'models': adb.list_models()})
        elif args.cmd == 'list':
            for m in adb.list_models():
                print(f"{m['name']}\t{m['bytes']}")
        elif args.cmd == 'push':
            for f in args.files:
                r = adb.push(f, args.kind)
                print(f"Pushed {pathlib.Path(f).name} -> {r['remote']}" + (f" ({r['triangles']} triangles, {r['skins']} skin(s))" if 'triangles' in r else ''))
            print('In the headset: Refresh, then Next/Previous and Load GLB.')
        elif args.cmd == 'delete':
            print(adb.delete(args.name))
        elif args.cmd == 'log':
            print(adb.save_log(args.out))
        elif args.cmd == 'install':
            print(adb.install(args.apk))
        return 0
    except (TransferError, ValueError, OSError, subprocess.TimeoutExpired) as e:
        print(f'Error: {e}', file=sys.stderr)
        return 1


def gui():
    import threading, tkinter as tk
    from tkinter import ttk, filedialog
    root = tk.Tk(); root.title('Quest Sandbox | Model Transfer'); root.geometry('760x480')
    frame = ttk.Frame(root, padding=16); frame.pack(fill='both', expand=True)
    ttk.Label(frame, text='Model transfer (USB)', font=('Segoe UI', 18, 'bold')).pack(anchor='w')
    ttk.Label(frame, text='Connect the Quest by USB, enable developer mode, accept USB debugging, and launch the app once.').pack(anchor='w', pady=(2, 10))
    log = tk.Text(frame, height=16, wrap='word')

    def write(s):
        log.insert('end', str(s) + '\n'); log.see('end')

    def task(fn):
        def worker():
            try:
                result = fn(Adb())
                root.after(0, write, result)
            except Exception as e:
                root.after(0, write, f'Error: {e}')
        threading.Thread(target=worker, daemon=True).start()

    bar = ttk.Frame(frame); bar.pack(anchor='w', pady=6)
    ttk.Button(bar, text='Check headset', command=lambda: task(lambda a: {'device': a.require_device(), 'app_installed': a.app_installed()})).pack(side='left', padx=(0, 8))
    for label, kind, types in [('Send character…', 'character', [('Binary glTF', '*.glb')]), ('Send outfit…', 'outfit', [('Binary glTF', '*.glb')]),
                               ('Send hair…', 'hair', [('Binary glTF', '*.glb')]), ('Send overlay…', 'overlay', [('PNG overlay', '*.png')])]:
        ttk.Button(bar, text=label, command=lambda k=kind, t=types: [task(lambda a, f=f: a.push(f, k)) for f in filedialog.askopenfilenames(filetypes=t)]).pack(side='left', padx=(0, 8))
    ttk.Button(bar, text='List headset models', command=lambda: task(lambda a: a.list_models())).pack(side='left', padx=(0, 8))
    ttk.Button(bar, text='Save headset log', command=lambda: task(lambda a: a.save_log())).pack(side='left', padx=(0, 8))
    ttk.Button(bar, text='Install APK…', command=lambda: (lambda f: f and task(lambda a: a.install(f)))(filedialog.askopenfilename(filetypes=[('Android package', '*.apk')]))).pack(side='left')
    log.pack(fill='both', expand=True)
    write(f'adb: {find_adb() or "not found - install Android platform-tools or SideQuest"}')
    write(f'Library on headset: {REMOTE}')
    root.mainloop()


if __name__ == '__main__':
    if len(sys.argv) > 1:
        sys.exit(cli(sys.argv[1:]))
    gui()
