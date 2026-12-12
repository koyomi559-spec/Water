#!/usr/bin/env python3
r"""
Bake a physically simulated, bottom-anchored directional liquid water splash
8x8 Flipbook (2048x2048 Linear RGBA) for Water E13 (OceanSprayGPU.shader)
using local headless Blender 4.5 Mantaflow FLIP fluid simulation.

Channel contract (matches Assets/Shader/OceanSprayGPU.shader):
  R: Directional liquid sheet & spray density (Linear, bottom-anchored)
  G: Camera/Tangent-space liquid surface normal X (0.5 neutral, +Right)
  B: Camera/Tangent-space liquid surface normal Y (0.5 neutral, +Up)
  A: Crisp high-frequency water droplets & lacy sheet-edge breakup mask

Usage:
  python tools/bake_directional_splash_flipbook.py \
      --out-dir .agent/captures/asset-scout/bl-pc09-trio/c1_splash_bake \
      --blender-exe "C:\Program Files\Blender Foundation\Blender 4.5\blender.exe"
"""

import argparse
import json
import math
import shutil
import subprocess
import sys
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw
from scipy.ndimage import distance_transform_edt, gaussian_filter, sobel


BLENDER_BAKE_SCRIPT = r'''
import math
import os
import sys
import bpy
from mathutils import Vector

argv = sys.argv
if "--" in argv:
    argv = argv[argv.index("--") + 1:]
else:
    argv = []

out_dir = argv[0]
res_max = int(argv[1]) if len(argv) > 1 else 96
total_frames = int(argv[2]) if len(argv) > 2 else 68
start_render = int(argv[3]) if len(argv) > 3 else 3
num_flip_frames = 64

norm_dir = os.path.join(out_dir, "frames_normal")
drop_dir = os.path.join(out_dir, "frames_droplets")
cache_dir = os.path.join(out_dir, "fluid_cache")
os.makedirs(norm_dir, exist_ok=True)
os.makedirs(drop_dir, exist_ok=True)
os.makedirs(cache_dir, exist_ok=True)

bpy.ops.wm.read_factory_settings(use_empty=True)
scene = bpy.context.scene
scene.frame_start = 1
scene.frame_end = total_frames
scene.render.fps = 30

# Render engine: EEVEE Next (Blender 4.2+) with Raw linear color management
try:
    scene.render.engine = 'BLENDER_EEVEE_NEXT'
except Exception:
    scene.render.engine = 'BLENDER_EEVEE'

scene.render.resolution_x = 256
scene.render.resolution_y = 256
scene.render.resolution_percentage = 100
scene.render.film_transparent = True
scene.render.image_settings.file_format = 'PNG'
scene.render.image_settings.color_mode = 'RGBA'
scene.render.image_settings.color_depth = '16'
scene.view_settings.view_transform = 'Raw'
scene.view_settings.look = 'None'
scene.view_settings.exposure = 0.0
scene.view_settings.gamma = 1.0

if hasattr(scene, "eevee"):
    if hasattr(scene.eevee, "taa_render_samples"):
        scene.eevee.taa_render_samples = 8
    if hasattr(scene.eevee, "use_shadows"):
        scene.eevee.use_shadows = False

# Empty black transparent world
world = bpy.data.worlds.new("SplashWorld")
scene.world = world
world.use_nodes = True
bg = world.node_tree.nodes.get("Background")
if bg:
    bg.inputs[0].default_value = (0.0, 0.0, 0.0, 1.0)
    bg.inputs[1].default_value = 0.0

# 1. Fluid Domain (X: 5.4m, Y: 2.8m, Z: 5.4m), bottom at Z=0
bpy.ops.mesh.primitive_cube_add(size=1.0, location=(0.0, 0.0, 2.7))
domain = bpy.context.active_object
domain.name = "SplashDomain"
domain.scale = (5.4, 2.8, 5.4)
bpy.ops.object.transform_apply(scale=True)

dom_mod = domain.modifiers.new(name="Fluid", type='FLUID')
dom_mod.fluid_type = 'DOMAIN'
ds = dom_mod.domain_settings
ds.domain_type = 'LIQUID'
ds.resolution_max = res_max
ds.time_scale = 0.62
ds.cfl_condition = 4.0
ds.timesteps_max = 4
ds.timesteps_min = 1
ds.use_collision_border_front = False
ds.use_collision_border_back = False
ds.use_collision_border_left = False
ds.use_collision_border_right = False
ds.use_collision_border_top = False
ds.use_collision_border_bottom = False

# FLIP surface + mesh tuning for tearing thin water sheets & ligaments
ds.flip_ratio = 0.97
ds.particle_max = 16
ds.particle_min = 4
ds.particle_number = 2
ds.particle_randomness = 0.18
ds.use_mesh = True
ds.mesh_scale = 2
ds.mesh_particle_radius = 1.55
ds.mesh_smoothen_pos = 1
ds.mesh_smoothen_neg = 1
ds.use_spray_particles = True
ds.use_foam_particles = False
ds.use_bubble_particles = False
for k, v in [
    ("sndparticle_potential_max_wavecrest", 2.0),
    ("sndparticle_potential_min_wavecrest", 0.65),
    ("sndparticle_potential_max_trappedair", 12.0),
    ("sndparticle_potential_min_trappedair", 3.5),
    ("sndparticle_sampling_wavecrest", 90),
    ("sndparticle_sampling_trappedair", 60),
    ("sndparticle_life_min", 0.8),
    ("sndparticle_life_max", 2.4),
    ("sndparticle_potential_radius", 2),
    ("sndparticle_update_radius", 2),
]:
    if hasattr(ds, k):
        setattr(ds, k, v)

ds.cache_type = 'ALL'
ds.cache_directory = cache_dir
ds.cache_frame_start = 1
ds.cache_frame_end = total_frames
ds.cache_data_format = 'UNI'
ds.cache_mesh_format = 'BOBJECT'

# 2. Directional Fan Inflow Emitters (bottom-anchored impact impulse, active frames 1..8)
def add_jet(name, loc, scale, rot_euler, vel, off_frame):
    bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=2, radius=0.5, location=loc)
    obj = bpy.context.active_object
    obj.name = name
    obj.scale = scale
    obj.rotation_euler = rot_euler
    bpy.ops.object.transform_apply(scale=True, rotation=True)
    mod = obj.modifiers.new(name="Fluid", type='FLUID')
    mod.fluid_type = 'FLOW'
    fs = mod.flow_settings
    fs.flow_type = 'LIQUID'
    fs.flow_behavior = 'INFLOW'
    fs.use_initial_velocity = True
    fs.velocity_coord = vel
    fs.subframes = 2
    fs.use_inflow = True
    fs.keyframe_insert(data_path="use_inflow", frame=1)
    fs.keyframe_insert(data_path="use_inflow", frame=off_frame - 1)
    fs.use_inflow = False
    fs.keyframe_insert(data_path="use_inflow", frame=off_frame)
    obj.hide_render = True
    return obj

# Central upward-fanning impact sheet + asymmetric left/right oblique wings (active frames 1..11 at time_scale=0.62)
add_jet("JetCenter", (0.0, 0.0, 0.38), (0.72, 0.30, 0.34), (0.0, 0.06, 0.0), (0.20, 0.0, 8.8), 11)
add_jet("JetLeft",   (-0.36, 0.04, 0.34), (0.44, 0.26, 0.28), (0.0, -0.36, 0.0), (-2.5, 0.18, 7.6), 10)
add_jet("JetRight",  (0.34, -0.04, 0.36), (0.48, 0.26, 0.30), (0.0, 0.32, 0.0), (2.2, -0.15, 8.0), 10)

# 3. Irregular Reef Lip Deflector right above emitters to split sheet into lacy crown & tendrils
bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=2, radius=0.22, location=(0.08, 0.02, 0.72))
rock1 = bpy.context.active_object
rock1.name = "SplitterLipA"
rock1.scale = (0.72, 0.55, 0.28)
bpy.ops.object.transform_apply(scale=True)
rmod1 = rock1.modifiers.new(name="Fluid", type='FLUID')
rmod1.fluid_type = 'EFFECTOR'
rmod1.effector_settings.effector_type = 'COLLISION'
rmod1.effector_settings.surface_distance = 0.02
rock1.hide_render = True

bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=2, radius=0.16, location=(-0.38, -0.03, 0.66))
rock2 = bpy.context.active_object
rock2.name = "SplitterLipB"
rock2.scale = (0.55, 0.50, 0.25)
bpy.ops.object.transform_apply(scale=True)
rmod2 = rock2.modifiers.new(name="Fluid", type='FLUID')
rmod2.fluid_type = 'EFFECTOR'
rmod2.effector_settings.effector_type = 'COLLISION'
rmod2.effector_settings.surface_distance = 0.02
rock2.hide_render = True

# 4. Mild Turbulence Field to tear liquid sheet into organic holes & filaments
bpy.ops.object.effector_add(type='TURBULENCE', location=(0.0, 0.0, 2.2))
turb = bpy.context.active_object
turb.field.strength = 4.2
turb.field.size = 0.55
turb.field.flow = 0.4
turb.field.noise = 0.25

# 5. Bake Mantaflow Simulation (Data + Mesh + Spray Particles)
print(f"[Blender] Baking Mantaflow FLIP liquid (res={res_max}, frames=1..{total_frames})...", flush=True)
bpy.context.view_layer.objects.active = domain
domain.select_set(True)
bpy.ops.fluid.bake_all()
print("[Blender] Fluid bake complete!", flush=True)

# 6. Camera-Space Normal Emission Material for Liquid Mesh
mat_norm = bpy.data.materials.new("LiquidCamNormal")
mat_norm.use_nodes = True
nt = mat_norm.node_tree
nt.nodes.clear()
n_geo = nt.nodes.new("ShaderNodeNewGeometry")
n_vtf = nt.nodes.new("ShaderNodeVectorTransform")
n_vtf.vector_type = 'NORMAL'
n_vtf.convert_from = 'WORLD'
n_vtf.convert_to = 'CAMERA'
n_mul = nt.nodes.new("ShaderNodeVectorMath")
n_mul.operation = 'SCALE'
n_mul.inputs["Scale"].default_value = 0.5
n_add = nt.nodes.new("ShaderNodeVectorMath")
n_add.operation = 'ADD'
n_add.inputs[1].default_value = (0.5, 0.5, 0.5)
n_emit = nt.nodes.new("ShaderNodeEmission")
n_emit.inputs["Strength"].default_value = 1.0
n_out = nt.nodes.new("ShaderNodeOutputMaterial")

nt.links.new(n_geo.outputs["Normal"], n_vtf.inputs["Vector"])
nt.links.new(n_vtf.outputs["Vector"], n_mul.inputs[0])
nt.links.new(n_mul.outputs["Vector"], n_add.inputs[0])
nt.links.new(n_add.outputs["Vector"], n_emit.inputs["Color"])
nt.links.new(n_emit.outputs["Emission"], n_out.inputs["Surface"])

domain.data.materials.clear()
domain.data.materials.append(mat_norm)

# White emission material for spray droplets pass
mat_white = bpy.data.materials.new("DropletWhite")
mat_white.use_nodes = True
wnt = mat_white.node_tree
wnt.nodes.clear()
w_emit = wnt.nodes.new("ShaderNodeEmission")
w_emit.inputs["Color"].default_value = (1.0, 1.0, 1.0, 1.0)
w_emit.inputs["Strength"].default_value = 1.0
w_out = wnt.nodes.new("ShaderNodeOutputMaterial")
wnt.links.new(w_emit.outputs["Emission"], w_out.inputs["Surface"])

# Droplet icosphere prototype for particle rendering
bpy.ops.mesh.primitive_ico_sphere_add(subdivisions=1, radius=0.032, location=(0.0, 0.0, -20.0))
drop_proto = bpy.context.active_object
drop_proto.name = "DropProto"
drop_proto.data.materials.append(mat_white)

# Configure particle systems on domain for Pass 2
spray_psys = []
for ps in domain.particle_systems:
    ps.settings.render_type = 'OBJECT'
    ps.settings.instance_object = drop_proto
    ps.settings.particle_size = 1.0
    ps.settings.size_random = 0.55
    if "spray" in ps.name.lower() or "spray" in ps.settings.name.lower():
        ps.settings.particle_size = 1.15
        spray_psys.append(ps)
    else:
        # Liquid core FLIP particles smaller
        ps.settings.particle_size = 0.65

# 7. Orthographic Front Camera (bottom-anchored with comfortable top/side headroom)
cam_data = bpy.data.cameras.new("SplashOrthoCam")
cam_data.type = 'ORTHO'
cam_data.ortho_scale = 6.2
cam_data.clip_start = 0.1
cam_data.clip_end = 50.0
cam_obj = bpy.data.objects.new("SplashOrthoCam", cam_data)
scene.collection.objects.link(cam_obj)
cam_obj.location = (0.0, -8.0, 2.95)
cam_obj.rotation_euler = (math.radians(90.0), 0.0, 0.0)
scene.camera = cam_obj

# Pass 1: Render Liquid Mesh (Camera-Space Normal + Silhouette Alpha), particles hidden
domain.show_instancer_for_render = True
for ps in domain.particle_systems:
    ps.settings.render_type = 'NONE'

print("[Blender] Rendering Pass 1 (Liquid Mesh Camera-Space Normals + Alpha)...", flush=True)
for idx in range(num_flip_frames):
    f = start_render + idx
    scene.frame_set(f)
    scene.render.filepath = os.path.join(norm_dir, f"frame_{idx:03d}.png")
    bpy.ops.render.render(write_still=True)

# Pass 2: Render Secondary Spray & Ballistic Droplets only (mesh hidden via show_instancer_for_render=False)
domain.show_instancer_for_render = False
for ps in domain.particle_systems:
    ps.settings.render_type = 'OBJECT'
    ps.settings.instance_object = drop_proto

print("[Blender] Rendering Pass 2 (FLIP & Spray Ballistic Droplets)...", flush=True)
for idx in range(num_flip_frames):
    f = start_render + idx
    scene.frame_set(f)
    scene.render.filepath = os.path.join(drop_dir, f"frame_{idx:03d}.png")
    bpy.ops.render.render(write_still=True)

print("[Blender] All 64x2 frames rendered cleanly!", flush=True)
'''


def smoothstep(e0: float, e1: float, x: np.ndarray | float):
    t = np.clip((x - e0) / max(e1 - e0, 1e-6), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def make_cell_safe_mask(size: int, hard_margin: int = 4, soft_margin: int = 12, bottom_soft: int = 8) -> np.ndarray:
    yy, xx = np.mgrid[0:size, 0:size]
    d_left = xx
    d_right = (size - 1) - xx
    d_top = yy
    d_bot = (size - 1) - yy
    m_lr = smoothstep(hard_margin, soft_margin, np.minimum(d_left, d_right))
    m_top = smoothstep(hard_margin, soft_margin, d_top)
    m_bot = smoothstep(2, bottom_soft, d_bot)
    return (m_lr * m_top * m_bot).astype(np.float32)


def load_16bit_rgba(path: Path) -> np.ndarray:
    im = Image.open(path)
    arr = np.asarray(im)
    if arr.dtype == np.uint16:
        return arr.astype(np.float32) / 65535.0
    return arr.astype(np.float32) / 255.0


def pack_flipbook(out_dir: Path, out_png: Path) -> dict:
    norm_dir = out_dir / "frames_normal"
    drop_dir = out_dir / "frames_droplets"
    grid = 8
    cell = 256
    num_frames = grid * grid
    safe_mask = make_cell_safe_mask(cell, hard_margin=4, soft_margin=14, bottom_soft=8)

    atlas = np.zeros((grid * cell, grid * cell, 4), dtype=np.uint8)
    stats = {"non_empty_frames": 0, "peak_r": 0.0, "peak_a": 0.0, "mean_r_mid": 0.0}

    # Pre-scan bounding box across all frames to auto-center/maximize fill while preserving bottom anchor!
    raw_norms = []
    raw_drops = []
    max_alpha_union = np.zeros((cell, cell), dtype=np.float32)
    for i in range(num_frames):
        n_arr = load_16bit_rgba(norm_dir / f"frame_{i:03d}.png")
        d_arr = load_16bit_rgba(drop_dir / f"frame_{i:03d}.png")
        raw_norms.append(n_arr)
        raw_drops.append(d_arr)
        max_alpha_union = np.maximum(max_alpha_union, np.maximum(n_arr[..., 3], d_arr[..., 3]))

    # Compute tight crop box across entire animation, anchored at bottom, keeping 1:1 aspect ratio
    ys, xs = np.where(max_alpha_union > 0.05)
    if len(xs) > 100:
        x_min, x_max = int(xs.min()), int(xs.max())
        y_min, y_max = int(ys.min()), int(ys.max())
        cx = 0.5 * (x_min + x_max)
        w = (x_max - x_min + 1) * 1.14
        h = (y_max - y_min + 1) * 1.12
        side = int(max(w, h, 96))
        side = min(side, cell)
        bx0 = int(round(cx - side * 0.5))
        bx0 = max(0, min(cell - side, bx0))
        by1 = min(cell, y_max + int(side * 0.04))
        by0 = max(0, by1 - side)
        by1 = by0 + side
    else:
        bx0, by0, side = 0, 0, cell

    def crop_and_resize(arr: np.ndarray) -> np.ndarray:
        if side == cell and bx0 == 0 and by0 == 0:
            return arr
        sub = arr[by0:by0 + side, bx0:bx0 + side]
        # Resize each channel cleanly with bilinear/lanczos
        out = np.zeros((cell, cell, sub.shape[2]), dtype=np.float32)
        for ch in range(sub.shape[2]):
            im = Image.fromarray(np.round(np.clip(sub[..., ch], 0.0, 1.0) * 65535.0).astype(np.uint16))
            im_r = im.resize((cell, cell), Image.Resampling.BILINEAR)
            out[..., ch] = np.asarray(im_r, dtype=np.float32) / 65535.0
        return out

    mid_r_vals = []
    for i in range(num_frames):
        t = i / float(num_frames - 1)
        n_arr = crop_and_resize(raw_norms[i])
        d_arr = crop_and_resize(raw_drops[i])

        mesh_alpha = n_arr[..., 3]
        drop_alpha = d_arr[..., 3]
        nx_raw = n_arr[..., 0] * 2.0 - 1.0
        ny_raw = n_arr[..., 1] * 2.0 - 1.0
        nz_raw = np.clip(n_arr[..., 2] * 2.0 - 1.0, 0.0, 1.0)

        # Smooth temporal fade in/out so frame 0 and frame 63 never pop
        attack = float(smoothstep(0.0, 0.04, t + 0.015))
        decay = float(1.0 - 0.90 * smoothstep(0.68, 1.0, t))

        # R channel: Crisp liquid sheet core + airy spray droplets (normalized to rich dynamic range)
        mist_halo = gaussian_filter(drop_alpha, sigma=1.4, mode="constant", cval=0.0) * 0.62
        core_density = mesh_alpha * (0.55 + 0.45 * np.power(nz_raw, 0.55))
        R = np.clip(np.maximum(core_density, mist_halo) * 1.15 * attack * decay, 0.0, 1.0) * safe_mask

        # G, B channels: Native 3D camera-space liquid surface normals + fallback gradient on droplets
        # Blend native 3D normal on liquid mesh with Sobel normal on isolated droplets
        drop_h = gaussian_filter(drop_alpha, sigma=1.0, mode="constant", cval=0.0)
        dx_d = -sobel(drop_h, axis=1, mode="constant", cval=0.0) * 2.5
        dy_d = sobel(drop_h, axis=0, mode="constant", cval=0.0) * 2.5
        dmag = np.sqrt(dx_d * dx_d + dy_d * dy_d + 1.0)
        nx_d = np.clip(dx_d / dmag, -0.85, 0.85)
        ny_d = np.clip(dy_d / dmag, -0.85, 0.85)

        w_mesh = smoothstep(0.08, 0.35, mesh_alpha)
        nx = nx_raw * w_mesh + nx_d * (1.0 - w_mesh)
        ny = ny_raw * w_mesh + ny_d * (1.0 - w_mesh)

        # Outward-dilate valid liquid normals 8 px into transparent halo to prevent dark mip seams
        valid = np.maximum(mesh_alpha, drop_alpha) > 0.08
        if np.any(valid):
            _, nearest_idx = distance_transform_edt(~valid, return_indices=True)
            nx_dil = nx[nearest_idx[0], nearest_idx[1]]
            ny_dil = ny[nearest_idx[0], nearest_idx[1]]
            dist_out = distance_transform_edt(~valid).astype(np.float32)
            halo_w = (1.0 - smoothstep(1.0, 9.0, dist_out)) * safe_mask
            nx = np.where(valid, nx, nx_dil) * halo_w
            ny = np.where(valid, ny, ny_dil) * halo_w
        else:
            nx = np.zeros_like(R)
            ny = np.zeros_like(R)

        G = np.clip(0.5 + 0.5 * nx, 0.0, 1.0)
        B = np.clip(0.5 + 0.5 * ny, 0.0, 1.0)

        # A channel: High-frequency droplets + thin filigree sheet edges (avoid solid white early blob)
        thin_edge = mesh_alpha * (1.0 - smoothstep(0.25, 0.82, nz_raw)) * 0.85
        highpass_filigree = np.clip((mesh_alpha - gaussian_filter(mesh_alpha, sigma=2.8)) * 2.2, 0.0, 1.0)
        isolated_drops = np.clip(drop_alpha * (1.0 - 0.55 * mesh_alpha), 0.0, 1.0)
        A = np.clip(np.maximum(isolated_drops * 1.15, np.maximum(thin_edge, highpass_filigree * 0.85)) * attack * (1.0 - 0.60 * smoothstep(0.76, 1.0, t)), 0.0, 1.0) * safe_mask

        if R.max() > 0.05 or A.max() > 0.05:
            stats["non_empty_frames"] += 1
        stats["peak_r"] = max(stats["peak_r"], float(R.max()))
        stats["peak_a"] = max(stats["peak_a"], float(A.max()))
        if 8 <= i <= 40:
            mid_r_vals.append(float(R.mean()))

        row, col = divmod(i, grid)
        y0, x0 = row * cell, col * cell
        frame_rgba = np.stack([R, G, B, A], axis=-1)
        atlas[y0:y0 + cell, x0:x0 + cell, :] = np.round(np.clip(frame_rgba, 0.0, 1.0) * 255.0).astype(np.uint8)

    stats["mean_r_mid"] = float(np.mean(mid_r_vals)) if mid_r_vals else 0.0
    stats["crop_box"] = [bx0, by0, side]

    out_png.parent.mkdir(parents=True, exist_ok=True)
    Image.fromarray(atlas, mode="RGBA").save(out_png, format="PNG", optimize=True)

    # Render QA visual preview sheet (Lit preview of 8 key frames + R/GB/A inspection)
    qa_path = out_dir / "qa_preview.png"
    key_frames = [2, 6, 12, 20, 30, 42, 52, 60]
    qa = Image.new("RGB", (len(key_frames) * 160 + 20, 4 * 168 + 44), (16, 22, 32))
    draw = ImageDraw.Draw(qa)
    row_labels = [
        "Row 1: Simulated Lit Water Splash (Ocean Background + Sun + Mie Backlit)",
        "Row 2: R Channel (Liquid Sheet & Spray Density)",
        "Row 3: GB Channels (Native 3D Liquid Camera-Space Normals)",
        "Row 4: A Channel (Ballistic Droplets & Filigree Breakup)",
    ]
    sun_dir = np.array([0.45, 0.65, 0.61], dtype=np.float32)
    sun_dir /= np.linalg.norm(sun_dir)

    for r_idx, lbl in enumerate(row_labels):
        draw.text((12, 8 + r_idx * 168), lbl, fill=(148, 210, 255))

    for idx, fnum in enumerate(key_frames):
        row, col = divmod(fnum, grid)
        tile = atlas[row * cell:(row + 1) * cell, col * cell:(col + 1) * cell].astype(np.float32) / 255.0
        R, G, B, A = tile[..., 0], tile[..., 1], tile[..., 2], tile[..., 3]
        nx = G * 2.0 - 1.0
        ny = B * 2.0 - 1.0
        nz = np.sqrt(np.clip(1.0 - nx * nx - ny * ny, 0.04, 1.0))
        ndotl = np.clip((nx * sun_dir[0] + ny * sun_dir[1] + nz * sun_dir[2] + 0.35) / 1.35, 0.0, 1.0)
        lit_alpha = np.clip(R * (0.55 + 0.45 * A) + 0.35 * A, 0.0, 1.0)
        bg_col = np.array([0.08, 0.24, 0.36], dtype=np.float32)
        water_col = np.stack([
            0.52 + 0.48 * ndotl,
            0.64 + 0.36 * ndotl,
            0.72 + 0.28 * ndotl,
        ], axis=-1)
        comp = bg_col[None, None, :] * (1.0 - lit_alpha[..., None]) + water_col * lit_alpha[..., None]

        views = [
            np.round(np.clip(comp, 0.0, 1.0) * 255.0).astype(np.uint8),
            np.round(np.clip(np.stack([R, R, R], axis=-1), 0.0, 1.0) * 255.0).astype(np.uint8),
            np.round(np.clip(np.stack([G, B, np.full_like(G, 0.85)], axis=-1), 0.0, 1.0) * 255.0).astype(np.uint8),
            np.round(np.clip(np.stack([A, A, A], axis=-1), 0.0, 1.0) * 255.0).astype(np.uint8),
        ]
        x_pos = 10 + idx * 160
        for r_idx, v in enumerate(views):
            im_v = Image.fromarray(v, mode="RGB").resize((148, 148), Image.Resampling.LANCZOS)
            qa.paste(im_v, (x_pos, 26 + r_idx * 168))
            if r_idx == 0:
                draw.text((x_pos + 4, 28), f"F{fnum:02d}", fill=(255, 240, 160))

    qa.save(qa_path, format="PNG")
    stats["qa_preview"] = str(qa_path)
    stats["out_png"] = str(out_png)
    return stats


def main() -> int:
    ap = argparse.ArgumentParser(description="Bake directional liquid water splash flipbook with Blender Mantaflow")
    ap.add_argument("--out-dir", required=True)
    ap.add_argument("--out-png", default="", help="Output 2048x2048 RGBA PNG path (defaults to <out-dir>/OceanSprayFlipbook_Directional.png)")
    ap.add_argument("--blender-exe", default=r"C:\Program Files\Blender Foundation\Blender 4.5\blender.exe")
    ap.add_argument("--res", type=int, default=96)
    ap.add_argument("--keep-cache", action="store_true")
    args = ap.parse_args()

    out_dir = Path(args.out_dir).resolve()
    out_dir.mkdir(parents=True, exist_ok=True)
    out_png = Path(args.out_png).resolve() if args.out_png else (out_dir / "OceanSprayFlipbook_Directional.png")

    blender_script = out_dir / "_blender_mantaflow_bake.py"
    blender_script.write_text(BLENDER_BAKE_SCRIPT, encoding="utf-8")

    cmd = [
        args.blender_exe,
        "--background",
        "--factory-startup",
        "--python-exit-code", "1",
        "--python", str(blender_script),
        "--",
        str(out_dir),
        str(args.res),
        "68",
        "3",
    ]
    print("[Runner] Launching Blender headless FLIP bake:", " ".join(cmd), flush=True)
    res = subprocess.run(cmd, check=False)
    if res.returncode != 0:
        print(f"[Error] Blender exited with code {res.returncode}", file=sys.stderr)
        return res.returncode

    stats = pack_flipbook(out_dir, out_png)
    if not args.keep_cache:
        cache_p = out_dir / "fluid_cache"
        if cache_p.exists():
            shutil.rmtree(cache_p, ignore_errors=True)

    print(json.dumps(stats, indent=2, ensure_ascii=False))
    return 0


if __name__ == "__main__":
    raise SystemExit(main())
