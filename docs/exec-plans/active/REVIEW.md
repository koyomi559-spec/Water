# REVIEW.md｜F006 里程碑 Stage B 验收与插审报告

- **Feature ID**：`F006`（`pass1-logic` ｜ **`is_milestone: true`** ｜ `BL-A04` + `BL-A05`）
- **审核轮次**：`Round 1 / 2`
- **验收结论**：**`PASS`**（0 Blocker / 0 Major / 0 Minor，触发 **【闸门 2】** 待用户确认后提交并推进 `F007`）
- **审核执行**：Antigravity（当前窗口 Gemini 4 Hydrogen High + `research` (`flash`) L1 只读静态初检子代理）
- **Stage A 执行方**：Codex（会话 `01a22dff-68b2-7971-b1c3-91c7eb781f45`，报告见 [EXECUTION_REPORT.md](./EXECUTION_REPORT.md)）

---

## 1. L1 静态初检与接口契约核验（`PASS`）

1. **Git 范围、序列化保护与 `.asmdef` 隔离**：
   - `git status --porcelain` 核实全部代码改动严格落在 `CURRENT_TASK.md` 允许范围内；Unity 编译后已自动生成成对的 `OceanSpectrumPreset.cs.meta` 与 `OceanSpectrumPresetEditModeTests.cs.meta`。
   - `FFTOceanSurface.cs` 完整保留既有序列化字段（`viewCamera`、`bands`、`bandWeights`、`rings`、`sectors`、`radius`），新增可选 `[SerializeField] private OceanSpectrumPreset spectrumPreset;`（默认 `null` 时沿用组件自身序列化 `bandWeights`）与非负钳位 `BandWeights` 访问器。
   - `Water.Runtime`（含 `OceanSpectrumPreset.cs`、`FFTOceanSurface.cs`）零 `UnityEditor` 引用。
2. **Shader 静态审计与零开销隔离**：
   - `shader_static_audit.py Assets/Shader --max-variants 2048 --strict`：**全目录 7 文件 0 Error / 0 Warning、无 UTF-8 BOM**；`FFTOcean.shader` 为 57 Props / 48 CBUFFER 成员 / 2048 理论局部变体（发布构建自动裁剪未用 `shader_feature_local_fragment`）。
   - 5 项接口全量核验：
     - **接口 1（全局大气/雾）**：`FFTOceanAtmosphere.hlsl` 声明 6 项全局均匀变量（不入 `UnityPerMaterial`），`ResolveOceanAtmosphere` / `SampleAtmosphereSky` / `EvaluateAtmosphereFog` 由 `FFTOcean.shader` 与 `FFTOceanSky.shader` 共用；`_OceanGlobalAtmosphereWeight == 0` 时零额外变体、精确回退本地参数。
     - **接口 2（可插拔反射）**：暴露 `_SkyProbeBlend`（默认 `0.32`）；重构为 `EvaluateOceanReflection` 并预留 `_UsePlanarReflection`（`_OCEAN_PLANAR_REFLECTION`）、`_PlanarReflectionTex`、`_PlanarReflectionBlend`、`_PlanarReflectionDistortion`。
     - **接口 3（云影透射率）**：新增 `SampleCloudTransmittance(float3 positionWS)` 与 `_OCEAN_CLOUD_SHADOW` 钩子，汇入 `directVisibility = visibility * cloudVisibility`；关闭时内联返回 `1.0h`。
     - **接口 4（昼夜光比与雨滴钩子）**：移除硬编码 `kScatterInShadow` / `kFoamInShadow` / `kFoamNeutralLight`，暴露 `_ScatterShadowFloor`（`0.23`）、`_FoamShadowFloor`（`0.27`）、`_FoamAmbientTint`（`0.45`）、`_FoamSunDesaturation`（`0.35`）与 `_RainRippleStrength`（`0.0`）+ `EvaluateRainRippleSlope(...)`；泡沫直接光与 `ambientSH` 分离，无硬截断黑块。
     - **接口 5（`OceanSpectrumPreset` SO）**：实现 4 波段默认参数（`256 / 91 / 23 / 5.3 m`）、`EvaluateBlend`（时间夹紧 + 非负钳位 + 空端点回退）与 `ApplyRuntimeBlend`（仅更新 `BandWeights` 与材质天气标量，运行时不重算 $H_0(k)$）。

---

## 2. L2 / L3 Unity 实测与 4 时段 / 扩展接口实拍（`PASS`）

| 验收项 | 执行手段 | 实测结果 |
| :--- | :--- | :--- |
| **Domain Reload 编译屏障** | `refresh_unity(force, all, compile=request)` + `read_console` | C# 与 Shader 零编译 Error、零 Shader Warning |
| **场景与材质完整性** | `manage_scene(validate)` + `manage_material(get_material_info)` | `FFTOcean.unity` `0 Issue / 0 Missing Script`；`Water_FFTOcean.mat`（57 Props）与 `Sky_FFTOcean.mat` 均正常编译 |
| **EditMode 全量测试** | `run_tests(mode="EditMode", assembly_names=["Water.Tests.EditMode"])` | **`45 / 45 Passed`**（`1.234s`，含新增 11 项 Shader 属性/默认值、`_OCEAN_PLANAR_REFLECTION` / `_OCEAN_CLOUD_SHADOW` 阈值同步、`OceanSpectrumPreset` 插值及 GPU 混合不重算 $H_0(k)$ 测试） |
| **PlayMode 回归测试** | `run_tests(mode="PlayMode", assembly_names=["Water.Tests.PlayMode"], init_timeout=120000)` | **`1 / 1 Passed`**（`0.058s`）；已还原 TestRunner 临时改写的 `ProjectSettings/*.asset` |
| **L3 4 时段与海天同步实拍** | `OceanLookdevProbe.SeekOceanTo(4.0)` + `CAM-02-MidSunPath` `game_view` | [01_high_sun_local.png](../../../Captures/F006/01_high_sun_local.png)（`_OceanGlobalAtmosphereWeight=0` 本地基线与 F005 一致）<br>[02_golden_hour_global.png](../../../Captures/F006/02_golden_hour_global.png)（`Weight=1` 日落海天与远雾同步暖金，无硬切）<br>[03_blue_hour_global.png](../../../Captures/F006/03_blue_hour_global.png)（蓝调时刻海天冷灰蓝同步） |
| **L3 黑夜白沫不自发光实拍** | 月夜弱光 + `sun.intensity=0, ambient=0` 实拍 | [04_night_moonlight.png](../../../Captures/F006/04_night_moonlight.png)（月夜白沫随微光压暗，无荧光白边）<br>[05_night_zero_light_foam_check.png](../../../Captures/F006/05_night_zero_light_foam_check.png)（零直射/零环境光下白沫与散射严格归零，夜空反射与远雾仍正常衔接） |
| **L3 云影/雨滴/平面反射钩子** | 临时克隆材质（不污染原资产）+ 临时云影/平面纹理 | [06_cloud_shadow_and_rain_hooks-1.png](../../../Captures/F006/06_cloud_shadow_and_rain_hooks-1.png) 与 [06b_cloud_rain_diff_x4.png](../../../Captures/F006/06b_cloud_rain_diff_x4.png)（中心圆形云影准确压暗太阳高光/散射/白沫、投影区外自动回退 `1.0`，近景 `<20m` 雨滴涟漪随距离衰减）<br>[07_planar_reflection_hook.png](../../../Captures/F006/07_planar_reflection_hook.png)（平面反射在菲涅尔掠射角正确畸变混入） |

---

## 3. 下一步动作（【闸门 2】待用户确认）

1. 确认 `F006` 5 项预留接口、黑夜白沫去自发光与 `OceanSpectrumPreset` 验收结果，并批准本地原子 Commit（建议：`feat(ocean): implement 5 Phase-B atmosphere/cloud/weather hooks & OceanSpectrumPreset [F006]`，暂不 `git push`）。
2. **模型接力提醒**：按 [AGENTS.md](../../AGENTS.md) 规则，本轮 `F006` Stage B 实测已在当前 **Gemini 4 Hydrogen (High)** 窗口完成；如需严格由 **Gemini 4 Neon** 签收里程碑与统筹 `F007` 终审，可在确认闸门 2 后落盘交接并新开 Neon 窗口接续 `F007`（4 时段 Lookdev 矩阵精调 + 3 机位 Golden Visual Baseline 冻结）。
3. 可选装配确认：是否在 `F006` 提交前或 `F007` 中用 `manage_scriptable_object` 生成一份默认 `OceanSpectrumPreset` 示例 `.asset` 资产（如 `Assets/Settings/OceanPreset_Default.asset`），当前 `FFTOcean.unity` 保持 `spectrumPreset = null` 以维持 100% 序列化兼容。
