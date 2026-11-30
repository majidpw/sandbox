"""VaM character -> Quest Sandbox GLB conversion pipeline.

Inputs
  *.qsx.json            resolved character exported by the QuestExport VaM plugin (full fidelity path)
  *.vap / appearance or scene *.json / *.var
                        direct (offline) path: the preset's custom morphs (.vmi/.vmb) and textures are
                        resolved from the VaM folder and applied to a neutral base mesh exported once
                        with the plugin ("Export character + neutral base mesh"). Built-in VaM morphs,
                        clothing and hair geometry are not stored in presets: they are reported as
                        unresolved and need the plugin export.
Output
  GLB (skinned, morph targets, PBR materials, embedded textures) for the APK's glTFast importer,
  plus <out>.report.json / <out>.report.md and <out>.preview.png.
"""
import json, os, pathlib, re, subprocess, sys, tempfile, time, traceback
from dataclasses import dataclass, field

import numpy as np

from . import qsx, textures as tx, weights as wt, gltf_io, preview
from .appearance import parse_appearance
from .morphs import load_morph, read_vmb, read_vmi, resolve_values, apply_morphs
from .vamfs import VaMFileSystem, ResolveError

HERE = pathlib.Path(getattr(sys, '_MEIPASS', pathlib.Path(__file__).resolve().parent.parent))
CONVERTER_VERSION = '0.7.5'
QUEST_TRIANGLE_BUDGET = 300000
MORPH_LIMIT = {'quest': 16, 'high': 64}

# Python port of the APK's HumanoidMap aliases (Assets/Sandbox/Scripts/HumanoidMap.cs).
CORE_ALIASES = {
    'Hips': ['hips', 'hip', 'pelvis', 'rootpelvis', 'jhips'], 'Spine': ['spine', 'abdomen', 'spine01', 'spinelower', 'abdomenlower', 'jspine'],
    'Chest': ['chest', 'spine1', 'spine2', 'spine02', 'abdomen2', 'abdomenupper', 'chestlower', 'upperchest', 'jchest'], 'Head': ['head', 'jhead'],
    'LeftUpperArm': ['leftarm', 'lshldr', 'leftupperarm', 'upperarml', 'larm', 'lshldrbend', 'upperarmleft'],
    'LeftForearm': ['leftforearm', 'lforearm', 'leftlowerarm', 'forearml', 'lowerarml', 'lforearmbend', 'forearmleft'],
    'RightUpperArm': ['rightarm', 'rshldr', 'rightupperarm', 'upperarmr', 'rarm', 'rshldrbend', 'upperarmright'],
    'RightForearm': ['rightforearm', 'rforearm', 'rightlowerarm', 'forearmr', 'lowerarmr', 'rforearmbend', 'forearmright'],
    'LeftThigh': ['leftupleg', 'lthigh', 'leftupperleg', 'thighl', 'lthighbend', 'thighleft', 'leftthigh'],
    'LeftShin': ['leftleg', 'lshin', 'leftlowerleg', 'shinl', 'calfl', 'shinleft', 'leftshin', 'leftknee'],
    'RightThigh': ['rightupleg', 'rthigh', 'rightupperleg', 'thighr', 'rthighbend', 'thighright', 'rightthigh'],
    'RightShin': ['rightleg', 'rshin', 'rightlowerleg', 'shinr', 'calfr', 'shinright', 'rightshin', 'rightknee']}
EXTRA_ALIASES = {'Neck': ['neck', 'neck1', 'neck01', 'neckupper', 'necklower', 'jneck'], 'LeftEye': ['lefteye', 'eyel', 'leye', 'eyeleft'],
                 'RightEye': ['righteye', 'eyer', 'reye', 'eyeright'], 'LeftHand': ['lefthand', 'lhand', 'handl', 'handleft'],
                 'RightHand': ['righthand', 'rhand', 'handr', 'handright']}
SECONDARY_KEYWORDS = ['hair', 'ponytail', 'braid', 'bang', 'fringe', 'pigtail', 'skirt', 'cape', 'cloak', 'coat', 'scarf', 'ribbon', 'sleeve', 'dress', 'cloth', 'hood', 'necktie', 'tassel', 'earring', 'tail']
# VaM texture regions -> Genesis 2 material names.
REGION_MATERIALS = {'face': ['face', 'lips', 'ears', 'nostrils', 'eyesocket'], 'torso': ['torso', 'neck', 'hips', 'nipples'],
                    'limbs': ['arms', 'forearms', 'hands', 'legs', 'feet', 'shoulders', 'fingernails', 'toenails'],
                    'genitals': ['genitalia', 'anus']}


def norm(name):
    s = ''.join(c for c in name.lower() if c.isalnum())
    for prefix in ('mixamorig', 'bip01', 'bip001', 'characterbase', 'armature', 'def'):
        if s.startswith(prefix) and len(s) > len(prefix):
            s = s[len(prefix):]
    return s


class ConversionError(Exception):
    pass


@dataclass
class Options:
    mode: str = 'quest'                 # 'quest' (Quest-optimized) or 'high' (high fidelity)
    texture_size: int = 0               # 0 = mode default
    vam_root: str = None
    base_qsx: str = None                # neutral base export, required for VAP/VAR/JSON input
    blender: str = None
    weights: str = 'auto'               # auto | blender | envelope
    hair_bones: bool = True
    fit_clothing: bool = True
    expression_morphs: list = field(default_factory=list)   # VaM urls / file paths of .vmi (with sibling .vmb)
    preset: str = None                  # preset path inside a VAR
    previews: bool = True
    export: str = 'full'                # full | outfit | hair  (outfit/hair GLBs keep the skeleton for binding)
    progress: object = None             # callable(fraction, message)


class Log:
    def __init__(self, cb):
        self.cb = cb; self.steps = []; self.t0 = time.time()

    def __call__(self, frac, msg):
        self.steps.append({'t': round(time.time() - self.t0, 2), 'progress': round(frac, 3), 'step': msg})
        if self.cb:
            self.cb(frac, msg)


# ------------------------------------------------------------------ helpers
def find_bone(bones, aliases):
    names = {norm(b.name): i for i, b in enumerate(bones)}
    for a in aliases:
        if a in names:
            return names[a]
    return None


def facing_transform(bones, body_vertices):
    """Yaw rotation (about +Y) making the skeleton face +Z, translation putting feet on y=0 and hips at x=z=0."""
    l = find_bone(bones, CORE_ALIASES['LeftUpperArm']) or find_bone(bones, CORE_ALIASES['LeftThigh'])
    r = find_bone(bones, CORE_ALIASES['RightUpperArm']) or find_bone(bones, CORE_ALIASES['RightThigh'])
    yaw = 0.0
    if l is not None and r is not None:
        right = bones[r].position - bones[l].position; right[1] = 0
        if np.linalg.norm(right) > 1e-6:
            fwd = np.cross(right, [0, 1, 0])           # same formula as RestPose.BodyFrame (Unity Vector3.Cross)
            yaw = np.arctan2(fwd[0], fwd[2])           # current heading
    c, s = np.cos(-yaw), np.sin(-yaw)
    R = np.array([[c, 0, s], [0, 1, 0], [-s, 0, c]])
    q = np.array([0, np.sin(-yaw / 2), 0, np.cos(-yaw / 2)])
    rotated = body_vertices @ R.T
    hips = find_bone(bones, CORE_ALIASES['Hips'])
    hp = (R @ bones[hips].position) if hips is not None else rotated.mean(0)
    t = np.array([-hp[0], -rotated[:, 1].min(), -hp[2]])
    return R, q, t, float(np.degrees(yaw))


def transform_character(ch, R, q, t):
    for m in ch.meshes:
        m.vertices = (m.vertices @ R.T + t).astype(np.float32)
        if m.normals is not None:
            m.normals = (m.normals @ R.T).astype(np.float32)
        m.morph_targets = [(n, (d @ R.T).astype(np.float32)) for n, d in m.morph_targets]
    for b in ch.bones:
        b.position = R @ b.position + t
        b.rotation = gltf_io.quat_mul(q, b.rotation)


def map_render_to_base(render_local, base_local, tol=2e-4):
    grid = wt.Grid(base_local)
    idx, dist = grid.knn(render_local, 1)
    ok = dist[:, 0] < tol
    return idx[:, 0], float(ok.mean()) if len(ok) else 0.0


def roughness_from_gloss(gloss):
    if gloss is None:
        return 0.55
    g = float(gloss)
    g = g / 10.0 if g > 1.5 else g          # VaM gloss sliders are 0..10 on skin, 0..1 elsewhere
    return float(np.clip(1.0 - g * 0.8, 0.08, 1.0))


def alpha_mode_for(name, queue, has_alpha_tex):
    n = name.lower()
    if any(k in n for k in ('cornea', 'tear', 'reflection', 'moisture', 'eyereflection')):
        return 'BLEND'
    if any(k in n for k in ('lash', 'hair', 'brow')) or has_alpha_tex:
        return 'MASK'
    if queue and queue > 2500:
        return 'BLEND'
    return 'OPAQUE'


# ------------------------------------------------------------------ direct path
class DirectInput:
    def __init__(self, path, opts, log, report):
        self.path = pathlib.Path(path); self.opts = opts; self.log = log; self.report = report
        self.fs = VaMFileSystem(opts.vam_root) if opts.vam_root else VaMFileSystem(None)
        self.pkg = None
        self.preset_dir = None

    def load_preset(self):
        p = self.path
        if p.suffix.lower() == '.var':
            self.pkg = self.fs.add_package(p) or None
            if not self.pkg:
                raise ConversionError(f'{p.name}: VAR file name must be Creator.Package.Version.var')
            names = self.pkg.names()
            presets = [n for n in names if n.lower().endswith('.vap') and '/appearance/' in n.lower()] + \
                      [n for n in names if n.lower().endswith('.json') and n.lower().startswith('saves/scene/')]
            if self.opts.preset:
                presets = [n for n in names if n.lower() == self.opts.preset.lower()] or presets
            if not presets:
                raise ConversionError(f'{p.name} contains no appearance preset (.vap) or scene with a Person. '
                                      'Package extraction alone is not a character conversion.')
            self.report['preset'] = f'{self.pkg.id}:/{presets[0]}'
            return parse_appearance(self.pkg.read(presets[0]), source=self.report['preset'])
        self.preset_dir = p.parent
        self.report['preset'] = str(p)
        # Presets saved inside an installed package folder structure may reference SELF paths.
        return parse_appearance(p.read_bytes(), source=str(p))

    def morph_index(self, gender):
        """Loose and packaged .vmi files by display/file name for name-only (built-in style) references."""
        index = {}
        if self.fs.root:
            for f in (self.fs.root / 'Custom' / 'Atom' / 'Person' / 'Morphs').rglob('*.vmi') if (self.fs.root / 'Custom').is_dir() else []:
                index.setdefault(f.stem.lower(), ('loose', f))
        for versions in self.fs.packages.values():
            for pkg in versions.values():
                for n in pkg.names():
                    if n.lower().endswith('.vmi') and '/morphs/' in n.lower():
                        index.setdefault(pathlib.PurePosixPath(n).stem.lower(), (pkg, n))
        return index

    def resolve_morphs(self, app):
        morphs, settings, unresolved = {}, {}, []
        index = None
        for m in app.morphs:
            if abs(m.value) < 1e-6:
                continue
            try:
                if m.is_custom:
                    vmi = self.fs.resolve(m.uid, self.pkg, self.preset_dir).data
                    vmb = self.fs.resolve(m.uid[:-4] + '.vmb', self.pkg, self.preset_dir).data
                else:
                    index = index if index is not None else self.morph_index(app.gender)
                    hit = index.get(m.name.lower()) or index.get(m.uid.lower())
                    if not hit:
                        raise ResolveError(f'{m.name}: built-in VaM morph; geometry is inside VaM, not in the preset')
                    src, ref = hit
                    if src == 'loose':
                        vmi, vmb = ref.read_bytes(), ref.with_suffix('.vmb').read_bytes() if ref.with_suffix('.vmb').exists() else None
                    else:
                        vmi = src.read(ref); vmb = src.read(ref[:-4] + '.vmb') if src.find(ref[:-4] + '.vmb') else None
                if vmb is None:
                    raise ResolveError(f'{m.name}: .vmb deltas missing')
                morph = load_morph(vmi, vmb)
                morphs[m.name] = morph; settings[m.name] = m.value
            except (ResolveError, ValueError) as e:
                unresolved.append({'morph': m.name, 'value': m.value, 'reason': str(e)})
        return morphs, settings, unresolved

    def build(self):
        if not self.opts.base_qsx:
            raise ConversionError('Preset/VAR input needs the neutral base mesh: export it once in VaM with '
                                  'QuestExport "Export character + neutral base mesh" and select it as Base mesh.')
        self.log(0.08, 'Loading neutral base mesh')
        ch = qsx.load(self.opts.base_qsx)
        body = ch.body
        if body is None or body.base_neutral is None or body.uv_neutral is None or body.to_world is None:
            raise ConversionError('Base mesh export lacks neutral base vertices; re-export with "+ neutral base mesh".')
        app = self.load_preset()
        self.report['appearance'] = app.summary()
        self.log(0.15, f'Resolving {len(app.morphs)} morph settings')
        morphs, settings, unresolved = self.resolve_morphs(app)
        values, formula_notes = resolve_values(settings, morphs)
        morphed, rows = apply_morphs(body.base_neutral, morphs, values)
        mapping, coverage = map_render_to_base(body.uv_neutral, body.base_neutral)
        if coverage < 0.98:
            raise ConversionError(f'Base mesh topology mismatch (only {coverage:.1%} of render vertices map to base vertices).')
        M = body.to_world
        delta_local = (morphed - body.base_neutral)[mapping]
        neutral_world = (np.c_[body.uv_neutral, np.ones(len(body.uv_neutral))] @ M.T)[:, :3]
        body.vertices = (neutral_world + delta_local @ M[:3, :3].T).astype(np.float32)
        body.normals = None
        body.base_morphed = morphed
        # Skeleton follows the morphed surface (approximation of VaM joint-centre formulas).
        jj, ww = wt.envelope_weights((np.c_[body.base_neutral, np.ones(len(body.base_neutral))] @ M.T)[:, :3], ch.bones)
        dworld = (morphed - body.base_neutral) @ M[:3, :3].T
        moved = 0
        for i, b in enumerate(ch.bones):
            sel = (jj[:, 0] == i) & (ww[:, 0] > 0.6)
            if sel.sum() >= 8:
                b.position = b.position + dworld[sel].mean(0); moved += 1
        # Drop clothing/hair that belong to the base export's own state; preset items need a plugin export.
        dropped = [m.name for m in ch.meshes if m.kind in ('clothing', 'hair')]
        ch.meshes = [m for m in ch.meshes if m.kind not in ('clothing', 'hair')]
        self.apply_preset_textures(app, ch)
        self.report['morphs'] = {'applied': [r for r in rows if r['status'] == 'applied'], 'rejected': [r for r in rows if r['status'] != 'applied'],
                                 'unresolved': unresolved, 'formula_notes': formula_notes}
        self.report['skeleton_adjustment'] = f'{moved} bones moved with the morphed surface (approximation of VaM joint formulas)'
        self.report['clothing_hair'] = {'preset_items': [c.id for c in app.clothing if c.enabled] + [h.id for h in app.hair if h.enabled],
                                        'status': 'not converted offline: clothing/hair geometry (.vab) is VaM-internal; use a QuestExport character export',
                                        'base_export_items_dropped': dropped}
        return ch, app

    def apply_preset_textures(self, app, ch):
        res = []
        for region, kinds in app.textures.items():
            names = REGION_MATERIALS.get(region, []) + [region]
            targets = [m for m in ch.materials if any(n in m.name.lower() for n in names)]
            for kind, url in kinds.items():
                slot = {'diffuse': 'diffuse', 'normal': 'normal', 'decal': 'decal', 'specular': 'specular', 'gloss': 'gloss'}.get(kind)
                try:
                    data = self.fs.resolve(url, self.pkg, self.preset_dir).data
                    for m in targets:
                        m.textures[slot] = data
                    res.append({'region': region, 'kind': kind, 'url': url, 'materials': [m.name for m in targets], 'status': 'resolved' if targets else 'no matching material'})
                except ResolveError as e:
                    res.append({'region': region, 'kind': kind, 'url': url, 'status': 'missing', 'reason': str(e)})
        self.report['preset_textures'] = res


def dedupe_materials(ch):
    """VaM can hand several meshes separate Material objects with identical textures (the yen export
    carried the full skin set twice). Merges materials whose name, settings and texture bytes match,
    remaps submesh indices, and returns how many were removed."""
    import hashlib
    keep, remap, seen = [], {}, {}
    for i, m in enumerate(ch.materials):
        sig = (m.name, m.shader, tuple(m.color), m.gloss, m.alpha_adjust, m.render_queue,
               tuple(sorted((k, hashlib.sha1(v).hexdigest()) for k, v in m.textures.items())))
        if sig in seen:
            remap[i] = seen[sig]
        else:
            seen[sig] = remap[i] = len(keep); keep.append(m)
    removed = len(ch.materials) - len(keep)
    if removed:
        ch.materials = keep
        for mesh in ch.meshes:
            mesh.submeshes = [(remap.get(mi, mi) if mi >= 0 else mi, tri) for mi, tri in mesh.submeshes]
    return removed


# ------------------------------------------------------------------ main
def drop_overlapping_body_meshes(ch, body, tol=.004, share=.8):
    """VaM can export an extra body-part mesh lying exactly on the main body (same skin materials).
    Two surfaces in one place z-fight in the headset; such meshes are removed. Returns their names."""
    others = [m for m in ch.meshes if m is not body and m.kind == 'body']
    if not others:
        return []
    body_v = np.asarray(body.vertices, np.float64)
    grid = wt.Grid(body_v)
    dropped = []
    for m in others:
        mv = np.asarray(m.vertices, np.float64)
        if len(mv) < len(body_v):      # a smaller part lying on the body
            _, dist = grid.knn(mv, 1)
            dup = np.mean(dist[:, 0] < tol) >= share
        else:                          # VaM's merged mesh (body + graft): contains the whole body again
            _, dist = wt.Grid(mv).knn(body_v, 1)
            dup = np.mean(dist[:, 0] < tol) >= share
        if dup:
            ch.meshes = [x for x in ch.meshes if x is not m]; dropped.append(f'{m.name} ({len(m.vertices)} vertices)')
    return dropped


def prune_unused_materials(ch):
    """Drops materials that no mesh references and renumbers the submeshes. Returns how many."""
    used = sorted({mi for m in ch.meshes for mi, _ in m.submeshes if mi is not None and mi >= 0})
    if len(used) == len(ch.materials):
        return 0
    remap = {old: new for new, old in enumerate(used)}
    removed = len(ch.materials) - len(used)
    ch.materials = [ch.materials[i] for i in used]
    for m in ch.meshes:
        m.submeshes = [(remap.get(mi, -1) if mi is not None and mi >= 0 else mi, tri) for mi, tri in m.submeshes]
    return removed


def run_blender_weights(vertices, triangles, bones, blender):
    """Bone-heat on the WELDED surface: VaM's render mesh is split at every UV seam, which leaves
    Blender many loose islands and makes bone-heat fail for the whole body. Vertices at the same
    position are merged before Blender and the weights are copied back to every original vertex."""
    vertices = np.asarray(vertices, np.float32)
    ids = wt.weld_ids(vertices)
    n_weld = int(ids.max()) + 1 if len(ids) else 0
    first = np.full(n_weld, -1, np.int64); first[ids[::-1]] = np.arange(len(ids))[::-1]
    wverts = vertices[first]
    wtris = ids[np.asarray(triangles, np.int64).reshape(-1, 3)]
    wtris = wtris[(wtris[:, 0] != wtris[:, 1]) & (wtris[:, 1] != wtris[:, 2]) & (wtris[:, 0] != wtris[:, 2])]
    _, keep = np.unique(np.sort(wtris, 1), axis=0, return_index=True)
    wtris = wtris[np.sort(keep)]
    # Only the main skin surface goes to Blender: the VaM body also holds ~56 small closed parts
    # (eyeballs, teeth, tongue, lashes, nails, inner mouth) and with them bone-heat fails for the
    # WHOLE body (real VaM body: 0 -> 19812 of 19812 skin vertices weighted). The small parts are
    # left unweighted here and get anatomical weights + the eye rule in the pipeline.
    comp = wt.components(n_weld, wtris)
    main = np.bincount(comp).argmax()
    on = comp == main
    sub = -np.ones(n_weld, np.int64); sub[on] = np.arange(on.sum())
    stris = sub[wtris[on[wtris].all(1)]]
    sj, sw, _ = _blender_bone_heat(wverts[on], stris, bones, blender)
    j = np.zeros((n_weld, 4), np.int64); w = np.zeros((n_weld, 4), np.float32)
    j[on], w[on] = sj, sw
    j, w = j[ids], w[ids]
    return j, w, int((w.sum(1) < 0.5).sum())


def _blender_bone_heat(vertices, triangles, bones, blender):
    heads, tails = wt.bone_segments(bones)
    with tempfile.TemporaryDirectory() as d:
        inp, out = os.path.join(d, 'in.npz'), os.path.join(d, 'out.npz')
        np.savez(inp, vertices=vertices, triangles=triangles, heads=heads, tails=tails, parents=np.array([b.parent for b in bones]),
                 deform=wt.deform_bones(bones))   # face/helper/hair bones get no bone-heat skin (rig contract)
        script = HERE / 'blender_weights.py'
        r = subprocess.run([blender, '--background', '--factory-startup', '--disable-autoexec', '--python-exit-code', '1', '--python', str(script), '--', inp, out],
                           capture_output=True, text=True, errors='replace', timeout=1800)
        if r.returncode != 0 or not os.path.exists(out):
            raise RuntimeError('Blender bone-heat failed: ' + '\n'.join((r.stdout + r.stderr).splitlines()[-8:]))
        with np.load(out) as z:   # read fully and close before the temp folder is removed (Windows file lock)
            return z['joints'].copy(), z['weights'].copy(), int(z['unweighted'])


def convert(input_path, output_glb, opts=None):
    opts = opts or Options()
    log = Log(opts.progress)
    output_glb = pathlib.Path(output_glb)
    report = {'converter': CONVERTER_VERSION, 'input': str(input_path), 'output': str(output_glb), 'mode': opts.mode, 'warnings': [], 'unsupported': []}
    try:
        return _convert(pathlib.Path(input_path), output_glb, opts, log, report)
    except ConversionError as e:
        report['status'] = 'failed'; report['error'] = str(e)
    except Exception as e:  # report everything, never crash the GUI
        report['status'] = 'failed'; report['traceback'] = traceback.format_exc()
        frames = traceback.extract_tb(e.__traceback__)
        where = f' (at {pathlib.Path(frames[-1].filename).name}:{frames[-1].lineno} in {frames[-1].name})' if frames else ''
        report['error'] = f'{type(e).__name__}: {e}{where}'
    report['log'] = log.steps
    _write_report(output_glb, report)
    return report


def _convert(path, out, opts, log, report):
    if opts.mode not in MORPH_LIMIT:
        raise ConversionError('mode must be "quest" or "high"')
    log(0.02, f'Reading {path.name}')
    if not path.is_file():
        raise ConversionError(f'Input not found: {path}')
    low = path.name.lower()
    app = None; fs = None
    head = path.read_bytes()[:4096]
    if low.endswith('.qsx.json') or (low.endswith('.json') and re.search(rb'"format"\s*:\s*"qsx"', head)):
        ch = qsx.load(path); report['path'] = 'plugin export (resolved character)'
    elif low.endswith(('.vap', '.json', '.var')):
        direct = DirectInput(path, opts, log, report)
        ch, app = direct.build(); report['path'] = 'direct preset conversion onto neutral base mesh'
        fs = direct.fs
    elif low.endswith(('.vmi', '.vmb')):
        raise ConversionError('Morph files are applied to a character: open a QSX export or preset and add them as expression morphs.')
    else:
        raise ConversionError('Unsupported input. Use a QuestExport .qsx.json, a .vap/.json appearance preset, or a .var package.')
    body = ch.body
    if body is None:
        raise ConversionError('No body mesh in the character export.')
    if not ch.bones:
        raise ConversionError('No skeleton in the character export.')
    dupes = drop_overlapping_body_meshes(ch, body)
    if dupes:
        report['warnings'].append(f"Removed {len(dupes)} duplicate body mesh(es) lying on the skin ({', '.join(dupes)}): "
                                  'they made the skin flicker and look patchy.')
    report['source'] = {'exporter': ch.exporter, 'meshes': [{'name': m.name, 'kind': m.kind, 'vertices': int(len(m.vertices)),
                        'triangles': int(sum(len(t) for _, t in m.submeshes))} for m in ch.meshes], 'bones': len(ch.bones), 'notes': ch.notes}
    source_snapshot = [(m.vertices.copy(), np.concatenate([t for _, t in m.submeshes]) if m.submeshes else np.zeros((0, 3), int)) for m in ch.meshes]

    log(0.2, 'Normalizing orientation and floor')
    R, q, t, yaw = facing_transform(ch.bones, body.vertices)
    transform_character(ch, R, q, t)
    report['normalization'] = {'yaw_correction_deg': round(-yaw, 2), 'height_m': round(float(np.ptp(body.vertices[:, 1])), 3)}
    if not 0.3 < np.ptp(body.vertices[:, 1]) < 3.0:
        report['warnings'].append('Unusual character height; check export scale.')
    source_snapshot = [((v @ R.T + t), tri) for v, tri in source_snapshot]

    # ---- skeleton compatibility
    core = {k: find_bone(ch.bones, v) for k, v in CORE_ALIASES.items()}
    extra = {k: find_bone(ch.bones, v) for k, v in EXTRA_ALIASES.items()}
    report['skeleton'] = {'bones': len(ch.bones), 'core_mapped': {k: (ch.bones[i].name if i is not None else None) for k, i in core.items()},
                          'extra_mapped': {k: (ch.bones[i].name if i is not None else None) for k, i in extra.items()}}
    missing = [k for k, i in core.items() if i is None]
    report['skeleton']['apk_physics_compatible'] = not missing
    if missing:
        report['warnings'].append('APK physics/pose need bones: ' + ', '.join(missing) + ' (model will load as static).')

    # ---- winding (Unity: clockwise front faces => standard cross product points outward)
    body_tris = np.concatenate([tri for _, tri in body.submeshes])
    if wt.signed_volume(body.vertices, body_tris) < 0:
        body.submeshes = [(mi, tri[:, [0, 2, 1]]) for mi, tri in body.submeshes]
        body_tris = np.concatenate([tri for _, tri in body.submeshes])
        report['warnings'].append('Body triangle winding was inverted (inside-out); corrected.')
    # ---- weights
    log(0.3, 'Skin weights for body')
    if body.weight_source == 'exported':
        bj, bw = wt.apply_rig_contract(body.vertices, body.joints, body.weights, ch.bones)
    else:
        bj = bw = None
        blender = None
        if opts.weights in ('auto', 'blender'):
            try:
                sys.path.insert(0, str(HERE)); import convert as conv_mod
                blender = conv_mod.find_blender(opts.blender)
            except Exception:
                blender = None
        if blender:
            try:
                bj, bw, unweighted = run_blender_weights(body.vertices, body_tris, ch.bones, blender)
                n = len(body.vertices)
                body.weight_source = ('anatomical (Blender bone-heat found no solution)' if unweighted >= n else
                                      f'blender bone-heat (skin: {n - unweighted}/{n} vertices) + anatomical for small parts' if unweighted else 'blender bone-heat')
                if unweighted:
                    ej, ew = wt.anatomical_weights(body.vertices, body_tris, ch.bones)
                    miss = bw.sum(1) < 0.5
                    bj[miss], bw[miss] = ej[miss], ew[miss]
                    report['warnings'].append(f'{unweighted} vertices of small separate body parts (eyes, teeth, tongue, lashes, nails) got anatomical weights; the skin uses Blender bone-heat.')
            except Exception as e:
                report['warnings'].append(str(e)); bj = None
        elif opts.weights == 'blender':
            raise ConversionError('Blender not found; install Blender 4.x or choose envelope weights.')
        if bj is None:
            log(0.32, 'Anatomical skin weights (no Blender)')
            bj, bw = wt.anatomical_weights(body.vertices, body_tris, ch.bones)
            body.weight_source = 'anatomical (nearest deform bone, smooth joints)'
        bj, bw = wt.apply_rig_contract(body.vertices, bj, bw, ch.bones)
    body.joints, body.weights = bj, bw
    if body.weight_source != 'exported':
        report['unsupported'].append('Original DAZ TriAx skin weights are not available to plugins; weights were regenerated (' + body.weight_source + ').')

    # ---- clothing, hair, lashes, accessories
    body_normals = wt.vertex_normals(body.vertices, body_tris)
    fit_report, hair_report = [], {}
    bones = list(ch.bones)
    for m in ch.meshes:
        if m is body:
            continue
        log(0.4, f'Fitting and weighting {m.kind} "{m.name}"')
        if m.kind == 'clothing' and m.submeshes:
            tris = np.concatenate([tri for _, tri in m.submeshes])
            if wt.outward_fraction(m.vertices, tris, body.vertices, body_normals) < 0.35:
                m.submeshes = [(mi, tri[:, [0, 2, 1]]) for mi, tri in m.submeshes]
                report['warnings'].append(f'{m.name}: triangle winding was inverted; corrected.')
        if m.kind == 'clothing' and opts.fit_clothing:
            m.vertices, moved = wt.push_out(m.vertices, body.vertices, body_normals)
            fit_report.append({'mesh': m.name, 'vertices_pushed_outside_body': moved})
        if m.weight_source != 'exported':
            m.joints, m.weights, med = wt.transfer_weights(m.vertices, body.vertices, body.joints, body.weights)
            m.weight_source = f'transferred from body (median distance {med * 1000:.1f} mm)'
        if m.kind != 'hair':   # clothing / lashes: deform bones only, nothing follows the eyeballs
            m.joints, m.weights = wt.apply_rig_contract(m.vertices, m.joints, m.weights, bones, keep_eyes=False)
        if m.kind == 'hair' and opts.hair_bones and core['Head'] is not None:
            bones, hj, hw, chains = wt.add_hair_bones(bones, m.vertices, core['Head'])
            if chains:
                m.joints, m.weights = hj, hw
                m.weight_source = f'auto hair spring-bone chains ({chains}) + head'
            hair_report[m.name] = chains
    ch.bones = bones
    report['clothing_fit'] = fit_report
    report['hair_bones'] = hair_report
    if not any(m.kind == 'hair' for m in ch.meshes):
        report['unsupported'].append('No mesh hair in the export (VaM strand/sim hair is not exportable as geometry).')

    # ---- expression morph targets
    log(0.5, 'Expression morph targets')
    targets = list(body.morph_targets)
    expr_report = []
    if opts.expression_morphs:
        base_local = body.base_morphed if body.base_morphed is not None else body.base_neutral
        if base_local is None or body.to_world is None:
            report['warnings'].append('Expression morphs need base vertices in the export; skipped.')
        else:
            if body.base_neutral is not None and body.uv_neutral is not None:
                # Render<->base correspondence from the neutral meshes (topology is morph-independent).
                mapping, coverage = map_render_to_base(body.uv_neutral, body.base_neutral)
            else:
                Minv = np.linalg.inv(body.to_world)
                orig_world = (body.vertices - t) @ R   # undo normalization -> original world -> mesh local
                render_local = (np.c_[orig_world, np.ones(len(orig_world))] @ Minv.T)[:, :3]
                mapping, coverage = map_render_to_base(render_local, base_local, tol=1e-3)
            if fs is None:
                fs = VaMFileSystem(opts.vam_root) if opts.vam_root else VaMFileSystem(None)
            for ref in opts.expression_morphs:
                try:
                    p = pathlib.Path(ref)
                    if p.is_file():
                        vmi = p.read_bytes(); vmb = p.with_suffix('.vmb').read_bytes()
                    else:
                        vmi = fs.resolve(ref).data; vmb = fs.resolve(ref[:-4] + '.vmb').data
                    morph = load_morph(vmi, vmb)
                    if len(morph.indices) and morph.indices.max() >= len(base_local):
                        raise ValueError('topology mismatch')
                    full = np.zeros_like(base_local); full[morph.indices] = morph.deltas
                    d = (full[mapping] @ body.to_world[:3, :3].T) @ R.T
                    targets.append((morph.name, d.astype(np.float32)))
                    expr_report.append({'morph': morph.name, 'status': 'added', 'deltas': int(len(morph.indices)), 'mapping_coverage': round(coverage, 4)})
                except Exception as e:
                    expr_report.append({'morph': str(ref), 'status': 'failed', 'reason': str(e)})
    bad = [n for n, d in targets if len(d) != len(body.vertices)]
    if bad:   # a morph made for another mesh (different vertex count) is skipped, never a crash
        report['warnings'].append(f'Skipped {len(bad)} morph target(s) made for a different mesh: ' + ', '.join(bad[:5]))
        targets = [(n, d) for n, d in targets if len(d) == len(body.vertices)]
    limit = MORPH_LIMIT[opts.mode]
    if len(targets) > limit:
        report['warnings'].append(f'{len(targets) - limit} morph targets dropped ({opts.mode} limit {limit}).')
        targets = targets[:limit]
    body.morph_targets = targets
    report['expressions'] = {'morph_targets': [n for n, _ in targets], 'added': expr_report}

    # ---- materials and textures
    log(0.6, 'Materials and textures')
    merged = dedupe_materials(ch)
    if merged:
        report['warnings'].append(f'{merged} duplicate material(s) (same name, settings and textures) merged; '
                                  'their meshes share one copy of each texture.')
    unused = prune_unused_materials(ch)
    if unused:
        report['warnings'].append(f'{unused} material(s) used by no mesh (e.g. of a removed duplicate body) left out: smaller file, less Quest memory.')
    budget = tx.QUALITY[opts.mode]
    wmats, tex_report = [], []
    body_materials = {mi for mi, _ in body.submeshes}
    def load_base(m):
        img = None
        try:
            if 'diffuse' in m.textures:
                img = tx.open_image(m.textures['diffuse'])
            if img is not None and 'decal' in m.textures:
                img = tx.apply_decal(img, tx.open_image(m.textures['decal']))
            if img is not None and 'alpha' in m.textures:
                img = tx.merge_alpha(img, tx.open_image(m.textures['alpha']))
        except Exception as e:
            report['warnings'].append(f'{m.name}: diffuse/decal/alpha unreadable ({e})'); img = None
        return img
    base_images = {i: load_base(m) for i, m in enumerate(ch.materials)}
    # Even skin tone: VaM splits skin into face / torso / limbs / genitals textures with their own tints.
    # Each skin region's average colour is matched to the torso's (tint x texture), baked into the
    # texture, and the factor set to white, so the Quest shows one continuous skin.
    skin_gain = tx.skin_balance({i: (m.name, base_images[i], m.color) for i, m in enumerate(ch.materials)
                                 if i in body_materials and base_images[i] is not None and tx.is_skin_material(m.name)})
    if skin_gain:
        report['skin_balance'] = {ch.materials[i].name: [round(float(g), 3) for g in gain] for i, gain in skin_gain.items()}
    for i, m in enumerate(ch.materials):
        limit_px = opts.texture_size or (budget['body'] if i in body_materials else budget['other'])
        base_img = base_images.pop(i)
        entry = {'material': m.name, 'shader': m.shader}
        wm = gltf_io.WMaterial(m.name, base_color=tuple((list(m.color) + [1, 1, 1, 1])[:4]), roughness=roughness_from_gloss(m.gloss))
        if i in skin_gain and base_img is not None:
            base_img = tx.apply_gain(base_img, skin_gain[i]); wm.base_color = (1.0, 1.0, 1.0, wm.base_color[3])
        if base_img is not None:
            entry['diffuse_source_px'] = list(base_img.size)
            img, resized = tx.fit(base_img, limit_px)
            wm.base_image = tx.encode(img, 'diffuse'); entry['diffuse_output_px'] = list(img.size); entry['resized'] = resized
        if 'normal' in m.textures:
            try:
                normal = tx.normal_map(tx.open_image(m.textures['normal']))
                if normal is None:
                    report['warnings'].append(f'{m.name}: normal map unusable (packed format without data); left out so the skin is not dark.')
                else:
                    nimg, nres = tx.fit(normal, limit_px)
                    wm.normal_image = tx.encode(nimg, 'normal'); entry['normal_output_px'] = list(nimg.size)
            except Exception as e:
                report['warnings'].append(f'{m.name}: normal map unreadable ({e})')
        ignored = [k for k in m.textures if k in ('specular', 'gloss')]
        if ignored:
            entry['approximated'] = f'{"/".join(ignored)} maps folded into a constant roughness {wm.roughness:.2f}'
        wm.alpha_mode = alpha_mode_for(m.name, m.render_queue, base_img is not None and tx.has_alpha(base_img))
        wm.double_sided = wm.alpha_mode != 'OPAQUE'
        if m.alpha_adjust is not None and wm.alpha_mode == 'BLEND':
            c = list(wm.base_color); c[3] = float(np.clip(1 + m.alpha_adjust, 0.02, 1)); wm.base_color = tuple(c)
        entry['alpha_mode'] = wm.alpha_mode
        wmats.append(wm); tex_report.append(entry)
    report['materials'] = tex_report
    if not tex_report:
        report['warnings'].append('The VaM export contains no materials or textures, so the model is untextured (grey). '
                                  'See "Exporter notes" for what the plugin found; usually VaM had not drawn the character yet. '
                                  'Convert again (converter 0.7.2+ waits for the skin materials), keeping VaM\'s window open until it closes itself.')
    report['unsupported'].append('VaM skin shader features (subsurface scattering, specular/gloss maps, detail maps) are approximated with glTF metallic-roughness.')

    # ---- write
    log(0.75, 'Writing GLB')
    wmeshes = []
    # Mesh names carry their kind so the APK can swap outfits/hair and tint skin: "body:", "cloth:", "hair:", "lashes:".
    prefix = {'body': 'body', 'clothing': 'cloth', 'hair': 'hair', 'lashes': 'lashes'}
    keep = {'full': None, 'outfit': {'clothing'}, 'hair': {'hair'}}[opts.export]
    for m in ch.meshes:
        if keep is not None and m.kind not in keep:
            continue
        normals = m.normals if m.normals is not None and len(m.normals) == len(m.vertices) else wt.vertex_normals(m.vertices, np.concatenate([tri for _, tri in m.submeshes]))
        # VaM can export several meshes with the same object name; GLB names must be unique so the
        # APK and the round-trip validation below address each mesh separately.
        mesh_name = f"{prefix.get(m.kind, 'body')}:{m.name}"
        used = {w.name for w in wmeshes}
        if mesh_name in used:
            n = 2
            while f'{mesh_name}#{n}' in used:
                n += 1
            mesh_name = f'{mesh_name}#{n}'
        wmeshes.append(gltf_io.WMesh(mesh_name, m.vertices, normals, m.uv, [(mi, tri) for mi, tri in m.submeshes], m.joints, m.weights, m.morph_targets if m is body else []))
    if not wmeshes:
        raise ConversionError(f'Nothing to export for "{opts.export}": the character export contains no {"clothing" if opts.export == "outfit" else "hair"} meshes.')
    report['export'] = {'full': 'full character', 'outfit': 'outfit only (bind to the same character in the APK: Appearance > Next outfit)',
                        'hair': 'hair only (Appearance > Next hair)'}[opts.export]
    wbones = [gltf_io.WBone(b.name, b.parent, np.asarray(b.position, np.float64), np.asarray(b.rotation, np.float64)) for b in ch.bones]
    out.parent.mkdir(parents=True, exist_ok=True)
    tmp = out.with_suffix('.tmp.glb')
    size = gltf_io.write_glb(tmp, wmeshes, wbones, wmats, extras={'quest_sandbox': {'converter': CONVERTER_VERSION, 'mode': opts.mode, 'rig_contract': wt.RIG_CONTRACT,
                                                                       'weights': body.weight_source}})
    if size > 100 * 1024 * 1024:
        tmp.unlink(); raise ConversionError(f'GLB is {size / 1e6:.0f} MB, above the APK 100 MB limit. Use Quest-optimized mode or smaller textures.')

    # ---- validate
    log(0.85, 'Validating output')
    sys.path.insert(0, str(HERE)); from glbcheck import check
    summary = check(tmp)
    os.replace(tmp, out)
    doc, decoded = gltf_io.unity_meshes(out)
    errs = []
    for wm in wmeshes:
        for name, pos, tri, uv, j, w, mat in decoded:
            if name == wm.name:
                if pos.shape != np.shape(wm.positions):
                    report['warnings'].append(f'{wm.name}: vertex count changed in the GLB ({len(wm.positions)} -> {len(pos)}).')
                    errs.append(float('inf'))
                else:
                    errs.append(float(np.abs(pos - wm.positions).max()))
                break
    weight_ok = all((w is None) or np.allclose(np.asarray(w, np.float64).sum(1), 1, atol=1e-3) for _, _, _, _, _, w, _ in decoded)
    secondary = sum(1 for b in ch.bones if any(k in norm(b.name) for k in SECONDARY_KEYWORDS))
    validation = {'glb': summary, 'max_position_roundtrip_error_m': max(errs) if errs else None, 'weights_normalized': bool(weight_ok),
                  'triangles_within_quest_budget': summary['triangles'] <= QUEST_TRIANGLE_BUDGET, 'secondary_motion_bones': secondary}
    if summary['triangles'] > QUEST_TRIANGLE_BUDGET:
        report['warnings'].append(f'{summary["triangles"]} triangles exceed the APK budget {QUEST_TRIANGLE_BUDGET}: physics and secondary motion stay off on Quest.')
    if opts.previews:
        log(0.92, 'Rendering previews')
        src_parts = [(v, tri, None, None) for v, tri in source_snapshot]
        lo = np.min([p[0].min(0) for p in src_parts], axis=0); hi = np.max([p[0].max(0) for p in src_parts], axis=0)
        images = {}
        for mi, wm_ in enumerate(wmats):
            if wm_.base_image:
                try:
                    images[mi] = tx.open_image(wm_.base_image[0])
                except Exception:
                    pass
        out_parts = [(pos, tri, uv, images.get(mat)) for _, pos, tri, uv, _, _, mat in decoded]
        src_img, src_mask = preview.render(src_parts, bounds=(lo, hi))
        out_img, out_mask = preview.render(out_parts, bounds=(lo, hi))
        _, src_side = preview.render(src_parts, view='side', bounds=(lo, hi))
        _, out_side = preview.render(out_parts, view='side', bounds=(lo, hi))
        preview.side_by_side(src_img, out_img).save(out.with_suffix('.preview.png'))
        out_img.save(out.with_suffix('.thumb.png'))   # picture for the Quest app's model/outfit gallery
        report['thumbnail'] = str(out.with_suffix('.thumb.png'))
        validation['silhouette_iou_front'] = round(preview.iou(src_mask, out_mask), 4)
        validation['silhouette_iou_side'] = round(preview.iou(src_side, out_side), 4)
        report['preview'] = str(out.with_suffix('.preview.png'))
    report['validation'] = validation
    report['output_meshes'] = [{'name': m.name, 'kind': m.kind, 'vertices': int(len(m.vertices)), 'weights': m.weight_source,
                                'morph_targets': len(m.morph_targets) if m is body else 0} for m in ch.meshes]
    report['apk_compatibility'] = {
        'importer': 'glTFast runtime import of self-contained GLB (no external URIs)',
        'physics_ragdoll_pose_ik': 'supported' if report['skeleton']['apk_physics_compatible'] else 'static only (core bones missing)',
        'gaze': 'head + eyes' if extra['LeftEye'] is not None else ('head only' if core['Head'] is not None else 'unsupported'),
        'expressions': f'{len(targets)} blend shapes (Main menu > Next morph / Morph +25%)',
        'hair_clothing_secondary_motion': f'{secondary} spring-bone(s)' if secondary else 'none (no hair/cloth bones)',
        'hand_interaction': 'via fitted capsules in physics modes',
        'passthrough': 'independent of the model'}
    report['status'] = 'ok'
    report['log'] = log.steps
    log(1.0, 'Done')
    _write_report(out, report)
    return report


def _write_report(out, report):
    out = pathlib.Path(out)
    out.parent.mkdir(parents=True, exist_ok=True)
    pathlib.Path(str(out) + '.report.json').write_text(json.dumps(report, indent=2, default=str))
    from .report import markdown
    pathlib.Path(str(out) + '.report.md').write_text(markdown(report))


def inspect_dependencies(path, vam_root=None):
    """Quick, read-only dependency check for the GUI: what a preset references and whether each
    reference resolves locally. Returns {'kind', 'rows': [(type, reference, status, detail)], 'summary'}."""
    path = pathlib.Path(path)
    low = path.name.lower()
    if low.endswith('.qsx.json'):
        ch = qsx.load(path)
        rows = [('mesh', f'{m.name} ({m.kind})', 'included', f'{len(m.vertices)} vertices') for m in ch.meshes]
        rows += [('material', m.name, 'included', ', '.join(m.textures) or 'no textures') for m in ch.materials]
        return {'kind': 'QuestExport character', 'rows': rows, 'summary': f'{len(ch.meshes)} meshes, {len(ch.bones)} bones, {len(ch.materials)} materials'}
    opts = Options(vam_root=vam_root, base_qsx=None)
    d = DirectInput(path, opts, Log(None), {})
    app = d.load_preset()
    rows = []
    for m in app.morphs:
        if abs(m.value) < 1e-6:
            continue
        if m.is_custom:
            try:
                d.fs.resolve(m.uid, d.pkg, d.preset_dir, read=False); rows.append(('morph', m.name, 'resolved', m.uid))
            except ResolveError as e:
                rows.append(('morph', m.name, 'missing', str(e)))
        else:
            rows.append(('morph', m.name, 'built-in', 'needs plugin export or a loose .vmi in the VaM folder'))
    for region, kinds in app.textures.items():
        for kind, url in kinds.items():
            try:
                d.fs.resolve(url, d.pkg, d.preset_dir, read=False); rows.append(('texture', f'{region} {kind}', 'resolved', url))
            except ResolveError as e:
                rows.append(('texture', f'{region} {kind}', 'missing', str(e)))
    for item in app.clothing + app.hair:
        kind = 'clothing' if item in app.clothing else 'hair'
        try:
            if item.is_custom:
                d.fs.resolve(item.id, d.pkg, d.preset_dir, read=False)
            rows.append((kind, item.id, 'found' if item.is_custom else 'built-in', 'geometry needs QuestExport plugin export'))
        except ResolveError as e:
            rows.append((kind, item.id, 'missing', str(e)))
    for p in app.plugins:
        rows.append(('plugin', p, 'not run', 'scripts are never executed'))
    s = app.summary()
    return {'kind': 'VaM appearance preset', 'rows': rows,
            'summary': f"{s['morphs_nonzero']} active morphs ({s['custom_morphs']} custom), {len(s['clothing'])} clothing, {len(s['hair'])} hair, {s['texture_slots']} texture slots"}


def auto_convert(var_path, output_glb, opts, hub_consent=False, download_dependencies=True, hub_client=None, launcher=None, proxy=None):
    """One click: .var -> (download missing dependencies from the VaM Hub) -> automatic export in the
    user's VaM (background) -> Quest GLB. Returns the conversion report with 'auto' details merged in."""
    from . import hub as hubmod, auto
    log = Log(opts.progress)
    var_path = pathlib.Path(var_path)
    details = {'package': var_path.name}
    try:
        if not opts.vam_root:
            raise ConversionError('Select your VaM folder (the one with VaM.exe and AddonPackages).')
        fs = VaMFileSystem(opts.vam_root)
        if download_dependencies:
            log(0.02, 'Checking dependencies')
            client = hub_client or hubmod.HubClient(consent=hub_consent, proxy=proxy)
            if getattr(client, 'proxy', None):
                details['proxy'] = hubmod.redact(client.proxy)
            dep = hubmod.ensure_dependencies(var_path, fs, client, progress=lambda m, f: log(0.05, m))
            details['dependencies'] = dep
            if dep['missing'] and not hub_consent:
                details['dependency_note'] = 'Hub downloads need your one-time confirmation of the VaM Hub 18+ notice.'
        # Quest mode never needs more than 2048 px (it downsizes further); capture less to keep VaM's memory low.
        cap = 4096 if opts.mode == 'high' else 2048
        qsx_path, info = auto.export_with_vam(var_path, opts.vam_root, max_texture=cap, progress=lambda f, m: log(f, m), launcher=launcher)
        details['vam_export'] = info
        fwd = opts.progress
        opts.progress = (lambda f, m: fwd(0.55 + f * 0.45, m)) if fwd else None
        report = convert(qsx_path, output_glb, opts)
        opts.progress = fwd
    except (ConversionError, auto.AutoExportError, hubmod.HubError, OSError) as e:
        report = {'status': 'failed', 'error': str(e), 'input': str(var_path), 'output': str(output_glb), 'mode': opts.mode,
                  'converter': CONVERTER_VERSION, 'warnings': [], 'unsupported': []}
    report['auto'] = details
    missing = (details.get('dependencies') or {}).get('missing') or []
    if missing:
        report.setdefault('warnings', []).append(f'{len(missing)} dependency package(s) could not be installed automatically: ' +
                                                 ', '.join(m['package'] if isinstance(m, dict) else m for m in missing) + '. Items from them may be missing in the export.')
    _write_report(output_glb, report)
    return report


def _slot(slot, backend=None, model=None, local_url=None, kind='text'):
    """Legacy single-backend arguments -> slot dict; defaults from ai_creator.DEFAULT_SLOTS."""
    from . import ai_creator as ai
    if slot:
        return dict(slot)
    if backend:
        return {'type': 'claude' if backend == 'claude' else 'local', 'url': local_url or ai.DEFAULT_LOCAL_URL,
                'model': model or (ai.DEFAULT_CLAUDE_MODEL if backend == 'claude' else ai.DEFAULT_SLOTS[kind]['model'])}
    return dict(ai.DEFAULT_SLOTS[kind])


def ai_create(description, output_glb, opts, backend=None, api_key=None, model=None, local_url=None, planner=None, launcher=None,
              image=None, text_ai=None, vision_ai=None, fictional=False, fit_face=True, fit_body=True, effort='normal', judge=None):
    """Describe a character (and/or attach a picture) -> AI picks parts installed in the user's VaM -> VaM appearance
    preset (Custom/Atom/Person/Appearance/QuestSandboxAI/) -> background VaM export -> optional face/body fitting to
    the picture (fictional characters only, confirmed by the user AND classified by the AI) -> Quest GLB.
    text_ai / vision_ai: AI slots {type: local|claude, url, model}; the vision slot is used when a picture is attached.
    planner / judge: test overrides."""
    from . import ai_creator as ai, auto
    log = Log(opts.progress)
    text_slot = _slot(text_ai, backend, model, local_url, 'text'); vision_slot = _slot(vision_ai, backend, model, local_url, 'vision')
    slot = vision_slot if image else text_slot
    details = {'description': description, 'backend': slot.get('type'), 'ai_slot': {k: slot.get(k) for k in ('type', 'url', 'model')}}
    try:
        if not opts.vam_root:
            raise ConversionError('Select your VaM folder (the one with VaM.exe and AddonPackages).')
        if not description.strip() and not image:
            raise ConversionError('Describe the character or choose a reference picture.')
        pic = ai.load_reference_image(image) if image else None
        if image:
            details['reference_image'] = str(image)
        log(0.02, 'Scanning your VaM folder for looks, skins, hair, clothing and morphs')
        cat = ai.scan(opts.vam_root, progress=lambda m: log(0.05, m))
        details['catalog'] = cat.summary()
        if not (cat.looks or cat.morphs or cat.clothing or cat.hair):
            raise ConversionError('No looks, clothing, hair or morphs found in the VaM folder (AddonPackages or Custom).')
        log(0.08, f"Asking the {'vision' if image else 'text'} AI ({slot.get('model')}) to design the character")
        if planner:
            raw = planner(description, cat) if not pic else planner(description, cat, pic)
        else:
            raw = ai.plan_with_slot(slot, description, cat, api_key=api_key, image=pic, progress=lambda m: log(0.1, m))
        plan = ai.clean_plan(raw, cat)
        details['plan'] = plan
        log(0.15, f"AI plan: {plan['name']} - {len(plan['clothing'])} clothing, {len(plan['hair'])} hair, {len(plan['morphs'])} morphs. {plan['notes']}")
        rel = ai.build_preset(plan, cat, opts.vam_root)
        details['preset'] = rel
        log(0.2, f'Wrote VaM preset {rel} (you can open and adjust it in VaM)')
        cap = 4096 if opts.mode == 'high' else 2048
        qsx_path, info = auto.export_preset_file(rel, opts.vam_root, max_texture=cap, progress=lambda f, m: log(0.2 + f * .4, m), launcher=launcher)
        details['vam_export'] = info
        if image and (fit_face or fit_body):
            if not fictional:
                details['fitting'] = 'skipped: tick "This is a fictional character" to fit the face and body to the picture'
            elif plan['picture_kind'] != 'fictional':
                details['fitting'] = f"skipped: the AI judged the picture to be a {plan['picture_kind']} (real-person photos are style-only)"
            else:
                ask = judge or (lambda system, text, images, schema: ai.chat_json(vision_slot, system, text, images, schema, api_key=api_key))
                fitted = _fit_to_picture(qsx_path, rel, plan, cat, image, opts, fit_face, fit_body, effort, ask, output_glb, log)
                details['fitting'] = fitted['report']
                if fitted.get('reexport'):
                    log(0.62, 'Body changed: exporting the fitted character with VaM again (clothing follows the new shape)')
                    qsx_path, info2 = auto.export_preset_file(rel, opts.vam_root, max_texture=cap, progress=lambda f, m: log(0.62 + f * .1, m), launcher=launcher)
                    details['vam_export_fitted'] = info2
                elif fitted.get('qsx'):
                    qsx_path = fitted['qsx']
        fwd = opts.progress
        opts.progress = (lambda f, m: fwd(0.75 + f * 0.25, m)) if fwd else None
        report = convert(qsx_path, output_glb, opts)
        opts.progress = fwd
    except (ConversionError, ai.CreatorError, auto.AutoExportError, OSError) as e:
        report = {'status': 'failed', 'error': str(e), 'input': description, 'output': str(output_glb), 'mode': opts.mode,
                  'converter': CONVERTER_VERSION, 'warnings': [], 'unsupported': []}
    report['ai'] = details
    dropped = (details.get('plan') or {}).get('dropped') or []
    if dropped:
        report.setdefault('warnings', []).append(f'{len(dropped)} item(s) suggested by the AI are not installed and were skipped.')
    _write_report(output_glb, report)
    return report


def _fit_to_picture(qsx_path, preset_rel, plan, cat, image, opts, fit_face, fit_body, effort, ask, output_glb, log):
    """Face/body fitting on the exported character. Face-only changes are applied to the export directly
    (no second VaM run); body changes are written to the preset and re-exported so clothing follows."""
    from . import fitting, qsx as qsxmod
    from .vamfs import VaMFileSystem
    from PIL import Image
    say = lambda m: log(0.6, m)
    rep = {}
    ch = qsxmod.load(qsx_path); body = ch.body
    R, q, t, _ = facing_transform(ch.bones, body.vertices)
    V0 = body.vertices @ R.T + t
    pos = lambda aliases: (lambda i: None if i is None else np.asarray(ch.bones[i].position) @ R.T + t)(find_bone(ch.bones, aliases))
    head = pos(CORE_ALIASES['Head'])
    preset_file = pathlib.Path(opts.vam_root) / preset_rel
    preset = json.loads(preset_file.read_text())
    geo = next(x for x in preset['storables'] if x.get('id') == 'geometry')
    current = {str(m.get('uid') or m.get('name')).lower(): _num_value(m.get('value')) for m in geo.get('morphs', [])}
    fs = VaMFileSystem(opts.vam_root)
    ref = Image.open(image); ref.load(); ref = ref.convert('RGB')
    with_values = lambda kind: [dict(e, value=current.get(e['id'].lower(), 0.0)) for e in fitting.candidate_morphs(cat.morphs, kind)]
    changed = {}; names = {}; V_face = None; face_view = None; reexport = False
    if fit_face and head is not None:
        try:
            basis = fitting.morph_basis(body, with_values('face'), fs, R)
            say(f'Face fitting with {len(basis)} installed face morphs')
            res = fitting.fit_face_landmarks(body, V0, basis, ch.materials, head, ref, effort=effort, progress=say)
            if res is None:
                say('No realistic face found in the picture: asking the vision AI to compare (stylised / anime face)')
                res = fitting.fit_face_judge(body, V0, basis, ch.materials, head, ref, ask, effort=effort, progress=say)
            changed.update(res['values']); names.update(res['names'])
            V_face = res['V']; face_view = (res['bounds'], res['keep'])
            rep['face'] = {k: v for k, v in res.items() if k not in ('V', 'bounds', 'keep', 'names', 'values')}
            rep['face']['morphs_changed'] = len(res['values'])
            if res.get('turned_face'):
                rep['face']['note'] = 'The face in the picture is turned; a straight-on picture fits better.'
        except fitting.FitError as e:
            rep['face'] = f'not fitted: {e}'
    if fit_body:
        try:
            joints = _body_joints(ch, R, t, pos)
            basis = fitting.morph_basis(body, with_values('body'), fs, R)
            res = fitting.fit_body(V_face if V_face is not None else V0, basis, joints, ref, effort=effort, progress=say)
            if res is None:
                rep['body'] = 'not fitted: the picture does not show the full body (head to feet)'
            else:
                changed.update(res['values']); names.update(res['names'])
                rep['body'] = {k: v for k, v in res.items() if k not in ('V', 'names', 'values')}
                rep['body']['morphs_changed'] = len(res['values'])
                reexport = bool(res['values'])
        except fitting.FitError as e:
            rep['body'] = f'not fitted: {e}'
    if not changed:
        return {'report': rep}
    # Write fitted values into the preset (it stays the master copy, editable in VaM).
    by_uid = {str(m.get('uid') or m.get('name')).lower(): m for m in geo.get('morphs', [])}
    for mid, v in changed.items():
        m = by_uid.get(mid.lower())
        if m is None:
            m = {'uid': mid, 'name': names.get(mid, mid)}; geo.setdefault('morphs', []).append(m)
        m['value'] = f'{v:g}'
    preset_file.write_text(json.dumps(preset, indent=1))
    rep['morphs'] = {names.get(k, k): round(v, 3) for k, v in changed.items()}
    if V_face is not None and face_view:
        fitting.comparison(ref, body, ch.materials, V0, V_face, *face_view).save(pathlib.Path(output_glb).with_suffix('.fit.png'))
        rep['comparison'] = str(pathlib.Path(output_glb).with_suffix('.fit.png'))
    if reexport:
        return {'report': rep, 'reexport': True}
    body.vertices = ((V_face - t) @ R).astype(np.float32)         # back to the export's world space
    out = pathlib.Path(qsx_path).with_name(pathlib.Path(qsx_path).name.replace('.qsx.json', '.fitted.qsx.json'))
    out.write_bytes(qsxmod.dump(ch))
    return {'report': rep, 'qsx': out}


def _num_value(v):
    try:
        return float(v)
    except (TypeError, ValueError):
        return 0.0


def _body_joints(ch, R, t, pos):
    sh = [pos(CORE_ALIASES[k]) for k in ('LeftUpperArm', 'RightUpperArm')]
    hp = [pos(CORE_ALIASES[k]) for k in ('LeftThigh', 'RightThigh')]
    kn = [pos(CORE_ALIASES[k]) for k in ('LeftShin', 'RightShin')]
    if any(p is None for p in sh + hp + kn):
        from .fitting import FitError
        raise FitError('Skeleton joints for shoulders, hips and knees not found.')
    shin = find_bone(ch.bones, CORE_ALIASES['LeftShin'])
    kids = [np.asarray(b.position) @ R.T + t for b in ch.bones if b.parent == shin]
    ankle = min((k[1] for k in kids), default=0.08)
    return {'shoulder': float(np.mean([p[1] for p in sh])), 'hip': float(np.mean([p[1] for p in hp])),
            'knee': float(np.mean([p[1] for p in kn])), 'ankle': float(ankle), 'cx': float(np.mean([p[0] for p in hp]))}
