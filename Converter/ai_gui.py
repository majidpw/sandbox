"""'AI creator' tab: describe a character, the AI builds it from parts installed in your VaM, the converter
exports and converts it to a Quest GLB (with thumbnail), ready for 'Send to Quest'."""
import os, pathlib, queue, threading, tkinter as tk
from tkinter import ttk, filedialog, messagebox

from vam_gui import load_settings, save_settings

EXAMPLES = ['Tall athletic woman in her thirties, short red hair, freckles, green summer dress and sandals',
            'Elegant businesswoman, long dark hair in a bun, navy blazer and pencil skirt, heels',
            'Sporty young adult runner, ponytail, tank top, leggings and trainers, light tan skin']


class AITab(ttk.Frame):
    def __init__(self, master):
        super().__init__(master, padding=14)
        s = load_settings()
        self.vam = tk.StringVar(value=s.get('vam_root', ''))
        self.dst = tk.StringVar(value=s.get('ai_output_dir', str(pathlib.Path.home() / 'Downloads')))
        from vam.ai_creator import DEFAULT_SLOTS
        self.slots = {}
        for kind in ('text', 'vision'):   # two AI slots: no picture -> text AI, picture -> vision AI
            d = {**DEFAULT_SLOTS[kind], **(s.get(f'ai_{kind}') or {})}
            self.slots[kind] = {k: tk.StringVar(value=str(d.get(k, ''))) for k in ('type', 'url', 'model', 'context')}
        self.key = tk.StringVar(value=s.get('ai_key', ''))
        self.remember_key = tk.BooleanVar(value=bool(s.get('ai_key')))
        self.fictional = tk.BooleanVar(value=False)
        self.fit_face = tk.BooleanVar(value=s.get('ai_fit_face', True)); self.fit_body = tk.BooleanVar(value=s.get('ai_fit_body', True))
        self.effort = tk.StringVar(value=s.get('ai_effort', 'normal'))
        self.mode = tk.StringVar(value=s.get('mode', 'quest'))
        self.image = tk.StringVar(); self.photo = None
        self.q = queue.Queue(); self.busy = False; self.last = None; self.status = None
        self.columnconfigure(1, weight=1)
        ttk.Label(self, text='AI character creator', font=('Segoe UI', 17, 'bold')).grid(row=0, columnspan=3, sticky='w')
        ttk.Label(self, text='Describe a character. The AI picks a look, skin, hair, clothing and body/face morphs from what is installed '
                             'in your VaM,\nwrites a normal VaM preset (Custom/Atom/Person/Appearance/QuestSandboxAI) and converts it to a Quest GLB.').grid(row=1, columnspan=3, sticky='w', pady=(0, 8))
        ttk.Label(self, text='Description').grid(row=2, column=0, sticky='nw')
        self.desc = tk.Text(self, height=4, wrap='word'); self.desc.grid(row=2, column=1, columnspan=2, sticky='ew', padx=6)
        self.desc.insert('1.0', s.get('ai_last_description', EXAMPLES[0]))
        ex = ttk.Frame(self); ex.grid(row=3, column=1, sticky='w', padx=6)
        for i, e in enumerate(EXAMPLES):
            ttk.Button(ex, text=f'Example {i + 1}', command=lambda e=e: (self.desc.delete('1.0', 'end'), self.desc.insert('1.0', e))).pack(side='left', padx=(0, 6))
        pic = ttk.Frame(self); pic.grid(row=3, column=2, rowspan=1, sticky='e')
        ttk.Button(pic, text='Reference picture…', command=self.pick_image).pack(side='left')
        ttk.Button(pic, text='Clear', command=lambda: self.set_image('')).pack(side='left', padx=4)
        self.preview = ttk.Label(self, text='No picture: the description alone is used', anchor='center')
        self.preview.grid(row=2, column=3, rowspan=3, padx=(8, 0), sticky='n')
        for row, label, var, cmd in [(4, 'VaM folder', self.vam, self.pick_vam), (5, 'Save GLB in', self.dst, self.pick_dst)]:
            ttk.Label(self, text=label).grid(row=row, column=0, sticky='w', pady=3)
            ttk.Entry(self, textvariable=var).grid(row=row, column=1, sticky='ew', padx=6)
            ttk.Button(self, text='Browse…', command=cmd).grid(row=row, column=2)
        ai = ttk.LabelFrame(self, text='AI models', padding=8); ai.grid(row=6, columnspan=3, sticky='ew', pady=8); ai.columnconfigure(3, weight=1)
        ttk.Label(ai, text='Slot').grid(row=0, column=0, sticky='w'); ttk.Label(ai, text='Type').grid(row=0, column=1, sticky='w')
        ttk.Label(ai, text='Server').grid(row=0, column=2, sticky='w'); ttk.Label(ai, text='Model').grid(row=0, column=3, sticky='w')
        ttk.Label(ai, text='Context').grid(row=0, column=4, sticky='w', padx=(6, 0))
        for r, (kind, label) in enumerate((('text', 'Text AI (no picture)'), ('vision', 'Vision AI (picture)')), start=1):
            v = self.slots[kind]
            ttk.Label(ai, text=label).grid(row=r, column=0, sticky='w', padx=(0, 8))
            ttk.Combobox(ai, textvariable=v['type'], values=['local', 'claude'], width=7, state='readonly').grid(row=r, column=1, sticky='w')
            ttk.Entry(ai, textvariable=v['url'], width=28).grid(row=r, column=2, sticky='w', padx=6)
            ttk.Entry(ai, textvariable=v['model']).grid(row=r, column=3, sticky='ew')
            ttk.Combobox(ai, textvariable=v['context'], values=['8192', '16384', '32768', '65536'], width=7).grid(row=r, column=4, sticky='w', padx=(6, 0))
        ttk.Label(ai, text='Claude API key').grid(row=3, column=0, sticky='w', pady=(6, 0))
        ttk.Entry(ai, textvariable=self.key, show='•').grid(row=3, column=1, columnspan=2, sticky='ew', pady=(6, 0), padx=(0, 6))
        ttk.Checkbutton(ai, text='Remember on this PC', variable=self.remember_key).grid(row=3, column=3, sticky='w', pady=(6, 0))
        ttk.Label(ai, text='local = Ollama (http://127.0.0.1:11434) or LM Studio (http://127.0.0.1:1234/v1) · claude = model id, e.g. claude-opus-5-5 (needs the key)').grid(row=4, column=0, columnspan=4, sticky='w', pady=(4, 0))
        fit = ttk.LabelFrame(self, text='Fit to picture (fictional characters only)', padding=8); fit.grid(row=7, columnspan=3, sticky='ew')
        ttk.Checkbutton(fit, text='This is a fictional character (not a photo of a real person)', variable=self.fictional).pack(side='left')
        ttk.Checkbutton(fit, text='Fit face', variable=self.fit_face).pack(side='left', padx=(16, 0))
        ttk.Checkbutton(fit, text='Fit body', variable=self.fit_body).pack(side='left', padx=8)
        ttk.Label(fit, text='Effort').pack(side='left', padx=(8, 2))
        ttk.Combobox(fit, textvariable=self.effort, values=['quick', 'normal', 'best'], width=7, state='readonly').pack(side='left')
        opts = ttk.Frame(self); opts.grid(row=8, columnspan=3, sticky='w', pady=(6, 0))
        ttk.Radiobutton(opts, text='Quest-optimized', variable=self.mode, value='quest').pack(side='left')
        ttk.Radiobutton(opts, text='High fidelity', variable=self.mode, value='high').pack(side='left', padx=8)
        bar = ttk.Frame(self); bar.grid(row=9, columnspan=3, sticky='w', pady=6)
        self.b_scan = ttk.Button(bar, text='Scan my VaM', command=self.scan); self.b_scan.pack(side='left', padx=(0, 8))
        self.b_create = ttk.Button(bar, text='Create character', command=self.create); self.b_create.pack(side='left', padx=(0, 8))
        self.b_send = ttk.Button(bar, text='Send to Quest (USB)', command=self.send, state='disabled'); self.b_send.pack(side='left')
        self.progress = ttk.Progressbar(self, maximum=1.0); self.progress.grid(row=10, columnspan=3, sticky='ew', pady=4)
        self.step = ttk.Label(self, text='Idle'); self.step.grid(row=11, columnspan=3, sticky='w')
        self.log = tk.Text(self, wrap='word', height=10); self.log.grid(row=12, columnspan=3, sticky='nsew'); self.rowconfigure(12, weight=1)
        self.write('Uses only parts installed in your VaM. Adults only; no likenesses of real people. '
                   'With Claude, your description and the list of your installed part names are sent to the Claude API.')
        self.after(100, self.poll)

    def pick_image(self):
        p = filedialog.askopenfilename(filetypes=[('Pictures', '*.png *.jpg *.jpeg *.webp *.bmp'), ('All files', '*')])
        if p:
            self.set_image(p)

    def set_image(self, path):
        self.image.set(path)
        if not path:
            self.photo = None; self.preview.configure(image='', text='No picture: the description alone is used'); return
        try:
            from PIL import Image, ImageTk
            img = Image.open(path); img.thumbnail((220, 220)); self.photo = ImageTk.PhotoImage(img)
            self.preview.configure(image=self.photo, text='')
            self.write(f'Reference picture: {path}. Fictional characters (art, anime, game, CGI, AI-generated): the face is matched with '
                       'your face morphs plus hair, outfit and body. Photos of real people: style only (outfit, hair, colours). '
                       'For local AI choose a vision model such as huihui_ai/qwen3-vl-abliterated:30b.')
        except Exception as e:
            self.image.set(''); self.write(f'Cannot open picture: {e}')

    def pick_vam(self):
        p = filedialog.askdirectory(title='VaM installation folder (contains AddonPackages and Custom)')
        if p:
            self.vam.set(p)

    def pick_dst(self):
        p = filedialog.askdirectory(title='Folder for the created GLBs')
        if p:
            self.dst.set(p)

    def write(self, s):
        self.log.insert('end', str(s) + '\n'); self.log.see('end')

    def remember(self, description):
        s = load_settings()
        s.update({'vam_root': self.vam.get(), 'ai_output_dir': self.dst.get(), 'ai_last_description': description,
                  'ai_text': self.slot('text'), 'ai_vision': self.slot('vision'), 'ai_fit_face': self.fit_face.get(),
                  'ai_fit_body': self.fit_body.get(), 'ai_effort': self.effort.get(),
                  'ai_key': self.key.get().strip() if self.remember_key.get() else ''})

    def slot(self, kind):
        return {k: v.get().strip() for k, v in self.slots[kind].items()}
        save_settings(s)

    def background(self, fn):
        if self.busy:
            return
        self.busy = True
        for b in (self.b_scan, self.b_create):
            b['state'] = 'disabled'

        def run():
            try:
                self.q.put(fn())
            except Exception as e:
                self.q.put(('error', f'{type(e).__name__}: {e}'))
        threading.Thread(target=run, daemon=True).start()

    def progress_cb(self, f, m):
        self.q.put(('progress', (f, m)))

    def scan(self):
        root = self.vam.get().strip()
        if not root:
            messagebox.showinfo('VaM folder', 'Choose your VaM folder first.'); return
        from vam import ai_creator

        def job():
            cat = ai_creator.scan(root, progress=lambda m: self.q.put(('log', m)))
            return ('final', f'Your VaM: {cat.summary()}. Looks: ' + ', '.join(x['name'] for x in cat.looks[:12]) + (' …' if len(cat.looks) > 12 else ''))
        self.background(job)

    def create(self):
        desc = self.desc.get('1.0', 'end').strip(); root = self.vam.get().strip()
        image = self.image.get().strip() or None
        if (not desc and not image) or not root:
            messagebox.showinfo('AI creator', 'Enter a description or choose a reference picture, and choose your VaM folder.'); return
        key = self.key.get().strip() or None
        used = self.slot('vision' if image else 'text')
        if used['type'] == 'claude' and not key and not os.environ.get('ANTHROPIC_API_KEY'):
            messagebox.showinfo('Claude API key', 'Paste your Anthropic API key (console.anthropic.com > API keys), or choose Local AI.'); return
        self.remember(desc)
        from vam import pipeline
        out = pathlib.Path(self.dst.get() or '.') / 'AI_character.quest.glb'
        opts = pipeline.Options(mode=self.mode.get(), vam_root=root, progress=self.progress_cb)

        def job():
            r = pipeline.ai_create(desc, out, opts, api_key=key, image=image, text_ai=self.slot('text'), vision_ai=self.slot('vision'),
                                   fictional=self.fictional.get(), fit_face=self.fit_face.get(), fit_body=self.fit_body.get(),
                                   effort=self.effort.get())
            name = ((r.get('ai') or {}).get('plan') or {}).get('name')
            if r.get('status') == 'ok' and name:   # name the files after the character
                final = out.with_name(name.replace(' ', '_') + '.quest.glb')
                for suffix in ('', '.report.json', '.report.md'):
                    src = pathlib.Path(str(out) + suffix)
                    if src.exists():
                        src.replace(pathlib.Path(str(final) + suffix))
                for suffix in ('.thumb.png', '.preview.png', '.fit.png'):
                    src = out.with_suffix(suffix)
                    if src.exists():
                        src.replace(final.with_suffix(suffix))
                r['output'] = str(final)
            return ('report', r)
        self.write(f'Creating: {desc}')
        from status_window import StatusWindow
        if self.status and self.status.winfo_exists():
            self.status.destroy()
        fitting = bool(image) and self.fictional.get() and (self.fit_face.get() or self.fit_body.get())
        self.status = StatusWindow(self, (desc or 'Character from picture')[:140], with_fitting=fitting, claude=used['type'] == 'claude')
        self.background(job)

    def send(self):
        if not self.last:
            return

        def job():
            import transfer
            return ('final', transfer.Adb().push(self.last, 'character'))
        self.background(job)

    def poll(self):
        try:
            while True:
                kind, payload = self.q.get_nowait()
                if kind == 'progress':
                    f, m = payload; self.progress['value'] = f; self.step['text'] = m
                    if self.status and self.status.winfo_exists():
                        self.status.note(f, m)
                    continue
                if kind == 'log':
                    self.write(payload); continue          # progress note: the job is still running
                if kind == 'final':
                    self.write(payload)
                elif kind == 'error':
                    self.write('Error: ' + payload); messagebox.showerror('AI creator', payload)
                elif kind == 'report':
                    r = payload
                    ai = r.get('ai') or {}; plan = ai.get('plan') or {}
                    if plan:
                        self.write(f"AI chose: {plan.get('name')} - {plan.get('notes', '')}")
                    if ai.get('fitting'):
                        self.write(f"Fitting: {ai['fitting'] if isinstance(ai['fitting'], str) else ', '.join(f'{k}: {v}' for k, v in ai['fitting'].items() if k in ('face', 'body'))}")
                    if r.get('status') == 'ok':
                        self.last = r['output']; self.b_send['state'] = 'normal'
                        self.write(f"Done: {r['output']}  (report: {r['output']}.report.md)")
                    else:
                        self.write('Failed: ' + str(r.get('error'))); messagebox.showerror('AI creator', str(r.get('error')))
                    if self.status and self.status.winfo_exists():
                        self.status.finish(r, send=self.send)
                    self.progress['value'] = 1.0 if r.get('status') == 'ok' else 0
                    self.step['text'] = 'Done' if r.get('status') == 'ok' else 'Failed - see the log'
                self.busy = False
                for b in (self.b_scan, self.b_create):
                    b['state'] = 'normal'
        except queue.Empty:
            pass
        self.after(150, self.poll)
