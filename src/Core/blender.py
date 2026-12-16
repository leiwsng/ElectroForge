"""ElectroForge fixed background worker. Only declarative solids cross the boundary."""
import json
import sys
from pathlib import Path

import bpy
from mathutils import Vector

args = sys.argv[sys.argv.index("--") + 1:] if "--" in sys.argv else [sys.argv[-1]]
tri_view = "--triview" in args
folder = Path([a for a in args if not a.startswith("--")][0])
parts = json.loads((folder / "parts.json").read_text(encoding="utf-8-sig"))
bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
points, faces = [], []
for idx, part in enumerate(parts):
    shape = part["shape"]
    if shape == "box":
        bpy.ops.mesh.primitive_cube_add(size=1)
    elif shape == "cylinder":
        bpy.ops.mesh.primitive_cylinder_add(vertices=32, radius=.5, depth=1)
    elif shape == "sphere":
        bpy.ops.mesh.primitive_uv_sphere_add(segments=20, ring_count=12, radius=.5)
    else:
        raise ValueError("Unknown solid")
    obj = bpy.context.object
    obj.scale = part["size"]
    obj.rotation_euler = part.get("rotation") or (0, 0, 0)
    obj.location = part["center"]
    color = part.get("color")
    if isinstance(color, list) and len(color) == 3:
        mat = bpy.data.materials.new(name=f"SolidMat_{idx}")
        mat.use_nodes = True
        bsdf = mat.node_tree.nodes.get("Principled BSDF")
        if bsdf is not None:
            bsdf.inputs["Base Color"].default_value = (float(color[0]), float(color[1]), float(color[2]), 1.0)
        obj.data.materials.append(mat)
    bpy.context.view_layer.update()
    mesh = obj.data
    mesh.calc_loop_triangles()
    base = len(points)
    faces.extend(base + i for tri in mesh.loop_triangles for i in tri.vertices)
    points.extend(obj.matrix_world @ v.co for v in mesh.vertices)

with (folder / "mesh.json").open("w") as out:
    json.dump(dict(vertices=[x for p in points for x in p], indices=faces), out)
bpy.ops.wm.obj_export(filepath=str(folder / "model.obj"), forward_axis='Y',
                      up_axis='Z', export_materials=False, export_triangulated_mesh=True)

low = Vector(tuple(min(p[i] for p in points) for i in range(3)))
high = Vector(tuple(max(p[i] for p in points) for i in range(3)))
span = max(1e-4, (high - low).length)
target = (high + low) * .5
bpy.ops.object.camera_add(location=target + Vector((1, -1.5, 1)) * span)
cam = scene.camera = bpy.context.object
cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler()
cam.data.type = 'ORTHO'
cam.data.ortho_scale = span * 1.12
cam.data.clip_start = span * .01
scene.world = bpy.data.worlds.new("Studio")
scene.world.color = (.22, .26, .34)
bpy.ops.object.light_add(type='SUN', rotation=(.5, -.45, 0))
bpy.context.object.data.energy = 3
scene.render.engine = 'CYCLES'
scene.cycles.device = 'CPU'
scene.cycles.samples = 6
scene.cycles.use_denoising = False
scene.render.resolution_x = scene.render.resolution_y = 512
scene.render.resolution_percentage = 100
scene.render.image_settings.file_format = 'PNG'
scene.render.filepath = "//preview.png"  # Relative to the saved .blend, even in paths containing template braces.
bpy.ops.wm.save_as_mainfile(filepath=str(folder / "model.blend"))
bpy.ops.render.render(write_still=True)

if tri_view:
    tile = 256
    scene.render.resolution_x = scene.render.resolution_y = tile
    views = [
        ("front", Vector((0, -2.0, 0))),
        ("side", Vector((2.0, 0, 0))),
        ("iso", Vector((1.0, -1.5, 1.0))),
    ]
    tiles = []
    for name, offset in views:
        cam.location = target + offset * span
        cam.rotation_euler = (target - cam.location).to_track_quat('-Z', 'Y').to_euler()
        vp = folder / f"_tile_{name}.png"
        scene.render.filepath = f"//_tile_{name}.png"
        bpy.ops.render.render(write_still=True)
        img = bpy.data.images.load(str(vp))
        tiles.append((img, list(img.pixels)))
    stitched = bpy.data.images.new("TriView", width=tile * 3, height=tile, alpha=True)
    buf = [0.0] * (tile * 3 * tile * 4)
    for vi, (_, px) in enumerate(tiles):
        for row in range(tile):
            src_off = row * tile * 4
            dst_off = (row * tile * 3 + vi * tile) * 4
            buf[dst_off:dst_off + tile * 4] = px[src_off:src_off + tile * 4]
    stitched.pixels = buf
    stitched.filepath_raw = str(folder / "preview_triview.png")
    stitched.file_format = 'PNG'
    stitched.save()
    for name, _ in views:
        vp = folder / f"_tile_{name}.png"
        if vp.exists():
            vp.unlink()
