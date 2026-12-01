# AGENTS.md

> `Water` 工程图形学、TA Shader 研发与 GPU 性能优化双 Agent + 多模型共用入口地图。详细规格、实验卡与历史诊断按下方索引按需查阅，勿将大段细节堆砌在此处。

## 1. 项目目标与 Unity / URP 实盘基线

- **项目定位**：Unity URP 水体渲染学习、TA Shader 研发与 GPU 性能优化实验工程（核心场景：`Assets/Scenes/FFTOcean.unity`，正弦/Gerstner 示例：`Assets/Scenes/SampleScene.unity`）。
- **Unity & URP 基线**：
  - Unity：`2022.3.62f3c1` ｜ URP：`14.0.12` ｜ 目标 API：`Windows / D3D11` ｜ Color Space：`Linear`
  - Active URP Asset：`Assets/Settings/URP-HighFidelity.asset`（`HDR: On`、`MSAA: 4x`、`ShadowDistance: 150`、`ShadowCascades: 4`）
  - Active Renderer：`Assets/Settings/URP-HighFidelity-Renderer.asset`（启用全屏 `SSAO`：`Downsample=0, Source=DepthNormals`）
  - `FFTOcean.unity` 主相机：`RequiresDepthTexture: On`、`Antialiasing: FXAA`（URP Asset 全局 `RequireOpaqueTexture: Off`）
  - 核心已安装包：`com.coplaydev.unity-mcp`、`com.unity.render-pipelines.universal`、`com.unity.test-framework`
  - `unityMCP` 实例：`Water@4c3c902307b0684c`（已验证工具组：`core`, `docs`, `profiling`, `testing`, `vfx`, `scripting_ext`）
- **核心代码地图**：
  - C# 计算与网格：`Assets/Scripts/FFTOceanSurface.cs`、`InitialSpectrumGenerator.cs`、`SpectrumScratchSet.cs`、`WaterPlaneCreator.cs`、`Assets/Scripts/Ocean/OceanSpectrumPreset.cs`、`OceanLookdevProbe.cs`、`OceanCameraController.cs`
  - Shader / Compute：`Assets/Shader/FFTOcean.shader`、`FFTOceanAtmosphere.hlsl`、`InitialSpectrum.compute`、`FFTOceanSky.shader`、`FFTOceanPreview.shader`、`Gerstner.shader`、`SunOfSines.shader`
- **视觉黄金基准与当前阶段**：模式 A（`FFTOcean.unity` 固定机位 + `docs/graphics-lab/baselines/`，已 **`FROZEN`** 3 机位 `2331×1311` 基准）｜当前处于：**Phase A（`F001 ~ F007`）已完成并保存基线 → 随时可新开窗口探讨视觉精进、进入 Phase B（ToD/体积云/天气）或 Track B（`gpu-perf-lab`）**。
- **协作与提交策略**：`agent-union` MCP 优先（异常降级仓库黑板文件 + 短指令）；原子 Commit 策略：**每次提交前展示摘要确认（默认）**（`git push` 始终须显式确认）。

## 2. 技能叠加、多模型与双 Agent 资产隔离红线

- **按任务激活全局技能**（`C:\Users\33749\.gemini\config\skills\`）：
  - 视觉/数学/Shader 效果研发与 Lookdev → **`ta-shader-dev`**
  - GPU 热点归因、单变量 A/B 性能优化与 L3 图像 Diff 回归 → **`gpu-perf-lab`**
  - 跨文件双 Agent 协同、EditMode 装配与资产安全红线 → **`unity-game-workflow`**
- **多模型分工与防热切铁律**：
  - **Antigravity · 创意、Lookdev 与快检层（Gemini 4 Hydrogen / `flash` 只读子代理）**：Phase 1/2 视觉基准与 Lookdev、L1 静态初检与 L3 审美走查；不冻结系统架构或签收全局终审。
  - **Antigravity · 架构、Unity 装配与终审层（Gemini 4 Neon `high`/`xhigh`）**：Phase 3~5 架构冻结、`unity_reflect` 核验、派发任务单、**在 EditMode 经 `unityMCP` 过编译屏障与装配场景/Prefab/材质/Volume**、L2/Tier 2 实测裁决与终审。**严禁同窗热切换 Hydrogen ↔ Neon**，切换必须落盘交接并新开目标模型窗口。
  - **Codex（纯代码与 Shader 执行层）**：仅写 `Assets/Scripts/`、`Assets/Shader/` 与测试 C#，写回 `EXECUTION_REPORT.md`。**严禁手改 `.unity`/`.prefab`/`.mat`/`.asset` 原生 YAML；严禁手建/删改/伪造 `.meta`；严禁执行 `git commit`；严禁无 `[FormerlySerializedAs]` 裸改名已序列化字段/类名。**
- **弹性协同模式**：跨文件重构、Compute+C# 管线或正式性能优化切片走单写者令牌（Stage A Codex 写码 → Stage B Antigravity 编译装配验收）；单文件 Shader 公式原型或材质/光照微调允许 Quick Lookdev 端到端迭代（触碰 `>3` 文件或管线变动即升回正式模式）。

## 3. `unityMCP` 与工程长期硬规则

1. **EditMode 专属装配与 Pre-flight**：永久资产与场景改动仅在 EditMode 完成并显式 `manage_scene(save)`；切场景/进 PlayMode 前必检查 Prefab Stage、Dirty Scene 与 Active Scene；退出 PlayMode 后核查 `git diff` 防资产污染。
2. **编译屏障与测试防卡死**：改码后必过 `refresh_unity(mode="force", scope="all", compile="request")` + `mcpforunity://editor/state` 就绪轮询 + `read_console` 零 Error 门禁；`PlayMode` 测试必设 `init_timeout=120000`。
3. **非 `Assets/` 截图与无 UTF-8 BOM**：临时对比图、热力图与三联审图一律写 `/Captures/<slug>/`（已入 `.gitignore`，**绝不落入 `Assets/`**）；L2/L3 以 `capture_source="game_view"` 为主判据；`.shader`/`.hlsl`/`.compute` 必须为无 BOM UTF-8（防 FXC `X3000`）。
4. **Payload 分页纪律**：`get_hierarchy` 用 `page_size=50` + `cursor`；`get_components` 先 `include_properties=false`；`manage_asset(search)` 必设 `generate_preview=false`；`read_console` 的 `count` 传字符串；多对象优先 `batch_execute`（`≤25` 条/批）。
5. **开发与优化解耦、4 闸门与范围防火墙**：性能实验期间严禁顺手改视觉公式；亚毫秒级保留裁决必须走 Tier 2 独立 Development Build 交替配对 A/B（`≥3` 组 × `≥240` 有效帧）+ L3 视觉回归。常规非里程碑 `pass1-logic` 自动推进，仅在「首单启动前 / 里程碑 Neon 插审后 / `pass2-polish` 终审 / 连续 2 轮返工熔断」停顿确认；新灵感一律入 `docs/exec-plans/BACKLOG.md`。
6. **反孤立 `.meta` 与只读归档边界**：每次原子 Commit 前核查 `Assets/**` 增删与 `.meta` 成对；根目录 `agent task/`（已入 `.gitignore`）作为接入前历史学习与首轮诊断归档，**只读保留，严禁删除、移动或重写**。

## 4. 正式黑板与关键资料索引

- 最新会话交接：`docs/handoffs/2026-12-01-phase-a-complete-handoff.md`
- 架构与 URP API 契约：`ARCHITECTURE.md`、`docs/design-docs/URP_14_API_CONTRACTS.md`
- 切片清单与当前验收：`docs/exec-plans/active/feature_list.json`、`docs/exec-plans/active/REVIEW.md`
- 3D 海洋视觉规范：`docs/design-system/VISUAL_SPEC.md`
- Shader 规格卡：`docs/graphics-lab/SHADER_SPEC.md`
- 视觉优先级与 Golden Baseline：`docs/graphics-lab/VISUAL_PRIORITY.md`
- Tier 2 GPU 性能基线台账：`docs/graphics-lab/PERF_BASELINE.md`
- 工作流待办防火墙：`docs/exec-plans/BACKLOG.md`
- 图形实验室总览：`docs/graphics-lab/README.md`
- 历史接入与架构背景：`docs/handoffs/2026-11-28-phase1-setup.md`、`docs/handoffs/shader-perf-workflow-brief.md`
- 历史参考（只读）：`agent task/FFTOcean 性能优化计划.md`、`agent task/FFTOcean 1080p 基线与 GPU 分段测量.md`、`agent task/FFTOcean 深度优化分析与建议.md`

## 5. 按角色接手必读与目录约定

- **Antigravity 接手**：本文件 + `docs/handoffs/2026-12-01-phase-a-complete-handoff.md` + `ARCHITECTURE.md` + `docs/design-docs/URP_14_API_CONTRACTS.md` + `docs/exec-plans/active/feature_list.json` + `git status/diff` + `mcpforunity://editor/state`。
- **Codex 执行**：本文件 + `docs/exec-plans/active/CURRENT_TASK.md`（或 `DELTA_TASK.md`）+ 任务单引用的规格文件（返工必读 `REVIEW.md`）。
- **目录约定（按需建，不预建空目录）**：`/Captures/`（临时抓帧/Diff）；`docs/graphics-lab/`（`README.md`、`SHADER_SPEC.md`、`VISUAL_PRIORITY.md`、`PERF_BASELINE.md`、按需建 `baselines/` 与 `experiments/`）；`docs/exec-plans/`（`BACKLOG.md`、按需建 `active/` 与 `completed/`）；`docs/handoffs/`；`agent task/`（只读归档）。
