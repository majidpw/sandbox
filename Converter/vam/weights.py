"""Skin-weight generation and transfer, clothing fit correction and automatic hair bones.

- envelope_weights: distance-to-bone-segment weights (fallback when Blender is unavailable).
- transfer_weights: copies body weights to clothing/hair/lash vertices from the nearest body
  vertices (inverse-distance blend of k neighbours), so clothing deforms with the body.
- push_out: moves clothing vertices that sit inside the body surface back outside it.
- add_hair_bones: optional spring-bone chains for mesh hair so the APK's SecondaryMotion can
  animate it (bone names contain "hair").
All operations are deterministic, local and numpy-only.
"""
import numpy as np

MAX_INFLUENCES = 4


class Grid:
    """Uniform spatial hash for k-nearest queries on up to a few hundred thousand points."""

    def __init__(self, points, cell=None):
        self.p = np.asarray(points, np.float64)
        span = np.ptp(self.p, axis=0).max() if len(self.p) else 1.0
        self.cell = cell or max(span / max(8.0, round(len(self.p) ** (1 / 3))), 1e-4)
        self.lo = self.p.min(axis=0) if len(self.p) else np.zeros(3)
        keys = np.floor((self.p - self.lo) / self.cell).astype(np.int64)
        self.buckets = {}
        for i, k in enumerate(map(tuple, keys)):
            self.buckets.setdefault(k, []).append(i)

    def knn(self, q, k=4):
        q = np.asarray(q, np.float64)
        out_i = np.zeros((len(q), k), np.int64); out_d = np.full((len(q), k), np.inf)
        keys = np.floor((q - self.lo) / self.cell).astype(np.int64)
        for n, (pt, key) in enumerate(zip(q, keys)):
            r = 1
            while True:
                cand = []
                for dx in range(-r, r + 1):
                    for dy in range(-r, r + 1):
                        for dz in range(-r, r + 1):
                            cand.extend(self.buckets.get((key[0] + dx, key[1] + dy, key[2] + dz), ()))
                if len(cand) >= k or r > 64:
                    break
                r += 1
            if not cand:
                continue
            cand = np.array(cand); d = np.linalg.norm(self.p[cand] - pt, axis=1)
            order = np.argsort(d)[:k]
            out_i[n, :len(order)] = cand[order]; out_d[n, :len(order)] = d[order]
        return out_i, out_d


def normalize_top4(joint_weight_rows):
    """rows: list of {joint: weight}. Returns (M,4) joints, (M,4) weights normalized."""
    m = len(joint_weight_rows)
    j = np.zeros((m, MAX_INFLUENCES), np.int64); w = np.zeros((m, MAX_INFLUENCES), np.float32)
    for i, row in enumerate(joint_weight_rows):
        top = sorted(row.items(), key=lambda kv: -kv[1])[:MAX_INFLUENCES]
        s = sum(v for _, v in top) or 1.0
        for c, (jj, ww) in enumerate(top):
            j[i, c] = jj; w[i, c] = ww / s
    return j, w


def bone_segments(bones):
    """Segment per bone: from bone to the mean of its children (leaf: extend along parent direction)."""
    pos = np.array([b.position for b in bones], np.float64)
    children = {i: [] for i in range(len(bones))}
    for i, b in enumerate(bones):
        if b.parent >= 0:
            children[b.parent].append(i)
    ends = np.zeros_like(pos)
    for i, b in enumerate(bones):
        if children[i]:
            ends[i] = pos[children[i]].mean(axis=0)
        elif b.parent >= 0:
            d = pos[i] - pos[b.parent]; ends[i] = pos[i] + d * 0.5
        else:
            ends[i] = pos[i] + np.array([0, 0.1, 0])
    return pos, ends


def envelope_weights(vertices, bones, exclude=()):
    a, b = bone_segments(bones)
    usable = np.array([i not in exclude for i in range(len(bones))])
    v = np.asarray(vertices, np.float64)
    ab = b - a; l2 = np.maximum((ab ** 2).sum(1), 1e-12)
    rows = []
    chunk = 2048
    joints = np.zeros((len(v), MAX_INFLUENCES), np.int64); weights = np.zeros((len(v), MAX_INFLUENCES), np.float32)
    for s in range(0, len(v), chunk):
        p = v[s:s + chunk, None, :]
        t = np.clip(((p - a[None]) * ab[None]).sum(-1) / l2[None], 0, 1)
        d = np.linalg.norm(p - (a[None] + t[..., None] * ab[None]), axis=-1)
        d[:, ~usable] = np.inf
        idx = np.argsort(d, axis=1)[:, :MAX_INFLUENCES]
        dd = np.take_along_axis(d, idx, 1)
        w = 1.0 / np.maximum(dd, 1e-4) ** 4
        w[~np.isfinite(dd)] = 0
        w /= np.maximum(w.sum(1, keepdims=True), 1e-12)
        joints[s:s + chunk] = idx; weights[s:s + chunk] = w
    return joints, weights


def transfer_weights(target_vertices, body_vertices, body_joints, body_weights, k=4):
    grid = Grid(body_vertices)
    idx, dist = grid.knn(target_vertices, k)
    inv = 1.0 / np.maximum(dist, 1e-5) ** 2
    inv[~np.isfinite(dist)] = 0
    rows = []
    for n in range(len(target_vertices)):
        acc = {}
        for c in range(k):
            if inv[n, c] == 0:
                continue
            for jj, ww in zip(body_joints[idx[n, c]], body_weights[idx[n, c]]):
                if ww > 0:
                    acc[int(jj)] = acc.get(int(jj), 0.0) + ww * inv[n, c]
        rows.append(acc or {0: 1.0})
    j, w = normalize_top4(rows)
    return j, w, float(np.median(dist[:, 0][np.isfinite(dist[:, 0])])) if len(dist) else 0.0


def vertex_normals(vertices, triangles):
    n = np.zeros_like(vertices, dtype=np.float64)
    tri = np.asarray(triangles).reshape(-1, 3)
    if len(tri):
        f = np.cross(vertices[tri[:, 1]] - vertices[tri[:, 0]], vertices[tri[:, 2]] - vertices[tri[:, 0]])
        for c in range(3):
            np.add.at(n, tri[:, c], f)
    l = np.linalg.norm(n, axis=1, keepdims=True)
    return (n / np.maximum(l, 1e-12)).astype(np.float32)


def signed_volume(vertices, triangles):
    t = np.asarray(triangles).reshape(-1, 3); v = np.asarray(vertices, np.float64)
    return float(np.einsum('ij,ij->i', v[t[:, 0]], np.cross(v[t[:, 1]], v[t[:, 2]])).sum() / 6.0)


def outward_fraction(vertices, triangles, body_vertices, body_normals):
    """Share of faces whose normal points away from the body surface (clothing orientation check)."""
    t = np.asarray(triangles).reshape(-1, 3); v = np.asarray(vertices, np.float64)
    centres = v[t].mean(1)
    f = np.cross(v[t[:, 1]] - v[t[:, 0]], v[t[:, 2]] - v[t[:, 0]])
    idx, _ = Grid(body_vertices).knn(centres, 1)
    return float(((f * body_normals[idx[:, 0]]).sum(1) > 0).mean()) if len(t) else 1.0


def push_out(cloth_vertices, body_vertices, body_normals, offset=0.002):
    """Moves cloth vertices that are inside (behind the nearest body vertex normal) to offset outside."""
    grid = Grid(body_vertices)
    idx, dist = grid.knn(cloth_vertices, 1)
    nearest = idx[:, 0]
    rel = cloth_vertices - body_vertices[nearest]
    depth = (rel * body_normals[nearest]).sum(1)
    inside = (depth < offset) & np.isfinite(dist[:, 0]) & (dist[:, 0] < 0.05)
    out = np.array(cloth_vertices, np.float32, copy=True)
    out[inside] += body_normals[nearest[inside]] * (offset - depth[inside])[:, None]
    return out, int(inside.sum())


def add_hair_bones(bones, hair_vertices, head_index, sectors=8, segments=3, min_length=0.08):
    """Creates up to `sectors` chains of `segments` bones hanging from the head; returns
    (new_bones, joints, weights) for the hair vertices. Short hair (< min_length below the
    scalp) stays rigidly on the head. bones: list of QBone-like objects (mutated copy returned)."""
    from copy import copy
    head = bones[head_index]
    hp = np.asarray(head.position, np.float64)
    v = np.asarray(hair_vertices, np.float64)
    rel = v - hp
    top = v[:, 1].max()
    angle = np.arctan2(rel[:, 0], rel[:, 2])
    sector = ((angle + np.pi) / (2 * np.pi) * sectors).astype(int) % sectors
    new_bones = [copy(b) for b in bones]
    rows = [{head_index: 1.0} for _ in range(len(v))]
    scalp = hp[1] + 0.05
    created = 0
    for s in range(sectors):
        mask = sector == s
        if mask.sum() < 12:
            continue
        ys = v[mask, 1]
        lowest = ys.min()
        if scalp - lowest < min_length:
            continue
        centre = v[mask].mean(axis=0)
        start = np.array([centre[0], min(scalp, top), centre[2]])
        end = np.array([centre[0] * 1.0, lowest, centre[2]])
        prev = head_index; chain = []
        for k in range(segments):
            t = k / segments
            p = start + (end - start) * t
            nb = type(head)(f'hair_auto_{s}_{k}', prev, p, np.array([0, 0, 0, 1.0]))
            new_bones.append(nb); prev = len(new_bones) - 1; chain.append(prev)
        created += 1
        seg_len = (start[1] - end[1]) / segments
        for i in np.where(mask)[0]:
            depth = (start[1] - v[i, 1]) / max(seg_len, 1e-6)
            if depth <= 0:
                continue
            k0 = int(min(np.floor(depth), segments - 1)); f = min(depth - k0, 1.0)
            row = {chain[k0]: 1.0 - f * 0.5}
            if k0 + 1 < segments:
                row[chain[k0 + 1]] = f * 0.5
            if depth < 1:
                row[head_index] = 1 - depth
            rows[i] = row
    j, w = normalize_top4(rows)
    return new_bones, j, w, created


# ------------------------------------------------------------------ rig contract (shared with the Quest app)
# RIG_CONTRACT 1 = the body mesh is skinned only to deform bones (deform_bones), except eyeball
# vertices (within EYE_RADIUS of an eye bone) which follow that eye; skin tone balanced across regions.
# GLBs carry asset.extras.quest_sandbox.rig_contract; the Quest app (LocalModels.RigContract) asks for a
# re-conversion when a file is older. Tests/test_rig_contract.py checks both sides.
RIG_CONTRACT = 1
EYE_RADIUS = 0.016
# Matched at the START of the bone name after an optional l/r side letter (so "lForeArm" is not "ear").
NON_DEFORM = ('eye', 'jaw', 'lowerjaw', 'upperjaw', 'tongue', 'brow', 'lip', 'cheek', 'nose', 'nostril', 'ear', 'lid', 'lash', 'teeth', 'mouth', 'chin',
              'pect', 'breast', 'nipple', 'areola', 'glute', 'labia', 'gen', 'anus', 'squint', 'smile', 'mid_brow', 'center_brow')
NON_DEFORM_ANYWHERE = ('hair', 'ponytail', 'braid', 'pigtail', 'fringe', 'physics', 'jiggle', 'collider')


def deform_bones(bones):
    """Skeleton bones that should carry skin: spine, neck, head, limbs, hands, fingers, feet, toes.
    Face rig, breast/glute helpers and hair/secondary bones are excluded (the head / chest carry them)."""
    keep = []
    for b in bones:
        raw = b.name.split(':')[-1]
        n = raw.lower()
        stem = n[1:] if len(raw) > 1 and raw[0] in 'lrLR' and (raw[1].isupper() or raw[1] in '_ ') else n
        stem = stem.lstrip('_ ')
        keep.append(not (any(stem.startswith(k) for k in NON_DEFORM) or any(k in n for k in NON_DEFORM_ANYWHERE)))
    return np.array(keep, bool)


def is_eye_bone(name):
    """lEye / rEye / LeftEye / eye_L / Eye.R ...: the eyeball bones (not eyelids or brows)."""
    n = ''.join(ch for ch in name.split(':')[-1].lower() if ch.isalnum())
    return n in ('leye', 'reye', 'lefteye', 'righteye', 'eyel', 'eyer', 'eyeleft', 'eyeright', 'lefteyeball', 'righteyeball')


def deform_parents(bones, deform=None):
    """Nearest deform ancestor of every bone (itself if it deforms; -1 if none)."""
    deform = deform_bones(bones) if deform is None else deform
    out = []
    for i, b in enumerate(bones):
        p = i
        while p >= 0 and not deform[p]:
            p = bones[p].parent
        out.append(p)
    return np.array(out, np.int64)


def weld_ids(vertices, cell=1e-5):
    """Same id for vertices at the same position (UV / normal seams), so smoothing never splits a seam."""
    q = np.round(np.asarray(vertices, np.float64) / cell).astype(np.int64)
    _, inv = np.unique(q, axis=0, return_inverse=True)
    return inv.ravel()


def components(n, triangles):
    """Connected-component label (0..k-1) of each of n vertices over the triangles (union-find)."""
    par = np.arange(n)
    def find(x):
        root = x
        while par[root] != root:
            root = par[root]
        while par[x] != root:
            par[x], x = root, par[x]
        return root
    for a, b, c in np.asarray(triangles, np.int64).reshape(-1, 3):
        ra, rb, rc = find(a), find(b), find(c)
        if ra != rb: par[ra] = rb
        rc2 = find(c)
        rb2 = find(b)
        if rc2 != rb2: par[rc2] = rb2
    roots = np.array([find(i) for i in range(n)])
    _, labels = np.unique(roots, return_inverse=True)
    return labels.ravel()


def apply_rig_contract(vertices, joints, weights, bones, keep_eyes=True):
    """Moves every weight on a non-deform bone to its nearest deform ancestor (eyes -> head,
    breast/glute helpers -> chest/pelvis, hair -> head ...). With keep_eyes, eyeball vertices
    (within EYE_RADIUS of an eye bone) follow that eye fully. Returns new (joints, weights)."""
    deform = deform_bones(bones)
    target = deform_parents(bones, deform)
    j = np.asarray(joints, np.int64); w = np.asarray(weights, np.float32)
    rows = [dict() for _ in range(len(j))]
    for k in range(j.shape[1]):
        tj = target[j[:, k]]
        for r in np.nonzero(w[:, k] > 0)[0]:
            t = int(tj[r]) if tj[r] >= 0 else int(j[r, k])
            rows[r][t] = rows[r].get(t, 0.0) + float(w[r, k])
    if keep_eyes:
        v = np.asarray(vertices, np.float64)
        for i, b in enumerate(bones):
            if is_eye_bone(b.name):
                near = np.linalg.norm(v - np.asarray(b.position, np.float64), axis=1) < EYE_RADIUS
                for r in np.nonzero(near)[0]:
                    rows[r] = {i: 1.0}
    return normalize_top4(rows)


def anatomical_weights(vertices, triangles, bones, joint_zone=.045, smooth_iters=4):
    """Rigging without Blender that deforms like a human body:
    1. each vertex belongs to the nearest segment of a *deform* bone (no face/helper bones);
    2. it blends only with that bone's parent or child, inside a zone around the joint (50/50 at the
       joint, fading to 0 at joint_zone metres), so no skin follows a bone it is not attached to;
    3. weights are smoothed along mesh edges (never through the air), giving soft, even joints.
    Returns (joints (N,4), weights (N,4))."""
    v = np.asarray(vertices, np.float64)
    deform = deform_bones(bones)
    parents = np.array([b.parent for b in bones])
    # nearest deform ancestor for every bone
    def deform_parent(i):
        p = parents[i]
        while p >= 0 and not deform[p]:
            p = parents[p]
        return p
    dparent = np.array([deform_parent(i) for i in range(len(bones))])
    pos = np.array([b.position for b in bones], np.float64)
    dchildren = {i: [k for k in range(len(bones)) if deform[k] and dparent[k] == i] for i in range(len(bones))}
    ends = pos.copy()
    for i in range(len(bones)):
        if dchildren[i]:
            ends[i] = pos[dchildren[i]].mean(0)
        elif dparent[i] >= 0:
            ends[i] = pos[i] + (pos[i] - pos[dparent[i]]) * .6
        else:
            ends[i] = pos[i] + [0, .1, 0]
    idx = np.where(deform)[0]
    a, b = pos[idx], ends[idx]
    ab = b - a; l2 = np.maximum((ab ** 2).sum(1), 1e-12); seg_len = np.sqrt(l2)
    col = {bone: c for c, bone in enumerate(idx)}
    W = np.zeros((len(v), len(idx)), np.float32)
    for s in range(0, len(v), 2048):
        p = v[s:s + 2048, None, :]
        t = np.clip(((p - a[None]) * ab[None]).sum(-1) / l2[None], 0, 1)
        d = np.linalg.norm(p - (a[None] + t[..., None] * ab[None]), axis=-1)
        best = np.argmin(d, 1); tb = t[np.arange(len(best)), best]
        rows = np.arange(len(best)) + s
        W[rows, best] = 1.0
        for r, c, tt in zip(rows, best, tb):
            bone = idx[c]; L = seg_len[c]
            zone = min(.3, joint_zone / max(L, 1e-4))
            par = dparent[bone]
            if tt < zone and par >= 0 and par in col:             # proximal joint: share with the parent
                f = .5 * (1 - tt / zone)
                W[r, c] = 1 - f; W[r, col[par]] += f
            elif tt > 1 - zone and dchildren[bone]:              # distal joint: share with the nearest child
                kids = dchildren[bone]
                kid = kids[int(np.argmin(np.linalg.norm(pos[kids] - v[r], axis=1)))]
                f = .5 * (tt - (1 - zone)) / zone
                W[r, c] = 1 - f; W[r, col[kid]] += f
    tri = np.asarray(triangles, np.int64).reshape(-1, 3)
    if len(tri) and smooth_iters:
        wid = weld_ids(v); nw = int(wid.max()) + 1
        cnt = np.bincount(wid, minlength=nw).astype(np.float32)[:, None]
        G = np.zeros((nw, W.shape[1]), np.float32); np.add.at(G, wid, W); G /= cnt     # welded weights
        e = wid[np.concatenate([tri[:, [0, 1]], tri[:, [1, 2]], tri[:, [2, 0]]])]
        e = e[e[:, 0] != e[:, 1]]
        e = np.unique(np.sort(e, 1), axis=0)
        deg = np.bincount(e.ravel(), minlength=nw).astype(np.float32)[:, None]
        has = deg[:, 0] > 0
        for _ in range(smooth_iters):
            S = np.zeros_like(G)
            np.add.at(S, e[:, 0], G[e[:, 1]]); np.add.at(S, e[:, 1], G[e[:, 0]])
            G[has] = .5 * G[has] + .5 * S[has] / deg[has]
        W = G[wid]
    top = np.argsort(-W, 1)[:, :MAX_INFLUENCES]
    tw = np.take_along_axis(W, top, 1)
    tw[tw < .01] = 0
    tw /= np.maximum(tw.sum(1, keepdims=True), 1e-12)
    return idx[top].astype(np.int64), tw.astype(np.float32)
