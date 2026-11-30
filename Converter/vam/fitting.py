"""Fit morph values to a reference picture of a FICTIONAL character (face and body).

Works on a QuestExport character (already morphed by VaM): morph deltas from the installed .vmi/.vmb
files are mapped onto the exported render mesh, so every candidate shape can be evaluated offline.

Face, realistic / CGI style: MediaPipe face landmarks (478 points) on the picture and on an offline
  render of the face; each landmark is tied to the mesh vertex under it, so landmark positions are a
  linear function of the morph weights. Bounded ridge least squares + similarity alignment
  (scale/rotation/position of the picture are ignored) fits the face morphs in a few iterations.
Body: MediaPipe pose + segmentation mask give silhouette widths (chest, waist, hips, thighs) relative to
  height; matching slices of the body mesh are fitted with Gauss-Newton on the body morphs.
Face, anime / stylised (no face found by MediaPipe): a vision AI judges the picture against the
  current render for a number of rounds and proposes morph changes; the best-scored result is kept.

Everything is bounded by each morph's own range and a pull towards the starting values (keeps faces
plausible). The face and identity of real people are never fitted: the caller only runs this for
pictures the user confirmed as fictional and the AI classified as fictional.
"""
import base64, io, json, os, pathlib, sys, urllib.request
import numpy as np
from PIL import Image, ImageDraw

from . import preview
from .morphs import load_morph

MODEL_FILES = {'face': ('face_landmarker.task', 'face_landmarker/face_landmarker/float16/1/face_landmarker.task'),
               'pose': ('pose_landmarker_full.task', 'pose_landmarker/pose_landmarker_full/float16/1/pose_landmarker_full.task')}
MODEL_BASE = 'https://storage.googleapis.com/mediapipe-models/'
FACE_GROUPS = ('head', 'face', 'eye', 'nose', 'mouth', 'lip', 'jaw', 'chin', 'cheek', 'brow', 'ear', 'forehead', 'temple')
BODY_GROUPS = ('body', 'torso', 'chest', 'breast', 'waist', 'hip', 'glute', 'leg', 'thigh', 'arm', 'shoulder', 'abdomen', 'belly', 'pelvis')
EXCLUDED = ('expression', 'pose', 'genital', 'gens', 'anus', 'vagina', 'penis', 'labia', 'nipple', 'areola', 'emotion', 'viseme', 'phoneme')
EFFORT = {'quick': {'face_morphs': 60, 'body_morphs': 20, 'iters': 4, 'judge_rounds': 6},
          'normal': {'face_morphs': 120, 'body_morphs': 35, 'iters': 6, 'judge_rounds': 12},
          'best': {'face_morphs': 200, 'body_morphs': 50, 'iters': 10, 'judge_rounds': 24}}


class FitError(Exception):
    pass


# ------------------------------------------------------------------ MediaPipe
def model_path(kind, progress=None):
    """Bundled model next to the converter, else a per-user cache (downloaded once from Google)."""
    name, rel = MODEL_FILES[kind]
    here = pathlib.Path(getattr(sys, '_MEIPASS', pathlib.Path(__file__).resolve().parents[1]))
    for d in (here / 'models', pathlib.Path(os.environ.get('APPDATA', pathlib.Path.home())) / 'QuestSandbox' / 'models'):
        if (d / name).is_file():
            return d / name
    cache = pathlib.Path(os.environ.get('APPDATA', pathlib.Path.home())) / 'QuestSandbox' / 'models'
    cache.mkdir(parents=True, exist_ok=True)
    if progress:
        progress(f'Downloading MediaPipe {kind} model (one time)')
    try:
        with urllib.request.urlopen(MODEL_BASE + rel, timeout=120) as r:
            (cache / name).write_bytes(r.read())
    except Exception as e:
        raise FitError(f'MediaPipe {kind} model missing and could not be downloaded ({e}).')
    return cache / name


_detectors = {}


def _detector(kind, progress=None):
    if kind in _detectors:
        return _detectors[kind]
    try:
        import mediapipe as mp
        from mediapipe.tasks.python import vision
        from mediapipe.tasks.python.core.base_options import BaseOptions
    except Exception as e:
        raise FitError(f'MediaPipe is not available ({e}).')
    base = BaseOptions(model_asset_path=str(model_path(kind, progress)))
    try:
        if kind == 'face':
            det = vision.FaceLandmarker.create_from_options(vision.FaceLandmarkerOptions(base_options=base, num_faces=1))
        else:
            det = vision.PoseLandmarker.create_from_options(vision.PoseLandmarkerOptions(base_options=base, num_poses=1, output_segmentation_masks=True))
    except Exception as e:   # native library / model problems: report, never crash the converter
        raise FitError(f'MediaPipe {kind} detector could not start ({e}).')
    _detectors[kind] = (mp, det)
    return _detectors[kind]


def detect_face(img, progress=None):
    """-> (468, 2) landmark pixels (irises excluded) or None."""
    mp, det = _detector('face', progress)
    a = np.ascontiguousarray(np.asarray(img.convert('RGB')))
    res = det.detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=a))
    if not res.face_landmarks:
        return None
    h, w = a.shape[:2]
    return np.array([(p.x * w, p.y * h) for p in res.face_landmarks[0][:468]], np.float64)


def detect_pose(img, progress=None):
    """-> (landmarks (33, 3) pixels + visibility, mask bool (H, W)) or None."""
    mp, det = _detector('pose', progress)
    a = np.ascontiguousarray(np.asarray(img.convert('RGB')))
    res = det.detect(mp.Image(image_format=mp.ImageFormat.SRGB, data=a))
    if not res.pose_landmarks:
        return None
    h, w = a.shape[:2]
    lm = np.array([(p.x * w, p.y * h, getattr(p, 'visibility', 1.0) or 0.0) for p in res.pose_landmarks[0]], np.float64)
    mask = res.segmentation_masks[0].numpy_view() > .5 if res.segmentation_masks else None
    if mask is not None and mask.ndim == 3:
        mask = mask[..., 0]
    return lm, mask


# ------------------------------------------------------------------ morph basis
def candidate_morphs(catalog_morphs, kind):
    groups = FACE_GROUPS if kind == 'face' else BODY_GROUPS
    out = []
    for m in catalog_morphs:
        g = f"{m.get('group', '')} {m.get('name', '')}".lower()
        if any(x in g for x in EXCLUDED):
            continue
        if any(x in g for x in groups):
            out.append(m)
    return out


def morph_basis(body, entries, fs, transform):
    """Per-unit-weight deltas on the exported render mesh, in the fitting (normalized) space.
    transform: rotation matrix applied to world directions. Returns [(entry, D (N,3))]."""
    from .pipeline import map_render_to_base
    if body.base_neutral is None or body.uv_neutral is None or body.to_world is None:
        raise FitError('The export has no neutral base mesh (needed to map morphs).')
    mapping, coverage = map_render_to_base(body.uv_neutral, body.base_neutral)
    if coverage < .9:
        raise FitError(f'Morph mapping covers only {coverage:.0%} of the mesh.')
    M = body.to_world[:3, :3]
    out = []
    for e in entries:
        try:
            vmi = fs.resolve(e['id']).data
            vmb = fs.resolve(e['id'][:-4] + '.vmb').data
            mo = load_morph(vmi, vmb)
        except Exception:
            continue
        if not len(mo.indices) or mo.indices.max() >= len(body.base_neutral):
            continue
        full = np.zeros((len(body.base_neutral), 3)); full[mo.indices] = mo.deltas
        D = (full[mapping] @ M.T) @ transform.T
        if np.abs(D).max() < 1e-6:
            continue
        out.append((e, D))
    return out


# ------------------------------------------------------------------ camera / rendering
class Camera:
    """The orthographic front camera of preview.render, reproduced so vertices map to pixels exactly."""
    def __init__(self, lo, hi, size):
        self.lo, self.hi, self.W, self.H = np.asarray(lo, float), np.asarray(hi, float), size[0], size[1]
        W, H = size
        self.span = max(hi[1] - lo[1], (hi[0] - lo[0]) * H / W, (hi[2] - lo[2]) * H / W, 1e-6) * 1.05
        self.c = (self.lo + self.hi) / 2

    def project(self, V):
        V = np.asarray(V, float)
        return np.c_[(V[:, 0] - self.c[0]) / self.span * self.H + self.W / 2, self.H / 2 - (V[:, 1] - self.c[1]) / self.span * self.H]

    def project_dir(self, D):
        return np.c_[D[:, 0] / self.span * self.H, -D[:, 1] / self.span * self.H]


def render_parts(body, V, mats, keep_tri=None):
    parts = []
    for mi, tri in body.submeshes:
        t = tri if keep_tri is None else tri[keep_tri(tri)]
        if not len(t):
            continue
        tex = None
        if 0 <= mi < len(mats) and 'diffuse' in mats[mi].textures:
            try:
                tex = Image.open(io.BytesIO(mats[mi].textures['diffuse'])); tex.load()
            except Exception:
                tex = None
        parts.append((V, t, body.uv, tex))
    return parts


# ------------------------------------------------------------------ math helpers
def similarity_align(src, dst):
    """Least-squares s, R, t with s*R*src + t ~= dst (2D Umeyama). Returns transformed src."""
    ms, md = src.mean(0), dst.mean(0)
    a, b = src - ms, dst - md
    U, S, Vt = np.linalg.svd(b.T @ a)
    d = np.sign(np.linalg.det(U @ Vt))
    R = U @ np.diag([1, d]) @ Vt
    s = (S * [1, d]).sum() / max((a ** 2).sum(), 1e-12)
    return (s * (R @ a.T)).T + md


def bounded_ridge(A, r, w, w0, lo, hi, lam):
    """min |A dw - r|^2 + lam |w + dw - w0|^2  subject to  lo <= w + dw <= hi.
    Active set: variables that hit a bound are fixed there and the rest re-solved."""
    n = len(w)
    dw = np.zeros(n); free = np.ones(n, bool)
    for _ in range(n + 1):
        fixed = ~free
        rhs_r = r - A[:, fixed] @ dw[fixed]
        Af = A[:, free]
        if free.any():
            dw[free] = np.linalg.solve(Af.T @ Af + lam * np.eye(free.sum()), Af.T @ rhs_r - lam * (w - w0)[free])
        target = w + dw
        over = free & ((target < lo - 1e-12) | (target > hi + 1e-12))
        if not over.any():
            break
        dw[over] = np.clip(target[over], lo[over], hi[over]) - w[over]
        free &= ~over
    return np.clip(w + dw, lo, hi) - w


# ------------------------------------------------------------------ face (landmarks)
def face_region(V, head_pos, radius=.15):
    sel = (np.linalg.norm(V - head_pos, axis=1) < radius) & (V[:, 2] > head_pos[2] - .03)
    return sel


def fit_face_landmarks(body, V0, basis, mats, head_pos, ref_img, effort='normal', progress=None):
    say = progress or (lambda m: None)
    cfg = EFFORT[effort]
    ref = detect_face(ref_img, progress=say)
    if ref is None:
        return None                                  # no realistic face found: caller uses the vision judge
    sel = face_region(V0, head_pos)
    if sel.sum() < 200:
        raise FitError('Could not find the face on the exported body.')
    lo, hi = V0[sel].min(0) - .01, V0[sel].max(0) + .01
    cam = Camera(lo, hi, (512, 512))
    keep = lambda tri: sel[tri].all(1)
    img, _ = preview.render(render_parts(body, V0, mats, keep), size=(512, 512), bounds=(lo, hi))
    cur = detect_face(img)
    if cur is None:
        raise FitError('The face on the render was not recognised; this character cannot be fitted by landmarks.')
    # Tie each landmark to the front-most vertex under it.
    P = cam.project(V0); idx_sel = np.where(sel)[0]; Pz = V0[idx_sel, 2]
    # Each landmark moves like the front surface under it: inverse-distance blend of the front-most
    # vertices within a few pixels (W: (K, Nsel) sparse-ish weights on the face vertices).
    Wt = np.zeros((len(cur), len(idx_sel)))
    for k, p in enumerate(cur):
        d = np.linalg.norm(P[idx_sel] - p, axis=1)
        near = np.where(d < 4.0)[0]
        if not len(near):
            near = np.array([np.argmin(d)])
        front = near[Pz[near] > Pz[near].max() - .008]          # surface facing the camera, not the back of the head
        wts = 1.0 / (d[front] + .5); Wt[k, front] = wts / wts.sum()
    vert = idx_sel[np.argmax(Wt, 1)]                            # dominant vertex (for reporting / influence ranking)
    # Keep the morphs that actually move landmark vertices; strongest first.
    lmD = lambda D: Wt @ D[idx_sel]                              # landmark displacement per unit weight (K, 3)
    infl = [(np.abs(lmD(D)).sum(), e, D) for e, D in basis]
    infl = [x for x in sorted(infl, key=lambda x: -x[0]) if x[0] > 1e-4][:cfg['face_morphs']]
    if not infl:
        raise FitError('None of the installed face morphs moves the face landmarks.')
    entries = [e for _, e, _ in infl]
    J = np.stack([cam.project_dir(lmD(D)).ravel() for _, _, D in infl], 1)         # (2K, M)
    w0 = np.array([e.get('value', 0.0) for e in entries]); w = w0.copy()
    lo_b = np.array([min(e['min'], e['max']) for e in entries]); hi_b = np.array([max(e['min'], e['max']) for e in entries])
    base_pts = cur.ravel()      # landmarks as detected on the render; the bound vertices only supply how they move
    iod = (np.linalg.norm(cur[33] - cur[263]) if len(cur) > 263 else float(np.ptp(cur[:, 0]) * .4)) or 1.0   # inter-ocular distance
    def error(wv):
        pts = (base_pts + J @ (wv - w0)).reshape(-1, 2)
        return float(np.sqrt(((similarity_align(ref, pts) - pts) ** 2).sum(1).mean()) / iod)
    before = error(w)
    lam = .05 * (np.linalg.norm(J, axis=0) ** 2).mean()                              # gentle pull to the start values (plausibility)
    for it in range(cfg['iters']):
        pts = (base_pts + J @ (w - w0)).reshape(-1, 2)
        target = similarity_align(ref, pts)
        dw = bounded_ridge(J, (target - pts).ravel(), w, w0, lo_b, hi_b, lam)
        w = w + dw
        say(f'Face fitting {it + 1}/{cfg["iters"]}: landmark error {error(w):.3f} (start {before:.3f})')
        if np.abs(dw).max() < 1e-3:
            break
    after = error(w)
    if after >= before:
        w = w0; after = before
    V = V0 + sum((w[i] - w0[i]) * infl[i][2] for i in range(len(infl)))
    yaw = abs((ref[1, 0] - (ref[33, 0] + ref[263, 0]) / 2) / max(abs(ref[33, 0] - ref[263, 0]), 1)) if len(ref) > 263 else 0.0
    return {'method': 'landmarks', 'values': {e['id']: float(w[i]) for i, e in enumerate(entries) if abs(w[i] - w0[i]) > 1e-3},
            'names': {e['id']: e['name'] for e in entries}, 'error_before': round(before, 4), 'error_after': round(after, 4),
            'V': V, 'bounds': (lo, hi), 'keep': keep, 'turned_face': bool(yaw > .25)}


# ------------------------------------------------------------------ body (silhouette)
def _slice_width(V, y, center_x, band=.012, gap=.03):
    s = V[np.abs(V[:, 1] - y) < band]
    if len(s) < 3:
        return None
    xs = np.sort(s[:, 0])
    steps = np.diff(xs)
    pos_steps = steps[steps > 1e-6]
    gap = max(gap, 4 * float(np.median(pos_steps))) if len(pos_steps) else gap   # sparse meshes: keep the torso in one piece
    cuts = np.where(steps > gap)[0]
    segs = np.split(xs, cuts + 1)
    seg = min(segs, key=lambda q: 0 if q[0] <= center_x <= q[-1] else min(abs(q[0] - center_x), abs(q[-1] - center_x)))
    return float(seg[-1] - seg[0])


def _mask_width(mask, y, cx):
    row = mask[int(np.clip(round(y), 0, mask.shape[0] - 1))]
    cols = np.where(row)[0]
    if not len(cols):
        return None
    runs = np.split(cols, np.where(np.diff(cols) > 1)[0] + 1)
    run = min(runs, key=lambda q: 0 if q[0] <= cx <= q[-1] else min(abs(q[0] - cx), abs(q[-1] - cx)))
    return float(run[-1] - run[0] + 1)


LEVELS = (('chest', 'sh', .25), ('waist', 'sh', .62), ('hips', 'hip', .05), ('thighs', 'hip', .35))


def body_measures_ref(ref_img, progress=None):
    det = detect_pose(ref_img, progress)
    if det is None:
        return None
    lm, mask = det
    if mask is None or min(lm[27, 2], lm[28, 2]) < .5:
        return None                                  # feet not visible: no full-body proportions
    top = np.where(mask.any(1))[0]
    if not len(top):
        return None
    sh, hip, knee, ank = [lm[[a, b], 1].mean() for a, b in ((11, 12), (23, 24), (25, 26), (27, 28))]
    height = ank - top[0]
    cx = lm[[23, 24], 0].mean()
    out = {}
    for name, base, f in LEVELS:
        y = sh + f * (hip - sh) if base == 'sh' else hip + f * (knee - hip)
        wdt = _mask_width(mask, y, cx)
        if wdt:
            out[name] = wdt / height
    return out if len(out) == len(LEVELS) else None


def body_measures_model(V, joints):
    sh, hip, knee, top, cx = joints['shoulder'], joints['hip'], joints['knee'], V[:, 1].max(), joints['cx']
    height = top - joints['ankle']
    out = {}
    for name, base, f in LEVELS:
        y = sh + f * (hip - sh) if base == 'sh' else hip + f * (knee - hip)
        w = _slice_width(V, y, cx)
        if w:
            out[name] = w / height
    return out


def fit_body(V0, basis, joints, ref_img, effort='normal', progress=None):
    say = progress or (lambda m: None)
    cfg = EFFORT[effort]
    ref = body_measures_ref(ref_img, progress=say)
    if ref is None:
        return None
    names = [n for n, _, _ in LEVELS]
    f0 = body_measures_model(V0, joints)
    if len(f0) != len(names):
        raise FitError('Could not measure the exported body.')
    basis = basis[:cfg['body_morphs']]
    entries = [e for e, _ in basis]
    w0 = np.array([e.get('value', 0.0) for e in entries]); w = w0.copy()
    lo_b = np.array([min(e['min'], e['max']) for e in entries]); hi_b = np.array([max(e['min'], e['max']) for e in entries])
    target = np.array([ref[n] for n in names])
    def V_of(wv):
        return V0 + sum((wv[i] - w0[i]) * basis[i][1] for i in range(len(basis)))
    def f(wv):
        m = body_measures_model(V_of(wv), joints)
        return np.array([m.get(n, np.nan) for n in names])
    before = float(np.sqrt(np.nanmean((f(w) - target) ** 2)))
    for it in range(cfg['iters']):
        fw = f(w)
        J = np.zeros((len(names), len(w)))
        for i in range(len(w)):
            h = .1 * max(hi_b[i] - lo_b[i], .1)
            wp = w.copy(); wp[i] = np.clip(wp[i] + h, lo_b[i], hi_b[i])
            if wp[i] == w[i]:
                wp[i] = np.clip(w[i] - h, lo_b[i], hi_b[i])
            if wp[i] != w[i]:
                J[:, i] = (f(wp) - fw) / (wp[i] - w[i])
        J = np.nan_to_num(J); r = np.nan_to_num(target - fw)
        lam = .05 * max((J ** 2).sum(0).mean(), 1e-6)
        dw = bounded_ridge(J, r, w, w0, lo_b, hi_b, lam)
        w = w + dw
        say(f'Body fitting {it + 1}/{cfg["iters"]}: proportion error {float(np.sqrt(np.nanmean((f(w) - target) ** 2))):.4f} (start {before:.4f})')
        if np.abs(dw).max() < 1e-3:
            break
    after = float(np.sqrt(np.nanmean((f(w) - target) ** 2)))
    if not after < before:
        w = w0; after = before
    return {'method': 'silhouette', 'values': {e['id']: float(w[i]) for i, e in enumerate(entries) if abs(w[i] - w0[i]) > 1e-3},
            'names': {e['id']: e['name'] for e in entries}, 'error_before': round(before, 4), 'error_after': round(after, 4),
            'target': {n: round(float(t), 4) for n, t in zip(names, target)}, 'V': V_of(w)}


# ------------------------------------------------------------------ face (vision-AI judge, stylised faces)
JUDGE_SCHEMA = {'type': 'object', 'properties': {
    'score': {'type': 'number', 'description': '0-10: how close the 3D face (image 2) is to the reference (image 1)'},
    'changes': {'type': 'array', 'items': {'type': 'object', 'properties': {'index': {'type': 'integer'}, 'value': {'type': 'number'}},
                                            'required': ['index', 'value'], 'additionalProperties': False}}},
    'required': ['score', 'changes'], 'additionalProperties': False}


def _b64(img):
    buf = io.BytesIO(); img.convert('RGB').save(buf, 'JPEG', quality=88)
    return base64.b64encode(buf.getvalue()).decode('ascii'), 'image/jpeg'


def fit_face_judge(body, V0, basis, mats, head_pos, ref_img, ask, effort='normal', progress=None):
    """ask(system, text, images, schema) -> dict (vision slot). Keeps the best-scored morph set."""
    say = progress or (lambda m: None)
    cfg = EFFORT[effort]
    sel = face_region(V0, head_pos)
    lo, hi = V0[sel].min(0) - .01, V0[sel].max(0) + .01
    keep = lambda tri: sel[tri].all(1)
    infl = sorted(((np.abs(D[sel]).sum(), e, D) for e, D in basis), key=lambda x: -x[0])[:40]
    if not infl:
        raise FitError('No installed face morphs to adjust.')
    entries = [e for _, e, _ in infl]
    w0 = np.array([e.get('value', 0.0) for e in entries]); w = w0.copy()
    lo_b = np.array([min(e['min'], e['max']) for e in entries]); hi_b = np.array([max(e['min'], e['max']) for e in entries])
    ref_small = ref_img.copy(); ref_small.thumbnail((768, 768))
    system = ('You compare a reference picture of a fictional character (image 1) with a 3D head (image 2) and adjust face morph '
              'sliders to make the 3D face closer in shape (face outline, eyes, nose, lips, jaw, cheeks, brows). Ignore hair, '
              'makeup, colours and lighting. Change at most 8 sliders per round, staying inside each range. Return JSON.')
    best = (-1.0, w.copy()); first_score = None
    for rnd in range(cfg['judge_rounds']):
        V = V0 + sum((w[i] - w0[i]) * infl[i][2] for i in range(len(infl)))
        img, _ = preview.render(render_parts(body, V, mats, keep), size=(512, 512), bounds=(lo, hi))
        sliders = '\n'.join(f"{i}: {e['name']} = {w[i]:.2f} (range {lo_b[i]:g}..{hi_b[i]:g})" for i, e in enumerate(entries))
        try:
            ans = ask(system, 'Sliders (index: name = value):\n' + sliders, [_b64(ref_small), _b64(img)], JUDGE_SCHEMA)
        except Exception as e:
            say(f'Vision AI round {rnd + 1} failed: {e}'); break
        score = float(ans.get('score', 0) or 0)
        first_score = score if first_score is None else first_score
        if score > best[0]:
            best = (score, w.copy())
        say(f'Vision AI round {rnd + 1}/{cfg["judge_rounds"]}: similarity {score:.1f}/10 (best {best[0]:.1f})')
        if score >= 9.5:
            break
        for ch in (ans.get('changes') or [])[:8]:
            i = ch.get('index')
            if isinstance(i, int) and 0 <= i < len(w):
                w[i] = float(np.clip(ch.get('value', w[i]), lo_b[i], hi_b[i]))
    w = best[1]
    V = V0 + sum((w[i] - w0[i]) * infl[i][2] for i in range(len(infl)))
    return {'method': 'vision AI judge', 'values': {e['id']: float(w[i]) for i, e in enumerate(entries) if abs(w[i] - w0[i]) > 1e-3},
            'names': {e['id']: e['name'] for e in entries}, 'score_first': first_score, 'score_best': best[0],
            'V': V, 'bounds': (lo, hi), 'keep': keep}


def comparison(ref_img, body, mats, V_before, V_after, bounds, keep):
    """Reference | before | after, face crops side by side."""
    tiles = [ref_img.convert('RGB').copy()]
    for V in (V_before, V_after):
        tiles.append(preview.render(render_parts(body, V, mats, keep), size=(384, 384), bounds=bounds)[0])
    tiles[0].thumbnail((384, 384))
    out = Image.new('RGB', (384 * 3 + 20, 410), (24, 24, 28)); d = ImageDraw.Draw(out)
    for i, (t, label) in enumerate(zip(tiles, ('Reference', 'Before fitting', 'After fitting'))):
        out.paste(t, (i * 394 + (384 - t.width) // 2, 24 + (384 - t.height) // 2)); d.text((i * 394 + 6, 4), label, fill=(230, 230, 230))
    return out
