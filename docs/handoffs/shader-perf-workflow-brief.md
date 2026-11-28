# 图形学、TA Shader 开发与 GPU 性能优化 AI 工作流设计要点（Handoff Brief）

> **用途**：供 **Neon** 新对话窗口基于以下已对齐的需求与环境实况，独立规划并搭建跨项目可复用的 AI 工作流框架。  
> **日期**：2026-11-28 ｜ **前置讨论来源**：需求访谈（`/grill-me` 7 项决策对齐）与本地环境实测。

---

## 一、 核心设计理念与工程原则（已达成共识）

### 1. 为什么“TA Shader 开发”与“GPU 性能优化”必须分离
- **TA Shader / 美术效果开发（Make it work & look right）**：核心是物理/数学正确性、视觉表现力、Debug View 验证、参数艺术化封装、多光照 Lookdev 矩阵与管线 pass 完整性。此时过早强加极端微优化（如强行揉碎通道、硬写死参数）会破坏可读性并掩盖数学 Bug。
- **GPU 性能优化（Make it fast without breaking it）**：核心是“先测量、再改写”，每次只做**单变量实验**，严禁在优化实验时顺手改视觉公式或新增特效；核心判据是 **Profiling 热点证据 + 成对 A/B 计时收益 + 无损视觉回归**。

### 2. 分离 ≠ 割裂：开发期必须守住的 3 条轻量化底线
为避免“效果做完后才发现算法选型差一个数量级、只能推翻重做”，TA 开发流需前置保留 3 条宏观约束（不做繁琐微优化）：
1. **数量级预算护栏**：选型期限制明显致命的反模式（如片元内无界几十步循环、每帧全量 GPU→CPU 同步回读），预估纹理采样与 Pass 量级。
2. **生产与消费接口解耦 + 特性独立开关**：类似 `FFTOcean` 将频谱/IFFT 计算与表面着色通过纹理分离，且保留类似 `Band Weights`、阴影/高光/泡沫独立开关，确保后期能做分段归因、Channel Packing 或 `Texture2DArray` 合并而不改变公式语义。
3. **视觉优先级清单（P0 / P1 / P2）与黄金基准交接**：
   - **P0（核心视觉灵魂）**：优化期严禁破坏（如近景主波轮廓、太阳高光、基础菲涅尔与泡沫可读性）。
   - **P1（重要氛围层）**：优先通过等效优化保住（如散射、阴影接收、远雾衔接）。
   - **P2（可退化细节）**：算力吃紧时优先做远景 LOD 衰减或低画质关闭。
   - 开发收尾必须冻结固定机位/时刻的 **Golden Visual Baseline**，无缝移交性能优化流。

### 3. 游戏内水体与 Shader 推荐的 4 层工程架构（供框架模板与审计标准参考）
1. **管线接入层**：URP `ScriptableRendererFeature` / `ScriptableRenderPass`（`RTHandle` 资源管理、深度/Opaque 纹理注入、正确渲染队列）。
2. **计算与数据生产层**：Compute / 预积分产出标准化 GPU 数据（支持通道打包、`Texture2DArray`、按波段/远近分帧更新）。
3. **几何与空间 LOD 层**：随相机网格 / 距离衰减 VTF 采样与远景降级。
4. **模块化 HLSL 库层**：通用算法拆 `.hlsl` Include，`.shader` 负责装配；严控 `UnityPerMaterial` CBUFFER（SRP Batcher 兼容）与 `shader_feature_local` 变体数；Shader Graph 场景下以 Custom Function Node 封装 `.hlsl` 保持兼容。

---

## 二、 `/grill-me` 已确认的 7 项架构决策

| 决策分支 | 已确认方案 | 对 Neon 规划的具体要求 |
| :--- | :--- | :--- |
| **1. 宿主层级与复用边界** | **全局可复用 Skill 叠加层 + 项目级 `AGENTS.md`** | Skill 建在 `~/.gemini/config/skills/`，复用本机既有 `unity-game-workflow` 底座，不重复造轮子；同时在当前 `Water` 工程接入 `AGENTS.md` 与规范目录。 |
| **2. Skill 拆分结构** | **拆为 2 个正交的轻量 Skill** | ① `ta-shader-dev`（TA Shader 与 Lookdev 开发）<br>② `gpu-perf-lab`（通用 GPU 性能 A/B 优化，可复用到特效/后处理/管线）<br>要求：遵循 Antigravity Skill 渐进式披露（`SKILL.md` 保持精简路由，细节放 `references/`，重复验证放 `scripts/`）。 |
| **3. Agent 协作模式** | **弹性双 Agent 协同** | 跨文件重构、Compute/C# 管线或正式优化切片遵循 `unity-game-workflow` 的 **Codex 写代码（禁改 `.unity`/`.prefab`/`.mat`/`.asset`/`.meta` 与 `git commit`）→ Antigravity 过编译屏障与 `unityMCP` EditMode 装配/实测**；轻量原型与 Quick Lookdev 允许 Antigravity 直接端到端迭代并过编译与 `game_view` 对比。 |
| **4. `ta-shader-dev` 技术栈** | **手写 URP HLSL / ShaderLab / Compute 为一等公民，兼顾 Shader Graph Custom Function** | 重点覆盖 `UnityPerMaterial` CBUFFER / SRP Batcher、辅助 Pass（`ShadowCaster`/`DepthOnly`/`DepthNormals`）、`_DEBUG_MODE` 调试视图（或 `Rendering Debugger` `DebugUI`）、美术化参数封装与 `ShaderGUI`、多光照 Lookdev 矩阵。 |
| **5. `gpu-perf-lab` 测量口径** | **两级分层测量（Two-Tier Measurement）** | **Tier 1（Editor 快筛）**：`unityMCP` Profiler / Rendering Debugger / Frame Debugger 筛明显热点、DrawCall 与合批问题；<br>**Tier 2（Build 裁决）**：亚毫秒级优化与正式保留结论必须走 **独立 Development Build + GPU 分段时间戳 + 交替配对 A/B（≥240 有效帧，中位数 & P95，对比 SwapChain 等待）**；疑难热点再上 RenderDoc（建议支持 `#pragma enable_d3d11_debug_symbols`）。 |
| **6. L3 视觉回归门禁** | **固定机位/固定时刻抓帧 + Python 图像 Diff + AI/人工审图** | 临时截图与热力图统一落盘 `Captures/`（已入 `.gitignore`，**绝不入 `Assets/`**）；脚本输出 MAE/RMSE/PSNR/SSIM 与差异热力图；动态画面支持固定探针时刻 `t` 对照。 |
| **7. 落地范围与历史目录边界** | **全局 Skill + 当前 `Water` 工程同步落地** | 全局生成两套 Skill 及模板/脚本；`Water` 工程根目录生成 `AGENTS.md`、`.gitignore` 补充 `Captures/`、新建正式图形学黑板目录（如 `docs/graphics-lab/`）；**保留 `agent task/` 作为历史学习与首轮诊断归档**，不破坏或重写其中内容。 |

---

## 三、 本机与当前项目已验证的事实（Neon 无需重复探测）

1. **当前项目基线**（`D:\1\study\LearingGameDevelopment\shader\Shader\Water`）：
   - 引擎与管线：`Unity 2022.3.62f3c1` ｜ `URP 14.0.12` ｜ 目标 API：`Windows / D3D11`
   - 核心场景：`Assets/Scenes/FFTOcean.unity`（4 尺度 JONSWAP / 2D IFFT / Jacobian 泡沫 / 跟随相机径向网格）与 `Assets/Scenes/SampleScene.unity`
   - 现有主要代码：`Assets/Scripts/FFTOceanSurface.cs`、`InitialSpectrumGenerator.cs`、`SpectrumScratchSet.cs`、`WaterPlaneCreator.cs`；`Assets/Shader/FFTOcean.shader`、`FFTOceanAtmosphere.hlsl`、`InitialSpectrum.compute` 等。
   - `agent task/` 中已有高质量历史优化范式可供借鉴（例如 `agent task/FFTOcean 性能优化计划.md` 中确立的：1080p Windows Development Build、关闭 VSync、正常 vs 暂停 FFT 对照、24 次 Compute Dispatch / 16 次 IFFT 核对、分段耗时、交替配对采集与 ≥0.05 ms 且超过轮次波动的保留门槛）。
2. **已安装全局 Skill 与 MCP 工具**：
   - 全局 Skill 根目录 `C:\Users\33749\.gemini\config\skills\` 已包含：`unity-game-workflow`、`dual-agent-workflow`、`ai-dev-workflow`、`archify`、`customize-agent-hud`。
   - 可用 MCP：`unityMCP`、`agent-union`（Codex 会话）。
   - Antigravity Skill 规范参考：`C:\Users\33749\.gemini\antigravity\builtin\skills\agy-customizations\docs\skills.md`。
3. **本机本地脚本运行环境（实测已就绪）**：
   - `Python 3.13.5`
   - `PIL`（Pillow）与 `numpy` 已安装
   - Windows SDK `fxc.exe` 已安装：`C:\Program Files (x86)\Windows Kits\10\bin\10.0.26100.0\x64\fxc.exe`（注：PowerShell 5.1 写 HLSL 临时文件若带 UTF-8 BOM 会触发 FXC `X3000` 报错，脚本或测试时需注意无 BOM 编码）。

---

## 四、 可参考的行业/官方 TA 实践锚点

- **Unity 官方工具链**：Lookdev 沙盒校准（灰球/铬球/色卡 + 多 HDRI 矩阵）、URP `Rendering Debugger`（含 `DebugUI` 自定义面板扩展）、`Graphics Test Framework`（`ImageAssert` 分硬件/API 黄金图对照理念）、RenderDoc 源码级调试。
- **Unity 官方示例结构**：`Boat Attack`（`WaterCommon.hlsl` 公共库抽离 + `PlanarReflections` 回退策略）与 `URP 3D Sample`（多场景分层 Lookdev 沙盒、通道打包与变体裁剪）。

---

## 五、 给新开 Neon 窗口的建议起步流程

新开 **Neon** 窗口后，可直接发送如下指令启动规划与搭建：

> 请先阅读 `D:\1\study\LearingGameDevelopment\shader\Shader\Water\docs\handoffs\shader-perf-workflow-brief.md`、`C:\Users\33749\.gemini\config\skills\unity-game-workflow\SKILL.md` 和 `C:\Users\33749\.gemini\antigravity\builtin\skills\agy-customizations\docs\skills.md`。  
> 基于要点文档中已确认的 7 项决策，先做整体架构设计（包括两个全局 Skill 的结构、与 `unity-game-workflow` 的正交边界、脚本接口与边界条件、以及 `Water` 工程的 `AGENTS.md` 与 `docs/graphics-lab/` 目录方案），向我确认方案后再实际生成文件并完成脚本自测。
