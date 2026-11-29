"""Minimal glTF 2.0 binary writer/reader for converted characters.

Input data is in Unity space (left-handed, +Y up, metres). glTF is right-handed; glTFast (used
by the Quest APK) converts back by negating X, so the writer negates X on positions, normals,
translations and morph deltas, maps quaternions (x,y,z,w)->(x,-y,-z,w) and reverses triangle
winding. A round trip through glTFast therefore restores the original Unity coordinates.
"""
import json, struct
from dataclasses import dataclass, field

import numpy as np

FLIP = np.array([-1.0, 1.0, 1.0])


def q_unity_to_gltf(q):
    x, y, z, w = q
    return np.array([x, -y, -z, w], np.float64)


def quat_matrix(q):
    x, y, z, w = q
    return np.array([[1 - 2 * (y * y + z * z), 2 * (x * y - z * w), 2 * (x * z + y * w)],
                     [2 * (x * y + z * w), 1 - 2 * (x * x + z * z), 2 * (y * z - x * w)],
                     [2 * (x * z - y * w), 2 * (y * z + x * w), 1 - 2 * (x * x + y * y)]])


def quat_mul(a, b):
    ax, ay, az, aw = a; bx, by, bz, bw = b
    return np.array([aw * bx + ax * bw + ay * bz - az * by, aw * by - ax * bz + ay * bw + az * bx,
                     aw * bz + ax * by - ay * bx + az * bw, aw * bw - ax * bx - ay * by - az * bz])


def quat_inv(q):
    return np.array([-q[0], -q[1], -q[2], q[3]]) / max(np.dot(q, q), 1e-12)


def quat_rotate(q, v):
    return quat_matrix(q) @ v


@dataclass
class WMaterial:
    name: str
    base_color: tuple = (1, 1, 1, 1)
    base_image: tuple = None     # (bytes, mime)
    normal_image: tuple = None
    roughness: float = 0.6
    metallic: float = 0.0
    alpha_mode: str = 'OPAQUE'
    alpha_cutoff: float = 0.5
    double_sided: bool = False


@dataclass
class WMesh:
    name: str
    positions: np.ndarray            # (M,3) unity
    normals: np.ndarray
    uv: np.ndarray
    primitives: list                 # [(material_index, triangles (K,3))]
    joints: np.ndarray = None        # (M,4)
    weights: np.ndarray = None
    targets: list = field(default_factory=list)   # [(name, deltas (M,3) unity)]


@dataclass
class WBone:
    name: str
    parent: int
    position: np.ndarray   # unity world
    rotation: np.ndarray   # unity world x,y,z,w


class _Buf:
    def __init__(self):
        self.data = bytearray(); self.views = []; self.accessors = []

    def view(self, raw, target=None):
        while len(self.data) % 4:
            self.data.append(0)
        v = {'buffer': 0, 'byteOffset': len(self.data), 'byteLength': len(raw)}
        if target:
            v['target'] = target
        self.data += raw; self.views.append(v)
        return len(self.views) - 1

    def accessor(self, arr, ctype, kind, target=None, minmax=False):
        arr = np.ascontiguousarray(arr)
        a = {'bufferView': self.view(arr.tobytes(), target), 'componentType': ctype, 'count': int(arr.shape[0]), 'type': kind}
        if minmax:
            a['min'] = arr.min(axis=0).tolist() if arr.ndim > 1 else [float(arr.min())]
            a['max'] = arr.max(axis=0).tolist() if arr.ndim > 1 else [float(arr.max())]
        self.accessors.append(a)
        return len(self.accessors) - 1


def write_glb(path, meshes, bones, materials, generator='Quest Sandbox VaM converter', extras=None):
    buf = _Buf()
    nodes = [{'name': 'Character', 'children': []}]
    # Skeleton: local transforms computed in Unity space, then converted.
    bone_nodes = []
    for i, b in enumerate(bones):
        if b.parent >= 0:
            pp, pr = bones[b.parent].position, bones[b.parent].rotation
            lp = quat_rotate(quat_inv(pr), np.asarray(b.position) - pp); lr = quat_mul(quat_inv(pr), b.rotation)
        else:
            lp, lr = np.asarray(b.position, np.float64), np.asarray(b.rotation, np.float64)
        lr = lr / np.linalg.norm(lr)
        nodes.append({'name': b.name, 'translation': (lp * FLIP).tolist(), 'rotation': q_unity_to_gltf(lr).tolist()})
        bone_nodes.append(len(nodes) - 1)
    for i, b in enumerate(bones):
        if b.parent >= 0:
            nodes[bone_nodes[b.parent]].setdefault('children', []).append(bone_nodes[i])
        else:
            nodes[0]['children'].append(bone_nodes[i])
    skin = None
    if bones:
        ibm = []
        for b in bones:
            m = np.eye(4)
            m[:3, :3] = quat_matrix(q_unity_to_gltf(np.asarray(b.rotation) / np.linalg.norm(b.rotation)))
            m[:3, 3] = np.asarray(b.position) * FLIP
            ibm.append(np.linalg.inv(m).T.reshape(-1))  # glTF matrices are column-major
        skin = {'joints': bone_nodes, 'inverseBindMatrices': buf.accessor(np.array(ibm, np.float32), 5126, 'MAT4'), 'skeleton': bone_nodes[0]}
    images, textures = [], []

    def texture(img):
        if not img:
            return None
        data, mime = img
        images.append({'bufferView': buf.view(data), 'mimeType': mime})
        textures.append({'source': len(images) - 1, 'sampler': 0})
        return len(textures) - 1

    gl_materials = []
    for m in materials:
        pbr = {'baseColorFactor': [float(c) for c in m.base_color], 'metallicFactor': float(m.metallic), 'roughnessFactor': float(m.roughness)}
        t = texture(m.base_image)
        if t is not None:
            pbr['baseColorTexture'] = {'index': t}
        gm = {'name': m.name, 'pbrMetallicRoughness': pbr, 'alphaMode': m.alpha_mode, 'doubleSided': bool(m.double_sided)}
        if m.alpha_mode == 'MASK':
            gm['alphaCutoff'] = float(m.alpha_cutoff)
        n = texture(m.normal_image)
        if n is not None:
            gm['normalTexture'] = {'index': n}
        gl_materials.append(gm)
    gl_meshes = []
    for mesh in meshes:
        pos = (mesh.positions * FLIP).astype(np.float32)
        attrs = {'POSITION': buf.accessor(pos, 5126, 'VEC3', 34962, True)}
        if mesh.normals is not None:
            nrm = (mesh.normals * FLIP).astype(np.float32)
            nrm /= np.maximum(np.linalg.norm(nrm, axis=1, keepdims=True), 1e-12)
            attrs['NORMAL'] = buf.accessor(nrm, 5126, 'VEC3', 34962)
        if mesh.uv is not None:
            uv = np.array(mesh.uv, np.float32, copy=True); uv[:, 1] = 1.0 - uv[:, 1]   # Unity UV origin bottom-left, glTF top-left
            attrs['TEXCOORD_0'] = buf.accessor(uv, 5126, 'VEC2', 34962)
        if mesh.joints is not None and skin:
            attrs['JOINTS_0'] = buf.accessor(mesh.joints.astype(np.uint16), 5123, 'VEC4', 34962)
            w = mesh.weights.astype(np.float32); w /= np.maximum(w.sum(1, keepdims=True), 1e-12)
            attrs['WEIGHTS_0'] = buf.accessor(w, 5126, 'VEC4', 34962)
        targets = [{'POSITION': buf.accessor((d * FLIP).astype(np.float32), 5126, 'VEC3', None, True)} for _, d in mesh.targets]
        prims = []
        for mat, tri in mesh.primitives:
            tri = np.asarray(tri).reshape(-1, 3)[:, [0, 2, 1]]
            ctype, dt = (5125, np.uint32) if len(pos) > 65535 else (5123, np.uint16)
            p = {'attributes': attrs, 'indices': buf.accessor(tri.reshape(-1).astype(dt), ctype, 'SCALAR', 34963), 'mode': 4}
            if mat >= 0:
                p['material'] = mat
            if targets:
                p['targets'] = targets
            prims.append(p)
        gm = {'name': mesh.name, 'primitives': prims}
        if mesh.targets:
            gm['weights'] = [0.0] * len(mesh.targets); gm['extras'] = {'targetNames': [n for n, _ in mesh.targets]}
        gl_meshes.append(gm)
        node = {'name': mesh.name, 'mesh': len(gl_meshes) - 1}
        if skin and mesh.joints is not None:
            node['skin'] = 0
        nodes.append(node); nodes[0]['children'].append(len(nodes) - 1)
    doc = {'asset': {'version': '2.0', 'generator': generator}, 'scene': 0, 'scenes': [{'nodes': [0]}], 'nodes': nodes,
           'meshes': gl_meshes, 'materials': gl_materials, 'buffers': [{'byteLength': 0}], 'bufferViews': buf.views, 'accessors': buf.accessors}
    if skin:
        doc['skins'] = [skin]
    if images:
        doc['images'] = images; doc['textures'] = textures
        doc['samplers'] = [{'magFilter': 9729, 'minFilter': 9987, 'wrapS': 10497, 'wrapT': 10497}]
    if extras:
        doc['asset']['extras'] = extras
    while len(buf.data) % 4:
        buf.data.append(0)
    doc['buffers'][0]['byteLength'] = len(buf.data)
    js = json.dumps(doc, separators=(',', ':')).encode('utf-8')
    js += b' ' * (-len(js) % 4)
    total = 12 + 8 + len(js) + 8 + len(buf.data)
    with open(path, 'wb') as f:
        f.write(struct.pack('<III', 0x46546C67, 2, total) + struct.pack('<II', len(js), 0x4E4F534A) + js + struct.pack('<II', len(buf.data), 0x004E4942) + bytes(buf.data))
    return total


# ---------------------------------------------------------------- reader (validation)
_DT = {5120: np.int8, 5121: np.uint8, 5122: np.int16, 5123: np.uint16, 5125: np.uint32, 5126: np.float32}
_N = {'SCALAR': 1, 'VEC2': 2, 'VEC3': 3, 'VEC4': 4, 'MAT4': 16}


def read_glb(path):
    with open(path, 'rb') as fh:
        data = fh.read()
    jl, _ = struct.unpack_from('<II', data, 12)
    doc = json.loads(data[20:20 + jl])
    bl, _ = struct.unpack_from('<II', data, 20 + jl)
    binary = data[28 + jl:28 + jl + bl]

    def acc(i):
        a = doc['accessors'][i]; v = doc['bufferViews'][a['bufferView']]
        n = _N[a['type']]
        arr = np.frombuffer(binary, _DT[a['componentType']], a['count'] * n, v.get('byteOffset', 0) + a.get('byteOffset', 0))
        return arr.reshape(a['count'], n) if n > 1 else arr
    return doc, acc


def unity_meshes(path):
    """Decode meshes back to Unity space (as glTFast would): [(name, positions, triangles, uv, joints, weights)]."""
    doc, acc = read_glb(path)
    out = []
    for m in doc.get('meshes', []):
        for p in m['primitives']:
            a = p['attributes']
            pos = acc(a['POSITION']).astype(np.float64) * FLIP
            tri = acc(p['indices']).reshape(-1, 3)[:, [0, 2, 1]].astype(np.int64)
            uv = acc(a['TEXCOORD_0']).astype(np.float64).copy() if 'TEXCOORD_0' in a else None
            if uv is not None:
                uv[:, 1] = 1 - uv[:, 1]
            j = acc(a['JOINTS_0']) if 'JOINTS_0' in a else None
            w = acc(a['WEIGHTS_0']) if 'WEIGHTS_0' in a else None
            out.append((m['name'], pos, tri, uv, j, w, p.get('material', -1)))
    return doc, out
