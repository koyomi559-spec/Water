# Water 工程工作流待办防火墙（BACKLOG）

> 遵守 `unity-game-workflow` 范围防火墙：非当前切片的新灵感、历史分析待优化项与跨阶段改进统一收口于此，**严禁在性能优化实验期间顺手混改视觉公式或新增特效**。
> 历史诊断来源归档于只读目录 `agent task/`（详见 [FFTOcean 深度优化分析与建议.md](../../agent%20task/FFTOcean%20深度优化分析与建议.md) 与 [FFT海洋渲染项目分析报告.md](../../agent%20task/FFT海洋渲染项目分析报告.md)）。

---

## 一、工作流接入与基线收尾（Phase 1 / Gate 1 必清项）

- [x] **BL-001｜修复 `SunOfSines.shader` UTF-8 BOM**：已移除文件头 `EF BB BF`，`shader_static_audit.py Assets/Shader` 全目录达到 0 Error。
- [ ] **BL-002｜冻结 Golden Visual Baseline（3 机位）**：待 `unityMCP` 连通后，在 `Assets/Scenes/FFTOcean.unity` 锁定 `CAM-01-CloseBuoy`、`CAM-02-MidSunPath`、`CAM-03-HorizonLOD` 与确定性探针时刻 `t`，正式抓图存至 `docs/graphics-lab/baselines/` 并更新 [VISUAL_PRIORITY.md](../graphics-lab/VISUAL_PRIORITY.md)。
- [ ] **BL-003｜建立 `.asmdef` 与基础 EditMode / PlayMode 冒烟测试**：当前 `com.unity.test-framework` 已安装但 `Assets/` 尚无测试程序集与自动化回归用例。

---

## 二、Track A：`ta-shader-dev`（视觉表现、Debug View、架构与稳定性）

> 以下条目涉及数学公式、渲染管线特性、C# 架构或视觉效果变更，**必须在 `ta-shader-dev` 下开发并通过 Lookdev 验收、重新冻结基线后，才可移交 `gpu-perf-lab` 测性能**。

### P1（高价值视觉与稳定性）
- [ ] **BL-A01｜`_SlopeAndJacobian.b` LEAN / Toksvig 远景高光抗锯齿**：利用当前未在 `FFTOcean.shader` 读取的 `.b` 通道存坡度二阶矩 $s_x^2 + s_z^2$，通过 Mip 均值与方差差值提升有效粗糙度，消除远海高光闪烁。
- [ ] **BL-A02｜接入 `_CameraOpaqueTexture` 实现浅水折射与 Beer-Lambert 深度吸收**：配合深度防渗色校验，改善航标水线处生硬接缝。
- [ ] **BL-A03｜修复 `Receive Shadows` 关键字与相机跟随/时间稳定性隐患**：
  - `FFTOcean.shader` 补齐 `#pragma shader_feature_local_fragment _RECEIVE_SHADOWS_OFF`；
  - `FFTOceanSurface.cs` 从 `LateUpdate` 迁至 `RenderPipelineManager.beginCameraRendering` 消除 1 帧滞后与 SceneView 脱离；
  - `InitialSpectrumGenerator.cs` 采用 `double` 累加模拟时间、泡沫步长 `Mathf.Min(Time.deltaTime, 0.1f) * 60f` 钳制、校验 `Kernel.IsValid` 防热重载除零、运行期 RT 改 `[NonSerialized]`。
- [ ] **BL-A04｜引入 `OceanSpectrumPreset`（ScriptableObject）**：将 `FFTOcean.unity` 4 个组件上重复的风场参数集中化，支持预设与插值。
- [ ] **BL-A05｜补齐 `_DEBUG_MODE` 调试视图与 `ShaderGUI`**：支持法线 / 坡度 / 泡沫 / 散射 / 高光 / LOD 单视图检查。

### P2（画质打磨与扩展能力）
- [ ] **BL-A06｜波峰斜率修正去 `abs` + 平铺白沫细节纹理**：避免波峰法线偏钝，增强近景浪花颗粒感。
- [ ] **BL-A07｜统一海面与天空盒大气参数**：通过全局颜色控制器同步 `_HorizonColor` / `_ZenithColor` 与太阳光晕。
- [ ] **BL-A08｜按分辨率特化 `groupshared` 与移动端 `ARGBHalf` 回退**：突破 32 KiB 固定共享内存声明，兼容 16 KiB LDS 设备。
- [ ] **BL-A09｜`AsyncGPUReadback` 低 Mip 浮力采样与水下视角支持**：驱动航标随浪摇摆及水下 Snell's Window。
- [ ] **BL-A10｜整理学习示例目录与 `WaterPlaneCreator.cs`**：修复注释乱码/不一致、处理超 65535 顶点 `IndexFormat.UInt32` 与残留 `Debug.Log`。

---

## 三、Track B：`gpu-perf-lab`（纯 GPU/管线/几何单变量 A/B 性能优化）

> **铁律**：以下每一项均须在 [PERF_BASELINE.md](../graphics-lab/PERF_BASELINE.md) 与冻结的 Golden Visual Baseline 基础上，建独立 `EXP-XXX-<slug>.md` 实验卡，**单变量**改动 + Tier 2 交替配对 A/B（≥3 组 × ≥240 有效帧）+ `image_diff_gate.py` L3 回归门禁，达标 `KEEP`、不达标 `REVERT`。
> **已淘汰微观实验（勿重复）**：单波段 256 点专用 IFFT（`+0.0187 ms`，落入 A/A 波动 `0.0205 ms`）与单波段两级蝶形融合（`+0.0128 ms`，未达 `0.05 ms` 门槛），归档于 `agent task/`。

### P0（高收益候选）
- [ ] **BL-B01｜`EXP-001` 海洋专用 URP Renderer（关闭/降级全屏 SSAO）与取消 `4×MSAA + FXAA` 叠加**：消除无意义的 1080p `DepthNormals` + 全屏 SSAO + 4×MSAA 带宽。
- [ ] **BL-B02｜`EXP-002` 360° 径向网格分块扇区/Clipmap 视锥剔除 + 半径对齐远裁剪面**：裁掉 `1000m~1200m` 死区与视锥外 ~65%–75% 顶点位移采样。
- [ ] **BL-B03｜`EXP-003` 纵向 IFFT 转置合并访存（Coalesced Memory Access）**：消除列跨步读取导致的 Cache Thrashing 与偏导纵向 IFFT `0.2135 ms` 偶发尖峰。
- [ ] **BL-B04｜`EXP-004` 四波段 `Texture2DArray` 批量并发 Dispatch**：将每帧 `24` 次 Compute Dispatch 合并为 `6` 次，消除波段间 UAV Barrier 与冗余 `TexturesReady()` / `SetTexture` 开销。

### P1（中高频收益候选）
- [ ] **BL-B05｜`EXP-005` 高频波段分辨率分级（256/256/128/128）+ 单 Pass Compute Mipmap**：削减 Band 2/3 像素量至 1/4 并消除 `GenerateMips()` 的 `0.356 ms` P95 长尾。
- [ ] **BL-B06｜`EXP-006` `FFTOcean.shader` 片元 `half` 混合精度、`exp2` 合并与远海阴影/接触泡沫距离剔除** + 质量档位波段数裁剪（`_OCEAN_BANDS_2` / `_OCEAN_BANDS_3`）。
- [ ] **BL-B07｜`EXP-007` 静态 Twiddle 查找表预计算与非活跃波段动态跳过**。
