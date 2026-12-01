# VISUAL_SPEC.md｜Water（FFTOcean）写实海洋与扩展接口视觉规范

> **状态**：`FROZEN`（Phase 2 定稿）｜**适用阶段**：`Phase 2 → Phase 3` 交接契约（由 **Hydrogen + 用户** 共同拍板，**Neon** 拆切片并由 **Codex** 执行，阶段 4 按 **L1 / L2 / L3** 实测验收）。严禁仅凭主观形容词做视觉决策；若受管线或性能限制须停下上报。

---

## 1. 视觉方向、分期范围与黄金基准模式

- **一句话视觉定位**：**写实自然海域（Realistic Open Ocean & Coastal Shallows）**——以沉稳深海蓝绿体散射、锐利清透的太阳碎光带（Sun Glitter Path）、自然碎裂的白沫颗粒、航标浅水折射融合与无缝海天大气过渡为核心。
- **分期实施边界（先海洋、后体积云，前置预留接口）**：
  - **Phase A（当前主攻）**：写实海洋 Shader 与 Lookdev 升级 + **为未来体积云/天气/Time of Day 预留 5 项渲染与数据接口**。
  - **Phase B（后续里程碑）**：Time of Day 控制器、天气系统（晴/阴/雨/暴风）与 URP 体积云 `ScriptableRendererFeature` 接入。
- **所选视觉黄金基准模式**：**模式 A（`Assets/Scenes/FFTOcean.unity` 实景 Lookdev）**
  - 当前基础参数已由 Quick Lookdev（Commit `81f5b4c`）校准并验证（见 `Captures/delta-20261128-realistic-ocean/after-r2.png`）。
  - 待海洋 Shader 核心升级（尤其 LEAN/Toksvig 消除远海反光带、碎沫贴图与浅水折射）首版合入后，正式冻结 3 机位黄金图至 `docs/graphics-lab/baselines/` 并更新 [VISUAL_PRIORITY.md](../graphics-lab/VISUAL_PRIORITY.md)。

---

## 2. 色彩情绪板、写实尺度与 ToD 4 时段视觉矩阵

### 2.1 日间写实海洋核心层级（当前 `FFTOcean.unity` 基准）

| 视觉层级 | 画面元素 | 明度（Value）与色彩倾向 | 饱和度约束 | 核心可读性与质感要求 |
| :--- | :--- | :--- | :--- | :--- |
| **天空与远雾背景** | `Sky_FFTOcean`、`FFTOcean` 远雾 | 地平线亮灰蓝（`0.54, 0.67, 0.78`）→ 天顶深空蓝（`0.035, 0.15, 0.36`） | 中低饱和（≤ 50%），禁止刺眼青紫 | 海平线与远雾颜色严格同源，严禁海天交界出现硬切色差 |
| **深海体散射（Body）** | 大面积海浪背光与迎光主体 | 深沉海水蓝青（`_ScatterColor ≈ 0.022, 0.175, 0.285`） | 克制中低饱和，波谷沉稳不死黑 | 呈现水体厚重感，避免“亮蓝塑料/果冻感” |
| **波峰次表面透光（Crest）** | 逆光大浪薄水层透射 | 自然深翡翠青（`_CrestColor ≈ 0.055, 0.42, 0.40`），随太阳色温偏移 | **严禁荧光青**（绿色通道不过曝溢出） | 仅在逆光强主波峰出现柔和透亮感，阴天/夜间自然衰减 |
| **高光光路（Glitter）** | 太阳微表面 Beckmann 镜面反射 | 暖白高亮（HDR 峰值受 `kMaxSunSpecular` 与 ACES 滚降控制） | 低饱和暖白 | 近中景碎光锐利闪耀；**远海不得因压平法线出现整片亮白反光条** |
| **白沫与浅水（Foam & Refraction）** | Jacobian 碎浪白沫 + 航标入水线 | 柔和冷白（`0.92, 0.96, 0.99`）+ 浅水折射透底吸收 | 近零饱和 | 呈现气泡网纹颗粒腐蚀，航标入水线有清晰浅水透视与接触泡沫 |

### 2.2 未来 Time of Day（4 时段）与天气 Lookdev 验收矩阵

> 海洋阶段所有光照常数（散射底亮、泡沫阴影底亮、高光掠射淡出）须支持以下 4 组时段矩阵验图，不得出现昼夜穿帮：

| 校准工况 | 太阳高度 / 光比 | 海面核心视觉预期 |
| :--- | :--- | :--- |
| **正午/下午（High Sun）** | 仰角 `11°~45°`，高光比 | 深海海军蓝主体 + 清晰波浪体块投影 + 锐利碎光带 + 自然波峰青绿透光 |
| **日出/日落（Golden Hour）** | 仰角 `2°~8°`，暖橙金太阳 + 冷紫蓝高空 | 强烈冷暖对撞；长条连续黄金碎光带（无噪点闪烁），逆光波峰微透暖金琥珀光 |
| **蓝调时刻（Blue Hour）** | 太阳刚落，微弱地平线余晖 + 天光主导 | 低饱和冷峻灰蓝，靠菲涅尔掠射天光反射与明暗波谷反差勾勒浪形 |
| **月夜 / 阴雨（Night & Overcast）** | 极弱主光（正午 `5%~15%`）或全散射阴天 | **白沫与阴影区必须随环境光同步压暗**，严禁黑夜中出现“自发光荧光白沫” |

---

## 3. 3D 材质、光照与 URP 后处理基线

- **渲染基线**：Unity `2022.3.62f3c1` ｜ URP `14.0.12` ｜ Color Space **`Linear`** ｜ Active URP Asset：`Assets/Settings/URP-HighFidelity.asset`（`HDR = On`，`MSAA = 4x`）。
- **Depth / Opaque 依赖**：
  - 当前主相机启用 `RequiresDepthTexture` 支撑接触泡沫；
  - 后续开启浅水折射切片时，由 **Neon** 在闸门 2 核验开启 `RequireOpaqueTexture`（URP Asset 或 Camera 级）。
- **主光与环境光基准（`FFTOcean.unity`）**：
  - `Directional Light`：当前 Lookdev 基准欧拉角 `(11, 160, 0)`，`intensity = 1.85`，暖日光 `{1.0, 0.935, 0.84, 1.0}`。
  - `Ambient`：`Trilight`（Sky `{0.28, 0.39, 0.56}` / Equator `{0.22, 0.29, 0.38}` / Ground `{0.055, 0.075, 0.11}`）。
- **URP Post-Processing Volume 硬边界（`Assets/Scenes/FFTOcean/GlobalVolumeProfile.asset`）**：
  - **Tonemapping**：**`ACES`**（确保高动态太阳高光自然滚降与日落暖调层次）。
  - **Bloom**：`Threshold ≥ 1.15`（当前 `1.25`），`Intensity ≤ 0.45`（当前 `0.32`），`Scatter = 0.65`（严禁低于 `1.0` 的阈值导致全屏海水泛白）。

---

## 4. Shader 参数暴露、SRP Batcher 与 5 项体积云/天气/ToD 预留接口契约

### 4.1 URP 合规与参数化底线
- 保持 `"RenderPipeline" = "UniversalPipeline"` 与完整 `CBUFFER_START(UnityPerMaterial) ... CBUFFER_END`（SRP Batcher 兼容，运行时波段数据继续经 `MaterialPropertyBlock` 注入）。
- 新增视觉开关使用 **`#pragma shader_feature_local_fragment`**，保证未开启的未来特性在当前**零运行时开销**。
- **必须补齐 `_DEBUG_MODE` 调试视图**：至少覆盖 `None`、`WorldNormal`、`SlopeVariance`、`FoamMask`、`ScatterSplit`、`Specular`、`RefractionDepth`、`BandLOD`。

### 4.2 为未来体积云 / 天气 / ToD 预留的 5 项核心接口（Phase A 必留）

1. **海天全局大气接口（`FFTOceanAtmosphere.hlsl`）**：
   - 抽离 `SampleAtmosphereSky(...)` 与 `EvaluateAtmosphereFog(...)`，支持全局开关（如 `_OCEAN_GLOBAL_ATMOSPHERE` / 全局颜色参数 `_OceanGlobalHorizonColor`、`_OceanGlobalZenithColor`、`_OceanGlobalFogColor`），无全局控制器时自动回退材质本地色板。
2. **可插拔反射源接口（`EvaluateOceanReflection`）**：
   - 将硬编码 `kSkyProbeBlend = 0.32h` 暴露为材质可控参数，并把反射采样封装为独立函数；预留 `_PlanarReflectionTex` 槽位与 `#pragma shader_feature_local_fragment _OCEAN_PLANAR_REFLECTION`，方便日后体积云动态 Sky Probe 或 Planar Reflection 无缝接入。
3. **云影投射钩子（`SampleCloudTransmittance`）**：
   - 在 `EvaluateLitWater()` 计算主光直射（高光与直接散射）时乘入 `half cloudVisibility = SampleCloudTransmittance(input.positionWS);`（默认宏关闭时内联返回 `1.0h`），未来接入体积云阴影贴图时无需改光照主干。
4. **昼夜/阴天动态光比钩子（去硬编码底亮）**：
   - 将当前写死的 `kScatterInShadow`、`kFoamInShadow`、`kFoamNeutralLight` 转为可受材质/全局大气环境强度缩放的参数，同时预留 `_RainRippleStrength` 钩子位置与波峰太阳色温联动，保证夜间与暴风雨白沫不发亮。
5. **渲染队列与深度契约（海面 vs 体积云排序）**：
   - 在 [SHADER_SPEC.md](../graphics-lab/SHADER_SPEC.md) 明确 `Queue="Transparent-50"`、`ZWrite On` 与体积云的先后渲染约定（体积云默认先于海面绘制进天空/背景，或后续在海面补 `DepthOnly` 供后合成云读取水深）。

---

## 5. 世界尺度、固定验收机位与动态波浪节奏

- **世界尺度**：`1 Unity Unit = 1 米`，海平面高度 `y = 0`，参考物 `Navigation Marker` 位于 `(11, -1.1, 11)`（缩放 `3.5, 2.8, 3.5`）。
- **固定验收机位清单**（所有 `L2` 抓帧与 `L3` Diff 均使用 `capture_source="game_view"`，输出到 `/Captures/<slug>/` 或冻结到 `docs/graphics-lab/baselines/`）：

| 机位 ID | 观测焦点 | 相机坐标 `[x, y, z]` | 欧拉角 `[rx, ry, rz]` / 目标 | FOV | 状态 |
| :--- | :--- | :---: | :---: | :---: | :--- |
| `CAM-01-CloseBuoy` | 近景主波法线、碎沫纹理、浅水折射与航标接触/阴影（P0+P1） | `[5.0, 3.0, 4.5]` | `[17.564, 42.709, 0.0]` | `60` | 已冻结（[cam01-close-buoy.png](../graphics-lab/baselines/cam01-close-buoy.png)） |
| `CAM-02-MidSunPath` | 中景大面、太阳碎光带、菲涅尔与深海散射对比（P0+P1） | `[0, 5.4, -16]` | `[10, 0, 0]` | `60` | 已冻结（[cam02-mid-sunpath.png](../graphics-lab/baselines/cam02-mid-sunpath.png)） |
| `CAM-03-HorizonLOD` | 远海地平线雾衔接、LEAN 抗锯齿（无亮白反光带）与去平铺（P1+P2） | `[-8.0, 14.0, -34.0]` | `[8.0, 342.0, 0.0]` | `60` | 已冻结（[cam03-horizon-lod.png](../graphics-lab/baselines/cam03-horizon-lod.png)） |

- **多波段与天气平滑过渡原则**：4 波段 FFT（`256 / 91 / 23 / 5.3 m`）运行时严禁直接重算 `H0(k)` 造成波形跳闪；后续天气强弱过渡统一通过 `OceanSpectrumPreset`（ScriptableObject）驱动 `BandWeights` 与材质参数平滑插值。

---

## 6. 性能硬预算与视觉反面清单（Anti-patterns）

### 性能硬预算
- **开发期结构预算**：片元海洋纹理采样 ≤ `4` 次（坡度/方差/泡沫打包在同一张四通道贴图）；稳态每帧 Compute Dispatch ≤ `24` 次（后期 Track B 目标合并为 `6` 次）；主热路径 `0` 每帧 GPU→CPU 同步回读。
- **实测基准锚点**：完整 1080p Tier 2 独立 Development Build 基线见 [PERF_BASELINE.md](../graphics-lab/PERF_BASELINE.md)（本 Phase A 完成视觉定稿后先重采视觉终稿基线，再开启 Track B 性能优化）。

### 视觉反面清单（L1 / L3 零容忍）
- [ ] 严禁出现洋红错误材质或 Shader 编译警告 / UTF-8 BOM（`shader_static_audit.py` 必须 0 Error）
- [ ] 严禁近景波峰出现高饱和“荧光青”或塑料果冻感
- [ ] 严禁远海地平线因法线压平出现整片镜面亮白反光带（必须靠 LEAN/Toksvig 方差粗糙度解决）
- [ ] 严禁白沫呈均匀糊白烟雾（必须具备细节网纹颗粒度）或航标水线硬插入不透明平面
- [ ] 严禁夜间/阴天白沫或波谷因固定阴影底亮而自发光
- [ ] 严禁 Bloom 阈值过低导致海面泛白或太阳高光糊成光团
