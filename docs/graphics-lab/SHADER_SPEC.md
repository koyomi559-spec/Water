# Shader / 渲染效果规格卡（SHADER_SPEC）：FFTOcean

- **效果名称**：URP 四波段 FFT 海洋水面（`Water/FFT Ocean`）
- **目标引擎 / 管线 / API**：Unity `2022.3.62f3c1` / URP `14.0.12` / Windows `D3D11`（`Linear` Color Space）
- **核心场景与资产**：`Assets/Scenes/FFTOcean.unity`、`Assets/Shader/Water_FFTOcean.mat`、`Assets/Shader/Sky_FFTOcean.mat`
- **视觉目标（一句话）**：通过四尺度 JONSWAP + TMA 频谱演化与二维 Stockham IFFT 生成近中远多尺度海浪位移、坡度法线与 Jacobian 泡沫，并在 URP 前向管线内融合 Beckmann/Smith 太阳高光、波峰次表面散射、天空与探针反射、主光阴影、接触泡沫及地平线远雾。

---

## 1. 4 层工程架构选型（当前实盘映射）

| 层级 | 负责文件 / 资产 | 关键设计决策（基于源码实况） |
| :--- | :--- | :--- |
| **1. 管线接入层** | `FFTOcean.shader`、`FFTOceanSky.shader`、`URP-HighFidelity.asset`、主相机 | `Queue="Transparent-50"`、`RenderType="Transparent"`、`ZWrite On`、仅 `UniversalForward` Pass；主相机在 `FFTOcean.unity` 启用 `RequiresDepthTexture` 供接触泡沫读取 `_CameraDepthTexture`；URP Asset 当前 `HDR=On`、`MSAA=4x`、`ShadowDistance=150`、`RequireOpaqueTexture=Off` |
| **2. 计算与数据生产层** | `InitialSpectrum.compute`、`InitialSpectrumGenerator.cs`、`SpectrumScratchSet.cs` | 4 个 `InitialSpectrumGenerator` 组件（256×256，周期 `256 / 91 / 23 / 5.3 m`）共享 `SpectrumScratchSet` 5 张 `ARGBFloat` 瞬态 RT；初始化产出静态 `_PackedSpectrum`（`ARGBFloat`）与 `_Dispersion`（`RFloat`）；逐帧 6 Kernel 调度（含 `CS_UpdateAndPackSpectrum`、横纵 Stockham IFFT、`CS_AssembleOceanMaps`）产出优先 `ARGBHalf` 的 `DisplacementAndFoam`（RGB=位移, A=泡沫）与 `SlopeAndJacobian`（RG=修正坡度, B=原始 Jacobian, A=泡沫）及 `RFloat` `FoamMask`（9 级 Mipmap + 三线性过滤） |
| **3. 几何与空间 LOD 层** | `FFTOceanSurface.cs`、`FFTOcean.shader` (`Vert`) | 程序化极坐标径向网格（`192` 圈 × `256` 扇区，`radius=1200 m`，`49,153` 顶点 / `98,048` 三角形），`LateUpdate` 跟随主相机 XZ 移动 `_GridCenter`；顶点按 `sampling.x` 步长计算 `log2` Mip 等级采样 4 层位移，并在 `[0.25, 0.95] * _ProjectionParams.z` 衰减至地平线 |
| **4. 模块化 HLSL 库层** | `FFTOceanAtmosphere.hlsl`、`FFTOcean.shader`、`FFTOceanSky.shader`、`FFTOceanPreview.shader` | 天空渐变 `OceanSkyGradient()` 抽离至 `FFTOceanAtmosphere.hlsl` 供海面与天空盒共用；`FFTOcean.shader` 使用 `UnityPerMaterial` CBUFFER（25 项标量/向量，兼容 SRP Batcher，属性经 `MaterialPropertyBlock` 注入 8 张纹理与 4 个波段向量）；`FFTOceanPreview.shader` 保留 EP07 单层调试预览能力 |

---

## 2. 数量级预算护栏（开发期底线）

- **片元海洋纹理采样**：每像素 `4` 次 `_OceanSlope0..3`（已借助 `_SlopeAndJacobian.a` 双写泡沫从 8 次减半），外加 `_CameraDepthTexture`（接触泡沫）、主光阴影贴图与反射探针采样。
- **顶点位移纹理采样**：每顶点 `4` 次 `SAMPLE_TEXTURE2D_LOD(_OceanDisplacement0..3)`。
- **Compute Dispatch 量级**：稳态每帧 `4` 波段 × `6` Kernel = `24` 次 Compute Dispatch（其中 `16` 次 Stockham IFFT）+ `8` 次 `GenerateMips()`；`fxc cs_5_0` 实测横纵 IFFT 静态 `groupshared` 为 `32,768 B`（`float4[2][1024]`）。
- **明确禁止的反模式**：
  - 禁止片元内无界动态循环；
  - 禁止在主渲染热路径加入每帧全量 GPU→CPU 同步回读；
  - 禁止在 `.shader` / `.hlsl` / `.compute` 写入 UTF-8 BOM（防 Windows FXC `X3000`）。

---

## 3. 特性隔离开关与 Debug View 状态

- **已具备的独立隔离开关**：
  - 单波段权重隔离：`FFTOceanSurface` 的 `bandWeights`（`_BandWeight` 四维向量，可单独置 0）。
  - 模拟 vs 绘制隔离：`InitialSpectrumGenerator` 支持停止 Dispatch 调度而沿用最后一帧输出贴图继续绘制海面（已在历史 Tier 2 基准中验证）。
  - 分层视觉系数归零：`Water_FFTOcean.mat` 支持将 `_SunSpecular`、`_CrestScatter`、`_ReflectionStrength`、`_FoamOpacity`、`_ContactFoam` 独立归零。
- **当前缺口（待补齐，已记入 `BACKLOG.md`）**：
  - `FFTOcean.shader` 尚未接入 `_DEBUG_MODE`（法线 / 坡度 / 泡沫 / 散射 / 高光 / LOD 等可视化调试视图）与独立 `ShaderGUI`。
  - `InitialSpectrum.compute` 尚无按分辨率特化的 `groupshared` 宏切换（当前固定 32 KiB，部分移动 GPU 上限为 16 KiB）。

---

## 4. URP 辅助 Pass 与静态审计现状

- `UniversalForward`：已实现（`FFTOcean.shader`、`FFTOceanPreview.shader`）。
- `ShadowCaster`：刻意省略（海面本身 `CastShadows=Off`，不向其他物体投射阴影）。
- `DepthOnly` / `DepthNormals`：刻意省略（海面排在 `Transparent-50`，依赖 `ZWrite On` 自身深度遮挡与不透明阶段产出的 `_CameraDepthTexture` 计算接触泡沫；注意 `URP-HighFidelity-Renderer.asset` 开启了全屏 SSAO `Source: DepthNormals`，仅作用于不透明物体如航标）。
- **静态审计实测（`shader_static_audit.py Assets/Shader`，2026-11-28）**：
  - `FFTOcean.shader`、`FFTOceanAtmosphere.hlsl`、`FFTOceanSky.shader`、`FFTOceanPreview.shader`、`Gerstner.shader`、`SunOfSines.shader`、`InitialSpectrum.compute` 全目录 **0 Error / 0 Warning**（`SunOfSines.shader` 历史 UTF-8 BOM 已移除；`InitialSpectrum.compute` `fxc cs_5_0` 6 个 Kernel 全过）。
