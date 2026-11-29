"""Local GUI for the authorized model conversion pipeline."""
import tkinter as tk
from tkinter import ttk, filedialog, messagebox
import pathlib, subprocess, sys, threading, queue, json, zipfile
from convert import inspect_var
ROOT=pathlib.Path(__file__).resolve().parent
class App(tk.Tk):
    def __init__(self):
        super().__init__(); self.title('Quest Sandbox | Model Converter'); self.geometry('820x560'); self.minsize(660,460)
        self.src=tk.StringVar();self.dst=tk.StringVar();self.blender=tk.StringVar(value='blender');self.q=queue.Queue();self.running=False
        frame=ttk.Frame(self,padding=18);frame.pack(fill='both',expand=True);frame.columnconfigure(1,weight=1)
        ttk.Label(frame,text='Local model converter',font=('Segoe UI',19,'bold')).grid(row=0,columnspan=3,sticky='w',pady=(0,8))
        ttk.Label(frame,text='Inspect VAR packages, or convert authorized exported meshes into Quest GLB.\nVAR presets alone do not contain the required rigged geometry.').grid(row=1,columnspan=3,sticky='w',pady=(0,18))
        for row,label,var,cmd in [(2,'Input',self.src,self.input),(3,'Output GLB',self.dst,self.output),(4,'Blender executable',self.blender,self.choose_blender)]:
            ttk.Label(frame,text=label).grid(row=row,column=0,sticky='w',pady=5);ttk.Entry(frame,textvariable=var).grid(row=row,column=1,sticky='ew',padx=8);ttk.Button(frame,text='Browse…',command=cmd).grid(row=row,column=2)
        buttons=ttk.Frame(frame);buttons.grid(row=5,columnspan=3,sticky='w',pady=14)
        self.inspect_button=ttk.Button(buttons,text='Inspect VAR',command=self.inspect);self.inspect_button.pack(side='left',padx=(0,8))
        self.convert_button=ttk.Button(buttons,text='Convert exported model',command=self.convert);self.convert_button.pack(side='left',padx=(0,8))
        ttk.Button(buttons,text='Validate GLB',command=lambda:self.run(['validate',self.src.get()])).pack(side='left',padx=(0,8))
        ttk.Button(buttons,text='Extract embedded GLB',command=self.extract).pack(side='left')
        self.log=tk.Text(frame,wrap='word',height=15);self.log.grid(row=6,columnspan=3,sticky='nsew');frame.rowconfigure(6,weight=1)
        self.after(100,self.poll)
    def input(self):
        p=filedialog.askopenfilename(filetypes=[('Character assets','*.var *.fbx *.obj *.gltf *.glb'),('All files','*')]);
        if p:self.src.set(p);self.dst.set(str(pathlib.Path(p).with_suffix('.quest.glb')))
    def output(self):
        p=filedialog.asksaveasfilename(defaultextension='.glb',filetypes=[('Binary glTF','*.glb')]);
        if p:self.dst.set(p)
    def choose_blender(self):
        p=filedialog.askopenfilename();
        if p:self.blender.set(p)
    def write(self,s):self.log.insert('end',str(s)+'\n');self.log.see('end')
    def run(self,args):
        if self.running:return
        self.running=True;self.inspect_button.state(['disabled']);self.convert_button.state(['disabled']);self.write('Running local operation…')
        def worker():
            try:
                r=subprocess.run([sys.executable,str(ROOT/'convert.py'),*args],capture_output=True,text=True,errors='replace');self.q.put((r.stdout+'\n'+r.stderr,r.returncode))
            except Exception as e:self.q.put((str(e),1))
        threading.Thread(target=worker,daemon=True).start()
    def inspect(self):self.run(['inspect',self.src.get()])
    def convert(self):
        if pathlib.Path(self.src.get()).suffix.lower()=='.var':
            messagebox.showinfo('Export required','A VaM appearance preset cannot be converted directly. Export the authorized base mesh with its morphs, rig and textures first, then select that file.');return
        self.run(['convert',self.src.get(),self.dst.get(),'--blender',self.blender.get()])
    def extract(self):
        if self.running:return
        try:
            members=[x for x in inspect_var(self.src.get())['assets']['meshes'] if x.lower().endswith('.glb')]
            if not members:raise ValueError('No complete GLB embedded. Export an authorized rigged mesh first.')
            win=tk.Toplevel(self);win.title('Select embedded GLB');win.geometry('650x320')
            box=tk.Listbox(win);box.pack(fill='both',expand=True)
            for m in members:box.insert('end',m)
            def pick():
                if not box.curselection():return
                member=members[box.curselection()[0]];win.destroy();self.run(['extract-glb',self.src.get(),member,self.dst.get()])
            ttk.Button(win,text='Extract and validate',command=pick).pack(pady=8)
        except Exception as e:messagebox.showerror('Extraction unavailable',str(e))
    def poll(self):
        try:
            msg,rc=self.q.get_nowait();self.write(msg);self.write('Success' if rc==0 else f'Failed (exit {rc})');self.running=False;self.inspect_button.state(['!disabled']);self.convert_button.state(['!disabled'])
        except queue.Empty:pass
        self.after(100,self.poll)
if __name__=='__main__':App().mainloop()
