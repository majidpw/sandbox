"""AI character creator (VaM route).

Describe a character in words -> an AI picks a starting look, skin, hair, clothing and morph values
*only from what is installed in the user's VaM* -> a normal VaM appearance preset is written to
Custom/Atom/Person/Appearance/QuestSandboxAI/ -> the usual automatic VaM export + Quest GLB conversion.

The AI never invents assets: every id it returns is checked against the scanned catalog and
anything unknown is dropped. Backends: the Claude API (user's own API key) or a local model server
on the PC (Ollama, or any server with an OpenAI-style /v1/chat/completions endpoint such as LM Studio).
"""
import json, pathlib, re, urllib.error, urllib.request
from dataclasses import dataclass, field

from .vamfs import VaMFileSystem, parse_var_name

APPEARANCE_DIR = pathlib.PurePosixPath('Custom/Atom/Person/Appearance/QuestSandboxAI')
DEFAULT_CLAUDE_MODEL = 'claude-opus-5-5'
DEFAULT_LOCAL_URL = 'http://127.0.0.1:11434'   # Ollama
MAX_MORPHS_IN_PROMPT = {'claude': 2500, 'local': 400}
# Two AI slots: 'text' (no picture) and 'vision' (picture attached). type: 'local' (Ollama, or an
# OpenAI-style server when the URL ends in /v1) or 'claude'. Both editable in the GUI / CLI.
DEFAULT_SLOTS = {'text': {'type': 'local', 'url': DEFAULT_LOCAL_URL, 'model': 'qwen36:latest'},
                 'vision': {'type': 'local', 'url': DEFAULT_LOCAL_URL, 'model': 'huihui_ai/qwen3-vl-abliterated:30b'}}


class CreatorError(Exception):
    pass


@dataclass
class Catalog:
    morphs: list = field(default_factory=list)     # {id, name, group, min, max}
    clothing: list = field(default_factory=list)   # {id, name, tags}
    hair: list = field(default_factory=list)       # {id, name, tags}
    looks: list = field(default_factory=list)      # {id, name}  appearance presets
    skins: list = field(default_factory=list)      # {id, name}  skin presets

    def ids(self, kind):
        return {x['id'] for x in getattr(self, kind)}

    def summary(self):
        return {k: len(getattr(self, k)) for k in ('looks', 'skins', 'hair', 'clothing', 'morphs')}


# ------------------------------------------------------------------ scan
def _json(data):
    try:
        return json.loads(data.decode('utf-8-sig') if isinstance(data, (bytes, bytearray)) else data)
    except (ValueError, UnicodeDecodeError):
        return {}


def _classify(path, gender):
    p = path.replace('\\', '/').lower()
    g = f'/{gender}/'
    if p.endswith('.vmi') and '/custom/atom/person/morphs/' in '/' + p and g in p:
        return 'morphs'
    if p.endswith('.vam') and p.startswith(f'custom/clothing/{gender}/'):
        return 'clothing'
    if p.endswith('.vam') and p.startswith(f'custom/hair/{gender}/'):
        return 'hair'
    if p.endswith('.vap') and p.startswith('custom/atom/person/appearance/'):
        return 'looks'
    if p.endswith('.vap') and p.startswith('custom/atom/person/skin/'):
        return 'skins'
    return None


def _entry(kind, ident, inner, read):
    stem = pathlib.PurePosixPath(inner).stem
    if kind == 'morphs':
        d = _json(read())
        return {'id': ident, 'name': d.get('displayName') or d.get('id') or stem, 'group': d.get('region') or d.get('group') or '',
                'min': float(d.get('min', 0) or 0), 'max': float(d.get('max', 1) or 1)}
    if kind in ('clothing', 'hair'):
        d = _json(read())
        tags = d.get('tags') or ''
        return {'id': ident, 'name': d.get('displayName') or stem, 'tags': tags if isinstance(tags, str) else ','.join(tags)}
    return {'id': ident, 'name': stem}


def scan(vam_root, gender='female', progress=None):
    """Lists the looks, skins, hair, clothing and custom morphs available in the VaM folder
    (newest version of each package, plus loose files under Custom/)."""
    say = progress or (lambda m: None)
    fs = VaMFileSystem(vam_root)
    cat = Catalog()
    for versions in fs.packages.values():
        pkg = versions[max(versions)]
        try:
            names = pkg.names()
        except Exception as e:  # broken zip: skip, keep scanning
            say(f'Skipped {pkg.path.name}: {e}'); continue
        for inner in names:
            kind = _classify(inner, gender)
            if not kind:
                continue
            try:
                getattr(cat, kind).append(_entry(kind, f'{pkg.id}:/{inner}', inner, lambda: pkg.read(inner, limit=4 * 1024 * 1024)))
            except Exception:
                continue
        pkg.close()
    custom = fs.root / 'Custom'
    if custom.is_dir():
        for f in custom.rglob('*'):
            if not f.is_file():
                continue
            rel = f.relative_to(fs.root).as_posix()
            kind = _classify(rel, gender)
            if kind and not rel.lower().startswith(APPEARANCE_DIR.as_posix().lower()):
                try:
                    getattr(cat, kind).append(_entry(kind, rel, rel, f.read_bytes))
                except Exception:
                    continue
    say('Found ' + ', '.join(f'{n} {k}' for k, n in cat.summary().items()))
    return cat


# ------------------------------------------------------------------ plan
PLAN_SCHEMA = {
    'type': 'object',
    'properties': {
        'name': {'type': 'string', 'description': 'Short file-friendly name for the character'},
        'refusal': {'type': 'string', 'description': 'Empty, or why the request cannot be made'},
        'picture_kind': {'type': 'string', 'enum': ['none', 'fictional', 'photo'],
                         'description': 'none (no picture), fictional (art/anime/game/CGI/AI character) or photo (real person)'},
        'base_look': {'type': 'string', 'description': 'Id of the appearance preset to start from, or empty'},
        'skin': {'type': 'string', 'description': 'Id of a skin preset, or empty to keep the base skin'},
        'hair': {'type': 'array', 'items': {'type': 'string'}},
        'clothing': {'type': 'array', 'items': {'type': 'string'}},
        'morphs': {'type': 'array', 'items': {'type': 'object', 'properties': {'id': {'type': 'string'}, 'value': {'type': 'number'}},
                                              'required': ['id', 'value'], 'additionalProperties': False}},
        'notes': {'type': 'string', 'description': 'One or two sentences on the choices'},
    },
    'required': ['name', 'refusal', 'picture_kind', 'base_look', 'skin', 'hair', 'clothing', 'morphs', 'notes'],
    'additionalProperties': False,
}

SYSTEM = """You design characters for a personal VR posing app from parts the user already owns in Virt-A-Mate.
Pick ONLY ids that appear in the catalog below; never invent ids. Choose:
- base_look: the appearance preset closest to the description (or empty for the default character);
- skin: a skin preset that matches skin tone/complexion if one fits (or empty);
- hair and clothing items that match the description (an outfit normally needs a top and bottom or a dress, plus shoes if listed);
- morphs: only those that clearly serve the description, values within each morph's [min,max] (usually 0..1), at most 60.
Rules: characters are adults; fully clothed unless the user asks only for underwear/swimwear-style items from the catalog;
never reproduce the likeness of a real, identifiable person. If the request breaks these rules, set refusal and leave the rest empty.
Reference pictures: first decide whether the picture shows a FICTIONAL character (illustration, anime, game or CGI character,
AI-generated original person) or a PHOTO of a real person.
- Fictional character: match it as closely as the catalog allows - face shape, eyes, nose, lips, jaw, cheeks and brows through the
  face morphs (use as many as help, values judged from the picture), plus hair, colours, outfit, body proportions and skin tone.
- Photo of a real person (including an actor playing a role): use it only as a style reference (clothing, colours, hairstyle,
  general body type, skin tone); never try to recreate that person's face or identity.
If the character is, or appears to be, under 18, set refusal. Say in notes which case you assumed.
Return JSON matching the schema."""


def catalog_text(cat, limit_morphs):
    def lines(items, extra):
        return '\n'.join(f"{x['id']} | {x['name']}" + (f" | {extra(x)}" if extra(x) else '') for x in items)
    morphs = sorted(cat.morphs, key=lambda m: (m['group'], m['name']))[:limit_morphs]
    return ('\n\n# Appearance presets (base_look)\n' + lines(cat.looks, lambda x: '') +
            '\n\n# Skin presets (skin)\n' + lines(cat.skins, lambda x: '') +
            '\n\n# Hair (hair)\n' + lines(cat.hair, lambda x: x.get('tags', '')) +
            '\n\n# Clothing (clothing)\n' + lines(cat.clothing, lambda x: x.get('tags', '')) +
            '\n\n# Morphs (morphs: id | name | group | range)\n' +
            '\n'.join(f"{m['id']} | {m['name']} | {m['group']} | {m['min']:g}..{m['max']:g}" for m in morphs))


def load_reference_image(path, max_side=1568):
    """Picture -> (base64 JPEG, media type), resized for vision models. Accepts PNG/JPEG/WebP/BMP."""
    import base64, io
    from PIL import Image
    try:
        img = Image.open(path); img.load()
    except Exception as e:
        raise CreatorError(f'Cannot read the picture: {e}')
    img = img.convert('RGB'); img.thumbnail((max_side, max_side))
    buf = io.BytesIO(); img.save(buf, 'JPEG', quality=88)
    return base64.b64encode(buf.getvalue()).decode('ascii'), 'image/jpeg'


def _user_text(description, has_image):
    if has_image:
        return ('Reference picture attached. ' + (description or 'Match its look.')).strip()
    return description


def plan_with_claude(description, cat, api_key=None, model=DEFAULT_CLAUDE_MODEL, image=None):
    import anthropic
    client = anthropic.Anthropic(api_key=api_key) if api_key else anthropic.Anthropic()
    try:
        resp = client.beta.messages.create(
            model=model, max_tokens=16000,
            betas=['server-side-fallback-2026-07-01'], fallbacks='default',
            cache_control={'type': 'ephemeral'},                     # the catalog repeats across runs
            system=SYSTEM + catalog_text(cat, MAX_MORPHS_IN_PROMPT['claude']),
            messages=[{'role': 'user', 'content': ([{'type': 'image', 'source': {'type': 'base64', 'media_type': image[1], 'data': image[0]}}] if image else [])
                       + [{'type': 'text', 'text': _user_text(description, bool(image))}]}],
            output_config={'effort': 'medium', 'format': {'type': 'json_schema', 'schema': PLAN_SCHEMA}},
        )
    except anthropic.AuthenticationError:
        raise CreatorError('Claude API key was rejected. Paste a valid key from console.anthropic.com.')
    except anthropic.PermissionDeniedError as e:
        raise CreatorError(f'Claude API permission denied: {e.message}')
    except anthropic.RateLimitError:
        raise CreatorError('Claude API rate limit reached; wait a minute and try again.')
    except anthropic.APIStatusError as e:
        raise CreatorError(f'Claude API error {e.status_code}: {e.message}')
    except anthropic.APIConnectionError:
        raise CreatorError('Cannot reach the Claude API. Check the internet connection.')
    if resp.stop_reason == 'refusal':
        raise CreatorError('The AI declined this description' + (f' ({resp.stop_details.explanation})' if getattr(resp, 'stop_details', None) else '.'))
    if resp.stop_reason == 'max_tokens':
        raise CreatorError('The AI answer was cut off; try a shorter description.')
    text = next((b.text for b in resp.content if b.type == 'text'), '')
    return _json(text)


def _post_local(endpoint, body, timeout, url, model):
    """POST to a local AI server. On HTTP 400 the request is retried without options some models or
    server versions reject (Ollama: 'think' on models without a thinking mode, JSON-schema 'format'
    on older versions -> plain JSON mode); the server's own error text is shown if all attempts fail."""
    opener = urllib.request.build_opener(urllib.request.ProxyHandler({}))   # local network: never via a proxy
    attempts = [dict(body)]
    if 'think' in body:
        attempts.append({k: v for k, v in body.items() if k != 'think'})
    if isinstance(body.get('format'), dict):
        attempts.append({**{k: v for k, v in body.items() if k != 'think'}, 'format': 'json'})
    if 'response_format' in body:
        attempts.append({**body, 'response_format': {'type': 'json_object'}})
    last = ''
    for b in attempts:
        req = urllib.request.Request(endpoint, data=json.dumps(b).encode(), headers={'Content-Type': 'application/json'})
        try:
            with opener.open(req, timeout=timeout) as r:
                return json.loads(r.read().decode('utf-8'))
        except urllib.error.HTTPError as e:
            try:
                detail = json.loads(e.read().decode('utf-8', 'replace')).get('error', '')
            except Exception:
                detail = ''
            last = f'HTTP {e.code}' + (f': {detail}' if detail else '')
            if e.code == 404 and 'model' in str(detail).lower():
                raise CreatorError(f'Model "{model}" is not installed in Ollama ({detail}). Run: ollama pull {model} - or pick a name from "ollama list".')
            if e.code != 400:
                break
        except Exception as e:
            raise CreatorError(f'Local AI server at {url} did not answer ({e}). Is Ollama / LM Studio running with model "{model}"?')
    raise CreatorError(f'Local AI server at {url} rejected the request ({last}). Model: "{model}".')


def plan_with_local(description, cat, url=DEFAULT_LOCAL_URL, model='llama3.1', timeout=600, image=None):
    """Ollama (/api/chat) or an OpenAI-style local server (URL ending in /v1)."""
    url = url.rstrip('/')
    system = SYSTEM + catalog_text(cat, MAX_MORPHS_IN_PROMPT['local'])
    msgs = [{'role': 'system', 'content': system}, {'role': 'user', 'content': _user_text(description, bool(image))}]
    if url.endswith('/v1'):
        body = {'model': model, 'messages': msgs, 'temperature': 0.4,
                'response_format': {'type': 'json_schema', 'json_schema': {'name': 'character_plan', 'schema': PLAN_SCHEMA}}}
        endpoint = url + '/chat/completions'
        if image:   # OpenAI-style multimodal content
            msgs[1]['content'] = [{'type': 'image_url', 'image_url': {'url': f'data:{image[1]};base64,{image[0]}'}},
                                  {'type': 'text', 'text': msgs[1]['content']}]
    else:
        # num_ctx: Ollama's default context (2-4k tokens) silently truncates the parts catalog.
        # think=False: Qwen3 / reasoning models answer directly (faster; no thinking text mixed into the JSON).
        body = {'model': model, 'messages': msgs, 'format': PLAN_SCHEMA, 'stream': False, 'think': False,
                'options': {'temperature': 0.4, 'num_ctx': 16384}}
        endpoint = url + '/api/chat'
        if image:   # Ollama vision models (e.g. qwen3-vl, llava) take base64 images on the message
            msgs[1]['images'] = [image[0]]
    data = _post_local(endpoint, body, timeout, url, model)
    text = data['choices'][0]['message']['content'] if 'choices' in data else (data.get('message') or {}).get('content', '')
    text = re.sub(r'(?s)<think>.*?</think>', '', text or '').strip()   # some servers still return thinking inline
    return _json(text)


def clean_plan(plan, cat):
    """Keeps only catalog ids, clamps morph values, reports what was dropped."""
    if not isinstance(plan, dict):
        raise CreatorError('The AI returned no usable answer.')
    if plan.get('refusal'):
        raise CreatorError('The AI declined: ' + plan['refusal'])
    dropped = []
    out = {'name': re.sub(r'[^A-Za-z0-9 _-]', '', plan.get('name') or 'AI character').strip()[:60] or 'AI character',
           'notes': plan.get('notes', ''),
           'picture_kind': plan.get('picture_kind') if plan.get('picture_kind') in ('none', 'fictional', 'photo') else 'none'}
    for key, kind in (('base_look', 'looks'), ('skin', 'skins')):
        v = plan.get(key) or ''
        if v and v not in cat.ids(kind):
            dropped.append(v); v = ''
        out[key] = v
    for key in ('hair', 'clothing'):
        ok = cat.ids(key)
        out[key] = [v for v in dict.fromkeys(plan.get(key) or []) if v in ok]
        dropped += [v for v in plan.get(key) or [] if v not in ok]
    by_id = {m['id']: m for m in cat.morphs}
    morphs = []
    for m in (plan.get('morphs') or [])[:60]:
        info = by_id.get(m.get('id') if isinstance(m, dict) else None)
        if not info:
            dropped.append(str(m.get('id') if isinstance(m, dict) else m)); continue
        try:
            value = float(m.get('value'))
        except (TypeError, ValueError):
            continue
        lo, hi = min(info['min'], info['max']), max(info['min'], info['max'])
        morphs.append({'id': info['id'], 'name': info['name'], 'value': round(min(max(value, lo), hi), 4)})
    out['morphs'] = morphs
    out['dropped'] = dropped
    return out


def plan_with_slot(slot, description, cat, api_key=None, image=None):
    slot = slot or {}
    if slot.get('type') == 'claude':
        return plan_with_claude(description, cat, api_key=api_key, model=slot.get('model') or DEFAULT_CLAUDE_MODEL, image=image)
    return plan_with_local(description, cat, url=slot.get('url') or DEFAULT_LOCAL_URL, model=slot.get('model') or 'qwen36:latest', image=image)


def chat_json(slot, system, text, images, schema, api_key=None, timeout=600):
    """One request to an AI slot with several images; returns the parsed JSON object (vision-AI judge)."""
    slot = slot or {}
    if slot.get('type') == 'claude':
        import anthropic
        client = anthropic.Anthropic(api_key=api_key) if api_key else anthropic.Anthropic()
        content = [{'type': 'image', 'source': {'type': 'base64', 'media_type': m, 'data': b}} for b, m in images] + [{'type': 'text', 'text': text}]
        try:
            resp = client.beta.messages.create(
                model=slot.get('model') or DEFAULT_CLAUDE_MODEL, max_tokens=4000,
                betas=['server-side-fallback-2026-07-01'], fallbacks='default', system=system,
                messages=[{'role': 'user', 'content': content}],
                output_config={'effort': 'low', 'format': {'type': 'json_schema', 'schema': schema}})
        except anthropic.APIError as e:
            raise CreatorError(f'Claude API error: {e}')
        if resp.stop_reason in ('refusal', 'max_tokens'):
            raise CreatorError(f'Claude stopped: {resp.stop_reason}')
        return _json(next((b.text for b in resp.content if b.type == 'text'), ''))
    url = (slot.get('url') or DEFAULT_LOCAL_URL).rstrip('/'); model = slot.get('model') or 'qwen36:latest'
    msgs = [{'role': 'system', 'content': system}, {'role': 'user', 'content': text}]
    if url.endswith('/v1'):
        msgs[1]['content'] = [{'type': 'image_url', 'image_url': {'url': f'data:{m};base64,{b}'}} for b, m in images] + [{'type': 'text', 'text': text}]
        body = {'model': model, 'messages': msgs, 'temperature': .3,
                'response_format': {'type': 'json_schema', 'json_schema': {'name': 'answer', 'schema': schema}}}
        endpoint = url + '/chat/completions'
    else:
        msgs[1]['images'] = [b for b, _ in images]
        body = {'model': model, 'messages': msgs, 'format': schema, 'stream': False, 'think': False, 'options': {'temperature': .3, 'num_ctx': 16384}}
        endpoint = url + '/api/chat'
    data = _post_local(endpoint, body, timeout, url, model)
    out = data['choices'][0]['message']['content'] if 'choices' in data else (data.get('message') or {}).get('content', '')
    return _json(re.sub(r'(?s)<think>.*?</think>', '', out or '').strip())


# ------------------------------------------------------------------ preset
def _read_any(fs, ident):
    if ':/' in ident:
        pkg_id, inner = ident.split(':/', 1)
        n = parse_var_name(pkg_id + '.var')
        pkg = fs.find_package(*n) if n else None
        if not pkg:
            raise CreatorError(f'Package for {ident} not found')
        return pkg_id, pkg.read(inner)
    return None, (fs.root / ident).read_bytes()


def _rebase(node, pkg_id):
    """SELF:/ references inside a package preset point into that package; outside it they need its id."""
    if isinstance(node, dict):
        return {k: _rebase(v, pkg_id) for k, v in node.items()}
    if isinstance(node, list):
        return [_rebase(v, pkg_id) for v in node]
    if isinstance(node, str) and pkg_id and node.startswith('SELF:/'):
        return f'{pkg_id}:/' + node[6:]
    return node


def build_preset(plan, cat, vam_root):
    """Writes the VaM appearance preset; returns its path relative to the VaM folder."""
    fs = VaMFileSystem(vam_root)
    storables = [{'id': 'geometry', 'character': 'Female 1', 'morphs': [], 'clothing': [], 'hair': []}]
    if plan['base_look']:
        pkg_id, data = _read_any(fs, plan['base_look'])
        storables = _rebase(_json(data).get('storables') or storables, pkg_id)
    if plan['skin']:
        pkg_id, data = _read_any(fs, plan['skin'])
        skin = _rebase(_json(data).get('storables') or [], pkg_id)
        replace = {s.get('id') for s in skin if s.get('id') != 'geometry'}
        storables = [s for s in storables if s.get('id') not in replace] + [s for s in skin if s.get('id') != 'geometry']
    geo = next((s for s in storables if s.get('id') == 'geometry'), None)
    if geo is None:
        geo = {'id': 'geometry', 'character': 'Female 1'}; storables.insert(0, geo)
    if plan['clothing']:
        geo['clothing'] = [{'id': c, 'internalId': pathlib.PurePosixPath(c.split(':/')[-1]).stem, 'enabled': 'true'} for c in plan['clothing']]
    if plan['hair']:
        geo['hair'] = [{'id': h, 'internalId': pathlib.PurePosixPath(h.split(':/')[-1]).stem, 'enabled': 'true'} for h in plan['hair']]
    morphs = {m.get('uid') or m.get('name'): m for m in geo.get('morphs', [])}
    for m in plan['morphs']:
        morphs[m['id']] = {'uid': m['id'], 'name': m['name'], 'value': f"{m['value']:g}"}
    geo['morphs'] = list(morphs.values())
    rel = APPEARANCE_DIR / (plan['name'].replace(' ', '_') + '.vap')
    out = fs.root / rel
    out.parent.mkdir(parents=True, exist_ok=True)
    out.write_text(json.dumps({'setUnlistedParamsToDefault': 'true', 'storables': storables}, indent=1))
    return rel.as_posix()
