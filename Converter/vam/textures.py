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
