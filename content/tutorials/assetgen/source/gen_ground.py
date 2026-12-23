"""Procedural grassy ground patch for the oak showcase scene (Blender headless).

Run:
    D:/blender/blender.exe --background --python content/tutorials/assetgen/source/gen_ground.py -- \
        --blend content/tutorials/assetgen/source/ground.blend \
        --glb content/tutorials/assetgen/source/ground.glb \
        --tex content/tutorials/assetgen/source

Outputs ground.blend + ground.glb (one mesh, one material with grass textures).
"""
import bpy
import math
import os
import sys


def parse_args():
    argv = sys.argv
    args = argv[argv.index("--") + 1:] if "--" in argv else []
    out = {
        "blend": os.path.join(os.path.dirname(os.path.abspath(__file__)), "ground.blend"),
        "glb": os.path.join(os.path.dirname(os.path.abspath(__file__)), "ground.glb"),
        "tex": os.path.dirname(os.path.abspath(__file__)),
    }
    i = 0
    while i < len(args):
        if args[i] == "--blend" and i + 1 < len(args):
            out["blend"] = args[i + 1]
            i += 2
        elif args[i] == "--glb" and i + 1 < len(args):
            out["glb"] = args[i + 1]
            i += 2
        elif args[i] == "--tex" and i + 1 < len(args):
            out["tex"] = os.path.abspath(args[i + 1])
            i += 2
        else:
            i += 1
    return out


def ground_height(x, y, r):
    # gentle mound under the tree, fading into soft rolling ripples
    dome = 0.075 * math.exp(-(r / 3.2) ** 2)
    ripples = 0.018 * math.sin(x * 0.55 + 0.7) * math.cos(y * 0.48 - 0.3) + 0.012 * math.sin(x * 1.35 - y * 1.1)
    return dome + ripples - 0.02


def build_ground(radius=15.0, rings=22, sectors=72, uv_tile=4.0):
    verts = [(0.0, 0.0, ground_height(0.0, 0.0, 0.0))]
    for ring in range(1, rings + 1):
        # denser rings near the middle where the trunk sits
        t = ring / rings
        r = radius * (t ** 1.35)
        for s in range(sectors):
            a = 2.0 * math.pi * s / sectors
            x = r * math.cos(a)
            y = r * math.sin(a)
            verts.append((x, y, ground_height(x, y, r)))

    def vid(ring, s):
        return 1 + (ring - 1) * sectors + (s % sectors)

    faces = []
    for s in range(sectors):
        faces.append((0, vid(1, s), vid(1, s + 1)))
    for ring in range(1, rings):
        for s in range(sectors):
            faces.append((vid(ring, s), vid(ring + 1, s), vid(ring + 1, s + 1), vid(ring, s + 1)))

    uvs = [(v[0] / uv_tile + 0.5, v[1] / uv_tile + 0.5) for v in verts]
    return verts, faces, uvs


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

    t_base = nt.nodes.new("ShaderNodeTexImage")
    t_base.image = load_img(base_png, False)
    t_base.location = (-400, 260)
    nt.links.new(t_base.outputs["Color"], bsdf.inputs["Base Color"])

    t_nrm = nt.nodes.new("ShaderNodeTexImage")
    t_nrm.image = load_img(normal_png, True)
    t_nrm.location = (-620, -60)
    nrm_map = nt.nodes.new("ShaderNodeNormalMap")
    nrm_map.location = (-260, -60)
    nt.links.new(t_nrm.outputs["Color"], nrm_map.inputs["Color"])
    nt.links.new(nrm_map.outputs["Normal"], bsdf.inputs["Normal"])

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

    verts, faces, uvs = build_ground()
    mesh = bpy.data.meshes.new("ground_mesh")
    mesh.from_pydata(verts, [], faces)
    mesh.update()

    uv_layer = mesh.uv_layers.new(name="UVMap")
    flat_uvs = [0.0] * (len(mesh.loops) * 2)
    li = 0
    for poly in mesh.polygons:
        for k in range(poly.loop_total):
            u, v = uvs[poly.vertices[k]]
            flat_uvs[(poly.loop_start + k) * 2] = u
            flat_uvs[(poly.loop_start + k) * 2 + 1] = v
            li += 1
    uv_layer.data.foreach_set("uv", flat_uvs)

    mat = make_material("GrassGround", args["tex"], "grass_basecolor.png", "grass_normal.png", "grass_orm.png")
    mesh.materials.append(mat)
    mesh.polygons.foreach_set("use_smooth", [True] * len(mesh.polygons))
    mesh.update()

    obj = bpy.data.objects.new("Ground", mesh)
    scene.collection.objects.link(obj)

    xs = [v[0] for v in verts]
    ys = [v[1] for v in verts]
    zs = [v[2] for v in verts]
    print("ground bounds x[%.2f, %.2f] y[%.2f, %.2f] z[%.2f, %.2f]" % (
        min(xs), max(xs), min(ys), max(ys), min(zs), max(zs)))

    os.makedirs(os.path.dirname(os.path.abspath(args["blend"])), exist_ok=True)
    os.makedirs(os.path.dirname(os.path.abspath(args["glb"])), exist_ok=True)
    bpy.ops.wm.save_as_mainfile(filepath=os.path.abspath(args["blend"]))
    export_glb(os.path.abspath(args["glb"]))
    print("saved:", args["blend"], args["glb"])


if __name__ == "__main__":
    main()
