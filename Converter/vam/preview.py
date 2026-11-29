"""Offline software previews (point splatting with a z-buffer, Lambert shading, texture colour)
and silhouette comparison between the source export and the converted GLB."""
import numpy as np
from PIL import Image


def render(parts, size=(384, 512), view='front', bounds=None):
    """parts: [(positions (N,3) unity, triangles (K,3), uv or None, PIL image or None)].
    Returns (PIL.Image RGB, mask bool array). Orthographic z-buffered triangle rasterizer;
    'front' looks at the +Z-facing character from the front, 'side' from its left."""
    W, H = size
    allp = np.concatenate([np.asarray(p[0]) for p in parts]) if parts else np.zeros((1, 3))
    lo, hi = bounds if bounds else (allp.min(0), allp.max(0))
    span = max(hi[1] - lo[1], (hi[0] - lo[0]) * H / W, (hi[2] - lo[2]) * H / W, 1e-6) * 1.05
    cx, cy, cz = (lo + hi) / 2
    img = np.full((H, W, 3), 0.12, np.float32); depth = np.full((H, W), np.inf)
    light = np.array([0.3, 0.5, 0.8]); light /= np.linalg.norm(light)
    for pos, tri, uv, tex in parts:
        pos = np.asarray(pos, np.float64); tri = np.asarray(tri, np.int64).reshape(-1, 3)
        if not len(tri):
            continue
        if view == 'side':
            pos = np.c_[pos[:, 2] - cz + cx, pos[:, 1], -(pos[:, 0] - cx) + cz]
        f = np.cross(pos[tri[:, 1]] - pos[tri[:, 0]], pos[tri[:, 2]] - pos[tri[:, 0]])
        fn = f / np.maximum(np.linalg.norm(f, axis=1, keepdims=True), 1e-12)
        shade = np.clip(np.abs(fn @ light), 0.25, 1.0)
        tex_a = np.asarray(tex.convert('RGB'), np.float32) / 255.0 if (tex is not None and uv is not None) else None
        sx = (pos[:, 0] - cx) / span * H + W / 2
        sy = H / 2 - (pos[:, 1] - cy) / span * H
        sz = -pos[:, 2]
        for k, (a, b, c) in enumerate(tri):
            xs = sx[[a, b, c]]; ys = sy[[a, b, c]]
            x0, x1 = max(int(np.floor(xs.min())), 0), min(int(np.ceil(xs.max())), W - 1)
            y0, y1 = max(int(np.floor(ys.min())), 0), min(int(np.ceil(ys.max())), H - 1)
            if x0 > x1 or y0 > y1:
                continue
            den = (ys[1] - ys[2]) * (xs[0] - xs[2]) + (xs[2] - xs[1]) * (ys[0] - ys[2])
            if abs(den) < 1e-12:
                continue
            gx, gy = np.meshgrid(np.arange(x0, x1 + 1) + 0.5, np.arange(y0, y1 + 1) + 0.5)
            w0 = ((ys[1] - ys[2]) * (gx - xs[2]) + (xs[2] - xs[1]) * (gy - ys[2])) / den
            w1 = ((ys[2] - ys[0]) * (gx - xs[2]) + (xs[0] - xs[2]) * (gy - ys[2])) / den
            w2 = 1 - w0 - w1
            inside = (w0 >= -1e-6) & (w1 >= -1e-6) & (w2 >= -1e-6)
            if not inside.any():
                continue
            z = w0 * sz[a] + w1 * sz[b] + w2 * sz[c]
            region = depth[y0:y1 + 1, x0:x1 + 1]
            win = inside & (z < region)
            if not win.any():
                continue
            region[win] = z[win]
            if tex_a is not None:
                u = w0 * uv[a, 0] + w1 * uv[b, 0] + w2 * uv[c, 0]
                v = w0 * uv[a, 1] + w1 * uv[b, 1] + w2 * uv[c, 1]
                th, tw = tex_a.shape[:2]
                tx_ = np.clip(((u % 1.0) * (tw - 1)).astype(int), 0, tw - 1)
                ty_ = np.clip(((1 - (v % 1.0)) * (th - 1)).astype(int), 0, th - 1)
                col = tex_a[ty_[win], tx_[win]] * shade[k]
            else:
                col = np.full((int(win.sum()), 3), 0.72 * shade[k])
            img[y0:y1 + 1, x0:x1 + 1][win] = col
    mask = np.isfinite(depth)
    return Image.fromarray((np.clip(img, 0, 1) * 255).astype(np.uint8)), mask


def iou(a, b):
    inter = np.logical_and(a, b).sum(); union = np.logical_or(a, b).sum()
    return float(inter / union) if union else 1.0


def side_by_side(left, right, labels=('Source (VaM export)', 'Converted (Quest GLB)')):
    from PIL import ImageDraw
    w, h = left.size
    out = Image.new('RGB', (w * 2 + 12, h + 24), (24, 24, 24))
    out.paste(left, (0, 24)); out.paste(right, (w + 12, 24))
    d = ImageDraw.Draw(out)
    d.text((6, 5), labels[0], fill=(230, 230, 230)); d.text((w + 18, 5), labels[1], fill=(230, 230, 230))
    return out
