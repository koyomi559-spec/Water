# Water 工程工作流待办防火墙（BACKLOG）

> 遵守 `unity-game-workflow` 范围防火墙：非当前切片的新灵感、历史分析待优化项与跨阶段改进统一收口于此，**严禁在性能优化实验期间顺手混改视觉公式或新增特效**。
> 历史诊断来源归档于只读目录 `agent task/`（详见 [FFTOcean 深度优化分析与建议.md](../../agent%20task/FFTOcean%20深度优化分析与建议.md) 与 [FFT海洋渲染项目分析报告.md](../../agent%20task/FFT海洋渲染项目分析报告.md)）。

---

## 一、工作流接入与基线收尾（Phase 1 / 2 收口）

- [x] **BL-001｜修复 `SunOfSines.shader` UTF-8 BOM**：已移除文件头 `EF BB BF`，`shader_static_audit.py Assets/Shader` 全目录达到 0 Error。
- [x] **BL-001b｜Quick Lookdev 首轮写实校准**：已切换 ACES + 抬高 Bloom 阈值 + 同步海天写实色板（Commit `81f5b4c`）。
- [ ] **BL-002｜冻结 Golden Visual Baseline（3 机位）**：在海洋首轮 Shader 升级完成 Lookdev 矩阵验图后，锁定 `CAM-01-CloseBuoy`、`CAM-02-MidSunPath`、`CAM-03-HorizonLOD` 黄金截图至 `docs/graphics-lab/baselines/` 并更新 [VISUAL_PRIORITY.md](../graphics-lab/VISUAL_PRIORITY.md)。
- [ ] **BL-003｜建立 `.asmdef` 与基础 EditMode / PlayMode 冒烟测试**：当前 `com.unity.test-framework` 已安装但 `Assets/` 尚无测试程序集与自动化回归用例（由 Neon 在 Phase 3 建立）。

---

## 二、Track A：`ta-shader-dev` —— Phase A 写实海洋升级与体积云/ToD 接口预留

> 按用户定调：**先做写实海洋 + 预留 5 项接口，完成后再进入体积云/ToD 里程碑**。全部切片须符合 [VISUAL_SPEC.md](../design-system/VISUAL_SPEC.md) 并在 4 时段 Lookdev 矩阵下通过 `game_view` 验收。

### P0（Phase A 必做核心切片）
- [ ] **BL-A00｜`_DEBUG_MODE` 调试视图与 `ShaderGUI`**：增加 `[KeywordEnum(None, WorldNormal, SlopeVariance, FoamMask, ScatterSplit, Specular, RefractionDepth, BandLOD)]`（`shader_feature_local_fragment`）与分组 `ShaderGUI`。
- [ ] **BL-A01｜`_SlopeAndJacobian.b` LEAN / Toksvig 远景高光抗锯齿 + 波峰斜率去 `abs`**：利用闲置 `.b` 通道存坡度二阶矩 $s_x^2 + s_z^2$ 推导次像素方差粗糙度，**彻底消除 Quick Lookdev 中暴露的远海地平线亮白反光带**；同步修正 `InitialSpectrum.compute` 波峰斜率 `abs` 偏钝问题。
- [ ] **BL-A02｜平铺白沫细节贴图 + 接触泡沫颗粒感升级**：引入无缝泡沫网纹纹理做阈值腐蚀，替换当前均匀“白雾状”泡沫；保持航标水线接触过渡自然锐利。
- [ ] **BL-A03｜接入 `_CameraOpaqueTexture` 实现浅水折射与 Beer-Lambert 深度吸收**：配合折射深度防渗色校验（需 Neon 在闸门 2 核验开启 URP `RequireOpaqueTexture`）。
- [ ] **BL-A04｜落地 5 项体积云 / 天气 / ToD 预留接口**：
  1. `FFTOceanAtmosphere.hlsl` 全局大气色/雾效接口（`_OCEAN_GLOBAL_ATMOSPHERE`）+ 本地材质回退；
  2. 可插拔反射接口 `EvaluateOceanReflection`（暴露 `_SkyProbeBlend` + 预留 `_PlanarReflectionTex` / `_OCEAN_PLANAR_REFLECTION`）；
  3. `SampleCloudTransmittance(positionWS)` 云影透射率钩子（`_OCEAN_CLOUD_SHADOW`，默认返回 `1.0h`）；
  4. 动态阴影底亮/泡沫环境光自适应（替换写死 `kScatterInShadow`/`kFoamInShadow`/`kFoamNeutralLight`，防止黑夜白沫自发光）+ 预留 `_RainRippleStrength` 接口；
  5. `Receive Shadows` 关键字修复（`_RECEIVE_SHADOWS_OFF`）、`FFTOceanSurface` 迁至 `beginCameraRendering`、`double` 模拟时钟、泡沫步长钳制与 `Kernel.IsValid` 防护。

### P1 / P2（Phase A 延展与可维护性）
- [ ] **BL-A05｜引入 `OceanSpectrumPreset`（ScriptableObject）**：集中管理 4 波段风场与泡沫参数，为后续天气系统平滑过渡（`BandWeights` + 预设混合）打底。
- [ ] **BL-A06｜按分辨率特化 `groupshared` 与移动端 `ARGBHalf` 回退**：突破 32 KiB 固定共享内存声明，兼容 16 KiB LDS 设备。
- [ ] **BL-A07｜`AsyncGPUReadback` 低 Mip 浮力采样与水下视角支持**：驱动航标随浪摇摆及水下 Snell's Window。
- [ ] **BL-A08｜整理学习示例目录与 `WaterPlaneCreator.cs`**：修复注释乱码/不一致、处理超 65535 顶点 `IndexFormat.UInt32` 与残留 `Debug.Log`。

---

## 三、Phase B：体积云、Time of Day 与天气系统里程碑（海洋满意后启动）

- [ ] **BL-C01｜Time of Day 与全局大气控制器**：按太阳高度角驱动主光、天顶/地平线/雾色全局参数、动态 Sky ReflectionProbe 刷新与 4 时段校准。
- [ ] **BL-C02｜URP 体积云 `ScriptableRendererFeature` + 云影投影**：接入大气云层并输出 `_CloudShadowMap` 对接海洋预留的 `SampleCloudTransmittance` 与反射接口。
- [ ] **BL-C03｜天气状态机与动态雨滴涟漪**：晴 / 阴 / 雨 / 暴风平滑插值 `OceanSpectrumPreset`、海雾距离与近景 2 层雨滴涟漪法线扰动。

---

## 四、Track B：`gpu-perf-lab`（纯 GPU/管线/几何单变量 A/B 性能优化）

> **铁律**：每项均须在冻结 Golden Visual Baseline 与基线台账后，建独立 `EXP-XXX-<slug>.md` 实验卡，**单变量**改动 + Tier 2 交替配对 A/B（≥3 组 × ≥240 有效帧）+ `image_diff_gate.py` L3 回归门禁，达标 `KEEP`、不达标 `REVERT`。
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
