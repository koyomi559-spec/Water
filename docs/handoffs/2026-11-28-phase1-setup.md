# Unity 会话交接 / 阶段交付记录｜2026-11-28 Phase 1 工作流接入基线

## 1. 本轮实际完成（接入准备与现状审计）
- 完成 `Water` 工程全量静态现状与历史记录核查：
  - 核对根目录 `agent task/` 内全部接入前历史记录（EP01–EP09 教学与复刻过程、Round 1/2 重构评估、2026-11-25/26 Tier 2 基线与被拒 IFFT 实验、2026-11-27 深度优化分析）。
  - 运行静态编译与 Shader 审计：
    - `dotnet build Assembly-CSharp.csproj --no-restore`：0 错误（2 条 `System.Net.Http` / `System.IO.Compression` 引用版本警告）。
    - `shader_static_audit.py Assets/Shader`：已移除 [SunOfSines.shader](../../Assets/Shader/SunOfSines.shader) 历史 UTF-8 BOM，全目录 7 个 Shader/HLSL/Compute 文件均 0 Error / 0 Warning；`InitialSpectrum.compute` 通过 `fxc cs_5_0` 六个 Kernel 离线编译探测（IFFT `tgsm=32768B`）。
- 新增工作流黑板文档（不覆盖现有文件）：
  - [SHADER_SPEC.md](../graphics-lab/SHADER_SPEC.md)：梳理 `FFTOcean` 4 层架构、预算护栏、隔离开关与 URP Pass 现状。
  - [BACKLOG.md](../exec-plans/BACKLOG.md)：将 `agent task/` 中接入前的未实施建议与本次审计缺口拆分为 Track A（`ta-shader-dev`）与 Track B（`gpu-perf-lab`）正式待办。

## 2. 历史目录与新工作流映射关系（`agent task/` 只读边界）

| 历史文件（`agent task/`，只读保留） | 对应接入后的正式黑板去向 | 说明 |
| :--- | :--- | :--- |
| `README.md`、`PROJECT_STATE.md`、`lessons/EP01..EP09.md`、`sources/` | 只读历史学习与复刻档案 | 不搬迁、不重写；记录从零到 EP09 成品的完整教学与单层验证证据 |
| `FFT海洋渲染项目分析报告.md`、`FFT海洋渲染代码评估与改进计划.md` | [SHADER_SPEC.md](../graphics-lab/SHADER_SPEC.md) | Round 1/2 重构已落地当前代码；架构边界与设计契约已收敛进 `SHADER_SPEC.md` |
| `FFTOcean 性能诊断记录.md`、`FFTOcean 性能优化计划.md`、`FFTOcean 1080p 基线与 GPU 分段测量.md` | [PERF_BASELINE.md](../graphics-lab/PERF_BASELINE.md) | 2026-11-25 同口径基线与保持门槛已承接至 `PERF_BASELINE.md` |
| `FFTOcean IFFT 256 点实验记录.md`、`FFTOcean IFFT 蝶形融合实验记录.md` | [BACKLOG.md](../exec-plans/BACKLOG.md)（已淘汰微观实验说明） | 两项单波段微观实验已证明未达 `0.05 ms` 门槛，避免后续重复踩坑 |
| `FFTOcean 深度优化分析与建议.md` | [BACKLOG.md](../exec-plans/BACKLOG.md) | P0/P1/P2 建议已拆入 Track A（视觉/架构）与 Track B（单变量性能实验） |

## 3. 模型窗口交接与 Unity 现场状态
- **模型窗口信息**：
  - 当前窗口模型：Gemini 4 Hydrogen（High）— 已完成 Phase 1 接入基线收口、静态审计与基线提交，可继续在当前 Hydrogen 窗口完成 Phase 2 黄金视觉基准冻结。
  - 下一步建议窗口：完成 3 机位黄金视觉基准冻结（`VISUAL_PRIORITY.md`）后，**新开独立 Gemini 4 Neon（`high`/`xhigh`）窗口**主持架构冻结、`.asmdef`/测试底座与阶段 4 调度验收（严禁同窗热切换）。
- **Unity & 工程现场快照**：
  - Unity / URP：`2022.3.62f3c1` / URP `14.0.12` ｜ Active URP Asset：`Assets/Settings/URP-HighFidelity.asset`（`HDR=On`, `MSAA=4x`, `ShadowDistance=150`）
  - Renderer Feature：`Assets/Settings/URP-HighFidelity-Renderer.asset` 启用全屏 `SSAO`（`Downsample=0, Source=DepthNormals`）
  - `FFTOcean.unity` 主相机：`pos=(0, 5.4, -16)`、`rot=(10, 0, 0)`、`FOV=60`、`RequiresDepthTexture=On`、`Antialiasing=FXAA`
  - Serialization / Color Space：`EditorSettings.asset` 已开启 `Force Text (2)` + `Visible Meta Files`；`ProjectSettings.asset` 为 `Linear (1)`
  - `unityMCP` 状态：**已连通并实测**（实例 `Water@4c3c902307b0684c`，已激活工具组：`core`, `docs`, `profiling`, `testing`, `vfx`, `scripting_ext`；`FFTOcean.unity` `manage_scene(validate)` 0 缺失/0 报错；`refresh_unity` 后 `read_console` 0 Error，仅 1 条 `MCP-FOR-UNITY` 重连瞬态 Warning）
  - `agent-union` 状态：**已连通**（`list_sessions` 正常返回活跃会话，支持直接派单协作）
- **当前所处确认闸门**：**Phase 1 已收口**（待用户确认是否立即冻结 3 机位 Golden Visual Baseline，并决定后续优先走 Track A 还是 Track B）。
- **当前 Git 状态**：
  - 分支：`master`（已完成接入工作流基线原子 Commit，工作区干净、无孤立 `.meta`）。
  - 本次基线包含：`AGENTS.md`、`.gitignore`（补充 `MemoryCaptures/`、`*.unityproj`、`/.codex/`）、`docs/` 黑板文档、`SunOfSines.shader` 去 UTF-8 BOM、以及 `InitialSpectrumGenerator.cs` / `FFTOcean.shader` / `FFTOceanPreview.shader` / `Water_FFTOcean.mat` / `Packages/manifest.json` 的已有基线收口。

## 4. 实测验证结果（严格区分已实测与未验证）
- **已实测通过**：
  - `dotnet build Assembly-CSharp.csproj --no-restore`：编译通过（0 Error）。
  - `shader_static_audit.py Assets/Shader/InitialSpectrum.compute --compile-probe fxc --profile cs_5_0`：PASS（6 个 Kernel 全部编译成功）。
  - `ProjectSettings` 序列化策略与 URP 配置核验完成。
  - `unityMCP` 在线实测：`manage_graphics(pipeline_get_info/pipeline_get_settings/feature_list)`、`manage_scene(validate)`（0 问题）与 `refresh_unity` 编译屏障后 `read_console`（0 Error，1 条 `MCP-FOR-UNITY` WebSocket 重连瞬态 Warning）均通过。
  - `shader_static_audit.py Assets/Shader`：全绿 PASS（0 Error / 0 Warning）。
- **未验证 / 阻塞项**：
  - `game_view` 黄金基准图尚未抓帧冻结（`VISUAL_PRIORITY.md` 仍为 `PENDING_CAPTURE`）。
  - 工程尚无 `.asmdef` 与 EditMode / PlayMode 自动化测试脚本。

## 5. 待确认问题（需要用户拍板）
- [x] **确认 1（`AGENTS.md` 与 `.gitignore` 补全）**：已执行并落盘。
- [x] **确认 2（基线清理与原子 Commit）**：已去除 `SunOfSines.shader` UTF-8 BOM，全目录静态审计 PASS，已完成工作流接入基线提交；后续切片沿用「每次 Commit 前展示摘要确认（默认）」。
- [ ] **确认 3（下一阶段主攻方向）**：是否立即在当前 Hydrogen 窗口经 `unityMCP` 锁定 3 个固定机位并冻结 Golden Visual Baseline（[VISUAL_PRIORITY.md](../graphics-lab/VISUAL_PRIORITY.md)），之后转交 **Neon** 窗口推进 **Track A（`ta-shader-dev`）** 或 **Track B（`gpu-perf-lab`）**？
