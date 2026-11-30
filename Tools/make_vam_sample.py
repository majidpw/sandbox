"""Generate the original, license-free "authorized sample character" used to validate the
VaM converter end to end. Everything is procedural (no DAZ/VaM assets):

  <out>/SampleVaM/                         mock VaM folder
      AddonPackages/QuestSandbox.SampleCharacter.1.var
          meta.json
          Custom/Atom/Person/Appearance/QuestSandbox/Sample.vap
          Custom/Atom/Person/Morphs/female/QuestSandbox/QS Broad Shoulders.vmi/.vmb
          Custom/Atom/Person/Morphs/female/QuestSandbox/QS Smile.vmi/.vmb
          Custom/Atom/Person/Textures/QuestSandbox/{face,torso,limbs}_d.png
  <out>/SampleCharacter.qsx.json           as written by the QuestExport plugin (morphs applied,
                                           clothing + mesh hair + lashes, neutral base included)

It follows the same layout as a real export (DAZ-style bone names, UV-seam duplicated render
vertices vs welded base vertices, eye/cornea/lash materials) at a far lower resolution.
Usage: python Tools/make_vam_sample.py <out_dir>
"""
import io, json, pathlib, sys, zipfile

import numpy as np
from PIL import Image, ImageDraw

ROOT = pathlib.Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / 'Converter'))
from vam import qsx  # noqa: E402
from vam.morphs import write_vmb  # noqa: E402

# Bones in the character's own space (facing +Z, left side at -X), metres, T-pose.
BONES = [('hip', -1, (0, 0.95, 0)), ('pelvis', 0, (0, 0.93, 0)), ('abdomen', 0, (0, 1.02, 0)), ('abdomen2', 2, (0, 1.12, 0)),
         ('chest', 3, (0, 1.25, 0)), ('neck', 4, (0, 1.45, 0)), ('head', 5, (0, 1.55, 0)), ('lEye', 6, (-0.032, 1.63, 0.075)),
         ('rEye', 6, (0.032, 1.63, 0.075)), ('lCollar', 4, (-0.05, 1.40, 0)), ('lShldr', 9, (-0.17, 1.40, 0)), ('lForeArm', 10, (-0.45, 1.40, 0)),
         ('lHand', 11, (-0.70, 1.40, 0)), ('rCollar', 4, (0.05, 1.40, 0)), ('rShldr', 13, (0.17, 1.40, 0)), ('rForeArm', 14, (0.45, 1.40, 0)),
         ('rHand', 15, (0.70, 1.40, 0)), ('lThigh', 1, (-0.10, 0.90, 0)), ('lShin', 17, (-0.10, 0.50, 0)), ('lFoot', 18, (-0.10, 0.08, 0)),
         ('rThigh', 1, (0.10, 0.90, 0)), ('rShin', 20, (0.10, 0.50, 0)), ('rFoot', 21, (0.10, 0.08, 0))]
MATERIALS = ['Face', 'Torso', 'Limbs', 'Irises', 'Cornea', 'Eyelashes', 'Shirt', 'Skirt', 'Hair']


def tube(a, b, r0, r1, segs=20, rings=10, cap=True):
    """Lat-long tube a->b with hemispherical caps; seam column duplicated (u=0 and u=1)."""
    a, b = np.array(a, float), np.array(b, float)
    axis = b - a; L = np.linalg.norm(axis); ax = axis / L
    ref = np.array([0, 0, 1.0]) if abs(ax[2]) < 0.9 else np.array([1.0, 0, 0])
    u_dir = np.cross(ax, ref); u_dir /= np.linalg.norm(u_dir); v_dir = np.cross(ax, u_dir)
    rows = []
    cap_rows = 4 if cap else 0
    for i in range(cap_rows):
        th = (np.pi / 2) * (1 - i / cap_rows); rows.append((a - ax * r0 * np.sin(th), r0 * np.cos(th)))
    for i in range(rings + 1):
        t = i / rings; rows.append((a + axis * t, r0 + (r1 - r0) * t))
    for i in range(1, cap_rows + 1):
        th = (np.pi / 2) * (i / cap_rows); rows.append((b + ax * r1 * np.sin(th), r1 * np.cos(th)))
    V, UV = [], []
    for ri, (c, r) in enumerate(rows):
        for j in range(segs + 1):
            ang = 2 * np.pi * j / segs
            V.append(c + (np.cos(ang) * u_dir + np.sin(ang) * v_dir) * r)
            UV.append((j / segs, ri / (len(rows) - 1)))
    T = []
    for ri in range(len(rows) - 1):
        for j in range(segs):
            p = ri * (segs + 1) + j; q = p + segs + 1
            T += [(p, p + 1, q), (p + 1, q + 1, q)]   # outward-facing in Unity (clockwise front faces)
    return np.array(V), np.array(UV), np.array(T)


def sphere(c, r, segs=24, rings=16):
    V, UV = [], []
    for i in range(rings + 1):
        th = np.pi * i / rings
        for j in range(segs + 1):
            ph = 2 * np.pi * j / segs
            V.append(np.array(c) + r * np.array([np.sin(th) * np.sin(ph), np.cos(th), np.sin(th) * np.cos(ph)]))
            UV.append((j / segs, 1 - i / rings))
    T = []
    for i in range(rings):
        for j in range(segs):
            p = i * (segs + 1) + j; q = p + segs + 1
            T += [(p, q, p + 1), (p + 1, q, q + 1)]
    return np.array(V), np.array(UV), np.array(T)


def quad_strip(top, bottom, width, normal, cols=2, rows=6):
    top, bottom = np.array(top, float), np.array(bottom, float)
    side = np.cross(bottom - top, normal); side /= np.linalg.norm(side)
    V, UV = [], []
    for i in range(rows + 1):
        for j in range(cols + 1):
            t, s = i / rows, j / cols - 0.5
            V.append(top + (bottom - top) * t + side * s * width + normal * 0.004 * t); UV.append((j / cols, 1 - t))
    T = []
    for i in range(rows):
        for j in range(cols):
            p = i * (cols + 1) + j; q = p + cols + 1
            T += [(p, q, p + 1), (p + 1, q, q + 1)]
    return np.array(V), np.array(UV), np.array(T)


class Builder:
    def __init__(self):
        self.V, self.UV, self.subs = [], [], {}

    def add(self, part, material):
        V, UV, T = part
        off = sum(len(v) for v in self.V)
        self.V.append(V); self.UV.append(UV)
        self.subs.setdefault(material, []).append(T + off)

    def arrays(self):
        V = np.concatenate(self.V).astype(np.float32); UV = np.concatenate(self.UV).astype(np.float32)
        subs = [(MATERIALS.index(m), np.concatenate(ts).astype(np.int64)) for m, ts in self.subs.items()]
        return V, UV, subs


def pos(name):
    return np.array(next(b[2] for b in BONES if b[0] == name), float)


def body_parts():
    b = Builder()
    b.add(sphere(pos('head') + [0, 0.07, 0], 0.105), 'Face')
    b.add(tube(pos('neck') - [0, 0.02, 0], pos('head'), 0.05, 0.048, cap=False), 'Torso')
    b.add(tube(pos('abdomen'), pos('chest') + [0, 0.12, 0], 0.13, 0.15), 'Torso')
    b.add(tube(pos('pelvis') - [0, 0.06, 0], pos('abdomen'), 0.15, 0.13), 'Torso')
    for s in 'lr':
        b.add(tube(pos(s + 'Shldr'), pos(s + 'ForeArm'), 0.05, 0.042), 'Limbs')
        b.add(tube(pos(s + 'ForeArm'), pos(s + 'Hand'), 0.042, 0.033), 'Limbs')
        b.add(tube(pos(s + 'Hand'), pos(s + 'Hand') + (pos(s + 'Hand') - pos(s + 'ForeArm')) * 0.3, 0.035, 0.025), 'Limbs')
        b.add(tube(pos(s + 'Thigh'), pos(s + 'Shin'), 0.075, 0.055), 'Limbs')
        b.add(tube(pos(s + 'Shin'), pos(s + 'Foot'), 0.055, 0.04), 'Limbs')
        b.add(tube(pos(s + 'Foot'), pos(s + 'Foot') + [0, -0.04, 0.16], 0.04, 0.035), 'Limbs')
        e = pos(s + 'Eye')
        b.add(sphere(e, 0.0115, 12, 8), 'Irises')
        b.add(sphere(e + [0, 0, 0.002], 0.0125, 12, 8), 'Cornea')
    return b


def weld(V):
    keys = np.round(V / 1e-6).astype(np.int64)
    _, first, inverse = np.unique(keys, axis=0, return_index=True, return_inverse=True)
    return V[first], inverse.reshape(-1)


def textures():
    def png(img):
        buf = io.BytesIO(); img.save(buf, 'PNG'); return buf.getvalue()
    skin = (226, 186, 160)
    face = Image.new('RGB', (512, 512), skin); d = ImageDraw.Draw(face)
    for x in (int(512 * 0.44), int(512 * 0.56)):          # front of the lat-long sphere is u=0.5
        d.ellipse([x - 14, 200, x + 14, 216], fill=(90, 60, 50))
    d.arc([226, 290, 286, 330], 20, 160, fill=(170, 80, 80), width=6)
    torso = Image.new('RGB', (512, 512), skin)
    limbs = Image.new('RGB', (512, 512), (220, 180, 155))
    iris = Image.new('RGB', (128, 128), (60, 110, 160)); ImageDraw.Draw(iris).ellipse([54, 54, 74, 74], fill=(10, 10, 10))
    shirt = Image.new('RGB', (256, 256), (40, 90, 150)); ds = ImageDraw.Draw(shirt)
    for y in range(0, 256, 32):
        ds.rectangle([0, y, 256, y + 10], fill=(230, 230, 240))
    skirt = Image.new('RGB', (256, 256), (60, 60, 70))
    hair = Image.new('RGBA', (256, 256), (0, 0, 0, 0)); dh = ImageDraw.Draw(hair)
    for x in range(4, 256, 9):
        dh.line([x, 0, x + 3, 255], fill=(70, 45, 25, 255), width=6)
    lash = Image.new('RGBA', (64, 16), (0, 0, 0, 0)); ImageDraw.Draw(lash).rectangle([0, 0, 64, 6], fill=(20, 15, 15, 255))
    normal = Image.new('RGB', (64, 64), (128, 128, 255))
    return {'Face': {'diffuse': png(face), 'normal': png(normal)}, 'Torso': {'diffuse': png(torso), 'normal': png(normal)},
            'Limbs': {'diffuse': png(limbs), 'normal': png(normal)}, 'Irises': {'diffuse': png(iris)}, 'Cornea': {},
            'Eyelashes': {'diffuse': png(lash)}, 'Shirt': {'diffuse': png(shirt)}, 'Skirt': {'diffuse': png(skirt)}, 'Hair': {'diffuse': png(hair)}}


def morph_deltas(base):
    shoulders = np.zeros_like(base)
    sel = (base[:, 1] > 1.30) & (base[:, 1] < 1.48) & (np.abs(base[:, 0]) > 0.08)
    shoulders[sel, 0] = np.sign(base[sel, 0]) * 0.035
    smile = np.zeros_like(base)
    h = pos('head') + [0, 0.07, 0]
    sel2 = (np.linalg.norm(base - h, axis=1) < 0.11) & (base[:, 2] > h[2] + 0.07) & (base[:, 1] < h[1] - 0.02) & (base[:, 1] > h[1] - 0.06)
    smile[sel2, 1] = (np.abs(base[sel2, 0]) * 0.25)
    return {'QS Broad Shoulders': shoulders, 'QS Smile': smile}


def sparse(d):
    idx = np.where(np.abs(d).sum(1) > 1e-9)[0]
    return idx, d[idx]


def main(out):
    out = pathlib.Path(out); out.mkdir(parents=True, exist_ok=True)
    body = body_parts(); V, UV, subs = body.arrays()
    base, mapping = weld(V)
    morphs = morph_deltas(base)
    shoulders_value = 0.8
    base_morphed = base + morphs['QS Broad Shoulders'] * shoulders_value
    render_morphed = base_morphed[mapping]
    # Atom placement in the VaM scene: rotated 30 degrees and moved, so normalization is exercised.
    yaw = np.radians(30); c, s = np.cos(yaw), np.sin(yaw)
    M = np.eye(4); M[:3, :3] = [[c, 0, s], [0, 1, 0], [-s, 0, c]]; M[:3, 3] = [1.5, 0.0, -0.7]
    world = lambda P: (np.c_[P, np.ones(len(P))] @ M.T)[:, :3]
    qy = np.array([0, np.sin(yaw / 2), 0, np.cos(yaw / 2)])
    ch = qsx.QCharacter(source='sample', atom='Person', exporter='make_vam_sample.py (procedural stand-in for QuestExport 1.0)',
                        notes=['Original procedural sample character; no DAZ/VaM assets.'])
    for name, parent, p in BONES:
        ch.bones.append(qsx.QBone(name, parent, world(np.array([p]))[0], qy.copy()))
    tex = textures()
    for name in MATERIALS:
        queue = 3000 if name in ('Cornea',) else 2450 if name in ('Hair', 'Eyelashes') else 2000
        color = (1, 1, 1, 0.15) if name == 'Cornea' else (1, 1, 1, 1)
        gloss = {'Face': 6.0, 'Torso': 6.0, 'Limbs': 5.5, 'Cornea': 1.0, 'Hair': 0.3}.get(name, 0.4)
        ch.materials.append(qsx.QMaterial(name, 'Custom/Subsurface/GlossNMCullComputeBuff' if name in ('Face', 'Torso', 'Limbs') else 'Custom/Transparent',
                                          tex[name], {}, color, gloss, -0.85 if name == 'Cornea' else None, queue))
    ch.meshes.append(qsx.QMesh('Genesis2Female.Shape', 'body', world(render_morphed).astype(np.float32), UV, None, subs,
                               base_morphed=base_morphed.astype(np.float32), base_neutral=base.astype(np.float32), uv_neutral=V, to_world=M))
    # Clothing: a shirt (with a few deliberately sunken vertices) and a skirt.
    cb = Builder()
    shirt = tube(pos('abdomen') - [0, 0.03, 0], pos('chest') + [0, 0.10, 0], 0.142, 0.163, cap=False)
    sv = shirt[0].copy(); sv[50:60] = sv[50:60] * [0.93, 1, 0.93]
    cb.add((sv, shirt[1], shirt[2]), 'Shirt')
    for side in 'lr':
        cb.add(tube(pos(side + 'Shldr'), pos(side + 'Shldr') + (pos(side + 'ForeArm') - pos(side + 'Shldr')) * 0.45, 0.06, 0.055, cap=False), 'Shirt')
    CV, CUV, csubs = cb.arrays()
    sb = Builder(); sb.add(tube(pos('pelvis') + [0, 0.02, 0], pos('pelvis') - [0, 0.38, 0], 0.165, 0.26, cap=False), 'Skirt')
    SV, SUV, ssubs = sb.arrays()
    hb = Builder()
    h = pos('head') + [0, 0.07, 0]
    for k in range(10):
        ang = np.radians(-80 + k * 160 / 9)
        d = np.array([np.sin(ang), 0, -np.cos(ang)])
        hb.add(quad_strip(h + d * 0.1 + [0, 0.05, 0], h + d * 0.14 + [0, -0.30, 0], 0.07, d), 'Hair')
    HV, HUV, hsubs = hb.arrays()
    lb = Builder()
    for side in 'lr':
        e = pos(side + 'Eye')
        lb.add(quad_strip(e + [-0.014, 0.012, 0.012], e + [-0.014, 0.018, 0.022], 0.028, np.array([0, 1.0, 0]), 4, 1), 'Eyelashes')
    LV, LUV, lsubs = lb.arrays()
    for name, kind, v, uv, sub in [('Shirt', 'clothing', CV, CUV, csubs), ('Skirt', 'clothing', SV, SUV, ssubs), ('Hair', 'hair', HV, HUV, hsubs), ('Eyelashes', 'lashes', LV, LUV, lsubs)]:
        ch.meshes.append(qsx.QMesh(name, kind, world(v).astype(np.float32), uv, None, sub))
    (out / 'SampleCharacter.qsx.json').write_bytes(qsx.dump(ch))

    # Mock VaM folder with a VAR containing the appearance preset, custom morphs and textures.
    vam = out / 'SampleVaM'; (vam / 'AddonPackages').mkdir(parents=True, exist_ok=True)
    mdir = 'Custom/Atom/Person/Morphs/female/QuestSandbox/'; tdir = 'Custom/Atom/Person/Textures/QuestSandbox/'
    preset = {'setUnlistedParamsToDefault': 'true', 'storables': [
        {'id': 'geometry', 'character': 'Female 1',
         'morphs': [{'uid': 'SELF:/' + mdir + 'QS Broad Shoulders.vmi', 'name': 'QS Broad Shoulders', 'value': str(shoulders_value)},
                    {'uid': 'Body Tone', 'name': 'Body Tone', 'value': '0.3'}],
         'clothing': [{'id': 'SELF:/Custom/Clothing/Female/QuestSandbox/Shirt/Shirt.vam', 'enabled': 'true'}],
         'hair': [{'id': 'SELF:/Custom/Hair/Female/QuestSandbox/Cards/Cards.vam', 'enabled': 'true'}]},
        {'id': 'textures', 'faceDiffuseUrl': 'SELF:/' + tdir + 'face_d.png', 'torsoDiffuseUrl': 'SELF:/' + tdir + 'torso_d.png',
         'limbsDiffuseUrl': 'SELF:/' + tdir + 'limbs_d.png', 'faceNormalUrl': 'SELF:/' + tdir + 'missing_n.png'},
        {'id': 'skin', 'Gloss': '6'}]}
    with zipfile.ZipFile(vam / 'AddonPackages' / 'QuestSandbox.SampleCharacter.1.var', 'w', zipfile.ZIP_DEFLATED) as z:
        z.writestr('meta.json', json.dumps({'licenseType': 'CC BY', 'creatorName': 'QuestSandbox', 'packageName': 'SampleCharacter',
                                            'description': 'Original procedural test character', 'dependencies': {}}))
        z.writestr('Custom/Atom/Person/Appearance/QuestSandbox/Sample.vap', json.dumps(preset, indent=1))
        for name, d in morphs.items():
            idx, dd = sparse(d)
            z.writestr(mdir + name + '.vmi', json.dumps({'id': name, 'displayName': name, 'group': 'Morph' if 'Shoulders' in name else 'Pose/Expressions',
                                                         'region': 'Body' if 'Shoulders' in name else 'Expressions', 'numDeltas': int(len(idx)), 'formulas': []}))
            z.writestr(mdir + name + '.vmb', write_vmb(idx, dd))
        for n in ('Face', 'Torso', 'Limbs'):
            z.writestr(tdir + n.lower() + '_d.png', tex[n]['diffuse'])
    print(out)


if __name__ == '__main__':
    main(sys.argv[1] if len(sys.argv) > 1 else 'build/vam-sample')
