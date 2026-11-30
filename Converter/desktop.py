"""Local GUI for the authorized model conversion pipeline (runs in-process; works as a frozen EXE)."""
import json, pathlib, queue, sys, threading, tkinter as tk
from tkinter import ttk, filedialog, messagebox

HERE = pathlib.Path(getattr(sys, '_MEIPASS', pathlib.Path(__file__).resolve().parent))
sys.path.insert(0, str(HERE))
import convert  # noqa: E402

try:  # optional drag-and-drop (bundled in the Windows EXE)
    from tkinterdnd2 import TkinterDnD
    BaseTk, DND = TkinterDnD.Tk, True
except Exception:
    BaseTk, DND = tk.Tk, False


class App(BaseTk):
    def __init__(self):
        super().__init__()
        self.title(f'Quest Sandbox | Model Converter {convert.VERSION}'); self.geometry('1180x780'); self.minsize(900, 620)
        self.src = tk.StringVar(); self.dst = tk.StringVar(); self.blender = tk.StringVar(value=convert.find_blender() or '')
        self.max_texture = tk.StringVar(value='0'); self.decimate = tk.DoubleVar(value=1.0); self.animations = tk.BooleanVar(value=True)
        self.q = queue.Queue(); self.running = False; self.buttons = []
        tabs = ttk.Notebook(self); tabs.pack(fill='both', expand=True)
        try:
            import vam_gui
            self.vam_tab = vam_gui.VaMTab(tabs, dnd=DND)
            tabs.add(self.vam_tab, text='VaM character')
        except Exception as e:  # keep the general converter usable if numpy/Pillow are missing
            err = ttk.Frame(tabs, padding=18); ttk.Label(err, text=f'VaM character tools unavailable: {e}').pack()
            tabs.add(err, text='VaM character')
        try:
            import ai_gui
            tabs.add(ai_gui.AITab(tabs), text='AI creator')
        except Exception as e:
            err = ttk.Frame(tabs, padding=18); ttk.Label(err, text=f'AI creator unavailable: {e}').pack()
            tabs.add(err, text='AI creator')
        frame = ttk.Frame(tabs, padding=18); frame.columnconfigure(1, weight=1)
        tabs.add(frame, text='Exported mesh / GLB tools')
        ttk.Label(frame, text='Local model converter', font=('Segoe UI', 19, 'bold')).grid(row=0, columnspan=3, sticky='w', pady=(0, 6))
        ttk.Label(frame, text='Convert authorized exported meshes (FBX/OBJ/glTF/GLB) into a self-contained Quest GLB, validate GLBs,\n'
                              'inspect VAR packages and resolve their dependencies. VAR appearance presets alone are not meshes.').grid(row=1, columnspan=3, sticky='w', pady=(0, 14))
        for row, label, var, cmd in [(2, 'Input', self.src, self.input), (3, 'Output GLB', self.dst, self.output), (4, 'Blender executable', self.blender, self.choose_blender)]:
            ttk.Label(frame, text=label).grid(row=row, column=0, sticky='w', pady=4)
            ttk.Entry(frame, textvariable=var).grid(row=row, column=1, sticky='ew', padx=8)
            ttk.Button(frame, text='Browse…', command=cmd).grid(row=row, column=2)
        opts = ttk.LabelFrame(frame, text='Morph-safe optimization', padding=8); opts.grid(row=5, columnspan=3, sticky='ew', pady=8)
        ttk.Label(opts, text='Max texture size').pack(side='left')
        ttk.Combobox(opts, textvariable=self.max_texture, values=['0', '512', '1024', '2048', '4096'], width=6, state='readonly').pack(side='left', padx=(4, 16))
        ttk.Label(opts, text='Decimate (meshes without shape keys)').pack(side='left')
        ttk.Spinbox(opts, from_=0.1, to=1.0, increment=0.05, textvariable=self.decimate, width=6).pack(side='left', padx=(4, 16))
        ttk.Checkbutton(opts, text='Keep animations', variable=self.animations).pack(side='left')
        bar = ttk.Frame(frame); bar.grid(row=6, columnspan=3, sticky='w', pady=6)
        for text, cmd in [('Convert exported model', self.convert), ('Validate GLB', self.validate), ('Inspect VAR', self.inspect),
                          ('Resolve dependencies…', self.resolve), ('Extract embedded GLB', self.extract)]:
            b = ttk.Button(bar, text=text, command=cmd); b.pack(side='left', padx=(0, 8)); self.buttons.append(b)
        self.log = tk.Text(frame, wrap='word', height=16); self.log.grid(row=7, columnspan=3, sticky='nsew'); frame.rowconfigure(7, weight=1)
        ttk.Label(frame, text='Everything runs locally. Imported plugins/scripts are never executed. Respect asset licenses.').grid(row=8, columnspan=3, sticky='w', pady=(6, 0))
        if not self.blender.get():
            self.write('Blender not detected. Install Blender 4.x (blender.org) and choose blender.exe to enable conversion.')
        self.after(100, self.poll)

    def input(self):
        p = filedialog.askopenfilename(filetypes=[('Character assets', '*.var *.fbx *.obj *.gltf *.glb'), ('All files', '*')])
        if p:
            self.src.set(p); self.dst.set(str(pathlib.Path(p).with_suffix('.quest.glb')))

    def output(self):
        p = filedialog.asksaveasfilename(defaultextension='.glb', filetypes=[('Binary glTF', '*.glb')])
        if p:
            self.dst.set(p)

    def choose_blender(self):
        p = filedialog.askopenfilename(title='Select blender executable')
        if p:
            self.blender.set(p)

    def write(self, s):
        self.log.insert('end', str(s) + '\n'); self.log.see('end')

    def run(self, args):
        if self.running:
            return
        self.running = True
        for b in self.buttons:
            b.state(['disabled'])
        self.write('> ' + ' '.join(args))
        threading.Thread(target=lambda: self.q.put(convert.run(args)), daemon=True).start()

    def convert(self):
        if pathlib.Path(self.src.get()).suffix.lower() == '.var':
            messagebox.showinfo('Export required', 'A VaM appearance preset cannot be converted directly. Export the authorized base mesh with its morphs, rig and textures first, then select that file. If the VAR contains a complete GLB, use Extract embedded GLB.')
            return
        args = ['convert', self.src.get(), self.dst.get(), '--max-texture', self.max_texture.get(), '--decimate', f'{self.decimate.get():.2f}']
        if self.blender.get():
            args += ['--blender', self.blender.get()]
        if not self.animations.get():
            args.append('--no-animations')
        self.run(args)

    def validate(self):
        target = self.src.get() if self.src.get().lower().endswith('.glb') else self.dst.get()
        self.run(['validate', target])

    def inspect(self):
        self.run(['inspect', self.src.get()])

    def resolve(self):
        folder = filedialog.askdirectory(title='Folder containing your installed .var packages (e.g. AddonPackages)')
        if folder:
            self.run(['resolve', self.src.get(), folder])

    def extract(self):
        if self.running:
            return
        try:
            members = [x for x in convert.inspect_var(self.src.get())['assets']['meshes'] if x.lower().endswith('.glb')]
            if not members:
                raise ValueError('No complete GLB embedded. Export an authorized rigged mesh first.')
            win = tk.Toplevel(self); win.title('Select embedded GLB'); win.geometry('650x320')
            box = tk.Listbox(win); box.pack(fill='both', expand=True)
            for m in members:
                box.insert('end', m)

            def pick():
                if not box.curselection():
                    return
                member = members[box.curselection()[0]]; win.destroy(); self.run(['extract-glb', self.src.get(), member, self.dst.get()])
            ttk.Button(win, text='Extract and validate', command=pick).pack(pady=8)
        except Exception as e:
            messagebox.showerror('Extraction unavailable', str(e))

    def poll(self):
        try:
            rc, msg = self.q.get_nowait()
            self.write(msg); self.write('Success' if rc == 0 else f'Failed (exit {rc})'); self.running = False
            for b in self.buttons:
                b.state(['!disabled'])
        except queue.Empty:
            pass
        self.after(100, self.poll)


def main():
    App().mainloop()


if __name__ == '__main__':
    main()
