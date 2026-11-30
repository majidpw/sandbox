"""'VaM character' tab of ModelConverter: drag-and-drop import, VaM folder, automatic dependency
resolution, quality modes, texture size, progress, source/converted previews, detailed report
and USB transfer to Quest. Everything runs locally; no network access."""
import json, os, pathlib, queue, sys, threading, tkinter as tk
from tkinter import ttk, filedialog, messagebox

HERE = pathlib.Path(getattr(sys, '_MEIPASS', pathlib.Path(__file__).resolve().parent))
sys.path.insert(0, str(HERE))
from vam import pipeline  # noqa: E402

SETTINGS = pathlib.Path(os.environ.get('APPDATA', pathlib.Path.home())) / 'QuestSandbox' / 'converter.json'
INPUT_TYPES = ('.qsx.json', '.var', '.vap', '.json')


def load_settings():
    try:
        return json.loads(SETTINGS.read_text())
    except Exception:
        return {}


def save_settings(d):
    try:
        SETTINGS.parent.mkdir(parents=True, exist_ok=True); SETTINGS.write_text(json.dumps(d, indent=1))
    except OSError:
        pass


def parse_drop(data):
    """tkdnd drop data: space separated, paths with spaces wrapped in braces."""
    out, cur, brace = [], '', False
    for ch in data:
        if ch == '{':
            brace = True; continue
        if ch == '}':
            brace = False; out.append(cur); cur = ''; continue
        if ch == ' ' and not brace:
            if cur:
                out.append(cur); cur = ''
            continue
        cur += ch
    if cur:
        out.append(cur)
    return out


class VaMTab(ttk.Frame):
    def __init__(self, master, dnd=False):
        super().__init__(master, padding=12)
        s = load_settings()
        self.src = tk.StringVar(); self.dst = tk.StringVar()
        self.vam = tk.StringVar(value=s.get('vam_root', '')); self.base = tk.StringVar(value=s.get('base_qsx', ''))
        self.mode = tk.StringVar(value=s.get('mode', 'quest')); self.tex = tk.StringVar(value=str(s.get('texture_size', 0)))
        self.hair = tk.BooleanVar(value=True); self.fit = tk.BooleanVar(value=True); self.export = tk.StringVar(value='full')
        self.expr = tk.StringVar(value=s.get('expressions', ''))
        self.automatic = tk.BooleanVar(value=s.get('automatic', True)); self.download = tk.BooleanVar(value=s.get('download_deps', True))
        self.hub_consent = bool(s.get('hub_consent'))
        from vam.hub import DEFAULT_PROXY
        self.proxy = tk.StringVar(value=s.get('proxy', DEFAULT_PROXY))
        self.q = queue.Queue(); self.busy = False; self.photo = None; self.last = None
        self.columnconfigure(1, weight=1)
        drop = ttk.Label(self, text='Drop a VaM character here: QuestExport .qsx.json, .var, .vap or appearance .json' if dnd else
                         'Choose a VaM character: QuestExport .qsx.json, .var, .vap or appearance .json (drag-and-drop needs tkinterdnd2)',
                         anchor='center', relief='ridge', padding=14)
        drop.grid(row=0, columnspan=3, sticky='ew', pady=(0, 8))
        if dnd:
            from tkinterdnd2 import DND_FILES
            for w in (drop, self):
                w.drop_target_register(DND_FILES); w.dnd_bind('<<Drop>>', lambda e: self.set_input(parse_drop(e.data)[0]))
        rows = [('Character', self.src, self.pick_input), ('Output GLB', self.dst, self.pick_output), ('VaM folder', self.vam, self.pick_vam),
                ('Neutral base mesh (.qsx.json, for presets)', self.base, self.pick_base), ('Expression morphs (.vmi, ; separated)', self.expr, self.pick_expr)]
        for r, (label, var, cmd) in enumerate(rows, start=1):
            ttk.Label(self, text=label).grid(row=r, column=0, sticky='w', pady=3)
            ttk.Entry(self, textvariable=var).grid(row=r, column=1, sticky='ew', padx=6)
            ttk.Button(self, text='Browse…', command=cmd).grid(row=r, column=2)
        opts = ttk.Frame(self); opts.grid(row=6, columnspan=3, sticky='w', pady=6)
        ttk.Radiobutton(opts, text='Quest-optimized', value='quest', variable=self.mode).pack(side='left')
        ttk.Radiobutton(opts, text='High fidelity', value='high', variable=self.mode).pack(side='left', padx=(6, 16))
        ttk.Label(opts, text='Texture size').pack(side='left')
        ttk.Combobox(opts, textvariable=self.tex, values=['0', '512', '1024', '2048', '4096'], width=6, state='readonly').pack(side='left', padx=(4, 4))
        ttk.Label(opts, text='(0 = mode default)').pack(side='left', padx=(0, 16))
        ttk.Checkbutton(opts, text='Hair spring bones', variable=self.hair).pack(side='left')
        ttk.Checkbutton(opts, text='Fit clothing to body', variable=self.fit).pack(side='left', padx=6)
        ttk.Label(opts, text='Export').pack(side='left', padx=(12, 2))
        ttk.Combobox(opts, textvariable=self.export, values=['full', 'outfit', 'hair'], width=7, state='readonly').pack(side='left')
        auto_row = ttk.Frame(self); auto_row.grid(row=11, columnspan=3, sticky='w')
        ttk.Checkbutton(auto_row, text='Fully automatic for .var files (runs my VaM in the background)', variable=self.automatic).pack(side='left')
        ttk.Checkbutton(auto_row, text='Download missing dependencies from the VaM Hub', variable=self.download).pack(side='left', padx=12)
        # Own row so it is never pushed off-screen by the long checkbox labels.
        proxy_row = ttk.Frame(self); proxy_row.grid(row=10, columnspan=3, sticky='w', pady=(2, 0))
        ttk.Label(proxy_row, text='Hub proxy').pack(side='left')
        ttk.Entry(proxy_row, textvariable=self.proxy, width=44).pack(side='left', padx=6)
        ttk.Button(proxy_row, text='Default', command=lambda: self.proxy.set(__import__('vam.hub', fromlist=['DEFAULT_PROXY']).DEFAULT_PROXY)).pack(side='left')
        ttk.Label(proxy_row, text='http://host:port; empty = system settings').pack(side='left', padx=6)
        bar = ttk.Frame(self); bar.grid(row=7, columnspan=3, sticky='w', pady=4)
        self.b_check = ttk.Button(bar, text='Check dependencies', command=self.check); self.b_check.pack(side='left', padx=(0, 8))
        self.b_convert = ttk.Button(bar, text='Convert', command=self.convert); self.b_convert.pack(side='left', padx=(0, 8))
        self.b_send = ttk.Button(bar, text='Send to Quest (USB)', command=self.send, state='disabled'); self.b_send.pack(side='left', padx=(0, 8))
        self.progress = ttk.Progressbar(self, maximum=1.0); self.progress.grid(row=8, columnspan=3, sticky='ew', pady=4)
        self.step = ttk.Label(self, text='Idle'); self.step.grid(row=9, columnspan=3, sticky='w')
        body = ttk.PanedWindow(self, orient='horizontal'); body.grid(row=12, columnspan=3, sticky='nsew', pady=6); self.rowconfigure(12, weight=1)
        self.preview = ttk.Label(body, text='Source / converted previews appear here', anchor='center'); body.add(self.preview, weight=1)
        self.log = tk.Text(body, wrap='word', width=60); body.add(self.log, weight=1)
        self.after(100, self.poll)

    # ---- pickers
    def set_input(self, p):
        self.src.set(p)
        name = pathlib.Path(p).name
        for ext in INPUT_TYPES:
            if name.lower().endswith(ext):
                name = name[:-len(ext)]; break
        self.dst.set(str(pathlib.Path(p).with_name(name + '.quest.glb')))
        self.check()

    def pick_input(self):
        p = filedialog.askopenfilename(filetypes=[('VaM character', '*.qsx.json *.var *.vap *.json'), ('All files', '*')])
        if p:
            self.set_input(p)

    def pick_output(self):
        p = filedialog.asksaveasfilename(defaultextension='.glb', filetypes=[('Binary glTF', '*.glb')])
        if p:
            self.dst.set(p)

    def pick_vam(self):
        p = filedialog.askdirectory(title='VaM installation folder (contains AddonPackages and Custom)')
        if p:
            self.vam.set(p)

    def pick_base(self):
        p = filedialog.askopenfilename(filetypes=[('QuestExport base mesh', '*.qsx.json')])
        if p:
            self.base.set(p)

    def pick_expr(self):
        ps = filedialog.askopenfilenames(filetypes=[('VaM morph', '*.vmi')])
        if ps:
            self.expr.set(';'.join(ps))

    def write(self, s):
        self.log.insert('end', str(s) + '\n'); self.log.see('end')

    def remember(self):
        save_settings({**load_settings(), 'vam_root': self.vam.get(), 'base_qsx': self.base.get(), 'mode': self.mode.get(), 'texture_size': int(self.tex.get() or 0), 'expressions': self.expr.get(),
                       'automatic': self.automatic.get(), 'download_deps': self.download.get(), 'hub_consent': self.hub_consent,
                       'proxy': '' if '@' in self.proxy.get() else self.proxy.get().strip()})

    # ---- actions
    def background(self, fn):
        if self.busy:
            return
        self.busy = True
        for b in (self.b_check, self.b_convert, self.b_send):
            b.state(['disabled'])

        def worker():
            try:
                self.q.put(('done', fn()))
            except Exception as e:
                self.q.put(('error', f'{type(e).__name__}: {e}'))
        threading.Thread(target=worker, daemon=True).start()

    def check(self):
        if not self.src.get():
            return
        self.log.delete('1.0', 'end'); self.write('Checking dependencies…')
        src, vam = self.src.get(), self.vam.get() or None
        self.background(lambda: ('deps', pipeline.inspect_dependencies(src, vam)))

    def convert(self):
        if not self.src.get() or not self.dst.get():
            messagebox.showinfo('Input needed', 'Choose a character and an output file.'); return
        self.remember(); self.log.delete('1.0', 'end'); self.progress['value'] = 0
        opts = pipeline.Options(mode=self.mode.get(), texture_size=int(self.tex.get() or 0), vam_root=self.vam.get() or None,
                                base_qsx=self.base.get() or None, hair_bones=self.hair.get(), fit_clothing=self.fit.get(),
                                expression_morphs=[e for e in self.expr.get().split(';') if e.strip()], export=self.export.get(),
                                progress=lambda f, m: self.q.put(('progress', (f, m))))
        src, dst = self.src.get(), self.dst.get()
        if self.automatic.get() and src.lower().endswith('.var'):
            if not self.vam.get():
                messagebox.showinfo('VaM folder needed', 'Select your VaM folder (the one with VaM.exe and AddonPackages).'); return
            if self.download.get() and not self.hub_consent:
                self.hub_consent = messagebox.askyesno('VaM Hub notice',
                    'Missing dependency packages are downloaded from the official VaM Hub (hub.virtamate.com).\n\n'
                    'The VaM Hub is an adult website. By continuing you confirm that you are at least 18 years old '
                    '(and the age of consent where you live), that you have the legal right to access adult material, '
                    'and that you accept the Hub\'s terms and each package\'s license.\n\nDo you confirm?')
                self.remember()
            consent = self.hub_consent; download = self.download.get(); proxy = self.proxy.get().strip() or None
            self.background(lambda: ('report', pipeline.auto_convert(src, dst, opts, hub_consent=consent, download_dependencies=download, proxy=proxy)))
            return
        self.background(lambda: ('report', pipeline.convert(src, dst, opts)))

    def send(self):
        if not self.last:
            return
        out = self.last; kind = self.export.get()

        def push():
            import transfer
            return ('sent', transfer.Adb().push(out, {'full': 'character', 'outfit': 'outfit', 'hair': 'hair'}[kind]))
        self.background(push)

    def poll(self):
        try:
            while True:
                kind, payload = self.q.get_nowait()
                if kind == 'progress':
                    f, m = payload; self.progress['value'] = f; self.step['text'] = m; continue
                self.busy = False
                for b in (self.b_check, self.b_convert):
                    b.state(['!disabled'])
                if kind == 'error':
                    self.write('Error: ' + payload); continue
                what, data = payload
                if what == 'deps':
                    self.write(f"{data['kind']}: {data['summary']}")
                    for t, ref, status, detail in data['rows']:
                        self.write(f'  [{status}] {t}: {ref}  {detail}')
                elif what == 'report':
                    self.show_report(data)
                elif what == 'sent':
                    self.write(f"Sent to headset: {data['remote']}. In the app: Refresh, then Load GLB.")
                    self.b_send.state(['!disabled'])
        except queue.Empty:
            pass
        self.after(100, self.poll)

    def show_report(self, r):
        md = pathlib.Path(r['output'] + '.report.md')
        self.write(md.read_text() if md.exists() else json.dumps(r, indent=1, default=str))
        if r.get('status') == 'ok':
            self.step['text'] = 'Converted: ' + r['output']; self.last = r['output']; self.b_send.state(['!disabled'])
            try:
                from PIL import Image, ImageTk
                img = Image.open(r["preview"]); img.thumbnail((470, 390))
                self.photo = ImageTk.PhotoImage(img); self.preview.configure(image=self.photo, text='')
            except Exception as e:
                self.write(f'(preview unavailable: {e})')
        else:
            self.step['text'] = 'Conversion failed - see report'
            messagebox.showerror('Conversion failed', r.get('error', 'Unknown error'))
