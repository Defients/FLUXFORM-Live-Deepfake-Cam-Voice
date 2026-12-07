"""Live settings editor, driven by the existing camera presentation thread."""
from dot.ocular_settings import EFFECTS, GROUPS, PRESETS, SIGNED, resolve, save_profile


class EyePanel:
    def __init__(self, opt):
        import tkinter as tk
        from tkinter import ttk, colorchooser
        self.tk, self.ttk, self.colorchooser = tk, ttk, colorchooser
        self.opt, self.busy, self.fields = opt, False, {}
        self.window = tk.Tk()
        self.window.title("DOT • OCULATRIX")
        self.window.protocol("WM_DELETE_WINDOW", self.close)
        self.window.bind("<Escape>", lambda event: self.close())
        frame = ttk.Frame(self.window, padding=12)
        frame.pack(fill="both", expand=True)
        self.name = tk.StringVar(master=self.window)
        preset = ttk.Combobox(frame, state="readonly", values=list(PRESETS), textvariable=self.name)
        preset.pack(fill="x")
        preset.bind("<<ComboboxSelected>>", lambda event: self.preset(self.name.get()))
        bar = ttk.Frame(frame)
        bar.pack(fill="x")
        for k,label in (("enabled","Enable"),("linked","Link eyes"),("debug","Preview masks")):
            var = tk.BooleanVar(master=self.window)
            self.fields[k] = var
            ttk.Checkbutton(bar,text=label,variable=var,command=lambda key=k:self.change(key)).pack(side="left")
        self.side = tk.StringVar(master=self.window,value="Both")
        sides = ttk.Combobox(frame,state="readonly",values=["Both","Left","Right"],textvariable=self.side)
        sides.pack(fill="x")
        sides.bind("<<ComboboxSelected>>",lambda event:self.select_side())
        self.slider(frame,"strength")
        tabs = ttk.Notebook(frame)
        tabs.pack(fill="both",expand=True)
        for title,keys in GROUPS.items():
            page = ttk.Frame(tabs,padding=5)
            tabs.add(page,text=title)
            for key in keys:
                self.slider(page,key)
            if title == "Optics":
                ttk.Button(page,text="Iris target color…",command=self.color).pack(anchor="w")
        footer = ttk.Frame(frame)
        footer.pack(fill="x")
        ttk.Button(footer,text="Save eyes",command=self.save).pack(side="right")
        ttk.Button(footer,text="Reset eyes",command=self.reset).pack(side="left")
        self.status = tk.StringVar(master=self.window, value="Changes appear live. Save eyes to keep them.")
        ttk.Label(frame,textvariable=self.status).pack(anchor="w")
        self.sync()

    def select_side(self):
        if self.side.get() != "Both":
            self.opt.ocular = dict(self.opt.ocular,linked=False)
        self.sync()

    def slider(self, parent, key):
        row = self.ttk.Frame(parent)
        row.pack(fill="x")
        self.ttk.Label(row,text=key.replace("_"," ").capitalize(),width=18).pack(side="left")
        var = self.tk.DoubleVar(master=self.window)
        self.fields[key] = var
        self.tk.Scale(row, variable=var, from_=-1 if key in SIGNED else 0, to=1,
                      orient="horizontal", resolution=.01, length=260,
                      command=lambda value: self.change(key)).pack(side="right",fill="x",expand=True)

    def sync(self):
        self.busy = True
        self.name.set(self.opt.ocular["preset"])
        for key,var in self.fields.items():
            s = self.opt.ocular
            var.set(s.get(self.side.get().lower(),{}).get(key,s[key]))
        self.window.update_idletasks()
        self.busy = False

    def change(self,key):
        val = self.fields[key].get()
        side = self.side.get().lower()
        independent = side in ("left","right") and key in EFFECTS and key != "symmetry"
        current = self.opt.ocular.get(side,{}).get(key,self.opt.ocular[key]) if independent else self.opt.ocular[key]
        if self.busy or val == current:
            return
        s = dict(self.opt.ocular)
        if key not in ("enabled","debug","strength","linked"):
            s["preset"] = "Custom"
        if independent:
            s[side] = dict(s[side],**{key:val})
        else:
            s[key] = val
        if key=="linked" and val:
            self.side.set("Both")
        self.opt.ocular = s
        self.sync()
        self.status.set("Live • unsaved")

    def preset(self, name):
        self.side.set("Both")
        if name=="Custom":
            self.opt.ocular = dict(self.opt.ocular,preset=name)
        else:
            self.opt.ocular = resolve(dict(preset=name,enabled=True,debug=self.opt.ocular["debug"]))
        self.sync()
        self.status.set("Live • unsaved")

    def reset(self):
        self.side.set("Both")
        self.opt.ocular = resolve()
        self.sync()
        self.status.set("Eyes reset • unsaved")

    def color(self):
        color = self.colorchooser.askcolor(self.opt.ocular["color"],parent=self.window)[1]
        if color:
            self.opt.ocular = dict(self.opt.ocular,color=color,preset="Custom")
            self.name.set("Custom")
            self.status.set("Live • unsaved")

    def save(self):
        try:
            save_profile(self.opt.ocular, self.opt.ocular_source)
            self.status.set("Eye settings saved for this DOT profile.")
        except OSError as error:
            self.status.set(str(error))

    def close(self):
        self.window.destroy()
        self.opt._ocular_panel = None


def handle_panel(opt, key):
    panel = getattr(opt,"_ocular_panel",None)
    if key == ord("a") and hasattr(opt,"ocular"):
        if panel is None:
            panel = opt._ocular_panel = EyePanel(opt)
        else:
            panel.window.lift()
    if panel is not None:
        panel.window.update()


def preview(frame, opt):
    import cv2
    engine = getattr(opt,"_ocular_engine",None)
    d = engine.debug if engine else None
    if not opt or not getattr(opt,"ocular",{}).get("debug") or not d:
        return frame
    out = frame.copy()
    tile = d.get("preview")
    if tile is not None:
        size = min(200,frame.shape[0]//2,frame.shape[1])
        out[:size,:size] = cv2.resize(tile,(size,size))
    labels = [d.get("reason","OCULATRIX {:.1f} ms".format(d.get("ms",0)))]
    for name, eye in d.get("eyes",{}).items():
        detail = eye if isinstance(eye,str) else eye.get("reason",
            "gain {:.2f} open {:.2f} pose {:.2f} iris {}".format(
                eye["gain"],eye["opening"],eye["pose"],eye.get("iris","off")))
        labels.append(name+" "+detail)
    for i,line in enumerate(labels):
        at = (5,frame.shape[0]-8-17*i)
        cv2.putText(out,line,at,0,.43,(0,0,0),3,cv2.LINE_AA)
        cv2.putText(out,line,at,0,.43,(130,245,255),1,cv2.LINE_AA)
    return out

