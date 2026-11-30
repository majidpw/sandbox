"""Parse VaM appearance presets (.vap), legacy appearance JSON and scene JSON into one model.

Only data is read. Plugin scripts referenced by a scene/preset are listed, never loaded.
"""
import json, re
from dataclasses import dataclass, field

TEXTURE_KEY = re.compile(r'^(?P<region>face|torso|limbs|genitals|lips|eyes?|lashes|tear|nails)(?P<kind>Diffuse|Specular|Gloss|Normal|Decal|Detail)Url$', re.I)


@dataclass
class MorphSetting:
    uid: str            # built-in display name, or a URL to a .vmi file
    name: str
    value: float

    @property
    def is_custom(self):
        return self.uid.lower().endswith('.vmi')


@dataclass
class ItemRef:
    id: str             # clothing/hair item reference (URL to .vam, or built-in name)
    enabled: bool = True
    internal_id: str = ''

    @property
    def is_custom(self):
        return self.id.lower().endswith(('.vam', '.vaj', '.vab'))


@dataclass
class Appearance:
    source: str
    character: str = ''                       # base character, e.g. "Female 1" (Genesis 2 based)
    gender: str = 'female'
    morphs: list = field(default_factory=list)
    clothing: list = field(default_factory=list)
    hair: list = field(default_factory=list)
    textures: dict = field(default_factory=dict)    # region -> kind -> url
    materials: dict = field(default_factory=dict)   # storable id -> {param: value}
    plugins: list = field(default_factory=list)     # listed only, never executed
    unknown_storables: list = field(default_factory=list)

    def summary(self):
        return {'character': self.character, 'gender': self.gender,
                'morphs': len(self.morphs), 'morphs_nonzero': sum(1 for m in self.morphs if abs(m.value) > 1e-6),
                'custom_morphs': sum(1 for m in self.morphs if m.is_custom),
                'clothing': [c.id for c in self.clothing if c.enabled], 'hair': [h.id for h in self.hair if h.enabled],
                'texture_slots': sum(len(v) for v in self.textures.values()), 'plugins_listed_not_run': self.plugins}


def _f(v, default=0.0):
    try:
        return float(v)
    except (TypeError, ValueError):
        return default


def _b(v):
    return str(v).lower() not in ('false', '0', 'no', '')


MATERIAL_STORABLES = ('skin', 'skinmaterials', 'irises', 'sclera', 'lacrimals', 'cornea', 'eyelashes', 'teeth', 'tongue', 'mouth', 'eyereflection')


def parse_appearance(data, source='preset', atom_id=None):
    """data: bytes/str/dict of a .vap, appearance .json or scene .json."""
    if isinstance(data, (bytes, bytearray)):
        data = data.decode('utf-8-sig')
    doc = json.loads(data) if isinstance(data, str) else data
    if not isinstance(doc, dict):
        raise ValueError('Not a VaM JSON document')
    storables = doc.get('storables')
    if storables is None and 'atoms' in doc:
        persons = [a for a in doc['atoms'] if a.get('type') == 'Person']
        if atom_id:
            persons = [a for a in persons if a.get('id') == atom_id] or persons
        if not persons:
            raise ValueError('Scene contains no Person atom')
        storables = persons[0].get('storables', [])
    if storables is None:
        raise ValueError('No storables found: not an appearance preset or scene')
    app = Appearance(source=source)
    for s in storables:
        sid = str(s.get('id', ''))
        low = sid.lower()
        if low == 'geometry':
            app.character = s.get('character', app.character)
            if 'male' in app.character.lower() and 'female' not in app.character.lower():
                app.gender = 'male'
            for m in s.get('morphs', []):
                uid = m.get('uid') or m.get('name') or ''
                app.morphs.append(MorphSetting(uid, m.get('name', uid), _f(m.get('value'))))
            for c in s.get('clothing', []):
                app.clothing.append(ItemRef(c.get('id', ''), _b(c.get('enabled', 'true')), c.get('internalId', '')))
            for h in s.get('hair', []):
                app.hair.append(ItemRef(h.get('id', ''), _b(h.get('enabled', 'true')), h.get('internalId', '')))
        elif low == 'textures':
            for k, v in s.items():
                m = TEXTURE_KEY.match(k)
                if m and v:
                    app.textures.setdefault(m.group('region').lower(), {})[m.group('kind').lower()] = v
        elif low in MATERIAL_STORABLES or low.endswith('materials'):
            app.materials[sid] = {k: v for k, v in s.items() if k != 'id'}
        elif low == 'pluginmanager' or 'plugins' in s:
            app.plugins += [str(p) for p in (s.get('plugins') or {}).values()]
        elif sid:
            app.unknown_storables.append(sid)
    return app
