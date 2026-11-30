"""QSX: character export format written by the QuestExport VaM plugin (see docs/QSX_FORMAT.md).

One JSON document; binary arrays are base64 little-endian float32/int32. Space: Unity world
(left-handed, Y up, metres) at the bind ("reset") pose.
"""
import base64, json, pathlib
from dataclasses import dataclass, field

import numpy as np


def f32(s, cols):
    return np.frombuffer(base64.b64decode(s), '<f4').reshape(-1, cols).astype(np.float32) if s else None


def i32(s):
    return np.frombuffer(base64.b64decode(s), '<i4').astype(np.int64) if s else None


def b64(a, dtype):
    return base64.b64encode(np.ascontiguousarray(a, dtype=dtype).tobytes()).decode('ascii')


@dataclass(eq=False)   # identity equality: fields hold numpy arrays (== on them raised 'operands could not be broadcast')
class QMaterial:
    name: str
    shader: str = ''
    textures: dict = field(default_factory=dict)   # slot -> PNG bytes
    texture_urls: dict = field(default_factory=dict)  # slot -> VaM url (direct path)
    color: tuple = (1, 1, 1, 1)
    gloss: float = None
    alpha_adjust: float = None
    render_queue: int = 2000


@dataclass(eq=False)   # identity equality: fields hold numpy arrays (== on them raised 'operands could not be broadcast')
class QMesh:
    name: str
    kind: str
    vertices: np.ndarray
    uv: np.ndarray
    normals: np.ndarray = None
    submeshes: list = field(default_factory=list)   # [(material_index, triangles (K,3))]
    base_morphed: np.ndarray = None
    base_neutral: np.ndarray = None
    uv_neutral: np.ndarray = None
    to_world: np.ndarray = None
    joints: np.ndarray = None   # (M,4)
    weights: np.ndarray = None  # (M,4)
    morph_targets: list = field(default_factory=list)  # [(name, deltas (M,3))]
    weight_source: str = ''


@dataclass(eq=False)   # identity equality: fields hold numpy arrays (== on them raised 'operands could not be broadcast')
class QBone:
    name: str
    parent: int
    position: np.ndarray
    rotation: np.ndarray  # x,y,z,w (Unity)


@dataclass(eq=False)   # identity equality: fields hold numpy arrays (== on them raised 'operands could not be broadcast')
class QCharacter:
    source: str
    atom: str = 'Person'
    exporter: str = ''
    bones: list = field(default_factory=list)
    meshes: list = field(default_factory=list)
    materials: list = field(default_factory=list)
    notes: list = field(default_factory=list)

    @property
    def body(self):
        bodies = [m for m in self.meshes if m.kind == 'body' and (m.base_morphed is not None or m.base_neutral is not None)]
        return bodies[0] if bodies else next((m for m in self.meshes if m.kind == 'body'), None)


def _num(v, default=None):
    """VaM's SimpleJSON writes numbers as strings ("0.5"); accept both, None/empty -> default."""
    if v is None or v == '':
        return default
    try:
        return float(v)
    except (TypeError, ValueError):
        return default


def _sidecar(base_dir, name):
    """Reads a texture file written next to the export. Only a plain file name in the same folder."""
    if base_dir is None:
        raise ValueError('This export references texture files; load it from its file path')
    if name != pathlib.PurePath(name).name or name.startswith('.') or not name.lower().endswith('.png'):
        raise ValueError(f'Unsafe texture file reference in export: {name!r}')
    f = base_dir / name
    if not f.is_file():
        raise ValueError(f'Texture file missing next to the export: {name}')
    return f.read_bytes()


def load(path_or_bytes):
    if isinstance(path_or_bytes, (str, pathlib.Path)):
        raw = pathlib.Path(path_or_bytes).read_bytes(); src = str(path_or_bytes)
    else:
        raw = path_or_bytes; src = 'memory'
    doc = json.loads(raw.decode('utf-8-sig'))
    base_dir = pathlib.Path(path_or_bytes).parent if isinstance(path_or_bytes, (str, pathlib.Path)) else None
    if doc.get('format') != 'qsx':
        raise ValueError('Not a QSX export (missing "format": "qsx")')
    if int(doc.get('version', 0)) != 1:
        raise ValueError(f'Unsupported QSX version {doc.get("version")}')
    ch = QCharacter(source=src, atom=doc.get('atom', 'Person'), exporter=doc.get('exporter', ''), notes=list(doc.get('notes', [])))
    for b in doc.get('bones', []):
        ch.bones.append(QBone(b['name'], int(b.get('parent', -1)), np.array(b['position'], np.float64), np.array(b['rotation'], np.float64)))
    for m in doc.get('materials', []):
        tex = {k: base64.b64decode(v) for k, v in (m.get('textures_png_base64') or {}).items() if v}
        for k, name in (m.get('textures_png_files') or {}).items():   # QuestExport 1.3+: PNG files next to the .qsx.json
            if name and k not in tex:
                tex[k] = _sidecar(base_dir, name)
        ch.materials.append(QMaterial(m.get('name', 'material'), m.get('shader', ''), tex, dict(m.get('texture_urls') or {}),
                                      tuple(_num(x, 1.0) for x in (m.get('color') or (1, 1, 1, 1))), _num(m.get('gloss')),
                                      _num(m.get('alpha_adjust')), int(_num(m.get('render_queue'), 2000))))
    for m in doc.get('meshes', []):
        v = f32(m['vertices'], 3)
        uv = f32(m.get('uv'), 2)
        if uv is None or len(uv) != len(v):
            uv = np.zeros((len(v), 2), np.float32)
        q = QMesh(m.get('name', 'mesh'), m.get('kind', 'body'), v, uv, f32(m.get('normals'), 3))
        for s in m.get('submeshes', []):
            tri = i32(s['triangles']).reshape(-1, 3)
            if tri.size and (tri.max() >= len(v) or tri.min() < 0):
                raise ValueError(f'{q.name}: triangle index out of range')
            q.submeshes.append((int(s.get('material', -1)), tri))
        q.base_morphed = f32(m.get('base_vertices_morphed'), 3)
        q.base_neutral = f32(m.get('base_vertices_neutral'), 3)
        q.uv_neutral = f32(m.get('uv_vertices_neutral'), 3)
        if m.get('to_world'):
            q.to_world = np.array(m['to_world'], np.float64).reshape(4, 4, order='F')  # Unity Matrix4x4 index order is column-major
        if m.get('joints') and m.get('weights'):
            q.joints = i32(m['joints']).reshape(-1, 4); q.weights = f32(m['weights'], 4); q.weight_source = 'exported'
        for t in m.get('morph_targets', []):
            idx = i32(t['indices']); d = f32(t['deltas'], 3)
            full = np.zeros_like(v); full[idx] = d
            q.morph_targets.append((t['name'], full))
        ch.meshes.append(q)
    if not ch.meshes:
        raise ValueError('QSX contains no meshes')
    return ch


def dump(ch):
    """Serialize (used for the synthetic sample and tests; the VaM plugin writes the same layout)."""
    doc = {'format': 'qsx', 'version': 1, 'exporter': ch.exporter or 'qsx.py', 'atom': ch.atom, 'units': 'meters', 'space': 'unity-world', 'notes': ch.notes,
           'bones': [{'name': b.name, 'parent': b.parent, 'position': list(map(float, b.position)), 'rotation': list(map(float, b.rotation))} for b in ch.bones],
           'materials': [], 'meshes': []}
    for m in ch.materials:
        doc['materials'].append({'name': m.name, 'shader': m.shader, 'color': list(m.color), 'gloss': m.gloss, 'render_queue': m.render_queue,
                                 'textures_png_base64': {k: base64.b64encode(v).decode('ascii') for k, v in m.textures.items()},
                                 'texture_urls': m.texture_urls})
    for q in ch.meshes:
        o = {'name': q.name, 'kind': q.kind, 'vertices': b64(q.vertices, '<f4'), 'uv': b64(q.uv, '<f4'),
             'submeshes': [{'material': mi, 'triangles': b64(t.reshape(-1), '<i4')} for mi, t in q.submeshes]}
        if q.normals is not None: o['normals'] = b64(q.normals, '<f4')
        if q.base_morphed is not None: o['base_vertices_morphed'] = b64(q.base_morphed, '<f4')
        if q.base_neutral is not None: o['base_vertices_neutral'] = b64(q.base_neutral, '<f4')
        if q.uv_neutral is not None: o['uv_vertices_neutral'] = b64(q.uv_neutral, '<f4')
        if q.to_world is not None: o['to_world'] = list(map(float, q.to_world.reshape(-1, order='F')))
        if q.joints is not None and q.weight_source == 'exported':
            o['joints'] = b64(q.joints.reshape(-1), '<i4'); o['weights'] = b64(q.weights, '<f4')
        doc['meshes'].append(o)
    return json.dumps(doc).encode('utf-8')
