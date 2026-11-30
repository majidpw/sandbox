"""Builds a Quest-ready character GLB from MakeHuman CC0 data, without running any MakeHuman code.

Inputs (both downloaded separately, CC0):
  --mpfb   MPFB2 data folder (src/mpfb/data of github.com/makehumancommunity/mpfb2): base mesh,
           shape targets, game-engine rig and its official skin weights
  --assets MakeHuman system assets (makehuman_system_assets_cc0.zip, unpacked): skins, eyes,
           eyebrows, eyelashes, teeth, tongue, hair, clothes
The character description is a small JSON file (see Tools/characters/*.json). Output follows the
converter's rig contract (body skin only on deform bones) and the APK's mesh naming
(body:/cloth:/hair:/lashes:), so it loads in the Quest app like a converted VaM character.

  python Tools/make_human_glb.py Tools/characters/american_curvy.json out.glb --mpfb DATA --assets ASSETS
"""
import argparse, gzip, json, pathlib, sys

import numpy as np
from PIL import Image

ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'Converter'))
from vam import gltf_io, textures as tx, weights as wt  # noqa: E402

UNIT = 0.1   # MakeHuman decimetres -> metres


# ------------------------------------------------------------------ files
def read_obj(path):
    """-> positions (N,3), uvs (T,2), faces [(vi list, ti list)], face groups, face materials."""
    v, vt, faces, groups, group = [], [], [], [], ''
    for line in open(path, encoding='utf-8', errors='replace'):
        p = line.split()
        if not p:
            continue
        if p[0] == 'v':
            v.append([float(x) for x in p[1:4]])
        elif p[0] == 'vt':
            vt.append([float(x) for x in p[1:3]])
        elif p[0] == 'g':
            group = p[1] if len(p) > 1 else ''
        elif p[0] == 'f':
            vi, ti = [], []
            for c in p[1:]:
                s = c.split('/')
                vi.append(int(s[0]) - 1); ti.append(int(s[1]) - 1 if len(s) > 1 and s[1] else -1)
            faces.append((vi, ti)); groups.append(group)
    return np.array(v, np.float64), np.array(vt, np.float64), faces, groups


def read_target(path):
    idx, d = [], []
    with gzip.open(path, 'rt') as f:
        for line in f:
            p = line.split()
            if len(p) == 4 and not line.startswith('#'):
                idx.append(int(p[0])); d.append([float(x) for x in p[1:]])
    return np.array(idx, np.int64), np.array(d, np.float64)


def read_kv(path):
    """mhmat / mhclo header: key -> list of value strings (last wins), plus raw lines."""
    out, lines = {}, open(path, encoding='utf-8', errors='replace').read().splitlines()
    for line in lines:
        p = line.split()
        if p and not p[0].startswith('#'):
            out[p[0]] = p[1:]
    return out, lines


def read_mhclo(path, base):
    """Fits a MakeHuman proxy (clothes, hair, eyes ...) to the current base mesh.
    Returns (fitted vertices (P,3), refs (P,3) int, ref weights (P,3), delete set, header)."""
    head, lines = read_kv(path)
    scale = np.ones(3)
    for k, axis in (('x_scale', 0), ('y_scale', 1), ('z_scale', 2)):
        if k in head:
            i, j, d = int(head[k][0]), int(head[k][1]), float(head[k][2])
            scale[axis] = abs(base[i, axis] - base[j, axis]) / d
    refs, ws, offs, deleted, mode = [], [], [], set(), None
    for line in lines:
        p = line.split()
        if not p or p[0].startswith('#'):
            continue
        if p[0] == 'verts':
            mode = 'verts'; continue
        if p[0] == 'delete_verts':
            mode = 'delete'; continue
        if mode == 'verts':
            if len(p) == 9:
                refs.append([int(x) for x in p[:3]]); ws.append([float(x) for x in p[3:6]]); offs.append([float(x) for x in p[6:9]])
            elif len(p) == 1 and p[0].lstrip('-').isdigit():
                refs.append([int(p[0])] * 3); ws.append([1.0, 0, 0]); offs.append([0, 0, 0])
            elif p[0].lstrip('-').replace('.', '', 1).isdigit():
                raise ValueError(f'{path.name}: unexpected vertex line: {line.strip()}')
            # other keywords (material, vertexboneweights_file ...) may follow "verts": skip them
        elif mode == 'delete':
            k = 0
            while k < len(p):
                if not p[k].isdigit():
                    mode = None if not p[k] == '-' else mode; k += 1; continue
                if k + 2 < len(p) and p[k + 1] == '-':
                    deleted.update(range(int(p[k]), int(p[k + 2]) + 1)); k += 3
                else:
                    deleted.add(int(p[k])); k += 1
    refs, ws, offs = np.array(refs), np.array(ws), np.array(offs)
    fitted = (base[refs] * ws[..., None]).sum(1) + offs * scale
    return fitted, refs, ws, deleted, head


# ------------------------------------------------------------------ mesh helpers
def split_by_uv(positions, uvs, faces, keep):
    """OBJ faces -> glTF-style vertices (one per (vertex, uv) pair) and triangles."""
    key, out_v, out_uv, src, tris = {}, [], [], [], []
    for (vi, ti), k in zip(faces, keep):
        if not k:
            continue
        ids = []
        for a, b in zip(vi, ti):
            kk = (a, b)
            if kk not in key:
                key[kk] = len(src); src.append(a); out_uv.append(uvs[b] if b >= 0 else (0, 0))
            ids.append(key[kk])
        for n in range(1, len(ids) - 1):
            tris.append([ids[0], ids[n], ids[n + 1]])
    src = np.array(src, np.int64)
    return src, np.array(out_uv, np.float32), np.array(tris, np.int64)


def smooth_normals(positions, faces, keep):
    """Per-vertex normals on the source indices (no seams at UV splits)."""
    n = np.zeros_like(positions)
    for (vi, _), k in zip(faces, keep):
        if not k:
            continue
        for m in range(1, len(vi) - 1):
            a, b, c = positions[vi[0]], positions[vi[m]], positions[vi[m + 1]]
            fn = np.cross(b - a, c - a)
            n[vi[0]] += fn; n[vi[m]] += fn; n[vi[m + 1]] += fn
    return n / np.maximum(np.linalg.norm(n, axis=1, keepdims=True), 1e-12)


def to_unity(p):
    q = np.asarray(p, np.float64) * UNIT
    return np.c_[-q[:, 0], q[:, 1], q[:, 2]]


def flip_uv(uv):
    uv = np.array(uv, np.float32); uv[:, 1] = 1 - uv[:, 1]   # OBJ (origin bottom-left) -> glTF (top-left)
    return uv


def image(path, max_side):
    img = Image.open(path); img.load()
    img, _ = tx.fit(img, max_side)
    return img


# ------------------------------------------------------------------ build
def build(spec, out, mpfb, assets):
    mpfb, assets = pathlib.Path(mpfb), pathlib.Path(assets)
    base, base_uv, faces, groups = read_obj(mpfb / '3dobjs' / 'base.obj')
    # 1. shape: weighted MakeHuman targets (macros mixed like MakeHuman's sliders)
    morphed = base.copy()
    for name, w in spec['targets'].items():
        f = mpfb / 'targets' / (name + '.target.gz')
        if not f.is_file():
            raise SystemExit(f'target not found: {name}')
        idx, d = read_target(f)
        if len(idx):   # some macro targets are empty (the base already has that shape)
            morphed[idx] += w * d
    # 2. skeleton: MakeHuman game-engine rig, joints at the (morphed) joint-cube centres
    rig = json.loads((mpfb / 'rigs' / 'standard' / f'rig.{spec.get("rig", "game_engine")}.json').read_text())
    gidx = {}
    for (vi, _), g in zip(faces, groups):
        if g.startswith('joint-'):
            gidx.setdefault(g, set()).update(vi)
    order, placed = [], set()
    while len(order) < len(rig):
        for name, b in rig.items():
            if name not in placed and (not b['parent'] or b['parent'] in placed):
                order.append(name); placed.add(name)
    bone_index = {n: i for i, n in enumerate(order)}
    head_pos = {n: morphed[sorted(gidx[rig[n]['head']['cube_name']])].mean(0) for n in order}
    bones_unity = to_unity(np.array([head_pos[n] for n in order]))
    # 3. official skin weights of that rig, per base vertex
    wdata = json.loads((mpfb / 'rigs' / 'standard' / f'weights.{spec.get("rig", "game_engine")}.json').read_text())['weights']
    rows = [dict() for _ in range(len(base))]
    for bname, pairs in wdata.items():
        if bname in bone_index:
            for vi, w in pairs:
                rows[vi][bone_index[bname]] = rows[vi].get(bone_index[bname], 0) + w
    base_j, base_w = wt.normalize_top4(rows)

    # 4. proxies (fitted to the morphed body)
    proxies, deleted = [], set()
    for item in spec['proxies']:
        folder = assets / item['path']
        mhclo = next(folder.glob('*.mhclo'))
        fitted, refs, rw, dele, head = read_mhclo(mhclo, morphed)
        deleted |= dele
        pv, puv, pfaces, _ = read_obj(folder / head['obj_file'][0])
        if len(pv) != len(fitted):
            raise SystemExit(f'{mhclo.name}: {len(pv)} obj vertices but {len(fitted)} fit lines')
        proxies.append((item, folder, fitted, refs, rw, puv, pfaces, head))

    meshes, materials = [], []

    def material(name, mhmat, max_side, alpha='OPAQUE', double=False, roughness=.6, texture=None):
        kv, _ = read_kv(mhmat)
        m = gltf_io.WMaterial(name, roughness=roughness, alpha_mode=alpha, double_sided=double)
        diffuse = texture or (kv.get('diffuseTexture') or [None])[0]
        if diffuse:
            img = image(mhmat.parent / pathlib.Path(diffuse).name, max_side)
            if alpha == 'OPAQUE' and img.mode in ('RGBA', 'LA'):
                img = img.convert('RGB')
            m.base_image = tx.encode(img, 'diffuse')
        nrm = (kv.get('normalmapTexture') or [None])[0]
        if nrm and (mhmat.parent / pathlib.Path(nrm).name).is_file():
            normal = tx.normal_map(image(mhmat.parent / pathlib.Path(nrm).name, max_side))
            if normal is not None:
                m.normal_image = tx.encode(normal, 'normal')
        materials.append(m)
        return len(materials) - 1

    def add_mesh(name, src_positions, faces_, keep, uv_table, joints_src, weights_src, mat):
        src, uv, tris = split_by_uv(src_positions, uv_table, faces_, keep)
        normals = smooth_normals(src_positions, faces_, keep)
        pos = to_unity(src_positions[src]); nrm = to_unity(normals[src]) / UNIT
        meshes.append(gltf_io.WMesh(name, pos.astype(np.float32), nrm.astype(np.float32), uv,   # OBJ and Unity share bottom-left UVs; the writer converts
                                    [(mat, tris)], joints_src[src], weights_src[src]))

    # body (minus skin hidden under clothes/shoes)
    skin = material('Skin', assets / spec['skin'], 2048, roughness=.55)
    keep = [g == 'body' and not any(v in deleted for v in vi) for (vi, _), g in zip(faces, groups)]
    add_mesh('body:makehuman', morphed, faces, keep, base_uv, base_j, base_w, skin)
    for item, folder, fitted, refs, rw, puv, pfaces, head in proxies:
        # proxy weights = blend of its three reference vertices' weights (as MakeHuman does)
        prow = []
        for r, w3 in zip(refs, rw):
            d = {}
            for vi, ww in zip(r, w3):
                for j, bw in zip(base_j[vi], base_w[vi]):
                    if bw > 0:
                        d[int(j)] = d.get(int(j), 0) + ww * bw
            prow.append(d)
        pj, pw = wt.normalize_top4(prow)
        kind = item['kind']
        alpha = item.get('alpha', 'MASK' if kind in ('hair', 'lashes') else 'OPAQUE')
        mhmat = assets / item['mhmat_path'] if item.get('mhmat_path') else next(folder.glob('*.mhmat'))
        mat = material(item['material_name'], mhmat, item.get('texture_size', 1024), alpha=alpha,
                       double=kind in ('hair', 'lashes'), roughness=item.get('roughness', .6))
        add_mesh(f'{kind}:{item["name"]}', fitted, pfaces, [True] * len(pfaces), puv, pj, pw, mat)

    # 5. feet on the floor, facing +Z (Unity), metres
    floor = min(m.positions[:, 1].min() for m in meshes)
    for m in meshes:
        m.positions[:, 1] -= floor
    bones_unity[:, 1] -= floor
    # winding: Unity space wants positive signed volume for the body (same check as the converter)
    body = meshes[0]
    if wt.signed_volume(body.positions, body.primitives[0][1]) < 0:
        for m in meshes:
            m.primitives = [(mi, t[:, [0, 2, 1]]) for mi, t in m.primitives]
    wbones = [gltf_io.WBone(n, bone_index[rig[n]['parent']] if rig[n]['parent'] else -1, bones_unity[i], np.array([0, 0, 0, 1.0]))
              for i, n in enumerate(order)]
    size = gltf_io.write_glb(out, meshes, wbones, materials, generator='Quest Sandbox MakeHuman builder',
                             extras={'quest_sandbox': {'converter': 'makehuman-builder 1', 'rig_contract': wt.RIG_CONTRACT,
                                                       'weights': 'MakeHuman official ' + spec.get('rig', 'game_engine'),
                                                       'name': spec.get('name', ''), 'license': 'CC0 (MakeHuman assets)'}})
    return size, meshes, wbones


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument('spec'); ap.add_argument('out')
    ap.add_argument('--mpfb', required=True); ap.add_argument('--assets', required=True)
    a = ap.parse_args()
    spec = json.loads(pathlib.Path(a.spec).read_text())
    size, meshes, bones = build(spec, a.out, a.mpfb, a.assets)
    print(f'{a.out}: {size / 1e6:.1f} MB, {len(meshes)} meshes, {sum(len(m.positions) for m in meshes)} vertices, '
          f'{sum(len(t) for m in meshes for _, t in m.primitives)} triangles, {len(bones)} bones')


if __name__ == '__main__':
    main()
