"""Procedural oak tree generator for Blender (headless) -> saves .blend and exports .glb.

Usage:
    D:/blender/blender.exe --background --python content/tutorials/assetgen/source/gen_tree.py -- \
        --blend content/tutorials/assetgen/source/oak_tree.blend \
        --glb   content/tutorials/assetgen/source/oak_tree.glb \
        --tex   content/tutorials/assetgen/source

Geometry is built directly with numpy/python (no bpy.ops modeling), so it runs fast
in background mode. Materials are glTF-friendly Principled BSDF graphs backed by the
procedurally generated PNGs from gen_tree_textures.py.
"""
import bpy
import math
import os
import random
import sys

from mathutils import Vector, Matrix


# ----------------------------------------------------------------------------
# args
# ----------------------------------------------------------------------------
def parse_args():
    argv = sys.argv
    args = argv[argv.index("--") + 1:] if "--" in argv else []
    out = {"blend": "", "glb": "", "tex": os.path.dirname(os.path.abspath(__file__))}
    i = 0
    while i < len(args):
        if args[i] == "--blend":
            out["blend"] = args[i + 1]; i += 2
        elif args[i] == "--glb":
            out["glb"] = args[i + 1]; i += 2
        elif args[i] == "--tex":
            out["tex"] = os.path.abspath(args[i + 1]); i += 2
        else:
            i += 1
    return out


# ----------------------------------------------------------------------------
# geometry accumulation
# ----------------------------------------------------------------------------
class MeshBuilder:
    def __init__(self):
        self.verts = []
        self.faces = []
        self.uvs = []       # one (u,v) per face loop, same order as faces
        self.face_mats = []
        self.face_smooth = []

    def add_vert(self, p):
        self.verts.append((p.x, p.y, p.z))
        return len(self.verts) - 1

    def add_face(self, idx, uvs, mat, smooth):
        self.faces.append(tuple(idx))
        self.uvs.extend(uvs)
        self.face_mats.append(mat)
        self.face_smooth.append(smooth)


def ortho_perp(v, axis):
    """Return a unit vector perpendicular to `axis`, roughly aligned with `v`."""
    d = axis.normalized()
    p = v - d * v.dot(d)
    if p.length_squared < 1e-8:
        p = d.orthogonal()
    return p.normalized()


def rotate_about(vec, axis, angle):
    return (Matrix.Rotation(angle, 3, axis.normalized()) @ vec)


# ----------------------------------------------------------------------------
# tube (trunk / branch / root) generation
# ----------------------------------------------------------------------------
def add_tube(mb, path, sides, u_rep, v_scale, mat_idx=0, cap_start=False, cap_end=True, smooth=True):
    """path: list of (Vector pos, radius). Builds a tapered tube with ring UV mapping.
    UV: v runs along arc length * v_scale (bottom->top), u wraps around `u_rep` times."""
    n = len(path)
    rings = []
    frames = []

    # initial frame
    t0 = (path[1][0] - path[0][0]).normalized()
    nx = ortho_perp(Vector((1, 0, 0)), t0)
    prev_t = t0

    arc = 0.0
    for i in range(n):
        p, r = path[i]
        if i == 0:
            t = (path[1][0] - path[0][0]).normalized()
        elif i == n - 1:
            t = (path[-1][0] - path[-2][0]).normalized()
        else:
            t = (path[i + 1][0] - path[i - 1][0]).normalized()
        # parallel transport
        if i > 0:
            rot_axis = prev_t.cross(t)
            if rot_axis.length > 1e-8:
                ang = math.acos(max(-1.0, min(1.0, prev_t.dot(t))))
                nx = rotate_about(nx, rot_axis, ang)
            nx = ortho_perp(nx, t)
        prev_t = t
        ny = t.cross(nx).normalized()
        frames.append((p, r, nx, ny, t))

        if i > 0:
            arc += (path[i][0] - path[i - 1][0]).length

        ring = []
        for j in range(sides):
            a = 2.0 * math.pi * j / sides
            # slight radius noise so trunk isn't a perfect lathe
            rr = r * (1.0 + 0.045 * math.sin(a * 3.0 + i * 1.7) + 0.03 * math.sin(a * 5.0 - i * 0.8))
            pos = p + nx * (math.cos(a) * rr) + ny * (math.sin(a) * rr)
            v_idx = mb.add_vert(pos)
            u = (j / sides) * u_rep
            ring.append((v_idx, u, arc * v_scale))
        rings.append(ring)

    # side quads
    for i in range(n - 1):
        ra, rb = rings[i], rings[i + 1]
        for j in range(sides):
            j2 = (j + 1) % sides
            a0, ua0, va0 = ra[j]
            a1, ua1, va1 = ra[j2]
            b0, ub0, vb0 = rb[j]
            b1, ub1, vb1 = rb[j2]
            # handle u seam wrap for the last quad
            if j == sides - 1:
                ua1 = u_rep
                ub1 = u_rep
            mb.add_face(
                (a0, a1, b1, b0),
                [(ua0, va0), (ua1, va1), (ub1, vb1), (ub0, vb0)],
                mat_idx, smooth)

    if cap_start:
        p, r, nx, ny, t = frames[0]
        c = mb.add_vert(p - t * (r * 0.3))
        ring = rings[0]
        for j in range(sides):
            j2 = (j + 1) % sides
            a0, u0, v0 = ring[j]
            a1, u1, v1 = ring[j2]
            mb.add_face((c, a1, a0), [(0.5, 0.0), (u1, v1), (u0, v0)], mat_idx, smooth)

    if cap_end:
        p, r, nx, ny, t = frames[-1]
        c = mb.add_vert(p + t * (r * 0.6))
        ring = rings[-1]
        arc_v = arc * v_scale
        for j in range(sides):
            j2 = (j + 1) % sides
            a0, u0, _ = ring[j]
            a1, u1, _ = ring[j2]
            mb.add_face((c, a0, a1), [(0.5, arc_v), (u0, arc_v), (u1, arc_v)], mat_idx, smooth)


# ----------------------------------------------------------------------------
# leaf generation
# ----------------------------------------------------------------------------
# quadrants of the 2x2 atlas, in Blender UV space (v up)
QUAD_UV_ORIGIN = [(0.0, 0.5), (0.5, 0.5), (0.0, 0.0), (0.5, 0.0)]


def leaf_uv(q, un, yn):
    qx, qy = QUAD_UV_ORIGIN[q]
    return (qx + 0.25 + 0.21 * un, qy + 0.035 + 0.43 * yn)


def add_leaf(mb, center, facing, axis, length, quad, mat_idx=1):
    """Leaf blade with a slight V fold + back side (engine has backface culling).
    facing: leaf normal; axis: direction from stem to tip."""
    n = facing.normalized()
    ydir = axis - n * axis.dot(n)
    if ydir.length_squared < 1e-6:
        ydir = n.orthogonal()
    ydir.normalize()
    xdir = ydir.cross(n).normalized()

    halfw = 0.245 * length
    # local layout: stem(0,0), left(-w,0.42L), center(0,0.45L,folded), right(+w,0.42L), tip(0,L)
    local = [
        (0.0, 0.0, 0.0, 0.0, 0.0),        # stem  (un, yn, fold)
        (-1.0, 0.42, -0.055, -1.0, 0.42),  # left
        (0.0, 0.45, 0.0, 0.0, 0.45),       # center midrib
        (1.0, 0.42, -0.055, 1.0, 0.42),    # right
        (0.0, 1.0, 0.0, 0.0, 1.0),         # tip
    ]

    def pos_of(un, yn, fold):
        return center + xdir * (un * halfw) + ydir * (yn * length) + n * (fold * length)

    # front side winding: (stem, left, center), (stem, center, right), (left, tip, center), (center, tip, right)
    tris = [(0, 1, 2), (0, 2, 3), (1, 4, 2), (2, 4, 3)]
    fverts = []
    for un, yn, fold, _, _ in local:
        fverts.append(mb.add_vert(pos_of(un, yn, fold)))
    bverts = []
    for un, yn, fold, _, _ in local:
        bverts.append(mb.add_vert(pos_of(un, yn, fold)))

    for (a, b, c) in tris:
        p0 = pos_of(local[a][0], local[a][1], local[a][2])
        p1 = pos_of(local[b][0], local[b][1], local[b][2])
        p2 = pos_of(local[c][0], local[c][1], local[c][2])
        nz = (p1 - p0).cross(p2 - p0).dot(n)
        if nz >= 0:
            front = (a, b, c)
            back = (c, b, a)
        else:
            front = (a, c, b)
            back = (b, c, a)
        mb.add_face([fverts[i] for i in front],
                    [leaf_uv(quad, local[i][0], local[i][1]) for i in front], mat_idx, False)
        mb.add_face([bverts[i] for i in back],
                    [leaf_uv(quad, local[i][0], local[i][1]) for i in back], mat_idx, False)


# ----------------------------------------------------------------------------
# tree skeleton
# ----------------------------------------------------------------------------
rng = random.Random(20261223)
LEAVES = []           # (center, facing, axis, length, quad)


def random_perp(t, rng):
    return ortho_perp(Vector((rng.uniform(-1, 1), rng.uniform(-1, 1), rng.uniform(-1, 1))), t)


def add_leaves_on_branch(pts, radii, depth, leaf_scale):
    """Scatter leaves along a twig. pts: polyline Vectors."""
    if depth < 3:
        return
    density = 3 if depth == 3 else 5
    for i in range(len(pts) - 1):
        p0, p1 = pts[i], pts[i + 1]
        seg = p1 - p0
        seg_len = seg.length
        if seg_len < 1e-5:
            continue
        for _ in range(density):
            tt = rng.uniform(0.05, 1.0)
            base = p0 + seg * tt
            # outward from branch axis + upward bias
            axis_dir = seg.normalized()
            off = random_perp(axis_dir, rng)
            off = (off + Vector((0, 0, 0.35))).normalized()
            pos = base + off * rng.uniform(0.06, 0.42)
            # leaf orientation
            facing = Vector((rng.uniform(-1, 1), rng.uniform(-1, 1), rng.uniform(-0.2, 1.0)))
            if facing.length_squared < 1e-4:
                facing = Vector((0, 0, 1))
            facing = (facing + off * 0.8).normalized()
            leaf_axis = (off * 0.55 + Vector((0, 0, -0.55)) + random_perp(axis_dir, rng) * 0.5).normalized()
            length = rng.uniform(0.22, 0.38) * leaf_scale
            quad = rng.randrange(4)
            LEAVES.append((pos, facing, leaf_axis, length, quad))

    # terminal cluster
    tip = pts[-1]
    dir_end = (pts[-1] - pts[-2]).normalized()
    for _ in range(5):
        off = random_perp(dir_end, rng)
        pos = tip + off * rng.uniform(0.02, 0.28) + dir_end * rng.uniform(-0.05, 0.12)
        facing = (dir_end * 0.4 + Vector((rng.uniform(-0.8, 0.8), rng.uniform(-0.8, 0.8), rng.uniform(0.1, 1.0)))).normalized()
        leaf_axis = (off + dir_end * 0.5 + Vector((0, 0, -0.25))).normalized()
        length = rng.uniform(0.22, 0.36) * leaf_scale
        LEAVES.append((pos, facing, leaf_axis, length, rng.randrange(4)))


def grow_branch(mb, start, direction, length, radius, depth, max_depth=4):
    """Grow one branch: curved polyline tube + recursive children + leaves on twigs."""
    seg_count = max(3, 6 - depth)
    pts = [start.copy()]
    dirs = [direction.normalized()]
    cur = start.copy()
    d = direction.normalized()

    # behavior tuning per depth: photo (upward pull), droop (downward sag at tip), turn jitter
    if depth == 0:
        photo, droop, jitter = 0.045, 0.0, 0.10
    elif depth == 1:
        photo, droop, jitter = 0.035, 0.015, 0.12
    elif depth == 2:
        photo, droop, jitter = 0.02, 0.035, 0.14
    elif depth == 3:
        photo, droop, jitter = 0.055, 0.03, 0.16
    else:
        photo, droop, jitter = 0.09, 0.02, 0.18

    seg_len = length / seg_count
    for i in range(seg_count):
        frac = (i + 1) / seg_count
        axis = random_perp(d, rng)
        d = rotate_about(d, axis, rng.uniform(-jitter, jitter))
        d = d + Vector((0, 0, photo - droop * frac))
        d.normalize()
        cur = cur + d * seg_len
        pts.append(cur.copy())
        dirs.append(d.copy())

    # radii along the branch: taper with slight knobbiness
    radii = []
    for i in range(len(pts)):
        frac = i / (len(pts) - 1)
        rr = radius * (1.0 - 0.72 * frac)
        rr *= 1.0 + 0.08 * math.sin(frac * 11.0 + depth)
        radii.append(max(rr, 0.012))

    path = [(pts[i], radii[i]) for i in range(len(pts))]
    sides = 10 if depth == 0 else (8 if depth == 1 else (6 if depth == 2 else (5 if depth == 3 else 4)))
    u_rep = 2 if depth == 0 else 1
    v_scale = 1.15 if depth <= 1 else 1.6
    add_tube(mb, path, sides, u_rep, v_scale, mat_idx=0, cap_start=False, cap_end=True, smooth=True)

    # leaves on twigs
    add_leaves_on_branch(pts, radii, depth, leaf_scale=1.0)

    if depth >= max_depth:
        return

    # children
    if depth == 0:
        child_count = rng.choice([2, 3, 3])
    elif depth == 1:
        child_count = rng.choice([2, 3])
    elif depth == 2:
        child_count = 2
    else:
        child_count = rng.choice([1, 2])

    child_len_scale = 0.66 if depth < 2 else 0.68
    child_rad_scale = 0.62
    spawn_start = 0.32 if depth == 0 else 0.35

    for ci in range(child_count):
        # spread spawn positions along the branch (skip the last third so the tip keeps growing)
        tpos = spawn_start + (1.0 - spawn_start) * (ci + rng.uniform(0.1, 0.95)) / child_count
        tpos = min(tpos, 0.94)
        # locate on polyline
        fi = tpos * (len(pts) - 1)
        i0 = int(fi)
        i0 = min(i0, len(pts) - 2)
        f = fi - i0
        p = pts[i0].lerp(pts[i0 + 1], f)
        pd = dirs[i0].lerp(dirs[i0 + 1], f).normalized()
        r_here = radii[i0] * (1 - f) + radii[i0 + 1] * f

        # child direction: rotate around a random perpendicular axis
        axis = random_perp(pd, rng)
        angle = math.radians(rng.uniform(28.0, 52.0) if depth < 2 else rng.uniform(30.0, 58.0))
        cd = rotate_about(pd, axis, angle)
        # keep branches from going back down into the trunk at low depth
        if cd.z < -0.15 and depth < 2:
            cd.z = abs(cd.z) * 0.6 + 0.15
            cd.normalize()
        clen = length * child_len_scale * rng.uniform(0.82, 1.08)
        crad = max(r_here * child_rad_scale, 0.014)
        grow_branch(mb, p - pd * 0.02, cd, clen, crad, depth + 1, max_depth)


def build_tree():
    mb = MeshBuilder()
    LEAVES.clear()

    # ---- trunk -------------------------------------------------------------
    trunk_h = 3.6
    rings = 14
    pts = []
    for i in range(rings + 1):
        z = trunk_h * i / rings
        # gentle S lean
        x = 0.16 * math.sin(z * 0.85) + 0.05 * math.sin(z * 2.1 + 0.7)
        y = 0.10 * math.sin(z * 0.65 + 1.1)
        base_r = 0.34 * (1.0 - 0.56 * (z / trunk_h) ** 0.85)
        flare = 0.17 * math.exp(-z / 0.33)
        r = base_r + flare
        pts.append((Vector((x, y, z)), r))
    add_tube(mb, pts, sides=14, u_rep=3.0, v_scale=1.25, mat_idx=0, cap_start=False, cap_end=True, smooth=True)

    # ---- roots -------------------------------------------------------------
    root_count = 7
    for ri in range(root_count):
        ang = 2.0 * math.pi * (ri + rng.uniform(-0.18, 0.18)) / root_count
        dir_xy = Vector((math.cos(ang), math.sin(ang), 0.0))
        rlen = rng.uniform(1.0, 1.7)
        rpts = []
        nseg = 5
        for si in range(nseg + 1):
            f = si / nseg
            out = 0.18 + rlen * f
            wig = 0.10 * math.sin(f * 4.0 + ri * 1.3)
            tang = Vector((-dir_xy.y, dir_xy.x, 0.0))
            pos = dir_xy * out + tang * wig
            # start up on the trunk flare, dive into the ground
            pos.z = 0.50 * (1 - f) ** 1.8 + 0.02 - 0.06 * f
            if si == 0:
                pos.z = 0.55
            rad = 0.145 * (1 - 0.82 * f) + 0.030
            if si == 0:
                rad = 0.19
            rpts.append((pos, rad))
        add_tube(mb, rpts, sides=8, u_rep=1.0, v_scale=1.4, mat_idx=0, cap_start=False, cap_end=True, smooth=True)

    # ---- main limbs ---------------------------------------------------------
    limb_count = 6
    for li in range(limb_count):
        ang = 2.0 * math.pi * (li + rng.uniform(-0.22, 0.22)) / limb_count
        # limbs spiral up the upper trunk
        h = 2.05 + (trunk_h - 0.35 - 2.05) * (li / (limb_count - 1)) * 0.92 + rng.uniform(-0.08, 0.08)
        h = min(h, trunk_h - 0.25)
        tx = 0.16 * math.sin(h * 0.85) + 0.05 * math.sin(h * 2.1 + 0.7)
        ty = 0.10 * math.sin(h * 0.65 + 1.1)
        trunk_pt = Vector((tx, ty, h))
        # limb elevation: lower limbs reach out more horizontally
        elev = math.radians(26.0 + 44.0 * (li / (limb_count - 1)) + rng.uniform(-6, 6))
        out = Vector((math.cos(ang) * math.cos(elev), math.sin(ang) * math.cos(elev), math.sin(elev)))
        length = rng.uniform(1.9, 2.5) * (1.0 - 0.18 * (li / (limb_count - 1)))
        grow_branch(mb, trunk_pt + out * 0.06, out, length, 0.145, 0, max_depth=4)

    # leader: a central branch continuing the trunk upward
    top_pt = pts[-1][0]
    grow_branch(mb, top_pt, Vector((0.15, -0.10, 1.0)).normalized(), 1.85, 0.135, 0, max_depth=4)

    # ---- leaves -------------------------------------------------------------
    print("bark verts so far:", len(mb.verts), "leaves:", len(LEAVES))
    for (pos, facing, axis, length, quad) in LEAVES:
        add_leaf(mb, pos, facing, axis, length, quad, mat_idx=1)
    print("total verts:", len(mb.verts), "faces:", len(mb.faces))
    return mb


# ----------------------------------------------------------------------------
# materials
# ----------------------------------------------------------------------------
def make_material(name, tex_dir, base_png, normal_png, orm_png):
    mat = bpy.data.materials.new(name)
    mat.use_nodes = True
    nt = mat.node_tree
    nt.nodes.clear()

    out = nt.nodes.new("ShaderNodeOutputMaterial")
    out.location = (500, 0)
    bsdf = nt.nodes.new("ShaderNodeBsdfPrincipled")
    bsdf.location = (200, 0)
    nt.links.new(bsdf.outputs["BSDF"], out.inputs["Surface"])

    def load_img(fn, non_color):
        img = bpy.data.images.load(os.path.join(tex_dir, fn))
        if non_color:
            img.colorspace_settings.name = 'Non-Color'
        return img

    # base color
    t_base = nt.nodes.new("ShaderNodeTexImage")
    t_base.image = load_img(base_png, False)
    t_base.location = (-400, 260)
    nt.links.new(t_base.outputs["Color"], bsdf.inputs["Base Color"])

    # normal
    t_nrm = nt.nodes.new("ShaderNodeTexImage")
    t_nrm.image = load_img(normal_png, True)
    t_nrm.location = (-620, -60)
    nrm_map = nt.nodes.new("ShaderNodeNormalMap")
    nrm_map.location = (-260, -60)
    nt.links.new(t_nrm.outputs["Color"], nrm_map.inputs["Color"])
    nt.links.new(nrm_map.outputs["Normal"], bsdf.inputs["Normal"])

    # ORM -> R=AO, G=Roughness, B=Metallic  (glTF packs metallicRoughness in G/B)
    t_orm = nt.nodes.new("ShaderNodeTexImage")
    t_orm.image = load_img(orm_png, True)
    t_orm.location = (-620, -380)
    sep = nt.nodes.new("ShaderNodeSeparateColor")
    sep.location = (-300, -380)
    nt.links.new(t_orm.outputs["Color"], sep.inputs["Color"])
    nt.links.new(sep.outputs["Green"], bsdf.inputs["Roughness"])
    nt.links.new(sep.outputs["Blue"], bsdf.inputs["Metallic"])
    return mat


def export_glb(glb_path):
    bpy.ops.object.select_all(action='SELECT')
    props = bpy.ops.export_scene.gltf.get_rna_type().properties.keys()
    kwargs = {
        "filepath": glb_path,
        "export_format": 'GLB',
        "use_selection": False,
        "export_apply": True,
        "export_animations": False,
        "export_cameras": False,
        "export_lights": False,
        "export_yup": True,
        "export_materials": 'EXPORT',
        "export_image_format": 'AUTO',
        "export_texcoords": True,
        "export_normals": True,
        "export_tangents": False,
    }
    kwargs = {k: v for k, v in kwargs.items() if k in props or k == "filepath"}
    bpy.ops.export_scene.gltf(**kwargs)


def main():
    args = parse_args()
    bpy.ops.wm.read_factory_settings(use_empty=True)
    scene = bpy.context.scene

    mb = build_tree()

    mesh = bpy.data.meshes.new("oak_tree_mesh")
    mesh.from_pydata(mb.verts, [], mb.faces)
    mesh.update()

    # uvs
    uv_layer = mesh.uv_layers.new(name="UVMap")
    loop_total = len(mesh.loops)
    flat_uvs = [0.0] * (loop_total * 2)
    # faces were added in the same order as polygons -> loops are contiguous
    li = 0
    for fi, poly in enumerate(mesh.polygons):
        for k in range(poly.loop_total):
            u, v = mb.uvs[li]
            flat_uvs[(poly.loop_start + k) * 2] = u
            flat_uvs[(poly.loop_start + k) * 2 + 1] = v
            li += 1
    uv_layer.data.foreach_set("uv", flat_uvs)

    # materials
    bark = make_material("Bark", args["tex"], "bark_basecolor.png", "bark_normal.png", "bark_orm.png")
    leaves = make_material("Leaves", args["tex"], "leaf_basecolor.png", "leaf_normal.png", "leaf_orm.png")
    mesh.materials.append(bark)
    mesh.materials.append(leaves)

    # per-face material / smooth
    mesh.polygons.foreach_set("material_index", mb.face_mats)
    mesh.polygons.foreach_set("use_smooth", mb.face_smooth)
    mesh.update()

    obj = bpy.data.objects.new("OakTree", mesh)
    scene.collection.objects.link(obj)

    # bbox printout for sanity
    xs = [v[0] for v in mb.verts]
    ys = [v[1] for v in mb.verts]
    zs = [v[2] for v in mb.verts]
    print("bounds x[%.2f, %.2f] y[%.2f, %.2f] z[%.2f, %.2f]" % (
        min(xs), max(xs), min(ys), max(ys), min(zs), max(zs)))

    os.makedirs(os.path.dirname(args["blend"]), exist_ok=True)
    os.makedirs(os.path.dirname(args["glb"]), exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(args["blend"]))
    export_glb(os.path.abspath(args["glb"]))
    print("saved:", args["blend"], args["glb"])


if __name__ == "__main__":
    main()
