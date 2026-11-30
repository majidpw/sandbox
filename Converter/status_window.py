"""Status window for the AI creator: live steps with timestamps, elapsed time and ETA, progress bar and,
at the end, the preview of the converted model (plus the face-fitting comparison)."""
import os, pathlib, time, tkinter as tk
from tkinter import ttk

from vam_gui import load_settings, save_settings

from vam.status import PHASES, classify, remaining


class StatusWindow(tk.Toplevel):
    def __init__(self, master, title, with_fitting, claude=False):
        super().__init__(master)
        self.title('AI creator - status'); self.geometry('760x640'); self.transient(master)
        times = load_settings().get('ai_phase_seconds') or {}
        self.expected = {k: float(times.get(k, d if not (k == 'ai' and claude) else 35)) for k, _, d in PHASES}
        self.phases = [p for p in PHASES if p[0] != 'fit' or with_fitting]
        self.t0 = time.time(); self.phase = None; self.phase_start = self.t0; self.measured = {}; self.done = False
        self.columnconfigure(0, weight=1)
        ttk.Label(self, text=title, font=('Segoe UI', 12, 'bold'), wraplength=720).grid(row=0, column=0, sticky='w', padx=12, pady=(10, 2))
        self.current = ttk.Label(self, text='Starting...', wraplength=720); self.current.grid(row=1, column=0, sticky='w', padx=12)
        self.timing = ttk.Label(self, text='', font=('Segoe UI', 10, 'bold')); self.timing.grid(row=2, column=0, sticky='w', padx=12, pady=(4, 0))
        self.bar = ttk.Progressbar(self, maximum=1.0); self.bar.grid(row=3, column=0, sticky='ew', padx=12, pady=6)
        steps = ttk.Frame(self); steps.grid(row=4, column=0, sticky='ew', padx=12)
        self.step_labels = {}
        for k, label, _ in self.phases:
            l = ttk.Label(steps, text='○ ' + label); l.pack(anchor='w'); self.step_labels[k] = l
        self.log = tk.Text(self, height=9, wrap='word'); self.log.grid(row=5, column=0, sticky='nsew', padx=12, pady=6); self.rowconfigure(5, weight=1)
        self.preview = ttk.Frame(self); self.preview.grid(row=6, column=0, sticky='ew', padx=12)
        bar = ttk.Frame(self); bar.grid(row=7, column=0, sticky='e', padx=12, pady=8)
        self.b_folder = ttk.Button(bar, text='Open folder', state='disabled'); self.b_folder.pack(side='left', padx=4)
        self.b_send = ttk.Button(bar, text='Send to Quest (USB)', state='disabled'); self.b_send.pack(side='left', padx=4)
        ttk.Button(bar, text='Close', command=self.destroy).pack(side='left', padx=4)
        self.photos = []
        self.tick()

    def note(self, fraction, message):
        if not self.winfo_exists():
            return
        self.bar['value'] = fraction; self.current['text'] = message
        self.log.insert('end', f'{time.time() - self.t0:6.0f}s  {message}\n'); self.log.see('end')
        phase = classify(message)
        if phase and phase != self.phase and phase in self.step_labels:
            now = time.time()
            if self.phase:
                self.measured[self.phase] = now - self.phase_start
                self.step_labels[self.phase]['text'] = '✓ ' + self.step_labels[self.phase]['text'][2:]
            self.phase = phase; self.phase_start = now
            self.step_labels[phase]['text'] = '▶ ' + self.step_labels[phase]['text'][2:]

    def eta(self):
        if self.done:
            return 0
        return remaining(self.expected, [k for k, _, _ in self.phases], self.phase, time.time() - self.phase_start)

    def tick(self):
        if not self.winfo_exists():
            return
        if not self.done:
            el = time.time() - self.t0; eta = self.eta()
            self.timing['text'] = f'Elapsed {int(el // 60)}:{int(el % 60):02d}   ·   about {max(1, round(eta / 60))} min left' if eta >= 60 else \
                                  f'Elapsed {int(el // 60)}:{int(el % 60):02d}   ·   about {int(eta)} s left'
            self.after(1000, self.tick)

    def finish(self, report, send=None):
        if not self.winfo_exists():
            return
        self.done = True; now = time.time()
        if self.phase:
            self.measured[self.phase] = now - self.phase_start
        ok = report.get('status') == 'ok'
        for k, l in self.step_labels.items():
            if k in self.measured or (ok and k != 'fit'):
                l['text'] = '✓ ' + l['text'][2:]
        if ok:   # remember real durations (smoothed) for the next ETA
            s = load_settings(); times = s.get('ai_phase_seconds') or {}
            for k, v in self.measured.items():
                times[k] = round(.5 * float(times.get(k, v)) + .5 * v, 1)
            s['ai_phase_seconds'] = times; save_settings(s)
        el = now - self.t0
        self.timing['text'] = (f'Finished in {int(el // 60)}:{int(el % 60):02d}' if ok else f'Failed after {int(el // 60)}:{int(el % 60):02d}')
        self.current['text'] = ('Done: ' + str(report.get('output'))) if ok else ('Failed: ' + str(report.get('error')))
        self.bar['value'] = 1.0 if ok else self.bar['value']
        if not ok:
            return
        out = pathlib.Path(report['output'])
        self.b_folder.configure(state='normal', command=lambda: os.startfile(out.parent) if hasattr(os, 'startfile') else None)
        if send:
            self.b_send.configure(state='normal', command=send)
        try:
            from PIL import Image, ImageTk
            for f, label in ((out.with_suffix('.thumb.png'), 'Converted model'), (out.with_suffix('.fit.png'), 'Face fitting: reference / before / after')):
                if f.is_file():
                    img = Image.open(f); img.thumbnail((360 if 'thumb' in f.name else 560, 300))
                    ph = ImageTk.PhotoImage(img); self.photos.append(ph)
                    box = ttk.Frame(self.preview); box.pack(side='left', padx=6)
                    ttk.Label(box, image=ph).pack(); ttk.Label(box, text=label).pack()
        except Exception as e:
            self.log.insert('end', f'(preview unavailable: {e})\n')
