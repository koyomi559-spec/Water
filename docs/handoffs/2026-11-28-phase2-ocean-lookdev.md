# Unity 会话交接 / 阶段交付记录｜2026-11-28 Phase 2 写实海洋定调与 Lookdev 交接

## 1. 本轮实际完成
- **Quick Lookdev 首轮写实校准并原子提交（`master @ 81f5b4c`）**：
  - 修改保存 `Assets/Scenes/FFTOcean.unity`、`Assets/Shader/Water_FFTOcean.mat`、`Assets/Shader/Sky_FFTOcean.mat`、`Assets/Scenes/FFTOcean/GlobalVolumeProfile.asset`，并落盘任务单 [DELTA_TASK.md](../exec-plans/active/DELTA_TASK.md)。
  - 完成 ACES Tonemapping、Bloom 阈值抬高（`1.25` / 强度 `0.32`）、深海体散射与克制翡翠波峰色板、海天颜色同步与 `Directional Light`（`11°, 160°, 0`, `intensity=1.85`）校准，对比截图位于 `Captures/delta-20261128-realistic-ocean/`（`before.png` vs `after-r2.png`）。
- **起草并定稿 Phase 2 视觉与接口规格**：
  - 新增 [VISUAL_SPEC.md](../design-system/VISUAL_SPEC.md)（已由用户确认定稿）：确立写实海洋视觉定位、ToD 4 时段验收矩阵、ACES/Bloom 基线、**5 项未来体积云/天气/ToD 预留接口契约**与视觉反面清单。
  - 更新 [SHADER_SPEC.md](../graphics-lab/SHADER_SPEC.md) 与 [BACKLOG.md](../exec-plans/BACKLOG.md)：收敛 Phase A（写实海洋 + 5 项预留接口）→ Phase B（ToD / 天气 / 体积云）→ Track B（`gpu-perf-lab` 性能压榨）的分阶段路线图。

## 2. 已确认的决定（只附链接，不重复抄写全文）
- 先做好写实海洋，并同步预留体积云/天气/ToD 接口，待海洋效果满意后再做体积云 → 详见 [VISUAL_SPEC.md](../design-system/VISUAL_SPEC.md)
- 首轮 Quick Lookdev 写实方向保留并已原子提交（`81f5b4c`）→ 详见 [DELTA_TASK.md](../exec-plans/active/DELTA_TASK.md)

## 3. 模型窗口交接与 Unity 现场状态
- **模型窗口切换指引（严禁同窗热切换）**：
  - 当前窗口模型：Gemini 4 Hydrogen（High）
  - 下一步建议窗口：待用户确认 [VISUAL_SPEC.md](../design-system/VISUAL_SPEC.md) 草案后，**新开独立 Gemini 4 Neon（`high`/`xhigh`）窗口**进入 Phase 3（架构冻结、`.asmdef`/测试底座、`feature_list.json` 切片与派单 Codex 实施 Phase A）。
- **Unity & `unityMCP` 现场快照**：
  - Unity / URP：`2022.3.62f3c1` / URP `14.0.12` ｜ Active URP Asset：`Assets/Settings/URP-HighFidelity.asset`（`HDR=On`, `MSAA=4x`, `RequireOpaqueTexture=Off` — 浅水折射切片需 Neon 在闸门 2 核验开启）
  - `unityMCP` 实例：`Water@4c3c902307b0684c` ｜ Active Scene：`Assets/Scenes/FFTOcean.unity`（已保存）
  - `agent-union`：已连通可用
- **当前所处确认闸门**：Phase 2 已定稿交棒 → **待新开 Neon 窗口进入 Phase 3 架构冻结与闸门 1（首轮编码任务单启动前确认）**。
- **当前 Git 状态**：`master` 已包含 Quick Lookdev（`81f5b4c`）与 Phase 2 规格定稿提交，工作区干净、无孤立 `.meta`。

## 4. 实测验证结果（严格区分已实测与未验证）
- **已实测通过**：
  - Quick Lookdev 同机位 `game_view` Before/After 实拍（`before.png` vs `after-r2.png`）与场景保存通过。
  - 已通过实拍复现“纯调参极限”：远海因 `detailFade` 压平法线但无 LEAN/Toksvig 粗糙度补偿，地平线太阳正下方仍会出现窄条亮白反光带，必须在 Phase A Shader 切片（`BL-A01`）中从数学层面根除。
- **未验证 / 待 Neon 阶段推进**：
  - `CAM-01-CloseBuoy` 与 `CAM-03-HorizonLOD` 机位坐标与黄金图待 Phase A Shader 升级后冻结；
  - `.asmdef` 与 EditMode / PlayMode 自动化测试尚未创建。

## 5. 待确认问题（需要用户拍板）
- [x] **审阅 [VISUAL_SPEC.md](../design-system/VISUAL_SPEC.md)**：用户已确认写实海洋方向、4 时段矩阵预期与 5 项体积云/ToD 预留接口定稿。
- [x] **提交规格文档并交棒 Neon**：已完成原子提交，请新开 **Neon（`high`/`xhigh`）** 窗口接手 Phase 3。

## 6. 下一步接续入口（给新开 Neon 窗口）
- **Antigravity（Neon）先读**：`AGENTS.md`、本交接文件、[VISUAL_SPEC.md](../design-system/VISUAL_SPEC.md)、[SHADER_SPEC.md](../graphics-lab/SHADER_SPEC.md)、[BACKLOG.md](../exec-plans/BACKLOG.md)、`mcpforunity://editor/state`。
- **建议第一步动作**：建立 `.asmdef` 与基础测试边界，核验 URP `OpaqueTexture` / `FFTOceanAtmosphere.hlsl` 契约，将 Track A `BL-A00 ~ BL-A04` 拆分为带里程碑标注的 `docs/exec-plans/active/feature_list.json`，经闸门 1 确认后通过 `agent-union` 派单 Codex 施工。
