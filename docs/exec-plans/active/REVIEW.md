# REVIEW.md｜F005 里程碑 Stage B 验收与插审报告

- **Feature ID**：`F005`（`pass1-logic` ｜ **`is_milestone: true`** ｜ `BL-A03`）
- **审核轮次**：`Round 1 / 2`
- **验收结论**：**`PASS`**（0 Blocker / 0 Major / 0 Minor，触发 **【闸门 2】** 待用户确认后提交并推进 `F006`）
- **主审角色**：Antigravity（Neon 主窗口）+ `research` (`flash`) L1 只读静态初检子代理
- **执行方**：Codex（会话 `01a22da4-7c19-7522-bc21-cbf7885ccd99`，报告见 [EXECUTION_REPORT.md](./EXECUTION_REPORT.md)）

---

## 1. L1 静态初检与 Neon 里程碑插审（`PASS`）

1. **URP 管线与 OpaqueTexture 接入决策**：
   - 采用 **Camera 级覆盖**（在 `Assets/Scenes/FFTOcean.unity` 的 `Main Camera` 开启 `UniversalAdditionalCameraData.requiresColorOption = CameraOverrideOption.On`，保持 `requiresDepthOption = On`），未改动全局 `URP-HighFidelity.asset`（避免无关场景支付额外 CopyColor 带宽）。
   - 核验 `URP-HighFidelity.asset` 既有 `OpaqueDownsampling = _2xBilinear` 在近景航标水下边缘抗锯齿自然、无明显锯齿或混边，当前无需改全局降采样设置。
2. **Shader 静态审计与零开销隔离**：
   - `shader_static_audit.py Assets/Shader --max-variants 512 --strict`：**全目录 7 文件 0 Error / 0 Warning、无 UTF-8 BOM**；`FFTOcean.shader` 为 46 Props / 38 CBUFFER 成员 / 512 理论局部变体（发布构建自动裁剪未用本地关键字）。
   - `#include "DeclareOpaqueTexture.hlsl"` 与全部 `SampleSceneColor` / 二次深度防渗色采样均严格包裹在 `#if defined(_OCEAN_REFRACTION)` 内，关闭时零额外采样；开启时仅增加 1 次深度采样 + 1 次不透明颜色采样。
   - 前景防渗色与 Beer-Lambert 数学核验无误：命中水面前方或天空盒远裁剪面时安全回退未扰动 `screenUV` / `rawWaterDepth`，天空盒背景 `validMask = 0` 使 `transmittance = 0` 精确收敛至既有深海体散射。
3. **`FFTOceanShaderGUI`**：在 `Foam & Contact` 与 `Distance & Horizon Fog` 之间新增 `Shallow Refraction` 折叠组，自定义绘制 `_UseRefraction` 并通过 `LocalKeyword` 同步 `_OCEAN_REFRACTION`。

---

## 2. L2 / L3 Unity 实测与近景折射防渗色实拍（`PASS`）

| 验收项 | 执行手段 | 实测结果 |
| :--- | :--- | :--- |
| **Domain Reload 编译屏障** | `refresh_unity(force, all, compile=request)` + `read_console` | `0 Error / 0 Warning` |
| **场景装配与完整性校验** | EditMode 启用主相机 `requiresColorOption = On`、保存 `FFTOcean.unity` + `manage_scene(validate)` | `totalIssues: 0, missingScripts: 0, brokenPrefabs: 0` |
| **EditMode 全量测试** | `run_tests(mode="EditMode", assembly_names=["Water.Tests.EditMode"])` | **`21 / 21 Passed`**（`0.851s`，覆盖全部折射属性默认值、`_OCEAN_REFRACTION` 关键字空间与 `0/0.49/0.5/1` 阈值同步） |
| **PlayMode 回归测试** | `run_tests(mode="PlayMode", assembly_names=["Water.Tests.PlayMode"], init_timeout=120000)` | **`1 / 1 Passed`**（`0.072s`）；退出后已还原 TestRunner 临时改写的 `ProjectSettings/*.asset` |
| **L3 航标半没水实拍验证** | 定位航标半没水时刻 `t = 4.0s`（`WaveHeightAtBuoy = +0.02m`）对比 OFF vs ON 与 `RefractionDepth` | [buoy_submerged_refraction_ab.png](../../../Captures/F005/buoy_submerged_refraction_ab.png)：水下航标筒身透过波纹折射清晰可见并随深度自然过渡至蓝绿水色；水上航标边缘**零前景渗色**；`RefractionDepth` 清晰呈现折射安全水深 |
| **L3 临时斜坡海底吸收验证** | 临时水下棋盘格斜坡（`finally` 销毁，零场景污染）验证 `0m → 5m` 深度渐变 | [seabed_refraction_proof.png](../../../Captures/F005/seabed_refraction_proof.png)：波纹折射畸变自然、红光先吸收的 Beer-Lambert 蓝绿过渡明显、水面上方物体与边缘零渗色 |
| **L3 深海色板零漂移验证** | `CAM-02-MidSunPath` 对比 OFF vs ON | [refraction_ab_comparison.png](../../../Captures/F005/refraction_ab_comparison.png) 底层与 [after_cam02_game_view.png](../../../Captures/F005/after_cam02_game_view.png) 确认深海主色板与远海地平线零漂移 |

---

## 3. 下一步动作（【闸门 2】待用户确认）

1. 确认 `F005` 里程碑折射效果与 `Main Camera` / `Water_FFTOcean.mat` 装配，并批准本地原子 Commit（`feat(ocean): add _CameraOpaqueTexture shallow refraction & depth anti-bleeding [F005]`，不推远端）。
2. 确认后立即派发下一切片——里程碑 **`F006`（`BL-A04` + `BL-A05`：落地 5 项体积云/天气/ToD 预留接口、根除黑夜白沫自发光与 `OceanSpectrumPreset` ScriptableObject）**。
