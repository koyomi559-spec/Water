# FFT Ocean — Real-Time Spectral Ocean & Atmosphere Renderer (Unity URP 14)

> **Milestone v1.0 · Track B GPU Optimized** ｜ **Engine:** Unity `2022.3.62f3` · URP `14.0.12` · Direct3D 11 · Linear Color Space  
> **Interactive Technical Breakdown:** [koyomi-portfolio.koyomi559.workers.dev/projects/fft-ocean](https://koyomi-portfolio.koyomi559.workers.dev/projects/fft-ocean/)

![Golden Hour Open Ocean](Media/Showcase/01-golden-open-ocean.jpg)

A real-time physically inspired ocean, coastal optics, and atmosphere rendering pipeline built in Unity URP 14 with custom HLSL shaders, Compute Shaders, and URP `ScriptableRendererFeature` passes — systematically profiled and optimized to **232 FPS at 1080p** on an RTX 4060 Laptop (`-23.6%` GPU frame time, zero P0 visual regression).

---

## Visual Showcase

| Spectral Buoyancy & 3D Sea Mist Halo (`CAM-01`) | Nordic Storm Overcast (`CAM-04`) |
| :---: | :---: |
| ![Buoy Close-up & Sea Mist](Media/Showcase/02-golden-buoy-mist.jpg)<br><sub>`E15` GPU FPI spectral buoyancy, `E14` froxel mist beacon halo & crest SSS</sub> | ![Nordic Storm](Media/Showcase/05-nordic-storm.jpg)<br><sub>`E11` multi-scattered storm clouds, cloud shadows & moody coastal swell</sub> |
| **Crystal Shallows Cove (`CAM-05`)** | **Shallow Beach Shoreline Boundary (`CAM-06`)** |
| ![Crystal Shallows Cove](Media/Showcase/03-crystal-cove.jpg)<br><sub>Elevated cove view: `E07` Snell refraction, dual-pass Beer-Lambert clarity & `E08` submerged RGB caustics</sub> | ![Shallow Beach Swash](Media/Showcase/04-shallow-beach.jpg)<br><sub>`1.75 m` eye-level beach POV: `E01` GPU JFA swash arc, `E06` three-layer foam & `E12` dry-to-wet sand transition</sub> |

> **Complementary Shallow-Water Views (`CAM-05` vs `CAM-06`)**: `CAM-05` looks down into the cove to highlight deep-to-shallow optical clarity, reef refraction, and RGB dispersion caustics; `CAM-06` drops to a `1.75 m` human eye-level beach perspective to expose the full **land-water shoreline boundary** — coupling the baked GPU JFA shoreline SDF (`_OceanCoastalFieldTex`) with spilling swash foam, porous dry-to-wet sand darkening (`FFTOceanWetness.hlsl`), and foreground-leak-guarded shallow Beer-Lambert absorption.

---

## Dynamic Boat Wake & Shader Pipeline Breakdown

### Real-Time Boat Wake (`E16` · 512² Windowed SWE + 19.47° Kelvin Wake)
![Dynamic Boat Wake](Media/Showcase/06-dynamic-boat-wake.jpg)

### Zero-Variant Shader Diagnostics (`CAM-04 Crystal Shallows`)
![Shader Pipeline Diagnostic Breakdown](Media/Showcase/07-pipeline-debug-breakdown.png)

---

## GPU Performance Optimization (`Track B` · 21 Paired A/B Experiments)

Following full visual completion (`E01–E16`), the pipeline underwent three structured optimization waves (**21 single-variable experiments: `8 Kept / 13 Reverted`**) measured in standalone Windows x64 Development Builds (`1920×1080`, D3D11, `RTX 4060 Laptop`, VSync Off, `≥ 260` steady frames/block in alternating `AB/BA` pairs) and gated against 4K (`3840×2160`) frozen-frame image-diff regression checks.

![Track B GPU Performance Benchmark](Media/Showcase/08-track-b-gpu-benchmark.png)

| Golden View / Weather Preset | Baseline (`6fce484`)<br>GPU Med / P95 (FPS) | Final (`6b79c82`)<br>GPU Med / P95 (FPS) | Net GPU Reduction | Frame Rate Uplift |
| :--- | :---: | :---: | :---: | :---: |
| **`CAM-04-CoastalHero` (`GoldenCinematic`)** | `5.02 / 5.55 ms` (~182 FPS) | **`3.84 / 4.33 ms` (232 FPS)** | **`-1.18 ms (-23.6%)`** | **`+50.0 FPS (+27.5%)`** |
| **`CAM-04-NordicStorm` (`NordicStorm`)** | `5.00 / 5.51 ms` (~184 FPS) | **`3.98 / 4.41 ms` (225 FPS)** | **`-1.02 ms (-20.4%)`** | **`+41.1 FPS (+22.3%)`** |
| **`CAM-05-CrystalCove` (`CrystalShallows`)** | `4.94 / 5.39 ms` (~185 FPS) | **`4.02 ms` (224 FPS)** | **`-0.92 ms (-18.6%)`** | **`+38.7 FPS (+20.9%)`** |
| **`CAM-02-MidSunPath` (`GoldenCinematic`)** | `4.03 / 4.30 ms` (~223 FPS) | **`3.12 / 3.38 ms` (280 FPS)** | **`-0.91 ms (-22.5%)`** | **`+56.7 FPS (+25.4%)`** |

- **Memory & Geometry Savings**: `-49 MB` VRAM (`EXP-002` half-res depth SSAO + `EXP-016` `2048²` 3-cascade shadows), `-9.44 MB/frame` 3D froxel bandwidth (`EXP-021` fused inject & temporal reprojection), `-31%` scene triangles (`1.08M → 744K`), and `-45` DrawCalls (`237 → 192`).
- **Kept Wins (`8/21`)**: `EXP-002` Half-Res Depth SSAO · `EXP-003` Half-Res Hi-Z SSR + 2-Step Refinement · `EXP-004` Compact 4×4 Cloud Raymarch + Horizon Early-Out · `EXP-009` Zero-Foam Pixel Fastpath · `EXP-013` SSR Mip-2 Start + Backface Early-Out · `EXP-016` `2048²` 3-Cascade Main Shadows · `EXP-019` 24-Step SSR Pareto Calibration · `EXP-021` Fused SeaMist Inject & Temporal Reprojection.

---

## Core Rendering Subsystems (`E01–E16`)

### 1. Spectral Wave Geometry & Physical Coupling
- **4-Cascade JONSWAP + TMA Spectral Ocean (`E01`)**: 6-kernel Stockham 2D IFFT compute pipeline (`4 × 256² RGBA16F` with 9 mip levels) driving a camera-following `192 × 256` radial grid, coupled with an orthogonal depth bake + GPU Jump Flooding Algorithm (JFA) shoreline SDF (`_OceanCoastalFieldTex`) for coastal spilling breakers and swash.
- **Elfouhaily Capillary Micro-Normals & Rain Ripples (`E03`, `E04`)**: One-time startup compute bake of a `128 × 128 × 32 RGBAHalf Texture2DArray` capillary normal & LEAN variance bank (zero per-frame compute), plus shared analytical `FFTOceanRain.hlsl` ripples reused by coastal rocks.
- **Non-Blocking GPU Spectral Buoyancy (`E15`)**: Unified `OceanBuoyancyQuery.compute` (`≤ 256` probes) with 4-step under-relaxed Fixed-Point Iteration (FPI) inverse displacement lookup and 3-slot ring-buffered `AsyncGPUReadback`.
- **Dynamic Boat Wakes & Water Interaction (`E16`)**: `512 × 512` texel-snapped windowed Shallow Water Equations (SWE) solver paired with a deterministic world-space `19.47°` Kelvin wake trail buffer.

### 2. Microfacet BRDF, Shallow Optics & Multi-Layer Foam
- **Specular Anti-Aliasing & Dual-Lobe Anisotropic GGX (`E02`)**: Combines hardware-mipmapped LEAN slope second moments (`_SlopeAndJacobian.b`) with Tokuyoshi & Kaplanyan (2021) projected-space NDF filtering, wind-aligned Cox-Munk bias, height-correlated Smith G2 visibility, and Karis sun-disk representative point lighting.
- **Crest Subsurface Scattering & Wave Self-Shadowing (`E05`)**: Vertex-stage 9-mip local crest thinness and 2-step directional wave self-shadowing feeding decoupled forward `CrestSSS` and trough ambient occlusion.
- **Three-Layer Advected Foam (`E06`)**: Ping-pong semi-Lagrangian wind-advected Jacobian foam history separating underwater churn, distorted surface lace, and thick whitecaps with `ddx/ddy` micro-normal relief and zero-foam fastpath culling.
- **Snell Refraction, Beer-Lambert Absorption & RGB Caustics (`E07`, `E08`, `E12`)**: Dual-depth foreground leak guard, dual-path Beer-Lambert absorption with analytical underwater aerial-fog inversion, Band 3 compute atomic photon-splatting caustics (`256² RHalf`) projected along Snell's refracted sun ray with RGB chromatic dispersion, and shared `FFTOceanWetness.hlsl` porous darkening + water-film clear coat for coastal rocks and buoys.

### 3. Unified Physical Atmosphere, Volumetric Clouds & Sea Mist
- **Hillaire Physical Sky & Aerial Perspective (`E10`)**: Compute LUTs (`Transmittance 256×64`, `MultiScatter 32×32`, `Sky-View 192×108`, octahedral `128²` `_OceanSkyEnvMap`) plus a `32³` camera-frustum aerial perspective froxel grid.
- **Volumetric Clouds & Shared Cloud Shadows (`E11`)**: Startup-baked `128³` Perlin-Worley / `32³` Worley 3D noises, compacted half-res `4×4` interleaved blue-noise raymarching with horizon early-out and Wrenninge 3-octave multi-scattering, temporal reprojection + bilateral upsampling, high-altitude cirrus, and a shared `512² RGHalf` `_OceanCloudShadowMap`.
- **3D Froxel Low-Altitude Sea Mist (`E14`)**: `128 × 72 × 64 RGBAHalf` exponential-depth froxel volume with fused inject/temporal reprojection, hugging wave troughs and coastlines (strictly zeroed underwater to protect refraction) with point-light halos around beacons and the lighthouse.

### 4. Reflections, Temporal Stability & Shader Hygiene
- **Hi-Z Cone-Traced Screen-Space Reflections (`E09`)**: Conservative Reversed-Z Hi-Z depth pyramid + 5-mip half-resolution HDR color pyramid starting traversal at Mip 2 with 24-step Pareto calibration, backface early-out, 2-step hit refinement, and LEAN roughness cone mip selection, seamlessly falling back to `_OceanSkyEnvMap`.
- **URP 14 TAA & Ocean Motion Vectors (`S00`, `S01`)**: Disables 4×MSAA to enable URP 14 TAA + RCAS, writes analytical water surface motion vectors via `OceanMotionVectorsRendererFeature`, keeps all diagnostics zero-variant (`_DebugSubMode`), and reuses URP global samplers to respect D3D11's 16-sampler limit.

---

## Single-Frame URP 14 Execution Flow

```text
beginCameraRendering
  ├─ InitialSpectrum.compute (4-cascade JONSWAP+TMA, Stockham IFFT, LEAN & advected foam, Band 3 caustics splat)
  ├─ OceanDynamicWave.compute (512² SWE + Kelvin wake trails)
  └─ OceanBuoyancyQuery.compute (4-step under-relaxed FPI + AsyncGPUReadback)
BeforeRenderingOpaques (-4 .. -1)
  ├─ [246] OceanAtmosphereRendererFeature (Transmittance / MultiScatter / Sky-View / Octahedral EnvMap)
  ├─ [247] OceanVolumetricCloudsRendererFeature (512² CloudShadowMap + Clouds→EnvMap composite)
  ├─ [248] OceanAtmosphereRendererFeature (32³ Aerial Perspective Froxel)
  └─ [249] OceanSeaMistRendererFeature (128×72×64 Fused Inject+Temporal Sea Mist Froxel)
RenderOpaques → RenderSkybox
  └─ Coastal rocks, lighthouse, buoy, rowboat (E12 wetness) + FFTOceanSky.shader
AfterRenderingSkybox (+2)
  └─ [402] OceanVolumetricCloudsRendererFeature (Compacted 4×4 two-speed raymarch + temporal reprojection + cirrus + SeaMist composite)
BeforeRenderingTransparents (-1)
  └─ [449] OceanSSRRendererFeature (Conservative Reversed-Z Hi-Z Depth + 5-mip HDR Color Pyramid)
Transparent - 50 (Queue 2950, ZWrite On)
  └─ FFTOcean.shader (Radial grid VTF, LEAN+Projected AA GGX, Refraction/Caustics, Hi-Z SSR, 3-layer Foam)
AfterRenderingTransparents → Post-Processing
  └─ [500] OceanMotionVectorsRendererFeature → URP TAA + RCAS + ACES Tone Mapping + Bloom
```

---

## Quick Start & Interactive Controls

1. Open the project in **Unity `2022.3.62f3`** (URP `14.0.12`, Windows D3D11).
2. Open `Assets/Scenes/FFTOcean.unity` and enter **Play Mode**.
   - **Weather / Lookdev Presets**: Press `1` (`GoldenCinematic`), `2` (`CrystalShallows`), `3` (`NordicStorm`).
   - **Shader Debug Views**: Select `Water_FFTOcean.mat` and switch `Debug View` (`CoastalField`, `WorldNormal`, `LeanVsProjectedAA`, `FoamThreeLayers`, `CloudShadow`, `Caustics`, `ReflectionSources`, `DynamicWaveSWE`, etc.).
   - **Wake Diagnostic Cameras** (when `OceanWakeCruiseProbe` is active): `F5` Default, `F6` Stern Chase, `F7` Top-Down, `F8` Bow Close-Up, `V` Cycle, `B` Calm Water toggle.
3. For simpler introductory wave studies (Sine / Gerstner), see `Assets/Scenes/SampleScene.unity`.

---

## Key References & Prior Art

- J. Tessendorf, *Simulating Ocean Water*, SIGGRAPH Course Notes (2001)
- C. J. Horvath, *Empirical Directional Wave Spectra for Computer Graphics*, DigiPro (2015)
- T. Elfouhaily et al., *A Unified Directional Spectrum for Long and Short Wind-Driven Waves*, JGR (1997)
- M. Olano & D. Baker, *LEAN Mapping*, ACM I3D (2010)
- Y. Tokuyoshi & A. S. Kaplanyan, *Stable Geometric Specular Antialiasing with Projected-Space NDF Filtering*, JCGT (2021)
- S. Hillaire, *A Scalable and Production Ready Sky and Atmosphere Rendering Technique*, EGSR (2020)
- A. Schneider & N. Vos, *Real-Time Volumetric Cloudscapes of Horizon Zero Dawn / Nubis*, SIGGRAPH (2015 / 2017)
- M. Wrenninge et al., *Oz: The Great and Volumetric*, SIGGRAPH (2013)
- Y. Uludag, *Hi-Z Screen-Space Cone-Traced Reflections*, GPU Pro 5 (2014)
- B. Wronski, *Volumetric Fog: Unified Compute Shader-Based Solution to Atmospheric Scattering*, SIGGRAPH (2014)
- H. W. Jensen, J. Legakis & J. Dorsey, *Rendering of Wet Materials*, EGWR (1999); S. Lagarde, *Water Drop* series
- J. Kerner, *Water Interaction Model for Boats in Video Games*, GDC (2015)

---

## Roadmap

- Pass-level hardware counter forensics & waterfall captures with **RenderDoc / NVIDIA Nsight Graphics** comparing Track B Baseline vs. Wave 3.
- Extended open-ocean dynamic weather transitions and coastal lookdev polish.

---

## Attribution & Licensing

- **Custom Code**: All HLSL shaders, modular `.hlsl` libraries, Compute Shaders, URP Renderer Features, buoyancy/SWE simulation scripts, and deterministic lookdev/benchmark tools are custom-written.
- **Third-Party Environment Props & Textures**:
  - `CoastalLighthouse` — *Old Lighthouse* by Nirved Kamble (`@nirved`, Sketchfab), **CC-BY 4.0**
  - `OceanNavigationBuoy` & `CliffLimestoneA` — **Poly Haven** (`ocean_buoy`, `rock_face_02`), **CC0 1.0**
  - `OceanFoamMultiChannel_Mask` & `ShallowSandSeabed` — **ambientCG** (`Foam001–003`, `Ground093C`), **CC0 1.0**
  - `AncraiteLimestoneRock`, `TalesFactoryMountainRocks`, `MarpaWoodenRowBoat` — Unity Asset Store free environment assets (**Standard Unity Asset Store EULA**)

---

## 中文简介

本项目是基于 **Unity 2022.3 / URP 14 / D3D11** 构建的实时频谱海洋、浅水光学与物理大气渲染工程（`E01–E16` 里程碑 v1.0 + Track B 21 组 GPU 性能单变量 A/B 优化完成）。核心涵盖 4 级联 JONSWAP+TMA IFFT 海浪、GPU JFA 岸线距离场与拍岸波、Elfouhaily 毛细微法线、LEAN + 投影空间各向异性 GGX 高光抗锯齿、三层平流泡沫、Snell 浅水折射与 RGB 色散焦散、Hillaire 物理大气与多散射体积云/云影、3D Froxel 低空盐雾、保守 Reversed-Z Hi-Z SSR、URP 14 TAA 海面运动矢量、异步 GPU 频谱浮力以及滑窗 SWE + Kelvin 船尾迹；浅滩展示通过 **`CAM-05` 俯视浅湾折射焦散**与 **`CAM-06` 1.75m 沙滩人眼水陆交界**双机位互补呈现拍岸白沫、干湿沙潮湿带与浅水透射过渡。在保持 4K 零 P0 视觉退化的前提下，通过独立 Build 交替配对 A/B 实测将 1080p 硬件 GPU 帧耗时从 `5.02 ms` 降至 **`3.84 ms`（`-23.6%`，`182 → 232 FPS`，显存净省 `49 MB`）**。更多图文拆解请见[个人作品集专题页](https://koyomi-portfolio.koyomi559.workers.dev/projects/fft-ocean/)。
