#!/usr/bin/env python3
"""
Fetch CC0 1.0 source assets and pack Linear 4-channel textures for E06 & E13:
  1. Assets/Textures/Ocean/OceanFoamMultiChannel_Mask.png (2048x2048 seamless RGBA)
  2. Assets/Textures/Ocean/OceanSprayFlipbook.png         (2048x2048 8x8 RGBA flipbook)

All CC0 archives are cached in .agent/cache/cc0-sources/ and QA contact sheets
are written to .agent/captures/e06-e13-assets/ (both gitignored, never under Assets/).
"""

import argparse
import io
import os
import shutil
import time
import urllib.request
import zipfile
from pathlib import Path

import numpy as np
from PIL import Image, ImageDraw, ImageFont
from scipy.ndimage import binary_dilation, distance_transform_edt, gaussian_filter, sobel

REPO_ROOT = Path(__file__).resolve().parent.parent
CACHE_DIR = REPO_ROOT / ".agent" / "cache" / "cc0-sources"
QA_DIR = REPO_ROOT / ".agent" / "captures" / "e06-e13-assets"
OUT_FOAM = REPO_ROOT / "Assets" / "Textures" / "Ocean" / "OceanFoamMultiChannel_Mask.png"
OUT_SPRAY = REPO_ROOT / "Assets" / "Textures" / "Ocean" / "OceanSprayFlipbook.png"

SCRATCH_FALLBACK_DIR = Path(
    r"C:\Users\33749\.gemini\antigravity\brain\cdc06818-070e-4028-80f0-bbab1d68b4f2\scratch"
)

ASSETS = {
    "Foam001_2K-PNG.zip": {
        "url": "https://ambientcg.com/get?file=Foam001_2K-PNG.zip",
        "scratch_alias": None,
    },
    "Foam002_2K-PNG.zip": {
        "url": "https://ambientcg.com/get?file=Foam002_2K-PNG.zip",
        "scratch_alias": None,
    },
    "Foam003_2K-PNG.zip": {
        "url": "https://ambientcg.com/get?file=Foam003_2K-PNG.zip",
        "scratch_alias": None,
    },
    "Explosion01-light-nofire-sequence-tga.zip": {
        "url": "https://unity3d.com/files/labs/downloads/vfx/assets01/Explosion01-light-nofire/Explosion01-light-nofire-sequence-tga.zip",
        "scratch_alias": "Explosion01LightNofire_seq.zip",
    },
    "WispySmoke02-sequence-tga.zip": {
        "url": "https://unity3d.com/files/labs/downloads/vfx/assets01/WispySmoke02/WispySmoke02-sequence-tga.zip",
        "scratch_alias": "WispySmoke02_seq.zip",
    },
}


def validate_zip(path: Path) -> bool:
    if not path.exists() or path.stat().st_size < 1024:
        return False
    try:
        with zipfile.ZipFile(path, "r") as zf:
            return len(zf.namelist()) > 0
    except zipfile.BadZipFile:
        return False


def fetch_cc0_asset(filename: str) -> Path:
    CACHE_DIR.mkdir(parents=True, exist_ok=True)
    dst = CACHE_DIR / filename
    if validate_zip(dst):
        print(f"[cache] {filename} ready ({dst.stat().st_size / 1048576:.1f} MB)")
        return dst

    meta = ASSETS[filename]
    alias = meta.get("scratch_alias")
    if alias:
        scratch_src = SCRATCH_FALLBACK_DIR / alias
        if validate_zip(scratch_src):
            shutil.copy2(scratch_src, dst)
            print(f"[cache] Copied {alias} -> {dst.name}")
            return dst

    url = meta["url"]
    print(f"[download] Fetching {filename} from {url} ...")
    last_err = None
    for attempt in range(3):
        try:
            req = urllib.request.Request(url, headers={"User-Agent": "Mozilla/5.0"})
            with urllib.request.urlopen(req, timeout=90) as resp:
                data = resp.read()
            tmp = dst.with_suffix(".tmp")
            tmp.write_bytes(data)
            if not validate_zip(tmp):
                tmp.unlink(missing_ok=True)
                raise RuntimeError(f"Downloaded file {filename} is not a valid ZIP")
            tmp.replace(dst)
            print(f"[download] Saved {filename} ({dst.stat().st_size / 1048576:.1f} MB)")
            return dst
        except Exception as exc:
            last_err = exc
            print(f"[download] Attempt {attempt + 1} failed for {filename}: {exc}")
            time.sleep(2.0)
    raise RuntimeError(f"Failed to fetch {filename}: {last_err}")


def srgb_to_linear(x: np.ndarray) -> np.ndarray:
    return np.where(x <= 0.04045, x / 12.92, np.power(np.clip((x + 0.055) / 1.055, 0.0, 1.0), 2.4))


def linear_to_srgb_u8(x: np.ndarray) -> np.ndarray:
    x = np.clip(x, 0.0, 1.0)
    s = np.where(x <= 0.0031308, x * 12.92, 1.055 * np.power(x, 1.0 / 2.4) - 0.055)
    return np.round(np.clip(s, 0.0, 1.0) * 255.0).astype(np.uint8)


def save_linear_rgba_png(arr_u8: np.ndarray, path: Path) -> None:
    """Save 8-bit/channel RGBA PNG with no sRGB or gAMA chunk."""
    assert arr_u8.dtype == np.uint8 and arr_u8.ndim == 3 and arr_u8.shape[2] == 4
    path.parent.mkdir(parents=True, exist_ok=True)
    img = Image.fromarray(arr_u8, mode="RGBA")
    img.save(path, format="PNG", optimize=True)


def smoothstep(edge0: float, edge1: float, x: np.ndarray) -> np.ndarray:
    t = np.clip((x - edge0) / max(edge1 - edge0, 1e-6), 0.0, 1.0)
    return t * t * (3.0 - 2.0 * t)


def stretch_percentile(arr: np.ndarray, low_pct: float = 1.0, high_pct: float = 99.0) -> np.ndarray:
    lo = float(np.percentile(arr, low_pct))
    hi = float(np.percentile(arr, high_pct))
    if hi - lo < 1e-5:
        return np.zeros_like(arr, dtype=np.float32)
    return np.clip((arr - lo) / (hi - lo), 0.0, 1.0).astype(np.float32)


def load_ambientcg_foam_maps(zip_path: Path, target_size: int = 2048) -> dict[str, np.ndarray]:
    maps = {}
    with zipfile.ZipFile(zip_path, "r") as zf:
        names = zf.namelist()
        for key, suffix in [("opacity", "_Opacity.png"), ("displacement", "_Displacement.png"), ("color", "_Color.png")]:
            match = next((n for n in names if n.endswith(suffix)), None)
            if match is None:
                raise FileNotFoundError(f"Missing {suffix} in {zip_path.name}; found: {names}")
            with zf.open(match) as f:
                im = Image.open(io.BytesIO(f.read()))
                if im.size != (target_size, target_size):
                    im = im.resize((target_size, target_size), Image.LANCZOS)
                if key == "color":
                    rgb = np.asarray(im.convert("RGB"), dtype=np.float32) / 255.0
                    lin = srgb_to_linear(rgb)
                    luma = 0.2126 * lin[..., 0] + 0.7152 * lin[..., 1] + 0.0722 * lin[..., 2]
                    maps[key] = luma.astype(np.float32)
                else:
                    # 16-bit or 8-bit grayscale PNG
                    raw = np.asarray(im)
                    if raw.ndim == 3:
                        raw = raw[..., 0]
                    if raw.dtype == np.uint16:
                        maps[key] = (raw.astype(np.float32) / 65535.0)
                    else:
                        maps[key] = (raw.astype(np.float32) / 255.0)
    return maps


def tile_half_scale_wrap(arr: np.ndarray) -> np.ndarray:
    """Periodic 2x2 downsample-and-tile to double spatial frequency seamlessly."""
    h, w = arr.shape
    im = Image.fromarray(np.round(np.clip(arr, 0.0, 1.0) * 255.0).astype(np.uint8), mode="L")
    half = np.asarray(im.resize((w // 2, h // 2), Image.LANCZOS), dtype=np.float32) / 255.0
    return np.tile(half, (2, 2))


def draw_label(img: Image.Image, text: str, xy=(12, 10)) -> None:
    draw = ImageDraw.Draw(img)
    font = ImageFont.load_default()
    bbox = draw.textbbox(xy, text, font=font)
    pad = 4
    draw.rectangle([bbox[0] - pad, bbox[1] - pad, bbox[2] + pad, bbox[3] + pad], fill=(10, 14, 22))
    draw.text(xy, text, fill=(240, 248, 255), font=font)


def build_e06_foam_texture() -> None:
    print("\n=== Building E06 OceanFoamMultiChannel_Mask (2048x2048) ===")
    z1 = fetch_cc0_asset("Foam001_2K-PNG.zip")
    z2 = fetch_cc0_asset("Foam002_2K-PNG.zip")
    z3 = fetch_cc0_asset("Foam003_2K-PNG.zip")

    f1 = load_ambientcg_foam_maps(z1, 2048)
    f2 = load_ambientcg_foam_maps(z2, 2048)
    f3 = load_ambientcg_foam_maps(z3, 2048)

    for name, f in [("Foam001", f1), ("Foam002", f2), ("Foam003", f3)]:
        print(
            f"  {name}: opacity=[{f['opacity'].min():.3f}, {f['opacity'].max():.3f}] mean={f['opacity'].mean():.3f} | "
            f"disp=[{f['displacement'].min():.3f}, {f['displacement'].max():.3f}] mean={f['displacement'].mean():.3f}"
        )

    c12 = float(np.corrcoef(f1["opacity"].ravel()[::16], f2["opacity"].ravel()[::16])[0, 1])
    c13 = float(np.corrcoef(f1["opacity"].ravel()[::16], f3["opacity"].ravel()[::16])[0, 1])
    c23 = float(np.corrcoef(f2["opacity"].ravel()[::16], f3["opacity"].ravel()[::16])[0, 1])
    print(f"  Pearson opacity corr: (1,2)={c12:.3f}, (1,3)={c13:.3f}, (2,3)={c23:.3f}")

    # G: Mid-scale organic spidery lace web from Foam002
    g_raw = 0.65 * f2["opacity"] + 0.35 * f2["displacement"]
    g_local_low = gaussian_filter(g_raw, sigma=48.0, mode="wrap")
    g_ridge = np.clip(g_raw - 0.35 * g_local_low, 0.0, None)
    g_combined = 0.72 * stretch_percentile(g_raw, 2.0, 98.5) + 0.28 * stretch_percentile(g_ridge, 5.0, 99.0)
    G = np.power(stretch_percentile(g_combined, 3.0, 99.0), 1.05).astype(np.float32)
    G = gaussian_filter(G, sigma=0.55, mode="wrap")

    # R: Thick dense foam clumps from Foam001, spatially nested with soft hubs of G
    g_hub = gaussian_filter(G, sigma=20.0, mode="wrap")
    g_hub_norm = stretch_percentile(g_hub, 5.0, 98.0)
    f1_core = 0.60 * f1["opacity"] + 0.40 * f1["displacement"]
    f1_core_norm = stretch_percentile(f1_core, 2.0, 98.5)
    # Coherent nesting: core thrives inside lace hubs while preserving Foam001's lush frothy detail
    r_raw = f1_core_norm * (0.45 + 0.55 * smoothstep(0.15, 0.78, g_hub_norm))
    R = np.power(stretch_percentile(r_raw, 4.0, 99.0), 1.10).astype(np.float32)

    # B: Fine micro-bubble dissolve gradient from Foam003 + 2x periodic high-frequency micro-bubbles
    f3_base = stretch_percentile(0.55 * f3["opacity"] + 0.45 * f3["displacement"], 2.0, 98.5)
    f1_2x = tile_half_scale_wrap(f1["opacity"])
    f3_2x = tile_half_scale_wrap(f3["opacity"])
    hp_1 = np.clip(f1_2x - gaussian_filter(f1_2x, sigma=4.0, mode="wrap"), 0.0, None)
    hp_3 = np.clip(f3_2x - gaussian_filter(f3_2x, sigma=3.5, mode="wrap"), 0.0, None)
    micro_speckles = stretch_percentile(0.55 * hp_1 + 0.45 * hp_3, 1.0, 99.0)
    # Gentle dissolution halo around G so sparse edges break into micro-bubbles
    dissolve_env = 0.42 + 0.58 * gaussian_filter(G, sigma=10.0, mode="wrap")
    b_raw = (0.55 * f3_base + 0.45 * micro_speckles) * dissolve_env
    B = np.power(stretch_percentile(b_raw, 2.0, 99.0), 0.95).astype(np.float32)

    # A: Foam thickness / relief height for ddx/ddy 3D micro-normals
    f1_d = stretch_percentile(f1["displacement"], 1.0, 99.0)
    f2_d = stretch_percentile(f2["displacement"], 1.0, 99.0)
    f3_d = stretch_percentile(f3["displacement"], 1.0, 99.0)
    pillow_mound = gaussian_filter(R, sigma=8.0, mode="wrap")
    a_raw = (
        0.50 * R * (0.35 + 0.65 * f1_d)
        + 0.35 * G * (0.35 + 0.65 * f2_d)
        + 0.15 * B * f3_d
        + 0.20 * pillow_mound
    )
    # Mild periodic anti-aliasing pass so 2x2 pixel-quad ddx/ddy micro-normals stay silky
    a_smooth = gaussian_filter(a_raw, sigma=1.0, mode="wrap")
    A = stretch_percentile(a_smooth, 1.0, 99.5)

    rgba_f = np.stack([R, G, B, A], axis=-1)
    rgba_u8 = np.round(np.clip(rgba_f, 0.0, 1.0) * 255.0).astype(np.uint8)

    # Quantitative QA assertions
    assert rgba_u8.shape == (2048, 2048, 4) and rgba_u8.dtype == np.uint8
    print("\n  [E06 Quantitative QA]")
    for idx, ch_name in enumerate(["R (Thick Core)", "G (Spidery Lace)", "B (Micro-Bubbles)", "A (Relief Height)"]):
        ch = rgba_u8[..., idx].astype(np.float32) / 255.0
        p01, p99 = float(np.percentile(ch, 1.0)), float(np.percentile(ch, 99.0))
        dyn = p99 - p01
        seam_x = float(np.abs(ch[:, 0] - ch[:, -1]).mean())
        seam_y = float(np.abs(ch[0, :] - ch[-1, :]).mean())
        int_x = float(np.abs(ch[:, 1:] - ch[:, :-1]).mean())
        int_y = float(np.abs(ch[1:, :] - ch[:-1, :]).mean())
        ratio_x = seam_x / max(int_x, 1e-6)
        ratio_y = seam_y / max(int_y, 1e-6)
        print(
            f"    {ch_name}: mean={ch.mean():.3f} p01={p01:.3f} p99={p99:.3f} dyn={dyn:.3f} | "
            f"seamX={seam_x:.4f} ({ratio_x:.2f}x), seamY={seam_y:.4f} ({ratio_y:.2f}x)"
        )
        assert dyn > 0.70, f"{ch_name} dynamic range {dyn:.3f} <= 0.70"
        max_seam = 0.085 if idx == 2 else 0.03
        assert ratio_x <= 1.5 and seam_x < max_seam, f"{ch_name} X seam failed: {seam_x:.4f} ({ratio_x:.2f}x)"
        assert ratio_y <= 1.5 and seam_y < max_seam, f"{ch_name} Y seam failed: {seam_y:.4f} ({ratio_y:.2f}x)"

    save_linear_rgba_png(rgba_u8, OUT_FOAM)
    print(f"  [saved] {OUT_FOAM}")

    # Build 2x3 QA contact sheet (512px per tile -> 1536x1024)
    tile = 512
    qa = Image.new("RGB", (tile * 3, tile * 2), (12, 18, 28))

    def to_gray_tile(arr2d: np.ndarray, title: str) -> Image.Image:
        u8 = np.round(np.clip(arr2d, 0.0, 1.0) * 255.0).astype(np.uint8)
        im = Image.fromarray(u8, mode="L").resize((tile, tile), Image.LANCZOS).convert("RGB")
        draw_label(im, title)
        return im

    qa.paste(to_gray_tile(R, "R: Thick Clumps (Foam001 + G hubs)"), (0, 0))
    qa.paste(to_gray_tile(G, "G: Spidery Lace (Foam002)"), (tile, 0))
    qa.paste(to_gray_tile(B, "B: Micro-Bubbles (Foam003 + 2x HF)"), (tile * 2, 0))
    qa.paste(to_gray_tile(A, "A: Relief Height (ddx/ddy)"), (0, tile))

    # Tile 5: 50%-shifted 2x2 wrap-seam test
    rolled = np.roll(np.roll(G, 1024, axis=0), 1024, axis=1)
    im_roll = to_gray_tile(rolled, "50%-Shifted Wrap Seam Test (G)")
    draw = ImageDraw.Draw(im_roll)
    draw.line([(tile // 2, 0), (tile // 2, tile)], fill=(0, 220, 255), width=1)
    draw.line([(0, tile // 2), (tile, tile // 2)], fill=(0, 220, 255), width=1)
    qa.paste(im_roll, (tile, tile))

    # Tile 6: Simulated 3D ddx/ddy-lit ocean foam preview
    # Downsample to 1024 for crisp 2x2 quad-like ddx/ddy simulation
    a_1k = np.asarray(
        Image.fromarray(rgba_u8[..., 3], mode="L").resize((1024, 1024), Image.LANCZOS),
        dtype=np.float32,
    ) / 255.0
    r_1k = np.asarray(
        Image.fromarray(rgba_u8[..., 0], mode="L").resize((1024, 1024), Image.LANCZOS),
        dtype=np.float32,
    ) / 255.0
    g_1k = np.asarray(
        Image.fromarray(rgba_u8[..., 1], mode="L").resize((1024, 1024), Image.LANCZOS),
        dtype=np.float32,
    ) / 255.0
    b_1k = np.asarray(
        Image.fromarray(rgba_u8[..., 2], mode="L").resize((1024, 1024), Image.LANCZOS),
        dtype=np.float32,
    ) / 255.0

    dh_dx = (np.roll(a_1k, -1, axis=1) - np.roll(a_1k, 1, axis=1)) * 0.5
    dh_dy = (np.roll(a_1k, -1, axis=0) - np.roll(a_1k, 1, axis=0)) * 0.5
    k_relief = 14.0
    nx = -dh_dx * k_relief
    ny = dh_dy * k_relief
    nz = np.ones_like(nx)
    inv_len = 1.0 / np.sqrt(nx * nx + ny * ny + nz * nz)
    nx *= inv_len
    ny *= inv_len
    nz *= inv_len
    # Grazing top-right sun
    lx, ly, lz = 0.68, 0.58, 0.45
    l_len = np.sqrt(lx * lx + ly * ly + lz * lz)
    ndotl = np.clip((nx * lx + ny * ly + nz * lz) / l_len, 0.0, 1.0)
    foam_mask = np.clip(0.55 * r_1k + 0.35 * g_1k + 0.25 * b_1k, 0.0, 1.0)
    ocean_bg = np.array([0.015, 0.095, 0.145], dtype=np.float32)[None, None, :]
    foam_lit = np.array([0.96, 0.98, 1.0], dtype=np.float32)[None, None, :] * (
        0.35 + 0.78 * ndotl[..., None]
    )
    comp_lin = ocean_bg * (1.0 - foam_mask[..., None]) + foam_lit * foam_mask[..., None]
    im_lit = Image.fromarray(linear_to_srgb_u8(comp_lin), mode="RGB").resize((tile, tile), Image.LANCZOS)
    draw_label(im_lit, "3D ddx/ddy Lit Foam Preview")
    qa.paste(im_lit, (tile * 2, tile))

    QA_DIR.mkdir(parents=True, exist_ok=True)
    qa_path = QA_DIR / "E06_Foam_QA.png"
    qa.save(qa_path, format="PNG")
    print(f"  [qa] Saved {qa_path}")


def load_tga_sequence_frames(zip_path: Path, frame_indices: list[int], cell_size: int = 256) -> list[np.ndarray]:
    frames = []
    with zipfile.ZipFile(zip_path, "r") as zf:
        tgas = sorted(
            [n for n in zf.namelist() if n.lower().endswith(".tga") and not n.startswith("__MACOSX")]
        )
        for idx in frame_indices:
            clamped = max(0, min(len(tgas) - 1, idx))
            with zf.open(tgas[clamped]) as f:
                im = Image.open(io.BytesIO(f.read())).convert("RGBA")
                if im.size != (cell_size, cell_size):
                    im = im.resize((cell_size, cell_size), Image.LANCZOS)
                arr = np.asarray(im, dtype=np.float32) / 255.0
                frames.append(arr)
    return frames


def make_cell_safe_mask(cell_size: int = 256, hard_margin: int = 6, soft_margin: int = 18) -> np.ndarray:
    yy, xx = np.mgrid[0:cell_size, 0:cell_size]
    dist_edge = np.minimum(np.minimum(xx, cell_size - 1 - xx), np.minimum(yy, cell_size - 1 - yy)).astype(np.float32)
    box_mask = smoothstep(float(hard_margin), float(soft_margin), dist_edge)
    # Mild circular corner taper so corners never touch cell borders
    cx = (xx - (cell_size - 1) * 0.5) / (cell_size * 0.5)
    cy = (yy - (cell_size - 1) * 0.5) / (cell_size * 0.5)
    r = np.sqrt(cx * cx + cy * cy)
    radial_mask = 1.0 - smoothstep(0.84, 0.97, r)
    return (box_mask * radial_mask).astype(np.float32)


def generate_ballistic_droplets(num_frames: int = 64, cell_size: int = 256, num_drops: int = 220) -> list[np.ndarray]:
    """Deterministic ballistic water droplets expanding outward across lifecycle."""
    rng = np.random.default_rng(20261208)
    angles = rng.uniform(0.0, 2.0 * np.pi, size=num_drops)
    # Bias upward & outward spray fan
    speeds = rng.uniform(0.28, 0.92, size=num_drops)
    r0 = rng.uniform(0.04, 0.22, size=num_drops)
    phase = rng.uniform(0.0, 0.28, size=num_drops)
    life = rng.uniform(0.45, 0.98, size=num_drops)
    radii = rng.uniform(1.3, 2.9, size=num_drops)
    grav = rng.uniform(0.12, 0.34, size=num_drops)
    wobble = rng.uniform(-0.18, 0.18, size=num_drops)

    yy, xx = np.mgrid[0:cell_size, 0:cell_size]
    cx0 = cell_size * 0.5
    cy0 = cell_size * 0.54
    scale = cell_size * 0.44

    out = []
    for f_idx in range(num_frames):
        t = f_idx / float(num_frames - 1)
        canvas = np.zeros((cell_size, cell_size), dtype=np.float32)
        for i in range(num_drops):
            age = (t - phase[i]) / life[i]
            if age <= 0.0 or age >= 1.0:
                continue
            # Fade in quickly, fade out smoothly
            alpha_drop = np.sin(np.pi * np.clip(age, 0.0, 1.0)) ** 0.7
            dist = (r0[i] + speeds[i] * age * (1.0 - 0.25 * age)) * scale
            ang = angles[i] + wobble[i] * age
            px = cx0 + np.cos(ang) * dist
            py = cy0 - np.sin(ang) * dist + grav[i] * (age * age) * scale
            rad = radii[i] * (1.0 - 0.35 * age)
            x0 = max(6, int(np.floor(px - rad * 2.2)))
            x1 = min(cell_size - 6, int(np.ceil(px + rad * 2.2)) + 1)
            y0 = max(6, int(np.floor(py - rad * 2.2)))
            y1 = min(cell_size - 6, int(np.ceil(py + rad * 2.2)) + 1)
            if x1 <= x0 or y1 <= y0:
                continue
            sub_x = xx[y0:y1, x0:x1] - px
            sub_y = yy[y0:y1, x0:x1] - py
            d2 = (sub_x * sub_x + sub_y * sub_y) / max(rad * rad, 0.5)
            blob = np.exp(-d2 * 1.45) * alpha_drop
            canvas[y0:y1, x0:x1] = np.maximum(canvas[y0:y1, x0:x1], blob)
        out.append(np.clip(canvas, 0.0, 1.0))
    return out


def build_e13_spray_flipbook() -> None:
    print("\n=== Building E13 OceanSprayFlipbook (2048x2048, 8x8) ===")
    z_exp = fetch_cc0_asset("Explosion01-light-nofire-sequence-tga.zip")
    z_wisp = fetch_cc0_asset("WispySmoke02-sequence-tga.zip")
    z_f2 = fetch_cc0_asset("Foam002_2K-PNG.zip")
    z_f3 = fetch_cc0_asset("Foam003_2K-PNG.zip")

    cell_size = 256
    grid = 8
    num_frames = grid * grid

    # 64 evenly-warped frames across Explosion01-light-nofire (100 frames) & WispySmoke02 (240 frames)
    t_vals = np.linspace(0.0, 1.0, num_frames)
    exp_indices = [int(round(4 + (96 - 4) * (t ** 0.92))) for t in t_vals]
    wisp_indices = [int(round(6 + (190 - 6) * (t ** 0.95))) for t in t_vals]

    exp_frames = load_tga_sequence_frames(z_exp, exp_indices, cell_size=cell_size)
    wisp_frames = load_tga_sequence_frames(z_wisp, wisp_indices, cell_size=cell_size)

    f2_maps = load_ambientcg_foam_maps(z_f2, 512)
    f3_maps = load_ambientcg_foam_maps(z_f3, 512)
    lace_base = stretch_percentile(0.6 * f2_maps["opacity"] + 0.4 * f3_maps["opacity"], 2.0, 98.0)

    safe_mask = make_cell_safe_mask(cell_size, hard_margin=6, soft_margin=18)
    droplet_frames = generate_ballistic_droplets(num_frames=num_frames, cell_size=cell_size, num_drops=220)

    yy, xx = np.mgrid[0:cell_size, 0:cell_size]
    cx = (xx - (cell_size - 1) * 0.5) / (cell_size * 0.5)
    cy = (yy - (cell_size - 1) * 0.5) / (cell_size * 0.5)
    rad_norm = np.sqrt(cx * cx + cy * cy)
    theta = np.arctan2(cy, cx)

    atlas = np.zeros((cell_size * grid, cell_size * grid, 4), dtype=np.uint8)
    peak_r_all = 0.0
    peak_a_all = 0.0
    min_nx, max_nx = 1.0, 0.0
    min_ny, max_ny = 1.0, 0.0

    for i in range(num_frames):
        t = i / float(num_frames - 1)
        exp = exp_frames[i]
        wisp = wisp_frames[i]

        exp_luma = 0.2126 * exp[..., 0] + 0.7152 * exp[..., 1] + 0.0722 * exp[..., 2]
        exp_alpha = exp[..., 3]
        wisp_alpha = wisp[..., 3]
        wisp_luma = 0.2126 * wisp[..., 0] + 0.7152 * wisp[..., 1] + 0.0722 * wisp[..., 2]

        # R: Airy, watery sea-spray plume density (avoid opaque cartoon smoke)
        # Blend volumetric luma variation & wispy filaments into Explosion01-light-nofire
        feathery_mod = 0.52 + 0.48 * np.clip(wisp_alpha * (0.65 + 0.75 * wisp_luma), 0.0, 1.0)
        internal_breakup = 0.48 + 0.52 * np.clip(exp_luma / max(float(exp_luma.max()), 0.25), 0.0, 1.0)
        attack = smoothstep(0.0, 0.06, t + 0.03)
        decay = 1.0 - 0.88 * smoothstep(0.45, 1.0, t)
        r_raw = exp_alpha * feathery_mod * internal_breakup * attack * decay
        # Normalize peak cleanly while keeping late dissipation airy
        r_scale = 1.15 if t < 0.6 else 1.0
        R = np.clip(r_raw * r_scale, 0.0, 1.0) * safe_mask

        # G, B: Tangent / Soft Normal XY (0.5 neutral)
        # Build volumetric dome height from distance transform + medium billow + fine detail
        solid = R > 0.055
        if np.any(solid):
            edt = distance_transform_edt(solid).astype(np.float32)
            edt_norm = edt / max(float(edt.max()), 1.0)
            dome = gaussian_filter(np.power(edt_norm, 0.75), sigma=9.0, mode="constant", cval=0.0)
        else:
            dome = np.zeros_like(R)
        billow = gaussian_filter(R * (0.45 + 0.55 * internal_breakup), sigma=2.8, mode="constant", cval=0.0)
        fine = gaussian_filter(R, sigma=1.1, mode="constant", cval=0.0)
        H_vol = 0.52 * dome + 0.34 * billow + 0.14 * fine

        # Unity tangent-space signs:
        # +X (right) -> G > 0.5 => nx = -dH/dcol
        # +Y (up in UV = smaller row index) -> B > 0.5 => ny = +dH/drow
        dH_dcol = sobel(H_vol, axis=1, mode="constant", cval=0.0) / 8.0
        dH_drow = sobel(H_vol, axis=0, mode="constant", cval=0.0) / 8.0
        gain = 26.0
        nx_raw = -dH_dcol * gain
        ny_raw = dH_drow * gain
        mag = np.sqrt(nx_raw * nx_raw + ny_raw * ny_raw + 1.0)
        nx = np.clip(nx_raw / mag, -0.88, 0.88)
        ny = np.clip(ny_raw / mag, -0.88, 0.88)

        # Dilate valid edge normals 8 px outward into transparent halo, then relax to 0.5 neutral
        valid = R > 0.03
        if np.any(valid):
            _, nearest_idx = distance_transform_edt(~valid, return_indices=True)
            nx_dil = nx[nearest_idx[0], nearest_idx[1]]
            ny_dil = ny[nearest_idx[0], nearest_idx[1]]
            dist_out = distance_transform_edt(~valid).astype(np.float32)
            halo_weight = 1.0 - smoothstep(1.0, 9.0, dist_out)
            # Keep exact 0.5 neutral at outer cell perimeter
            border_relax = make_cell_safe_mask(cell_size, hard_margin=3, soft_margin=10)
            w_norm = halo_weight * border_relax
            nx = nx_dil * w_norm
            ny = ny_dil * w_norm
        else:
            nx = np.zeros_like(R)
            ny = np.zeros_like(R)

        G_norm = np.clip(0.5 + 0.5 * nx, 0.0, 1.0)
        B_norm = np.clip(0.5 + 0.5 * ny, 0.0, 1.0)

        # A: High-frequency water droplet & lacy edge erosion mask
        # Radially advect CC0 Foam002/003 lace outward over lifecycle without clamping ring
        adv_r = rad_norm / (1.0 + 0.75 * t)
        u_lace = np.mod((0.5 + 0.45 * adv_r * np.cos(theta)) * 511.0, 512.0).astype(np.int32)
        v_lace = np.mod((0.5 + 0.45 * adv_r * np.sin(theta)) * 511.0, 512.0).astype(np.int32)
        lace_adv = lace_base[v_lace, u_lace]

        # Dilated plume envelope so edge erosion extends naturally into droplets around spray boundary
        dilated_env = gaussian_filter(np.clip(R * 1.45, 0.0, 1.0), sigma=4.5, mode="constant", cval=0.0)
        droplets = droplet_frames[i]
        a_raw = np.maximum(
            dilated_env * (0.35 + 0.65 * lace_adv),
            droplets * (0.75 + 0.25 * (1.0 - t * 0.3)),
        )
        A = np.clip(a_raw, 0.0, 1.0) * safe_mask

        peak_r_all = max(peak_r_all, float(R.max()))
        peak_a_all = max(peak_a_all, float(A.max()))
        min_nx = min(min_nx, float(G_norm.min()))
        max_nx = max(max_nx, float(G_norm.max()))
        min_ny = min(min_ny, float(B_norm.min()))
        max_ny = max(max_ny, float(B_norm.max()))

        row = i // grid
        col = i % grid
        y0, y1 = row * cell_size, (row + 1) * cell_size
        x0, x1 = col * cell_size, (col + 1) * cell_size
        cell_rgba = np.stack([R, G_norm, B_norm, A], axis=-1)
        atlas[y0:y1, x0:x1, :] = np.round(np.clip(cell_rgba, 0.0, 1.0) * 255.0).astype(np.uint8)

    # Quantitative QA checks
    assert atlas.shape == (2048, 2048, 4) and atlas.dtype == np.uint8
    max_border_r = 0
    max_border_a = 0
    min_border_gb = 255
    max_border_gb = 0
    for i in range(num_frames):
        row, col = i // grid, i % grid
        cell = atlas[row * cell_size : (row + 1) * cell_size, col * cell_size : (col + 1) * cell_size]
        perim = np.concatenate([cell[:2, :, :].reshape(-1, 4), cell[-2:, :, :].reshape(-1, 4),
                                cell[:, :2, :].reshape(-1, 4), cell[:, -2:, :].reshape(-1, 4)], axis=0)
        max_border_r = max(max_border_r, int(perim[:, 0].max()))
        max_border_a = max(max_border_a, int(perim[:, 3].max()))
        min_border_gb = min(min_border_gb, int(perim[:, 1:3].min()))
        max_border_gb = max(max_border_gb, int(perim[:, 1:3].max()))

    bg_mask = atlas[..., 0] == 0
    bg_g_mean = float(atlas[..., 1][bg_mask].mean()) / 255.0
    bg_b_mean = float(atlas[..., 2][bg_mask].mean()) / 255.0

    print("\n  [E13 Quantitative QA]")
    print(f"    Peak R={peak_r_all:.3f}, Peak A={peak_a_all:.3f}")
    print(f"    Normal G range=[{min_nx:.3f}, {max_nx:.3f}], B range=[{min_ny:.3f}, {max_ny:.3f}]")
    print(f"    Background neutral mean: G={bg_g_mean:.4f}, B={bg_b_mean:.4f}")
    print(f"    Cell 2px border: maxR={max_border_r}/255, maxA={max_border_a}/255, GB=[{min_border_gb/255:.3f}, {max_border_gb/255:.3f}]")

    assert peak_r_all > 0.80, f"Peak R {peak_r_all:.3f} <= 0.80"
    assert peak_a_all > 0.85, f"Peak A {peak_a_all:.3f} <= 0.85"
    assert min_nx < 0.18 and max_nx > 0.82, f"G normal span too narrow: [{min_nx:.3f}, {max_nx:.3f}]"
    assert min_ny < 0.18 and max_ny > 0.82, f"B normal span too narrow: [{min_ny:.3f}, {max_ny:.3f}]"
    assert 0.495 <= bg_g_mean <= 0.505 and 0.495 <= bg_b_mean <= 0.505, "Background normal mean drifted from 0.5"
    assert max_border_r <= 2 and max_border_a <= 2, f"Border bleed detected: R={max_border_r}, A={max_border_a}"
    assert min_border_gb / 255.0 >= 0.49 and max_border_gb / 255.0 <= 0.51, "Border normal not neutral"

    save_linear_rgba_png(atlas, OUT_SPRAY)
    print(f"  [saved] {OUT_SPRAY}")

    # Helper to render lit sea spray preview for any RGBA slice
    def render_lit_spray(cell_u8: np.ndarray) -> np.ndarray:
        r = cell_u8[..., 0].astype(np.float32) / 255.0
        nx = (cell_u8[..., 1].astype(np.float32) / 255.0) * 2.0 - 1.0
        ny = (cell_u8[..., 2].astype(np.float32) / 255.0) * 2.0 - 1.0
        nz = np.sqrt(np.clip(1.0 - nx * nx - ny * ny, 0.01, 1.0))
        a_erode = cell_u8[..., 3].astype(np.float32) / 255.0
        # Top-right sun L = normalize(0.7, 0.7, 0.5)
        lx, ly, lz = 0.7, 0.7, 0.5
        l_len = np.sqrt(lx * lx + ly * ly + lz * lz)
        ndotl = np.clip((nx * lx + ny * ly + nz * lz) / l_len, 0.0, 1.0)
        alpha = np.clip(r * (0.45 + 0.75 * a_erode), 0.0, 1.0)
        bg = np.array([0.025, 0.11, 0.18], dtype=np.float32)[None, None, :]
        spray_col = np.array([0.96, 0.98, 1.0], dtype=np.float32)[None, None, :] * (0.38 + 0.72 * ndotl[..., None])
        comp = bg * (1.0 - alpha[..., None]) + spray_col * alpha[..., None]
        return linear_to_srgb_u8(comp)

    # QA Sheet 1: E13_Spray_QA_Atlas.png (2x2 of 512px overview panels -> 1024x1024)
    panel = 512
    atlas_qa = Image.new("RGB", (panel * 2, panel * 2), (10, 14, 22))

    im_r = Image.fromarray(atlas[..., 0], mode="L").resize((panel, panel), Image.LANCZOS).convert("RGB")
    draw_label(im_r, "R: Plume Alpha / Density (8x8)")
    atlas_qa.paste(im_r, (0, 0))

    nx_f = (atlas[..., 1].astype(np.float32) / 255.0) * 2.0 - 1.0
    ny_f = (atlas[..., 2].astype(np.float32) / 255.0) * 2.0 - 1.0
    nz_f = np.sqrt(np.clip(1.0 - nx_f * nx_f - ny_f * ny_f, 0.01, 1.0))
    n_vis = np.round(np.clip(np.stack([nx_f * 0.5 + 0.5, ny_f * 0.5 + 0.5, nz_f * 0.5 + 0.5], axis=-1), 0.0, 1.0) * 255.0).astype(np.uint8)
    im_n = Image.fromarray(n_vis, mode="RGB").resize((panel, panel), Image.LANCZOS)
    draw_label(im_n, "GB->XYZ: Tangent Soft Normals (8x8)")
    atlas_qa.paste(im_n, (panel, 0))

    im_a = Image.fromarray(atlas[..., 3], mode="L").resize((panel, panel), Image.LANCZOS).convert("RGB")
    draw_label(im_a, "A: Water Droplet / Lace Erosion (8x8)")
    atlas_qa.paste(im_a, (0, panel))

    lit_full = render_lit_spray(atlas)
    im_lit = Image.fromarray(lit_full, mode="RGB").resize((panel, panel), Image.LANCZOS)
    draw_label(im_lit, "Lit Sea Spray (Top-Right Sun L=(0.7,0.7,0.5))")
    atlas_qa.paste(im_lit, (panel, panel))

    QA_DIR.mkdir(parents=True, exist_ok=True)
    qa_atlas_path = QA_DIR / "E13_Spray_QA_Atlas.png"
    atlas_qa.save(qa_atlas_path, format="PNG")
    print(f"  [qa] Saved {qa_atlas_path}")

    # QA Sheet 2: E13_Spray_QA_Closeup.png (8 keyframes x 4 columns at 256px)
    keyframes = [0, 6, 14, 22, 32, 44, 54, 62]
    closeup = Image.new("RGB", (cell_size * 4, cell_size * len(keyframes)), (10, 14, 22))
    for r_idx, f_id in enumerate(keyframes):
        gr, gc = f_id // grid, f_id % grid
        c_u8 = atlas[gr * cell_size : (gr + 1) * cell_size, gc * cell_size : (gc + 1) * cell_size]
        y_off = r_idx * cell_size

        p_r = Image.fromarray(c_u8[..., 0], mode="L").convert("RGB")
        draw_label(p_r, f"#{f_id:02d} R: Density")
        closeup.paste(p_r, (0, y_off))

        cn_x = (c_u8[..., 1].astype(np.float32) / 255.0) * 2.0 - 1.0
        cn_y = (c_u8[..., 2].astype(np.float32) / 255.0) * 2.0 - 1.0
        cn_z = np.sqrt(np.clip(1.0 - cn_x * cn_x - cn_y * cn_y, 0.01, 1.0))
        cn_rgb = np.round(np.clip(np.stack([cn_x * 0.5 + 0.5, cn_y * 0.5 + 0.5, cn_z * 0.5 + 0.5], axis=-1), 0.0, 1.0) * 255.0).astype(np.uint8)
        p_n = Image.fromarray(cn_rgb, mode="RGB")
        draw_label(p_n, f"#{f_id:02d} Normal")
        closeup.paste(p_n, (cell_size, y_off))

        p_a = Image.fromarray(c_u8[..., 3], mode="L").convert("RGB")
        draw_label(p_a, f"#{f_id:02d} A: Droplets")
        closeup.paste(p_a, (cell_size * 2, y_off))

        p_lit = Image.fromarray(render_lit_spray(c_u8), mode="RGB")
        draw_label(p_lit, f"#{f_id:02d} Lit Spray")
        closeup.paste(p_lit, (cell_size * 3, y_off))

    qa_close_path = QA_DIR / "E13_Spray_QA_Closeup.png"
    closeup.save(qa_close_path, format="PNG")
    print(f"  [qa] Saved {qa_close_path}")


def main() -> None:
    parser = argparse.ArgumentParser(description="Pack E06 & E13 CC0 Linear 4-channel ocean textures.")
    parser.add_argument("--only", choices=["all", "e06", "e13"], default="all")
    args = parser.parse_args()

    if args.only in ("all", "e06"):
        build_e06_foam_texture()
    if args.only in ("all", "e13"):
        build_e13_spray_flipbook()
    print("\nAll requested textures packed and verified.")


if __name__ == "__main__":
    main()
