"""Local asset inspection and conversion for authorized 3D character assets.

Converts already-exported FBX/OBJ/glTF/GLB into a self-contained Quest GLB via headless
Blender, validates GLBs, inspects VAR packages (metadata, dependencies, contents), resolves
VAR dependencies against a local package folder and extracts complete embedded GLBs.
It does NOT reconstruct VaM appearance presets (.vap/.json + morph deltas): that requires
the licensed base mesh, exact morph topology, rig and material references.
"""
import argparse, contextlib, io, json, os, pathlib, re, shutil, subprocess, sys, tempfile, zipfile

HERE = pathlib.Path(getattr(sys, '_MEIPASS', pathlib.Path(__file__).resolve().parent))
sys.path.insert(0, str(HERE))
from glbcheck import check, LIMIT  # noqa: E402

P = pathlib.Path
VERSION = '0.7.2'
MESH_INPUTS = ('.obj', '.fbx', '.gltf', '.glb')
VAR_NAME = re.compile(r'^(?P<creator>[^.\\/]+)\.(?P<package>[^.\\/]+)\.(?P<version>\d+|latest|min\d+)$', re.I)


def resource(name):
    """Path of a bundled helper file (works from source and from a PyInstaller EXE)."""
    return HERE / name


def inspect_var(path):
    with zipfile.ZipFile(path) as z:
        entries = z.infolist()
        if len(entries) > 50000:
            raise ValueError('Archive has too many entries')
        meta = {}
        if 'meta.json' in z.namelist():
            i = z.getinfo('meta.json')
            if i.file_size <= 2_000_000:
                meta = json.loads(z.read(i).decode('utf-8-sig'))
        groups = {k: [] for k in ('presets', 'textures', 'morphs', 'meshes', 'bundles', 'scripts')}
        mapping = {'.vap': 'presets', '.json': 'presets', '.jpg': 'textures', '.jpeg': 'textures', '.png': 'textures', '.dds': 'textures',
                   '.vmi': 'morphs', '.vmb': 'morphs', '.obj': 'meshes', '.fbx': 'meshes', '.glb': 'meshes', '.gltf': 'meshes',
                   '.assetbundle': 'bundles', '.cs': 'scripts', '.cslist': 'scripts', '.dll': 'scripts'}
        for entry in entries:
            if not entry.is_dir():
                kind = mapping.get(P(entry.filename).suffix.lower())
                if kind:
                    groups[kind].append(entry.filename)
        deps = sorted(flatten_dependencies(meta.get('dependencies', {}) if isinstance(meta, dict) else {}))
        notes = ['Inspection only. Presets and morph deltas are not complete rigged characters.']
        if groups['scripts']:
            notes.append('Package contains plugin scripts/DLLs; they are listed only and never executed.')
        if groups['bundles']:
            notes.append('Unity asset bundles are not loaded by the Quest sandbox.')
        return {'package': str(path), 'metadata': meta, 'dependencies': deps, 'assets': groups, 'note': ' '.join(notes)}


def flatten_dependencies(deps):
    """VAR meta.json nests dependencies: {"Creator.Pkg.3": {"dependencies": {...}}}."""
    out = set()
    if isinstance(deps, dict):
        for name, value in deps.items():
            out.add(str(name))
            if isinstance(value, dict):
                out |= flatten_dependencies(value.get('dependencies', {}))
    return out


def resolve_dependencies(var, packages_dir):
    """Match declared dependencies to .var files present in a local folder (no downloads)."""
    available = {}
    for f in P(packages_dir).rglob('*.var'):
        m = VAR_NAME.match(f.stem)
        if m and m.group('version').isdigit():
            key = (m.group('creator').lower(), m.group('package').lower())
            available.setdefault(key, []).append((int(m.group('version')), f))
    found, missing = {}, []
    for dep in inspect_var(var)['dependencies']:
        m = VAR_NAME.match(dep)
        if not m:
            missing.append(dep)
            continue
        versions = sorted(available.get((m.group('creator').lower(), m.group('package').lower()), []))
        v = m.group('version').lower()
        pick = None
        if versions:
            if v == 'latest':
                pick = versions[-1]
            elif v.startswith('min'):
                pick = next((x for x in reversed(versions) if x[0] >= int(v[3:])), None)
            else:
                pick = next((x for x in versions if x[0] == int(v)), None)
        if pick:
            found[dep] = str(pick[1])
        else:
            missing.append(dep)
    return {'package': str(var), 'search_folder': str(packages_dir), 'resolved': found, 'missing': sorted(missing),
            'note': 'Dependency resolution is metadata-level. It does not merge morphs or rebuild appearances.'}


def extract_glb(source, member, output):
    """Copy a selected, already self-contained GLB; never extract archive paths."""
    output = P(output)
    if output.suffix.lower() != '.glb':
        raise ValueError('Output must be GLB')
    if output.resolve() == P(source).resolve():
        raise ValueError('Input and output must differ')
    output.parent.mkdir(parents=True, exist_ok=True)
    with zipfile.ZipFile(source) as z:
        matches = [i for i in z.infolist() if i.filename == member]
        if len(matches) != 1:
            raise ValueError('Member must uniquely identify one archive entry')
        info = matches[0]
        if not member.lower().endswith('.glb') or info.is_dir() or info.file_size > LIMIT:
            raise ValueError('Choose an embedded GLB under 100 MiB')
        with tempfile.TemporaryDirectory(dir=output.parent) as tmp:
            candidate = P(tmp) / 'candidate.glb'
            with z.open(info) as src, candidate.open('wb') as dst:
                data = src.read(LIMIT + 1)
                if len(data) > LIMIT:
                    raise ValueError('Archive member too large')
                dst.write(data)
            report = check(candidate)
            os.replace(candidate, output)
    return report


def find_blender(hint=None):
    """Explicit path, BLENDER env, PATH, then standard Windows/macOS/Linux install folders."""
    for c in [hint, os.environ.get('BLENDER')]:
        if c and P(c).is_file():
            return str(P(c))
        if c and shutil.which(c):
            return shutil.which(c)
    if shutil.which('blender'):
        return shutil.which('blender')
    roots = [P(os.environ.get('ProgramFiles', r'C:\Program Files')) / 'Blender Foundation', P('/Applications'), P('/opt'), P('/usr/local')]
    candidates = []
    for r in roots:
        if r.is_dir():
            candidates += list(r.glob('Blender*/blender.exe')) + list(r.glob('Blender*.app/Contents/MacOS/Blender')) + list(r.glob('blender*/blender'))
    candidates.sort(key=lambda p: [int(x) if x.isdigit() else x for x in re.split(r'(\d+)', str(p))], reverse=True)
    return str(candidates[0]) if candidates else None


def convert_model(source, output, blender=None, max_texture=0, decimate=1.0, animations=True, timeout=1800):
    source, output = P(source), P(output)
    if source.suffix.lower() not in MESH_INPUTS:
        raise ValueError('Export a licensed mesh first: FBX, OBJ, GLTF or GLB. A VAR preset is not a complete mesh.')
    if not source.is_file():
        raise ValueError('Input file missing')
    if output.suffix.lower() != '.glb':
        raise ValueError('Output must end in .glb')
    if source.resolve() == output.resolve():
        raise ValueError('Use a separate output file')
    if not (0 < float(decimate) <= 1):
        raise ValueError('Decimate ratio must be in (0, 1]')
    exe = find_blender(blender)
    if not exe:
        raise ValueError('Blender not found. Install Blender 4.x or pass --blender with the full executable path.')
    output.parent.mkdir(parents=True, exist_ok=True)
    options = json.dumps({'max_texture': int(max_texture), 'decimate': float(decimate), 'animations': bool(animations)})
    with tempfile.TemporaryDirectory(dir=output.parent) as tmp:
        candidate = P(tmp) / 'converted.glb'
        cmd = [exe, '--background', '--factory-startup', '--disable-autoexec', '--python-exit-code', '1',
               '--python', str(resource('blender_export.py')), '--', str(source.resolve()), str(candidate.resolve()), options]
        r = subprocess.run(cmd, capture_output=True, text=True, errors='replace', timeout=timeout)
        export = {}
        for line in r.stdout.splitlines():
            if line.startswith('QUEST_EXPORT_REPORT '):
                export = json.loads(line[len('QUEST_EXPORT_REPORT '):])
        if r.returncode != 0 or not candidate.is_file():
            tail = '\n'.join((r.stdout + '\n' + r.stderr).strip().splitlines()[-25:])
            raise RuntimeError(f'Blender export failed (exit {r.returncode}).\n{tail}')
        report = check(candidate)
        os.replace(candidate, output)
    report['blender'] = exe
    report['optimization'] = export
    report['output'] = str(output)
    return report


def build_parser():
    p = argparse.ArgumentParser(prog='ModelConverter', description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    p.add_argument('--version', action='version', version=VERSION)
    s = p.add_subparsers(dest='cmd', required=True)
    a = s.add_parser('inspect', help='List VAR metadata, dependencies and contents'); a.add_argument('var', type=P)
    b = s.add_parser('convert', help='Exported FBX/OBJ/glTF/GLB -> Quest GLB (needs Blender)')
    b.add_argument('source', type=P); b.add_argument('output', type=P)
    b.add_argument('--blender', default=None, help='Blender executable (auto-detected if omitted)')
    b.add_argument('--max-texture', type=int, default=0, choices=[0, 512, 1024, 2048, 4096], help='Downscale larger textures (0 = keep)')
    b.add_argument('--decimate', type=float, default=1.0, help='Ratio for meshes WITHOUT shape keys (1 = off)')
    b.add_argument('--no-animations', action='store_true')
    c = s.add_parser('validate', help='Validate a self-contained GLB'); c.add_argument('glb', type=P)
    d = s.add_parser('extract-glb', help='Extract a complete GLB stored inside a VAR')
    d.add_argument('var', type=P); d.add_argument('member'); d.add_argument('output', type=P)
    e = s.add_parser('resolve', help='Resolve VAR dependencies against a local folder')
    e.add_argument('var', type=P); e.add_argument('packages_dir', type=P)
    v = s.add_parser('vam', help='Convert a VaM character (QuestExport .qsx.json, .var, .vap, appearance .json) to a Quest GLB')
    v.add_argument('input', type=P); v.add_argument('output', type=P)
    v.add_argument('--vam-root', help='VaM installation folder (AddonPackages, Custom)')
    v.add_argument('--base', help='Neutral base mesh .qsx.json (required for .var/.vap/.json presets)')
    v.add_argument('--mode', choices=['quest', 'high'], default='quest')
    v.add_argument('--texture-size', type=int, default=0, choices=[0, 512, 1024, 2048, 4096])
    v.add_argument('--weights', choices=['auto', 'blender', 'envelope'], default='auto')
    v.add_argument('--blender', default=None)
    v.add_argument('--expression', action='append', default=[], help='VaM url or path of an expression .vmi (repeatable)')
    v.add_argument('--no-hair-bones', action='store_true'); v.add_argument('--no-clothing-fit', action='store_true')
    v.add_argument('--no-preview', action='store_true')
    v.add_argument('--export', choices=['full', 'outfit', 'hair'], default='full', help='full character, or outfit/hair only for swapping in the APK')
    x = s.add_parser('vam-auto', help='One click: .var -> download dependencies (VaM Hub) -> export in your VaM (background) -> Quest GLB')
    x.add_argument('var', type=P); x.add_argument('output', type=P); x.add_argument('--vam-root', required=True)
    x.add_argument('--mode', choices=['quest', 'high'], default='quest'); x.add_argument('--texture-size', type=int, default=0, choices=[0, 512, 1024, 2048, 4096])
    x.add_argument('--no-download', action='store_true', help='do not fetch missing dependencies')
    from vam.hub import DEFAULT_PROXY
    x.add_argument('--proxy', default=DEFAULT_PROXY, help=f"HTTP proxy for Hub requests (default {DEFAULT_PROXY}; --proxy '' = system settings)")
    x.add_argument('--i-am-18-and-accept-vam-hub-terms', dest='hub_consent', action='store_true',
                   help='required for Hub downloads: you confirm you are 18+ and accept the VaM Hub terms and package licenses')
    w = s.add_parser('vam-deps', help='List what a VaM preset/package references and whether it resolves locally')
    w.add_argument('input', type=P); w.add_argument('--vam-root')
    c = s.add_parser('ai-create', help='Describe a character in words -> AI builds it from your VaM parts -> Quest GLB')
    c.add_argument('description'); c.add_argument('output', type=P); c.add_argument('--vam-root', required=True)
    c.add_argument('--backend', choices=['claude', 'local'], default='local', help='type of both AI slots (default local)')
    c.add_argument('--model', help='text AI model (default qwen36:latest; Claude: claude-opus-5-5)')
    c.add_argument('--vision-model', help='vision AI model for --image (default huihui_ai/qwen3-vl-abliterated:30b)')
    c.add_argument('--local-url', help='Local AI server: Ollama http://127.0.0.1:11434 or an OpenAI-style .../v1 URL')
    c.add_argument('--fictional', action='store_true', help='confirm the picture shows a fictional character (enables face/body fitting)')
    c.add_argument('--no-fit-face', action='store_true'); c.add_argument('--no-fit-body', action='store_true')
    c.add_argument('--effort', choices=['quick', 'normal', 'best'], default='normal')
    c.add_argument('--mode', choices=['quest', 'high'], default='quest')
    c.add_argument('--image', type=P, help='Reference picture (style reference: clothing, hair, body type, colours)')
    return p


def run(argv):
    """Execute a command; returns (exit_code, printed_json_or_message). Never raises."""
    p = build_parser()
    out = io.StringIO()
    try:
        with contextlib.redirect_stdout(out), contextlib.redirect_stderr(out):
            args = p.parse_args(argv)
        if args.cmd == 'validate':
            result = check(args.glb)
        elif args.cmd == 'extract-glb':
            result = extract_glb(args.var, args.member, args.output)
        elif args.cmd == 'inspect':
            result = inspect_var(args.var)
        elif args.cmd == 'resolve':
            result = resolve_dependencies(args.var, args.packages_dir)
        elif args.cmd == 'vam-auto':
            from vam import pipeline
            opts = pipeline.Options(mode=args.mode, texture_size=args.texture_size, vam_root=args.vam_root,
                                    progress=lambda f, m: sys.__stderr__.write(f'[{f:4.0%}] {m}\n') if sys.__stderr__ else None)
            r = pipeline.auto_convert(args.var, args.output, opts, hub_consent=args.hub_consent, download_dependencies=not args.no_download, proxy=args.proxy or None)
            brief = {k: r.get(k) for k in ('status', 'error', 'output', 'warnings')}; brief['auto'] = r.get('auto'); brief['report'] = str(args.output) + '.report.md'
            return (0 if r.get('status') == 'ok' else 1), json.dumps(brief, indent=2, default=str)
        elif args.cmd == 'ai-create':
            from vam import pipeline
            opts = pipeline.Options(mode=args.mode, vam_root=args.vam_root,
                                    progress=lambda f, m: sys.__stderr__.write(f'[{f:4.0%}] {m}\n') if sys.__stderr__ else None)
            # Claude key: ANTHROPIC_API_KEY environment variable (never a command-line argument).
            from vam import ai_creator
            def slot(kind, model):
                d = dict(ai_creator.DEFAULT_SLOTS[kind]); d['type'] = args.backend
                if args.local_url:
                    d['url'] = args.local_url
                if model:
                    d['model'] = model
                elif args.backend == 'claude':
                    d['model'] = ai_creator.DEFAULT_CLAUDE_MODEL
                return d
            r = pipeline.ai_create(args.description, args.output, opts, image=args.image, text_ai=slot('text', args.model),
                                   vision_ai=slot('vision', args.vision_model), fictional=args.fictional,
                                   fit_face=not args.no_fit_face, fit_body=not args.no_fit_body, effort=args.effort)
            brief = {k: r.get(k) for k in ('status', 'error', 'output', 'warnings')}; brief['ai'] = r.get('ai'); brief['report'] = str(args.output) + '.report.md'
            return (0 if r.get('status') == 'ok' else 1), json.dumps(brief, indent=2, default=str)
        elif args.cmd == 'vam-deps':
            from vam import pipeline
            result = pipeline.inspect_dependencies(args.input, args.vam_root)
        elif args.cmd == 'vam':
            from vam import pipeline
            opts = pipeline.Options(mode=args.mode, texture_size=args.texture_size, vam_root=args.vam_root, base_qsx=args.base, blender=args.blender,
                                    weights=args.weights, hair_bones=not args.no_hair_bones, fit_clothing=not args.no_clothing_fit,
                                    expression_morphs=args.expression, previews=not args.no_preview, export=args.export,
                                    progress=lambda f, m: sys.__stderr__.write(f'[{f:4.0%}] {m}\n') if sys.__stderr__ else None)
            r = pipeline.convert(args.input, args.output, opts)
            brief = {k: r.get(k) for k in ('status', 'error', 'output', 'path', 'validation', 'warnings', 'apk_compatibility')}
            brief['report'] = str(args.output) + '.report.md'
            return (0 if r.get('status') == 'ok' else 1), json.dumps(brief, indent=2, default=str)
        else:
            result = convert_model(args.source, args.output, args.blender, args.max_texture, args.decimate, not args.no_animations)
        return 0, json.dumps(result, indent=2)
    except SystemExit as e:
        return (e.code if isinstance(e.code, int) else 2), out.getvalue().strip()
    except (ValueError, RuntimeError, OSError, zipfile.BadZipFile, json.JSONDecodeError, subprocess.TimeoutExpired) as e:
        return 1, f'Error: {e}'


def main(argv=None):
    code, text = run(sys.argv[1:] if argv is None else argv)
    print(text)
    return code


if __name__ == '__main__':
    sys.exit(main())
