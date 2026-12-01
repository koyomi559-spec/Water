# REVIEW.md｜F007 Lookdev 矩阵终审与 Golden Visual Baseline 冻结报告

- **Feature ID**：`F007`（`pass2-polish` ｜ `requires_playtest_gate: true` ｜ `BL-002`）
- **审核轮次**：`Round 1 / 2`
- **验收结论**：**`PASS`**（用户已在【闸门 3】确认保存当前版本，并将在新会话探讨进一步视觉效果提升）
- **执行环境**：`Water@4c3c902307b0684c`（Unity `2022.3.62f3c1` / URP `14.0.12` / D3D11 / Linear）

---

## 1. L1 静态核查（`PASS`）

| 核查项 | 执行命令 / 工具 | 实测结果 |
| :--- | :--- | :--- |
| **Shader 全目录严格审计** | `shader_static_audit.py Assets/Shader --max-variants 2048 --strict` | **7/7 文件 0 Error / 0 Warning**，全目录无 UTF-8 BOM |
| **Compute `fxc` 离线编译** | `shader_static_audit.py Assets/Shader/InitialSpectrum.compute --compile-probe fxc --profile cs_5_0 --strict` | **6/6 Kernel 全部 `OK`**（`CS_HorizontalIFFT` / `CS_VerticalIFFT` `tgsm=32768B`） |
| **全工程场景完整性校验** | `manage_scene(validate)` on `FFTOcean.unity` & `SampleScene.unity` | `FFTOcean`: `totalIssues: 0, missingScripts: 0`；`SampleScene`: `totalIssues: 0, missingScripts: 0` |

---

## 2. L2 自动化测试、确定性抓帧与编辑器基线指标（`PASS`）

| 核查项 | 执行手段 | 实测结果 |
| :--- | :--- | :--- |
| **EditMode 全量回归** | `run_tests(mode="EditMode", assembly_names=["Water.Tests.EditMode"])` | **`45 / 45 Passed`**（`1.191s`，0 Failed / 0 Skipped） |
| **PlayMode 全量回归** | `run_tests(mode="PlayMode", assembly_names=["Water.Tests.PlayMode"], init_timeout=120000)` | **`1 / 1 Passed`**（`0.041s`，0 Failed / 0 Skipped）；已还原 `ProjectSettings/*.asset` |
| **7 项 `_DEBUG_MODE` 视图** | 临时克隆材质在 `CAM-02` / `CAM-01` (`t = 4.0s`) 抓 `game_view`（未污染 `Water_FFTOcean.mat`） | `debug_1_WorldNormal.png` ~ `debug_7_BandLOD.png` 均已逐张查验，无 NaN、无翻转、无通道异常 |
| **4 时段 Lookdev 矩阵** | `CAM-02-MidSunPath` (`t = 4.0s`) 抓 `game_view`（已还原场景光照与全局参数） | `tod_1_high_sun.png`、`tod_2_golden_hour.png`、`tod_3_blue_hour.png`、`tod_4a_overcast.png`、`tod_4b_night_moonlight.png` |
| **3 机位 Golden Baseline** | `OceanLookdevProbe.SeekOceanTo(4.0, 60)` + `superSize=3` (`2331×1311`) | 已冻结至 `docs/graphics-lab/baselines/`，并更新 [VISUAL_PRIORITY.md](../../graphics-lab/VISUAL_PRIORITY.md) 与 [VISUAL_SPEC.md](../../design-system/VISUAL_SPEC.md) |
| **Profiler FrameTiming (EditMode)** | `manage_profiler(get_frame_timing)` | `cpu_frame_time_ms: 3.0822 ms`（完整 1080p Standalone GPU 基准待 Track B 独立重建采集） |

---

## 3. L3 多模态审校：`VISUAL_SPEC.md` 反面清单逐条核查（`PASS`）

- [x] **无洋红错误材质 / Shader 警告 / UTF-8 BOM**：7/7 Shader/Compute 0 Error/0 Warning，材质全绿。
- [x] **无近景荧光青或塑料果冻感**：`cam02-mid-sunpath.png` / `cam03-horizon-lod.png` 波峰次表面散射呈自然深翡翠青，波谷厚重沉稳。
- [x] **无远海亮白反光带**：`cam03-horizon-lod.png` 经 LEAN/Toksvig 坡度方差粗糙度彻底消除远海镜面亮白条带，高光光路向地平线平滑收敛。
- [x] **白沫具网纹颗粒度且航标无硬切平面**：`cam01-close-buoy.png` 显示有机泡沫网纹、贴水接触泡沫与浅水折射，水上轮廓零前景渗色。
- [x] **夜间/阴天白沫不自发光**：`tod_4a_overcast.png` 与 `tod_4b_night_moonlight.png` 中白沫随直射光与环境光同步压暗，无荧光白边。
- [x] **Bloom 阈值克制**：ACES + `Threshold=1.25` 保持高光锐利且海面无全屏泛白。

---

## 4. 【闸门 3】待用户实机试玩拍板（Phase A 终审）

请您在 Unity Editor 中点击 **Play** 试玩体验 ~30 秒（可使用 `Main Camera` 上的 `OceanCameraController`：`右键 + WASD / QE / Shift` 自由飞掠、`Tab` 切换自动巡航、`R` 复位机位），确认以下两项后回复即可执行最终原子 Commit 并归档 Phase A：
1. 实机运行帧率、海浪动态节奏与近/中/远景画面是否符合预期；
2. 确认冻结 `docs/graphics-lab/baselines/` 3 张黄金基准图并提交 `F007`（本地 Commit，不 push）。
