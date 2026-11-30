"""Fully automatic VaM export: the converter drives the user's own VaM installation in the background.

1. Installs QuestSandbox.QuestExport.5.var into AddonPackages (bundled with ModelConverter).
2. Makes the QuestExport plugin auto-load as a session plugin (user-default session plugin preset;
   an existing user file is never overwritten).
3. Writes Saves/QuestExport/auto/request.json, starts VaM in desktop mode minimised, and waits for the
   worker's heartbeat, then for <id>.done / <id>.error.
4. Closes VaM and returns the exported .qsx.json path.
Nothing is sent anywhere; VaM only loads packages already in the user's AddonPackages folder.
"""
import json, os, pathlib, re, shutil, subprocess, sys, time, uuid, zipfile

HERE = pathlib.Path(getattr(sys, '_MEIPASS', pathlib.Path(__file__).resolve().parent.parent))
PLUGIN_VAR = 'QuestSandbox.QuestExport.5.var'
PLUGIN_URL = 'QuestSandbox.QuestExport.5:/Custom/Scripts/QuestSandbox/QuestExport.cs'
AUTO_DIR = pathlib.Path('Saves') / 'QuestExport' / 'auto'
# Session plugin "user defaults" preset files that VaM 1.2x loads on start-up (both known locations).
SESSION_DEFAULTS = [pathlib.Path('Custom') / 'PluginPresets' / 'Plugins_UserDefaults.vap',
                    pathlib.Path('Custom') / 'SessionPluginPresets' / 'SessionPlugins_UserDefaults.vap']


class AutoExportError(Exception):
    pass


def bundled_plugin():
    for c in [HERE / PLUGIN_VAR, HERE.parent / 'dist' / PLUGIN_VAR, HERE.parent / 'build' / PLUGIN_VAR]:
        if c.is_file():
            return c
    # Build it on the fly from the source tree (development use).
    src = HERE.parent / 'VaMPlugin'
    if src.is_dir():
        out = pathlib.Path(os.environ.get('TEMP', '/tmp')) / PLUGIN_VAR
        with zipfile.ZipFile(out, 'w', zipfile.ZIP_DEFLATED) as z:
            for f in sorted(src.rglob('*')):
                if f.is_file():
                    z.write(f, f.relative_to(src).as_posix())
        return out
    raise AutoExportError('QuestExport plugin package not found next to ModelConverter.')


def find_vam_exe(root):
    root = pathlib.Path(root)
    for name in ('VaM.exe', 'VaM'):
        if (root / name).is_file():
            return root / name
    raise AutoExportError(f'VaM.exe not found in {root}. Select the folder that contains VaM.exe and AddonPackages.')


def install(root, log=print):
    root = pathlib.Path(root)
    (root / 'AddonPackages').mkdir(exist_ok=True)
    target = root / 'AddonPackages' / PLUGIN_VAR
    for old in (root / 'AddonPackages').glob('QuestSandbox.QuestExport.*.var'):
        if old.name != PLUGIN_VAR:      # older plugin builds (e.g. .1 failed to compile on VaM 1.22)
            try: old.unlink(); log(f'Removed outdated {old.name}')
            except OSError as e: log(f'Could not remove outdated {old.name}: {e}')
    src = bundled_plugin()
    if not target.is_file() or target.read_bytes() != src.read_bytes():
        shutil.copyfile(src, target); log(f'Installed {PLUGIN_VAR} into AddonPackages')
    preset = {'setUnlistedParamsToDefault': 'true', 'storables': [{'id': 'PluginManager', 'plugins': {'plugin#0': PLUGIN_URL}}]}
    for rel in SESSION_DEFAULTS:
        f = root / rel
        if f.is_file():
            text = f.read_text(errors='replace')
            if PLUGIN_URL not in text and 'QuestSandbox.QuestExport.' in text:
                import re
                f.write_text(re.sub(r'QuestSandbox\.QuestExport\.\d+:', PLUGIN_URL.split(':')[0] + ':', text)); log(f'Updated {rel} to {PLUGIN_VAR}')
                text = f.read_text(errors='replace')
            if PLUGIN_URL not in text:
                log(f'Note: {rel} exists and does not include QuestExport; add it once in VaM (Session Plugin Presets).')
            continue
        f.parent.mkdir(parents=True, exist_ok=True)
        f.write_text(json.dumps(preset, indent=3)); log(f'Wrote session plugin defaults {rel}')
    (root / AUTO_DIR).mkdir(parents=True, exist_ok=True)


def choose_content(var_path):
    """Prefer an appearance preset (applied to a fresh, default-pose Person); fall back to a scene."""
    with zipfile.ZipFile(var_path) as z:
        names = z.namelist()
    presets = sorted(n for n in names if n.lower().endswith('.vap') and '/appearance/' in n.lower())
    scenes = sorted(n for n in names if n.lower().startswith('saves/scene/') and n.lower().endswith('.json'))
    clean = [p for p in presets if 'clean' in p.lower()] or presets
    return (clean[0] if clean else None), (scenes[0] if scenes else None), presets


def export_with_vam(var_path, vam_root, preset=None, with_base=True, max_texture=4096, timeout=600, progress=None, launcher=None):
    """Returns (qsx_path, details). launcher: override for tests (callable(cmd, cwd) -> Popen-like)."""
    var_path = pathlib.Path(var_path); root = pathlib.Path(vam_root)
    say = progress or (lambda f, m: None)
    exe = find_vam_exe(root) if launcher is None else None
    install(root, log=lambda m: say(0.1, m))
    from .vamfs import canonical_var_name
    canonical = canonical_var_name(var_path)
    if not canonical:
        raise AutoExportError(f'{var_path.name}: not a VaM package name (expected Creator.Package.Version.var).')
    pkg = canonical[:-4]
    target = root / 'AddonPackages' / canonical
    if var_path.parent.resolve() == (root / 'AddonPackages').resolve() and var_path.name != canonical:
        # VaM ignores browser-renamed files like "x.y.5(1).var": rename in place (or drop the duplicate copy).
        if not target.exists():
            var_path.rename(target); say(0.12, f'Renamed {var_path.name} -> {canonical} (VaM needs Creator.Package.Version.var)')
        var_path = target
    elif not target.is_file():
        shutil.copyfile(var_path, target); say(0.12, f'Copied look into AddonPackages as {canonical}')
    chosen, scene, presets = choose_content(var_path)
    if preset:
        chosen = preset
    if not chosen and not scene:
        raise AutoExportError(f'{var_path.name} has no appearance preset or scene to export.')
    rid = uuid.uuid4().hex[:12]
    out_rel = (AUTO_DIR / f'{pkg}_{rid}.qsx.json').as_posix()
    req = {'id': rid, 'output': out_rel, 'with_base': with_base, 'max_texture': max_texture, 'quit': True, 'settle_seconds': 10}
    if chosen:
        req['preset'] = f'{pkg}:/{chosen}'
    else:
        req['scene'] = f'{pkg}:/{scene}'
    qsx, info = _run_export(root, exe, req, say, launcher, timeout)
    info['presets_in_package'] = presets
    return qsx, info


def export_preset_file(preset_rel, vam_root, with_base=True, max_texture=2048, timeout=600, progress=None, launcher=None):
    """Exports a loose appearance preset (path relative to the VaM folder, e.g. one written by the AI
    creator) through the background VaM worker. Returns (qsx_path, details)."""
    root = pathlib.Path(vam_root); say = progress or (lambda f, m: None)
    if not (root / preset_rel).is_file():
        raise AutoExportError(f'Preset not found: {preset_rel}')
    exe = find_vam_exe(root) if launcher is None else None
    install(root, log=lambda m: say(0.1, m))
    rid = uuid.uuid4().hex[:12]
    stem = re.sub(r'[^A-Za-z0-9_-]', '_', pathlib.PurePosixPath(preset_rel).stem)
    req = {'id': rid, 'output': (AUTO_DIR / f'{stem}_{rid}.qsx.json').as_posix(), 'with_base': with_base, 'max_texture': max_texture,
           'quit': True, 'settle_seconds': 10, 'preset': pathlib.PurePosixPath(preset_rel).as_posix()}
    return _run_export(root, exe, req, say, launcher, timeout)


def _run_export(root, exe, req, say, launcher, timeout):
    rid = req['id']; out_rel = req['output']
    auto = root / AUTO_DIR
    for stale in ('alive.txt', 'request.json'):
        (auto / stale).unlink(missing_ok=True)
    req = dict(req, created=f'{time.time():.0f}')   # the plugin ignores requests older than 10 minutes
    (auto / 'request.json').write_text(json.dumps(req))
    say(0.15, f'Starting VaM in the background to export {req.get("preset") or req.get("scene")}')
    proc = launcher(['VaM', '-vrmode', 'None'], root) if launcher else _launch(exe, root)
    t0 = time.time(); alive_seen = False; done = auto / f'{rid}.done'; err = auto / f'{rid}.error'
    try:
        while time.time() - t0 < timeout:
            if (auto / 'alive.txt').exists() and not alive_seen:
                alive_seen = True; say(0.3, 'VaM worker is running; loading the look (morphs, clothing, hair)…')
            if done.exists():
                qsx = root / out_rel
                say(0.55, f'VaM export finished in {time.time() - t0:.0f} s')
                return qsx, {'request': req, 'seconds': round(time.time() - t0, 1)}
            if err.exists():
                raise AutoExportError('VaM export failed at ' + err.read_text(errors='replace').strip())
            if proc.poll() is not None and not done.exists():
                raise AutoExportError('VaM closed before exporting.' + ('' if alive_seen else ' The QuestExport session plugin never started: in VaM open Session Plugin Presets, add QuestExport.cs, and press "Set current as user defaults" once.'))
            if not alive_seen and time.time() - t0 > 180:
                raise AutoExportError('VaM started but the QuestExport worker did not. One-time fix: in VaM open Session Plugin Presets, add QuestSandbox.QuestExport.5 > QuestExport.cs, press "Set current as user defaults", then retry.')
            time.sleep(1)
        raise AutoExportError(f'Timed out after {timeout} s waiting for VaM to export.')
    finally:
        if proc.poll() is None:
            proc.terminate()
            try:
                proc.wait(15)
            except Exception:
                proc.kill()
        # Never leave a request behind: VaM started normally later must not run it again.
        for stale in ('request.json', 'alive.txt'):
            try: (auto / stale).unlink(missing_ok=True)
            except OSError: pass


def _launch(exe, root):
    kwargs = {'cwd': str(root)}
    if os.name == 'nt':
        si = subprocess.STARTUPINFO(); si.dwFlags |= subprocess.STARTF_USESHOWWINDOW; si.wShowWindow = 4  # SW_SHOWNOACTIVATE: visible (VaM must draw the character to create its skin materials) without taking focus
        kwargs['startupinfo'] = si
    return subprocess.Popen([str(exe), '-vrmode', 'None'], **kwargs)
