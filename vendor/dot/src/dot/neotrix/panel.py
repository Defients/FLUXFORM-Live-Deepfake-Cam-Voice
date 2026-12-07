"""Tk settings panel pumped only while open by DOT's presentation loop."""

from dataclasses import replace
from pathlib import Path

from .settings import APPEARANCE, GEOMETRY, PRESETS, Settings, load, save


class Panel:
    def __init__(self, engine):
        import tkinter as tk
        from tkinter import ttk
        self.engine, self.tk, self.ttk = engine, tk, ttk
        self.window = tk.Tk()
        self.window.title('NEOTRIX · Live facial calibration')
        self.window.protocol('WM_DELETE_WINDOW', self.close)
        self.window.bind('<Escape>', lambda _: self.close())
        self.busy = False
        self.fields = {}
        container = ttk.Frame(self.window, padding=12)
        container.pack(fill='both', expand=True)
        toggles = ttk.Frame(container)
        toggles.pack(fill='x')
        for key, label in (('enabled', 'Enable'), ('temporal', 'Temporal'), ('pose_adaptation', 'Pose'),
                           ('compare', 'Preview baseline'), ('debug', 'Show guides')):
            variable = tk.BooleanVar(self.window)
            self.fields[key] = variable
            ttk.Checkbutton(toggles, text=label, variable=variable,
                            command=lambda k=key: self.toggle(k)).pack(side='left', padx=(0, 7))
        controls = ttk.Frame(container)
        controls.pack(fill='x', pady=(8, 0))
        self.preset = tk.StringVar(self.window)
        combo = ttk.Combobox(controls, state='readonly', values=(*PRESETS, 'personalized'),
                             textvariable=self.preset, width=17)
        combo.pack(side='left')
        combo.bind('<<ComboboxSelected>>', self.choose_preset)
        self.stage = tk.StringVar(self.window)
        stage = ttk.Combobox(controls, state='readonly', values=('pre', 'post'),
                             textvariable=self.stage, width=7)
        stage.pack(side='left', padx=(7, 0))
        stage.bind('<<ComboboxSelected>>', self.choose_stage)
        for name, callback in (('Undo', self.undo), ('Reset all', self.reset), ('Save', self.save)):
            ttk.Button(controls, text=name, command=callback).pack(side='right', padx=(5, 0))
        self.row(container, 'strength', 0)
        tabs = ttk.Notebook(container)
        tabs.pack(fill='both', expand=True, pady=6)
        for title, keys in (('Eyes', GEOMETRY[:6]), ('Midface', GEOMETRY[6:11]),
                            ('Lower face', GEOMETRY[11:17]), ('Upper face', GEOMETRY[17:]),
                            ('Appearance', APPEARANCE)):
            page = ttk.Frame(tabs, padding=6)
            tabs.add(page, text=title)
            for key in keys:
                self.row(page, key, -100)
        self.status = tk.StringVar(self.window, value='Strength is in percent. Hold ± to repeat. Shift ± changes by 5.')
        ttk.Label(container, textvariable=self.status).pack(anchor='w')
        self.sync()

    def row(self, parent, key, minimum):
        tk, ttk = self.tk, self.ttk
        row = ttk.Frame(parent)
        row.pack(fill='x', pady=2)
        ttk.Label(row, text=key.replace('_', ' ').capitalize(), width=23).pack(side='left')
        variable = tk.IntVar(self.window)
        self.fields[key] = variable
        tk.Scale(row, variable=variable, from_=minimum, to=100, orient='horizontal',
                 resolution=1, length=220, showvalue=False,
                 command=lambda value: self.set_value(key, int(float(value)))).pack(side='left', fill='x', expand=True)
        ttk.Label(row, width=5, textvariable=variable).pack(side='left', padx=(5, 0))
        for direction, label in ((-1, '−'), (1, '+')):
            increment = [1]
            button = tk.Button(row, text=label, repeatdelay=330, repeatinterval=75, width=2,
                               command=lambda d=direction, step=increment: self.set_value(key, variable.get()+d*step[0]))
            button.bind('<ButtonPress-1>', lambda event, step=increment: step.__setitem__(0, 5 if event.state & 1 else 1))
            button.pack(side='left', padx=1)
        ttk.Button(row, text='Reset', width=6, command=lambda: self.set_value(key, 100 if key == 'strength' else 0)).pack(side='left', padx=(3, 0))

    def set_value(self, key, value):
        if self.busy:
            return
        settings = self.engine.settings
        if key == 'strength':
            updated = replace(settings, strength=max(0, min(100, value)))
        else:
            section = 'geometry' if key in GEOMETRY else 'appearance'
            updated = replace(settings, preset='personalized', **{
                section: dict(getattr(settings, section), **{key: max(-100, min(100, value))})})
        if updated != settings:
            self.engine.replace(updated)
            self.sync()
            self.status.set('Unsaved calibration')

    def toggle(self, key):
        value = self.fields[key].get()
        if key == 'compare':
            self.engine.set_compare(value)
        elif key == 'debug':
            self.engine.debug = value
        else:
            self.engine.replace(replace(self.engine.settings, **{key: value}))
            self.status.set('Unsaved calibration')

    def choose_preset(self, _):
        name = self.preset.get()
        enabled = self.engine.settings.enabled
        if name == 'personalized':
            path = Path(__file__).resolve().parents[3] / 'configs' / 'neotrix' / 'personalized-start.json'
            try:
                self.engine.replace(replace(load(path), enabled=enabled))
            except (OSError, TypeError, ValueError) as error:
                self.status.set(str(error))
                self.sync()
                return
        else:
            self.engine.replace(Settings.from_preset(name, enabled=enabled))
        self.sync()
        self.status.set('Unsaved calibration')

    def sync(self):
        self.busy = True
        settings = self.engine.settings
        self.preset.set(settings.preset)
        self.stage.set(settings.geometry_stage)
        for key, variable in self.fields.items():
            variable.set(settings.geometry.get(key, settings.appearance.get(key, getattr(settings, key, 0)))
                         if key not in ('compare', 'debug') else getattr(self.engine, key))
        self.busy = False

    def choose_stage(self, _):
        self.engine.replace(replace(self.engine.settings, geometry_stage=self.stage.get()))
        self.status.set('Unsaved calibration · pre before swap, post after compositing')

    def undo(self):
        self.engine.undo()
        self.sync()
        self.status.set('Unsaved calibration')

    def reset(self):
        self.engine.replace(Settings())
        self.sync()
        self.status.set('Neutral settings restored')

    def save(self):
        try:
            save(self.engine.save_path, self.engine.settings)
        except OSError as error:
            self.status.set(str(error))
        else:
            self.status.set('Saved · '+str(self.engine.save_path))

    def close(self):
        self.window.destroy()
        self.engine.panel = None
        self.engine.debug = False
