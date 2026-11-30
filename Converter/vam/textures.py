"""Texture decoding, decal compositing, alpha merging and Quest-budget resizing (Pillow)."""
import io

from PIL import Image

Image.MAX_IMAGE_PIXELS = 16384 * 16384  # refuse decompression bombs beyond 16k^2

QUALITY = {'high': {'body': 4096, 'other': 2048}, 'quest': {'body': 2048, 'other': 1024}}


def open_image(data):
    img = Image.open(io.BytesIO(data))
    img.load()
    return img


def fit(img, max_side):
    w, h = img.size
    if max(w, h) <= max_side:
        return img, False
    s = max_side / max(w, h)
    return img.resize((max(1, round(w * s)), max(1, round(h * s))), Image.LANCZOS), True


def merge_alpha(diffuse, alpha):
    alpha = alpha.convert('L').resize(diffuse.size, Image.LANCZOS)
    rgba = diffuse.convert('RGBA'); rgba.putalpha(alpha)
    return rgba


def apply_decal(diffuse, decal):
    base = diffuse.convert('RGBA'); d = decal.convert('RGBA').resize(base.size, Image.LANCZOS)
    return Image.alpha_composite(base, d)


def tint(img, color):
    if not color or all(abs(c - 1) < 1e-3 for c in color[:3]):
        return img
    r, g, b = [max(0.0, min(1.0, float(c))) for c in color[:3]]
    bands = img.convert('RGBA').split()
    bands = [bands[0].point(lambda x: x * r), bands[1].point(lambda x: x * g), bands[2].point(lambda x: x * b), bands[3]]
    return Image.merge('RGBA', bands)


def has_alpha(img):
    if img.mode not in ('RGBA', 'LA'):
        return False
    lo, _ = img.getchannel('A').getextrema()
    return lo < 250


def encode(img, kind):
    """Diffuse without alpha -> JPEG q92; anything with alpha, normal maps -> PNG."""
    buf = io.BytesIO()
    if kind != 'normal' and not has_alpha(img):
        img.convert('RGB').save(buf, 'JPEG', quality=92, optimize=True)
        return buf.getvalue(), 'image/jpeg'
    img.save(buf, 'PNG', optimize=True)
    return buf.getvalue(), 'image/png'


def solid(color, size=4):
    c = tuple(int(max(0, min(1, x)) * 255) for x in (list(color) + [1, 1, 1, 1])[:4])
    return Image.new('RGBA', (size, size), c)


# ------------------------------------------------------------------ even skin tone across regions
SKIN_EXCLUDED = ('eye', 'iris', 'pupil', 'sclera', 'cornea', 'tear', 'lacrimal', 'lash', 'brow', 'teeth', 'gum',
                 'tongue', 'mouth', 'nail', 'reflection', 'hair', 'cloth')


def is_skin_material(name):
    """Body-mesh materials that are skin (face, torso, limbs, lips, ears, genitals ...). Same exclusions
    as the Quest app's SkinShading.Excluded."""
    n = (name or '').lower()
    return not any(x in n for x in SKIN_EXCLUDED)


def mean_skin_color(img):
    """Average RGB (0..1, sRGB) of the opaque, non-background texels of a skin texture."""
    import numpy as np
    small = img.convert('RGBA').resize((64, 64), Image.BILINEAR)
    a = np.asarray(small, np.float32) / 255.0
    rgb, alpha = a[..., :3], a[..., 3]
    lum = rgb @ np.array([.299, .587, .114], np.float32)
    sel = (alpha > .5) & (lum > .06)
    if sel.sum() < 16:
        return None
    return rgb[sel].mean(0)


def skin_balance(regions, lo=.75, hi=1.3):
    """regions: {index: (material name, PIL image, colour tint)}. Returns {index: (gr, gg, gb)} gains to
    bake into each texture (the material factor then becomes white) so every region's tinted average
    colour matches the torso's (or the largest region's). Gains are bounded to [lo, hi]."""
    import numpy as np
    raw, eff = {}, {}
    for i, (name, img, color) in regions.items():
        m = mean_skin_color(img)
        if m is None:
            continue
        c3 = np.clip(np.asarray((list(color) + [1, 1, 1])[:3], np.float32), 0, 2)
        raw[i], eff[i] = m, m * c3
    if not raw:
        return {}
    ref = next((i for i in raw if any(k in regions[i][0].lower() for k in ('torso', 'body'))), None)
    if ref is None:
        ref = max(raw, key=lambda i: regions[i][1].size[0] * regions[i][1].size[1])
    target = eff[ref]
    return {i: tuple(float(g) for g in np.clip(target / np.maximum(raw[i], 1e-3), lo, hi)) for i in raw}


def apply_gain(img, gain):
    """Multiplies RGB by per-channel gains (alpha untouched)."""
    bands = list(img.convert('RGBA').split())
    for c in range(3):
        g = float(gain[c])
        bands[c] = bands[c].point(lambda v, g=g: min(255, int(v * g + .5)))
    out = Image.merge('RGBA', bands)
    return out if img.mode == 'RGBA' else out.convert(img.mode if img.mode in ('RGB', 'RGBA') else 'RGB')


def normal_map(img):
    """Tangent-space normal map as standard RGB (x, y, z) or None if it cannot be trusted.
    VaM/Unity keep normal maps 'DXT5nm'-packed: red is constant 1, x is in ALPHA, y in GREEN (z must be
    rebuilt). Captured as-is and saved as RGB, that reads as a normal pointing sideways and renders the
    whole character black on the Quest. Packed maps are unpacked; a map whose normals still do not
    face outwards (blue = z low) is rejected (no normal map is far better than a black character)."""
    import numpy as np
    a = np.asarray(img.convert('RGBA'), np.float32) / 255.0
    r, g, b, al = a[..., 0], a[..., 1], a[..., 2], a[..., 3]
    if r.mean() > .96 and r.std() < .03:                                 # DXT5nm / AG-packed (red is constant 1)
        if al.mean() > .98 and al.std() < .01:                            # alpha lost: nothing to rebuild x from
            return None
        x, y = al * 2 - 1, g * 2 - 1
    else:
        x, y = r * 2 - 1, g * 2 - 1
        if (b * 2 - 1).mean() > .5:                                       # already a standard normal map
            return img.convert('RGB')
    z = np.sqrt(np.clip(1 - x * x - y * y, 0, 1))
    if z.mean() < .5:
        return None
    out = np.stack([x, y, z], -1) * .5 + .5
    return Image.fromarray(np.clip(out * 255 + .5, 0, 255).astype(np.uint8), 'RGB')
