"""VaM morph files: .vmi (JSON metadata/formulas) and .vmb (binary vertex deltas).

VMB layout (little endian): int32 count, then count records of (int32 vertex, float32 dx, dy, dz).
Deltas index the *base* (welded) vertices of the character mesh, in the same space as the base
vertices exported by the QuestExport plugin. The reader validates the length against the count.
"""
import json, struct
from dataclasses import dataclass, field

import numpy as np


@dataclass
class Morph:
    name: str
    region: str = ''
    group: str = ''
    indices: np.ndarray = field(default_factory=lambda: np.zeros(0, np.int32))
    deltas: np.ndarray = field(default_factory=lambda: np.zeros((0, 3), np.float32))
    formulas: list = field(default_factory=list)   # [{'targetType','target','multiplier'}]
    is_pose_morph: bool = False


def read_vmb(data):
    if len(data) < 4:
        raise ValueError('VMB too short')
    (count,) = struct.unpack_from('<i', data, 0)
    if count < 0 or len(data) != 4 + count * 16:
        raise ValueError(f'VMB size mismatch: header says {count} deltas, file has {len(data)} bytes (expected {4 + max(count, 0) * 16})')
    rec = np.frombuffer(data, dtype=np.dtype([('v', '<i4'), ('d', '<f4', 3)]), count=count, offset=4)
    return rec['v'].astype(np.int32), rec['d'].astype(np.float32)


def write_vmb(indices, deltas):
    indices = np.asarray(indices, np.int32); deltas = np.asarray(deltas, np.float32)
    rec = np.zeros(len(indices), dtype=np.dtype([('v', '<i4'), ('d', '<f4', 3)]))
    rec['v'] = indices; rec['d'] = deltas
    return struct.pack('<i', len(indices)) + rec.tobytes()


def read_vmi(data):
    if isinstance(data, (bytes, bytearray)):
        data = data.decode('utf-8-sig')
    j = json.loads(data)
    return Morph(name=j.get('displayName') or j.get('id') or 'morph', region=j.get('region', ''), group=j.get('group', ''),
                 formulas=j.get('formulas', []) or [], is_pose_morph=str(j.get('isPoseControl', 'false')).lower() == 'true')


def load_morph(vmi_bytes, vmb_bytes):
    m = read_vmi(vmi_bytes)
    if vmb_bytes is not None:
        m.indices, m.deltas = read_vmb(vmb_bytes)
    return m


def resolve_values(settings, morphs):
    """Propagate MorphValue formulas one level deep (VaM evaluates linked morph values this way).
    settings: {name: value}; morphs: {name: Morph}. Returns (values, unsupported_formula_notes)."""
    values = dict(settings); notes = []
    for name, value in settings.items():
        m = morphs.get(name)
        if not m:
            continue
        for f in m.formulas:
            t = f.get('targetType', '')
            if t == 'MorphValue':
                tgt = f.get('target', '')
                values[tgt] = values.get(tgt, 0.0) + value * float(f.get('multiplier', 1))
            elif t:
                notes.append(f'{name}: formula {t} on {f.get("target", "?")} not applied offline (needs plugin export)')
    return values, notes


def apply_morphs(base_vertices, morphs, values):
    """base_vertices: (N,3) float32. Returns morphed copy and report rows."""
    out = np.array(base_vertices, dtype=np.float32, copy=True)
    report = []
    n = len(out)
    for name, value in values.items():
        m = morphs.get(name)
        if m is None or abs(value) < 1e-7:
            continue
        if len(m.indices) and (m.indices.max() >= n or m.indices.min() < 0):
            report.append({'morph': name, 'value': value, 'status': 'rejected', 'reason': f'vertex index {int(m.indices.max())} outside base mesh of {n} vertices (different topology)'})
            continue
        np.add.at(out, m.indices, m.deltas * value)
        report.append({'morph': name, 'value': value, 'status': 'applied', 'deltas': int(len(m.indices))})
    return out, report
