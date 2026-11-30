# REVIEW.md｜F001 Stage B 验收与里程碑插审报告

- **Feature ID**：`F001`（`foundation` ｜ **`is_milestone: true`**）
- **审核轮次**：`Round 1 / 2`
- **验收结论**：**`PASS`**（0 Blocker / 0 Major / 2 Minor 观察项，触发 **【闸门 2】** 待用户确认与原子 Commit）
- **主审角色**：Antigravity（Neon 主窗口）+ `research` (`flash`) L1 只读静态初检子代理
- **执行方**：Codex（会话 `01a22bd0-945d-7eb1-b2e1-f5deabb9f4dc`，报告见 [EXECUTION_REPORT.md](./EXECUTION_REPORT.md)）

---

## 1. L1 静态初检与越界审计（`PASS`）

1. **Git 范围与资产隔离**：
   - 仅修改 `Assets/Scripts/FFTOceanSurface.cs`、`Assets/Scripts/InitialSpectrumGenerator.cs`；
   - 新增 4 个 `.asmdef`、`AssemblyInfo.cs`、`OceanLookdevProbe.cs` 与 EditMode/PlayMode 测试脚本，由 Unity 自动生成 12 个成对 `.meta`（`Missing .meta: []`，`Orphan .meta: []`）；
   - 未触碰任何 `.unity` / `.prefab` / `.mat` / `.asset` / `.shader` / `.compute`、`Assets/TutorialInfo/` 或 `agent task/`；未擅自 `git commit`。
2. **`.asmdef` 编译边界**：
   - `Water.Runtime` 无裸 `using UnityEditor`；`Water.Editor` 限定 `Editor` 平台并原位纳入 `UnitySourceGeneratorProjectFix.cs`；
   - 两个测试 `.asmdef` 已按 Neon 批准移除过时的 `optionalUnityReferences`，保留显式 `UnityEngine.TestRunner` / `UnityEditor.TestRunner`、`nunit.framework.dll` 与 `UNITY_INCLUDE_TESTS`（已同步沉淀至 [URP_14_API_CONTRACTS.md](../../design-docs/URP_14_API_CONTRACTS.md)）。
3. **序列化安全**：
   - `FFTOceanSurface`、`InitialSpectrumGenerator`（含 `WindSpectrum`）、`WaterPlaneCreator` 原路径、全局命名空间、类名及全部已序列化字段名与默认值 100% 保留。
   - `SampleScene.unity` 对 `WaterPlaneCreator` 的 Script GUID（`40cc1e4c0a320274395e60544b1f8af1`）零变动。

---

## 2. Neon 里程碑插审（`PASS`）

- **渲染回调架构**：`FFTOceanSurface` 正确在 `OnEnable`/`OnDisable` 成对订阅与退订 `RenderPipelineManager.beginCameraRendering`；过滤 `null` 与 `CameraType.Preview`；`SceneView` 跟随当前渲染相机、`Game` 优先 `viewCamera`；保留 `RefreshSurfaceNow` 供探针与无 SRP 测试调用；稳态回调复用 Mesh 与缓存引用，零每帧堆分配。
- **模拟稳定性与确定性**：`InitialSpectrumGenerator` 采用 `double simulationTime` 防长时精度漂移，三处 `foamStep` 统一钳制 `[0, 4]`，`Kernel.IsValid` 正确识别 `default(Kernel)`（`threadsX == 0`），`SimulateDeterministic` 按固定步长从 `startTime` 精确递推至 `targetTimeSeconds`。
- **Minor 观察项（非阻塞，后续迭代顺手留意）**：
  1. `OceanLookdevProbe.cs` 整文件包裹于 `#if UNITY_EDITOR || DEVELOPMENT_BUILD`，后续须继续遵守“仅作为工具/静态入口调用，不持久化挂载到发布场景/Prefab”，避免 Release 构建出现 Missing Script。
  2. `DispatchInitialSpectrum` / `DispatchSpectrum` / `AssembleOceanMaps` 已有前置 `CacheKernels()` 门控与 `DispatchGrid` 内 `IsValid` 防护，后续若重构 Compute 调度可在方法入口再补一行 `IsValid` 早退。

---

## 3. L2 Unity 实测验收（全绿 `PASS`）

| 验收项 | 执行手段 | 实测结果 |
| :--- | :--- | :--- |
| **Domain Reload 编译屏障** | `refresh_unity(mode="force", scope="all", compile="request", wait_for_ready=true)` + `read_console` | `0 Error / 0 Warning`（仅 1 条正常 Domain Reload WebSocket 重连日志，清后再次运行为 `0` 条） |
| **场景完整性校验** | `manage_scene(action="validate")` on `Assets/Scenes/FFTOcean.unity` | `totalIssues: 0, missingScripts: 0, brokenPrefabs: 0` |
| **EditMode 自动化测试** | `run_tests(mode="EditMode", assembly_names=["Water.Tests.EditMode"])` | **`7 / 7 Passed`**（`0.475s`，含 `UInt16/UInt32` 网格、Scratch 池引用计数、极值风谱钳制、0 步与 4 步预热 GPU 逐字节确定性读回比对） |
| **PlayMode 自动化测试** | `run_tests(mode="PlayMode", assembly_names=["Water.Tests.PlayMode"], init_timeout=120000)` | **`1 / 1 Passed`**（`0.058s`，多帧推进、暂停/恢复、有效包围盒、MPB 绑定与销毁回收全过）；退出后已还原 Unity TestRunner 临时改写的 `ProjectSettings/EditorSettings.asset` 与 `ProjectSettings/ProjectSettings.asset` |
| **确定性视觉探针实拍** | EditMode 调用 `Water.Ocean.OceanLookdevProbe.SeekOceanTo(surface, 2.5d, 60)` + `manage_camera(game_view)` | 返回 `SeekOk=True, BandCount=4, BoundsSize=(2400, 64, 2400)`，四波段 `t=2.500` 对齐；实拍 [probe_t2_5.png](../../../Captures/F001/probe_t2_5.png) 画面完整、无洋红材质、零报错 |

---

## 3.5 用户追加微调与复验（2026-11-30 / 12-01）

- **海面仅跟随 Game `Main Camera`**：调整 `Assets/Scripts/FFTOceanSurface.cs`（`OnBeginCameraRendering` 统一锁定 `viewCamera != null ? viewCamera : Camera.main`，仍跳过 `CameraType.Preview`），便于用户在 Scene View 自由俯视观察径向网格随 `Main Camera` 移动。
- **新增简易测试摄像机控制器**：新增 `Assets/Scripts/Ocean/OceanCameraController.cs`（支持手动 `WASD`/`QE`/`Shift`/右键转向、按 `Tab` 开关 `Circle`/`Straight` 自动巡航、按 `R` 复位），已在 EditMode 挂载到 `Assets/Scenes/FFTOcean.unity` 的 `Main Camera` 并保存场景。
- **二次编译与回归复验**：`refresh_unity` 0 Error/0 Warning，`manage_scene(validate)` 0 Issue，EditMode **`7 / 7 Passed`**（`0.454s`）、PlayMode **`1 / 1 Passed`**（`0.105s`），全部 `.meta` 成对无孤立。

---

## 4. 下一步动作（【闸门 2】待用户确认）

1. 确认 `F001` 里程碑验收通过，并批准执行原子 Commit（将 Phase 3 冻结架构文档 + `F001` 代码/测试/成对 `.meta` 一次性提交，暂不 `git push`）。
2. 确认后随即起草并派发 `F002`（`_DEBUG_MODE` 7 调试视图 + `_RECEIVE_SHADOWS_OFF` + 分组 `FFTOceanShaderGUI`）给 Codex。
