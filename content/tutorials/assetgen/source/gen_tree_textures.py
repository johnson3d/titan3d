"""Procedural textures for the procedural oak tree (bark + leaf atlas).

Run with the repo's venv python (numpy + Pillow):
    cache/python/venv/Scripts/python.exe content/tutorials/assetgen/source/gen_tree_textures.py

Outputs (next to this script):
    bark_basecolor.png, bark_normal.png, bark_orm.png      (1024x1024, tiling in U)
    leaf_basecolor.png, leaf_normal.png, leaf_orm.png      (1024x1024, 2x2 leaf atlas)

ORM packing follows engine convention: R = AO, G = Roughness, B = Metallic.
"""
import os
import numpy as np
from PIL import Image

OUT_DIR = os.path.dirname(os.path.abspath(__file__))


def periodic_value_noise(size, gx, gy, rng):
    """Tileable value noise: random lattice (gx x gy) bilinear-upsampled to (size, size)."""
    lattice = rng.random((gy + 1, gx + 1)).astype(np.float64)
    lattice[gy, :] = lattice[0, :]
    lattice[:, gx] = lattice[:, 0]

    xs = np.linspace(0, gx, size, endpoint=False)
    ys = np.linspace(0, gy, size, endpoint=False)
    x0 = np.floor(xs).astype(int)
    y0 = np.floor(ys).astype(int)
    fx = (xs - x0)
    fy = (ys - y0)
    # smoothstep interpolation
    fx = fx * fx * (3 - 2 * fx)
    fy = fy * fy * (3 - 2 * fy)

    c00 = lattice[np.ix_(y0, x0)]
    c10 = lattice[np.ix_(y0, x0 + 1)]
    c01 = lattice[np.ix_(y0 + 1, x0)]
    c11 = lattice[np.ix_(y0 + 1, x0 + 1)]
    top = c00 * (1 - fx)[None, :] + c10 * fx[None, :]
    bot = c01 * (1 - fx)[None, :] + c11 * fx[None, :]
    return top * (1 - fy)[:, None] + bot * fy[:, None]


def fbm(size, gx, gy, octaves, rng, persistence=0.5, lacunarity=2.0):
    total = np.zeros((size, size), dtype=np.float64)
    amp = 1.0
    norm = 0.0
    cx, cy = gx, gy
    for _ in range(octaves):
        total += amp * periodic_value_noise(size, int(cx), int(cy), rng)
        norm += amp
        amp *= persistence
        cx *= lacunarity
        cy *= lacunarity
    return total / norm


def height_to_normal(height, strength=4.0, wrap_x=True):
    """Tangent-space normal map from a height field (DirectX-style: R=+U, G=+V-down)."""
    dx = (np.roll(height, -1, axis=1) - np.roll(height, 1, axis=1)) * 0.5
    dy = (np.roll(height, -1, axis=0) - np.roll(height, 1, axis=0)) * 0.5
    if not wrap_x:
        dx[:, 0] = 0
        dx[:, -1] = 0
    nx = -dx * strength * height.shape[1] / 256.0
    ny = dy * strength * height.shape[0] / 256.0
    nz = np.ones_like(height)
    inv = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz)
    n = np.stack([nx * inv, ny * inv, nz * inv], axis=-1)
    return (n * 0.5 + 0.5)


def save_rgb(arr, name):
    if arr.ndim == 2:
        arr = np.stack([arr, arr, arr], axis=-1)
    img = Image.fromarray(np.clip(arr * 255.0 + 0.5, 0, 255).astype(np.uint8), 'RGB')
    img.save(os.path.join(OUT_DIR, name))
    print('wrote', name, img.size)


def color_ramp(t, stops):
    """Piecewise linear color ramp. stops: [(t, (r,g,b)), ...] sorted by t."""
    out = np.zeros(t.shape + (3,), dtype=np.float64)
    for i in range(len(stops) - 1):
        t0, c0 = stops[i]
        t1, c1 = stops[i + 1]
        k = np.clip((t - t0) / max(1e-6, (t1 - t0)), 0.0, 1.0)[..., None]
        seg = np.array(c0) * (1 - k) + np.array(c1) * k
        mask = ((t >= t0) & (t <= t1))[..., None]
        out = np.where(mask, seg, out)
    out = np.where((t < stops[0][0])[..., None], np.array(stops[0][1]), out)
    out = np.where((t > stops[-1][0])[..., None], np.array(stops[-1][1]), out)
    return out


# --------------------------------------------------------------------------
# Bark: vertical furrowed mossy oak bark
# --------------------------------------------------------------------------
def gen_bark():
    size = 1024
    rng = np.random.default_rng(20261223)
    y = np.linspace(0, 1, size)[:, None]
    x = np.linspace(0, 1, size)[None, :]

    # long vertical fibers (stretched in V), plus domain warp for organic waviness
    warp_x = fbm(size, 4, 2, 3, rng) - 0.5
    fibers = fbm(size, 28, 3, 5, rng)
    fine = fbm(size, 96, 12, 4, rng)
    plates = fbm(size, 10, 5, 4, rng)

    # crack field: ridged noise -> deep vertical furrows between bark plates
    ridge_src = fbm(size, 12, 3, 4, rng)
    ridge_src = np.roll(ridge_src, (warp_x * 90).astype(int), axis=1) if False else ridge_src
    # apply horizontal domain warp by sampling via rolled rows
    warp_idx = (np.arange(size)[None, :] + (warp_x * 48).astype(int))
    warped = np.take_along_axis(ridge_src, np.mod(warp_idx, size), axis=1)
    cracks = 1.0 - np.abs(warped * 2.0 - 1.0)
    cracks = np.clip((cracks - 0.45) / 0.55, 0.0, 1.0)

    height = np.clip(cracks * 0.62 + fibers * 0.26 + fine * 0.12, 0.0, 1.0)
    # sharpen plate edges a bit
    height = height * height * (3 - 2 * height)

    stops = [
        (0.10, (0.055, 0.038, 0.028)),   # deep crevice
        (0.30, (0.155, 0.105, 0.070)),   # dark bark
        (0.55, (0.300, 0.215, 0.145)),   # mid bark
        (0.78, (0.420, 0.320, 0.225)),   # light ridge
        (0.95, (0.520, 0.430, 0.320)),   # worn highlights
    ]
    col = color_ramp(height, stops)

    # color variation: patches of redder / greyer bark
    tint = fbm(size, 5, 4, 3, rng)
    col *= (0.86 + 0.30 * tint)[..., None]
    col[..., 0] *= 0.96 + 0.10 * tint
    col[..., 1] *= 0.92 + 0.12 * tint

    # moss creeping up from the roots (v=0 is the root, bottom of UV)
    moss_mask = fbm(size, 6, 4, 4, rng)
    moss_fall = np.clip(1.35 - (y * 2.6 + moss_mask * 1.15), 0.0, 1.0)
    moss_fall *= np.clip(cracks * 0.4 + 0.75, 0.0, 1.0)
    moss_col = np.array([0.170, 0.245, 0.085]) * (0.70 + 0.65 * fine)[..., None]
    m = (moss_fall * 0.62)[..., None]
    col = col * (1 - m) + moss_col * m

    # subtle cavity AO baked into base color
    col *= (0.62 + 0.38 * height)[..., None]
    save_rgb(col, 'bark_basecolor.png')

    nrm = height_to_normal(height, strength=9.0, wrap_x=True)
    save_rgb(nrm, 'bark_normal.png')

    ao = np.clip(0.45 + 0.70 * height, 0.0, 1.0)
    rough = np.clip(0.94 - 0.18 * height + 0.05 * (fine - 0.5), 0.0, 1.0)
    metal = np.zeros_like(height)
    save_rgb(np.stack([ao, rough, metal], axis=-1), 'bark_orm.png')


# --------------------------------------------------------------------------
# Leaf atlas: 2x2 variants. Leaf geometry is leaf-shaped, so no alpha needed;
# background is filled with a matching edge color so mip bleeding stays green.
# --------------------------------------------------------------------------
LEAF_VARIANTS = [
    # (base, mid, tip, vein, width, length, serration)
    ((0.105, 0.230, 0.060), (0.170, 0.365, 0.085), (0.330, 0.520, 0.130), (0.360, 0.470, 0.160), 0.40, 0.86, 0.06),
    ((0.120, 0.255, 0.055), (0.215, 0.420, 0.095), (0.420, 0.580, 0.140), (0.440, 0.520, 0.170), 0.44, 0.84, 0.05),
    ((0.090, 0.215, 0.070), (0.140, 0.330, 0.095), (0.265, 0.460, 0.125), (0.320, 0.430, 0.150), 0.38, 0.88, 0.07),
    ((0.150, 0.260, 0.050), (0.290, 0.450, 0.085), (0.520, 0.620, 0.140), (0.560, 0.560, 0.170), 0.42, 0.82, 0.05),
]


def leaf_shape_mask(u, v, width, length, serration, seed_phase):
    """u,v in [-1,1]x[0,1] (v: 0=stem, 1=tip). Returns mask + distance-to-midrib."""
    # oval with pointed tip: half-width profile
    t = np.clip(v, 0.0, 1.0)
    profile = np.sin(np.pi * np.power(t, 0.78)) ** 0.85
    # serrated edges (gentle)
    tooth = 1.0 + serration * np.sin(t * np.pi * 11.0 + seed_phase) * 0.5
    half = width * profile * tooth
    # stem at the very base
    half = np.where(t < 0.06, np.maximum(half, 0.035), half)
    inside = (np.abs(u) <= half) & (v >= 0.0) & (v <= 1.0)
    return inside, half


def gen_leaf_atlas():
    size = 1024
    half = size // 2
    rng = np.random.default_rng(777)
    atlas_base = np.zeros((size, size, 3), dtype=np.float64)
    atlas_nrm = np.zeros((size, size, 3), dtype=np.float64)
    atlas_orm = np.zeros((size, size, 3), dtype=np.float64)

    for idx, (c_base, c_mid, c_tip, c_vein, width, length, serration) in enumerate(LEAF_VARIANTS):
        qx = (idx % 2) * half
        qy = (idx // 2) * half
        s = half
        yy, xx = np.mgrid[0:s, 0:s]
        u = (xx + 0.5) / s * 2.0 - 1.0     # -1..1 across
        v = 1.0 - (yy + 0.5) / s           # 0 (bottom) = stem, 1 = tip
        # shorten to the leaf's length, centered
        vv = (v - 0.07) / length
        inside, halfw = leaf_shape_mask(u, vv, width, length, serration, idx * 1.7)

        # color: base -> mid -> tip gradient along v
        g = np.clip(vv, 0, 1)
        grad = np.clip(g / 0.55, 0, 1)[..., None]
        col = np.array(c_base) * (1 - grad) + np.array(c_mid) * grad
        tipk = np.clip((g - 0.6) / 0.4, 0, 1)[..., None]
        col = col * (1 - tipk) + np.array(c_tip) * tipk

        # midrib + side veins
        midrib = np.exp(-(np.abs(u) / 0.018) ** 2) * np.clip(1.0 - g, 0, 1.2)
        vein_mask = np.zeros_like(u)
        for vi in range(1, 9):
            vy = vi / 9.5
            # veins sweep from midrib outward and toward tip
            slope = (np.abs(u) - 0.0) * 0.85
            dist = np.abs(vv - (vy + slope))
            vein_mask = np.maximum(vein_mask, np.exp(-(dist / 0.012) ** 2) * np.clip(1.0 - np.abs(u) / (halfw + 1e-4), 0, 1))
        veins = np.clip(midrib + 0.55 * vein_mask, 0.0, 1.0)
        col = col * (1 - 0.55 * veins[..., None]) + np.array(c_vein) * (0.55 * veins[..., None])

        # mottling + edge darkening
        mott = fbm(s, 6, 6, 4, np.random.default_rng(100 + idx))
        col *= (0.82 + 0.36 * mott)[..., None]
        edge = np.abs(u) / np.maximum(halfw, 1e-4)
        col *= (1.0 - 0.30 * np.clip((edge - 0.72) / 0.28, 0, 1))[..., None]

        # background fill = average edge-ish color, avoids dark seams under mips
        bg = np.array(c_mid) * 0.82
        qcol = np.where(inside[..., None], col, bg)

        # height for normal/roughness: midrib sunk, veins sunk, blade slightly pillowed between veins
        h = 0.55 + 0.35 * np.exp(-(np.abs(u) / (halfw + 1e-4)) ** 2 * 1.3) - 0.45 * veins
        h = np.where(inside, h, 0.45)

        qnrm = height_to_normal(h, strength=2.2, wrap_x=False)
        qao = np.where(inside, np.clip(0.72 + 0.42 * h, 0, 1), 1.0)
        qrough = np.where(inside, np.clip(0.62 + 0.35 * veins - 0.18 * mott + 0.1, 0, 1), 0.85)
        qorm = np.stack([qao, qrough, np.zeros_like(qao)], axis=-1)

        atlas_base[qy:qy + s, qx:qx + s] = qcol
        atlas_nrm[qy:qy + s, qx:qx + s] = qnrm
        atlas_orm[qy:qy + s, qx:qx + s] = qorm

    save_rgb(atlas_base, 'leaf_basecolor.png')
    save_rgb(atlas_nrm, 'leaf_normal.png')
    save_rgb(atlas_orm, 'leaf_orm.png')


# --------------------------------------------------------------------------
# Ground: tileable grass + soil patch for the showcase ground plane
# --------------------------------------------------------------------------
def gen_ground():
    size = 1024
    rng = np.random.default_rng(4242)
    patches = fbm(size, 4, 4, 4, rng)
    clumps = fbm(size, 22, 22, 4, rng)
    blades = fbm(size, 110, 110, 3, rng)
    soil = fbm(size, 9, 9, 5, rng)

    # grass color: deep green -> sunlit yellow-green, blended by clumps
    t = np.clip(clumps * 0.85 + patches * 0.25 - 0.05, 0.0, 1.0)
    grass = color_ramp(t, [
        (0.15, (0.055, 0.135, 0.035)),
        (0.40, (0.110, 0.235, 0.055)),
        (0.65, (0.185, 0.330, 0.075)),
        (0.88, (0.320, 0.430, 0.115)),
    ])
    grass *= (0.80 + 0.40 * blades)[..., None]

    # bare soil patches
    soil_mask = np.clip((soil - 0.60) / 0.18, 0.0, 1.0)[..., None]
    soil_col = np.array([0.205, 0.150, 0.090]) * (0.72 + 0.55 * blades)[..., None]
    col = grass * (1 - soil_mask) + soil_col * soil_mask

    height = np.clip(clumps * 0.55 + blades * 0.35 + patches * 0.10 - soil_mask[..., 0] * 0.25, 0.0, 1.0)
    col *= (0.60 + 0.40 * height)[..., None]
    save_rgb(col, 'grass_basecolor.png')

    nrm = height_to_normal(height, strength=6.0, wrap_x=True)
    save_rgb(nrm, 'grass_normal.png')

    ao = np.clip(0.55 + 0.55 * height, 0.0, 1.0)
    rough = np.clip(0.92 - 0.12 * height + 0.05 * (blades - 0.5), 0.0, 1.0)
    save_rgb(np.stack([ao, rough, np.zeros_like(height)], axis=-1), 'grass_orm.png')


if __name__ == '__main__':
    gen_bark()
    gen_leaf_atlas()
    gen_ground()
    print('done')
