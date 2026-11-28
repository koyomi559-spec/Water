# Water 图形学与性能实验室黑板（`docs/graphics-lab/`）

本目录是 `Water` 工程接入 `ta-shader-dev` 与 `gpu-perf-lab` 后的**正式图形学与 GPU 性能实验黑板**。

## 1. 核心台账

| 文档 | 职责 | 所属阶段 |
| :--- | :--- | :--- |
| [VISUAL_SPEC.md](../design-system/VISUAL_SPEC.md) | 写实海洋视觉硬约束、ToD 4 时段矩阵与 5 项体积云/天气预留接口契约 | Phase 2 视觉与接口定调 |
| [SHADER_SPEC.md](./SHADER_SPEC.md) | `FFTOcean` 4 层架构实盘映射、预算护栏、隔离开关与 URP 辅助 Pass 决策 | `ta-shader-dev` 架构规格 |
| [VISUAL_PRIORITY.md](./VISUAL_PRIORITY.md) | `FFTOcean` P0/P1/P2 视觉优先级清单、特性隔离开关与 Golden Visual Baseline 机位/时刻规格 | `ta-shader-dev` → `gpu-perf-lab` 交接契约 |
| [PERF_BASELINE.md](./PERF_BASELINE.md) | `FFTOcean` 1080p Tier 2 独立 Build 性能基线、四波段 GPU 分段热点与保留门槛 | `gpu-perf-lab` 基线台账 |
| [BACKLOG.md](../exec-plans/BACKLOG.md) | 从 `agent task/` 承接的 Phase A（写实海洋+预留接口）/ Phase B（体积云/ToD）/ Track B（性能实验）待办防火墙 | `unity-game-workflow` 范围防火墙 |
| [2026-11-28-phase2-ocean-lookdev.md](../handoffs/2026-11-28-phase2-ocean-lookdev.md) | Phase 2 写实定调、Quick Lookdev（`81f5b4c`）与 Neon 交接单 | 最新阶段交接 |
| [2026-11-28-phase1-setup.md](../handoffs/2026-11-28-phase1-setup.md) | Phase 1 接入基线、`agent task/` 映射与初始环境验收记录 | Phase 1 交接 |
| [shader-perf-workflow-brief.md](../handoffs/shader-perf-workflow-brief.md) | 本工作流 7 项架构决策与工具链实况交接记录 | 架构背景 |

## 2. 按需子目录约定（暂不预建空目录）

- `docs/graphics-lab/baselines/`：存放正式冻结、纳入版本追踪的少量 **Golden Visual Baseline** 截图（如 `cam01-close-buoy.png`）与 `baseline-manifest.json`。
- `docs/graphics-lab/experiments/`：存放单变量优化实验卡，统一按 `EXP-001-<slug>.md` 命名（模板见全局 `gpu-perf-lab/resources/PERF_EXPERIMENT.template.md`）。
- `/Captures/`（仓库根目录，已入 `.gitignore`）：存放所有临时抓帧、差异热力图 `diff_heatmap.png` 与三联审图 `contact_sheet.png`，**绝不放入 `Assets/`**。

## 3. 实验索引

| 实验 ID | 目标热点 | 状态 | 净收益（Median） | L3 视觉门禁 | 记录 |
| :--- | :--- | :---: | :---: | :---: | :--- |
| *（待建）* | 示例：`EXP-001` 海洋专用 URP Renderer 去冗余 SSAO/MSAA | `PLANNED` | - | - | - |

## 4. 与 `agent task/` 历史目录的边界

仓库根目录的 `agent task/` 完整保留作为接入前历史学习课程与第一轮诊断/探索归档（只读，不搬迁、不重写）。后续新建的正式 Shader 规格、Lookdev 记录与单变量性能实验统一落盘本目录。
