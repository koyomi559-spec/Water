# CURRENT_TASK.md｜Unity 双 Agent 执行任务单（Stage A 派发 Codex · 已签发执行）

> 本任务单由 **Antigravity（Neon 主窗口）** 签发。**Codex** 在 Stage A 独持写令牌，须严格按本契约编写纯代码与自动化测试，完成后写回 `docs/exec-plans/active/EXECUTION_REPORT.md` 并交回写令牌。

## 1. 任务元信息

- **Feature ID**：`F001`
- **任务标题**：建立四层 `.asmdef` 编译边界、EditMode/PlayMode 测试底座、升级 `beginCameraRendering` 与确定性海洋模拟探针
- **分层阶段**：`foundation`
- **里程碑标记（`is_milestone`）**：`true`（完成后触发 Neon 插审与闸门 2）— 理由：确立 4 层 `.asmdef` 编译边界、测试底座、渲染回调框架与确定性视觉探针契约
- **视觉与试玩要求**：`requires_visual_review`: `false` ｜ `requires_playtest_gate`: `false` ｜ `probe_mode`: `editmode_simulate`
- **当前轮次**：`Round 1 / 2`
- **参考真相文件**：
  - `AGENTS.md`
  - `ARCHITECTURE.md`
  - `docs/design-docs/URP_14_API_CONTRACTS.md`
  - `docs/design-system/VISUAL_SPEC.md`
  - `docs/graphics-lab/SHADER_SPEC.md`

## 2. 本单目标（Goal）

1. 在**不搬移现有 `.cs` 文件、不改名既有组件类名/命名空间/序列化字段**的前提下，就地创建 4 层 `.asmdef`（`Water.Runtime`、`Water.Editor`、`Water.Tests.EditMode`、`Water.Tests.PlayMode`）与 `Assets/Scripts/AssemblyInfo.cs`。
2. 升级 `InitialSpectrumGenerator.cs`：使用 `double` 累计模拟时钟、钳制泡沫时间步长 `foamStep`、增加 `Kernel.IsValid` 防护、暴露确定性推进方法 `SimulateDeterministic(...)`。
3. 升级 `FFTOceanSurface.cs`：将网格中心跟随相机逻辑迁移至 `RenderPipelineManager.beginCameraRendering`（兼容 SceneView 与 GameView、跳过 Preview 相机），并保留无渲染管线测试场景下的同步绑定方法。
4. 新增确定性视觉探针 `Assets/Scripts/Ocean/OceanLookdevProbe.cs` 及首批 EditMode / PlayMode 自动化测试，覆盖参数校验、资源池释放、确定性模拟可复现性与场景组件冒烟。

## 3. 范围、资产隔离与严禁触碰清单（Scope & Non-goals）

### 允许改动（Scope — 仅限纯代码、`.asmdef` 与测试）
- 新建：`Assets/Scripts/Water.Runtime.asmdef`
- 新建：`Assets/Scripts/AssemblyInfo.cs`
- 修改：`Assets/Scripts/FFTOceanSurface.cs`
- 修改：`Assets/Scripts/InitialSpectrumGenerator.cs`
- 新建：`Assets/Scripts/Ocean/OceanLookdevProbe.cs`
- 新建：`Assets/Editor/Water.Editor.asmdef`
- 新建：`Assets/Tests/EditMode/Water.Tests.EditMode.asmdef`
- 新建：`Assets/Tests/EditMode/OceanFoundationEditModeTests.cs`
- 新建：`Assets/Tests/PlayMode/Water.Tests.PlayMode.asmdef`
- 新建：`Assets/Tests/PlayMode/OceanFoundationPlayModeTests.cs`
- 写回：`docs/exec-plans/active/EXECUTION_REPORT.md`

### 严禁触碰（Non-goals & Unity 硬红线）
- **严禁手改任何 `.unity` / `.prefab` / `.mat` / `.asset` / `.controller` 原生 YAML 文件**。
- **严禁手建、删改或伪造任何 `.meta` 文件**（新增 `.asmdef` 与 `.cs` 的 `.meta` 一律由 Stage B Antigravity 通过 `refresh_unity` 让 Unity 自动生成）。
- **严禁执行 `git commit` 或 `git push`**。
- **严禁搬移现有 `Assets/Scripts/*.cs` 或 `Assets/Editor/UnitySourceGeneratorProjectFix.cs`，严禁更改 `FFTOceanSurface`、`InitialSpectrumGenerator`、`WaterPlaneCreator` 的类名、全局命名空间或既有 `[SerializeField]` / `public` 字段名**。
- **严禁在本单修改 `Assets/Shader/` 下任何 `.shader` / `.hlsl` / `.compute` 文件**（留待 `F002`~`F006`）。
- **严禁触碰 `Assets/TutorialInfo/` 与根目录只读归档 `agent task/`**。
- **严禁在 `Water.Runtime` 中无 `#if UNITY_EDITOR` 保护地 `using UnityEditor;`**。

## 4. 已核验 Unity API 清单（直接按此签名编码）

| 目标类型 / 成员 | 已核验命名空间与精确签名 | 使用注意 |
| :--- | :--- | :--- |
| `RenderPipelineManager.beginCameraRendering` | `UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering`<br>`static event Action<ScriptableRenderContext, Camera>` | 在 `OnEnable` 订阅、`OnDisable` 退订；回调中若 `camera.cameraType == CameraType.Preview` 立即返回 |
| `Camera.cameraType` | `UnityEngine.CameraType` (`Game`, `SceneView`, `Preview`, `VR`, `Reflection`) | `CameraType.SceneView` 跟随传入的 `camera`；`CameraType.Game` 优先 `viewCamera != null ? viewCamera : camera` |
| `Unity.RenderPipelines.Universal.Runtime` | `.asmdef` 引用名：`Unity.RenderPipelines.Universal.Runtime`、`Unity.RenderPipelines.Core.Runtime` | Unity 2022.3 / URP 14.0.12 已实盘核验存在 |
| Test Framework `.asmdef` | `optionalUnityReferences: ["TestAssemblies"]`、`overrideReferences: true`、`precompiledReferences: ["nunit.framework.dll"]`、`defineConstraints: ["UNITY_INCLUDE_TESTS"]` | 引用 `UnityEngine.TestRunner`、`UnityEditor.TestRunner`（EditMode 设 `includePlatforms: ["Editor"]`，PlayMode 设 `includePlatforms: []`） |

## 5. 具体实现约束

### 5.1 四层 `.asmdef` 配置要求
- `Assets/Scripts/Water.Runtime.asmdef`：`"name": "Water.Runtime"`，`"references": ["Unity.RenderPipelines.Core.Runtime", "Unity.RenderPipelines.Universal.Runtime"]`，`"autoReferenced": true`。
- `Assets/Scripts/AssemblyInfo.cs`：声明 `[assembly: InternalsVisibleTo("Water.Editor")]`、`[assembly: InternalsVisibleTo("Water.Tests.EditMode")]`、`[assembly: InternalsVisibleTo("Water.Tests.PlayMode")]`。
- `Assets/Editor/Water.Editor.asmdef`：`"name": "Water.Editor"`，`"includePlatforms": ["Editor"]`，`"references": ["Water.Runtime", "Unity.RenderPipelines.Core.Runtime", "Unity.RenderPipelines.Universal.Runtime"]`。
- `Assets/Tests/EditMode/Water.Tests.EditMode.asmdef`：`"name": "Water.Tests.EditMode"`，`"includePlatforms": ["Editor"]`，引用 `Water.Runtime`、`Water.Editor` 与 TestRunner 程序集。
- `Assets/Tests/PlayMode/Water.Tests.PlayMode.asmdef`：`"name": "Water.Tests.PlayMode"`，`"includePlatforms": []`，引用 `Water.Runtime`、`Unity.RenderPipelines.Universal.Runtime` 与 TestRunner 程序集。

### 5.2 `InitialSpectrumGenerator.cs` 稳健性与确定性升级
1. **双精度模拟时钟**：增加 `private double simulationTime;`（在 `Generate()` 与 `OnEnable()` 时合理初始化/重置，运行期 `Update()` 中以 `simulationTime += Time.deltaTime;` 累计，再以 `(float)simulationTime` 或显式参数传给 `_SpectrumTime`；保持 `Generate()` 在 EditMode 默认 `t = 0`）。
2. **泡沫步长钳制**：计算 `float foamStep = Mathf.Clamp(deltaTime * 60f, 0f, 4f);`，防止编辑器卡顿或断点恢复后单帧泡沫过爆或衰减畸变。
3. **`Kernel.IsValid` 防护**：在 `Kernel` 结构体增加 `public bool IsValid => Index >= 0 && threadsX > 0 && threadsY > 0;`（或显式 `isValid` 标志避免默认 struct `Index == 0` 误判为有效！），在 `DispatchGrid` 及 IFFT Dispatch 前检查有效性。
4. **确定性推进接口**：
   - 新增 `public double SimulationTime => simulationTime;`、`public bool HasSpectrum => hasSpectrum;`、`public bool PauseAutomaticSimulation { get; set; }`（默认 `false`，供确定性探针或后期性能隔离使用）。
   - 新增 `public void SimulateDeterministic(double targetTimeSeconds, int foamWarmupSteps = 0, float fixedStepSeconds = 1f / 60f)`：
     - 校验 `targetTimeSeconds` 与 `fixedStepSeconds` 有限且合法；
     - 确保频谱已生成（未生成或参数脏时执行 `Generate()` 初始化静态频谱与色散表，但不依赖 `Time.time`）；
     - 若 `foamWarmupSteps <= 0`，直接以 `targetTimeSeconds`、`step = Mathf.Clamp(fixedStepSeconds * 60f, 0f, 4f)`、`resetFoam: true` 推进一帧；
     - 若 `foamWarmupSteps > 0`，从 `startTime = targetTimeSeconds - foamWarmupSteps * fixedStepSeconds` 开始，首步 `resetFoam: true`，随后共迭代至 `targetTimeSeconds`（每步 `resetFoam: false`），最后更新 `simulationTime = targetTimeSeconds` 并调用 `BindOceanMaps(...)`。

### 5.3 `FFTOceanSurface.cs` 回调迁移
1. 在 `OnEnable()` 订阅 `RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;`，在 `OnDisable()` 退订 `RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;`。
2. `OnBeginCameraRendering(ScriptableRenderContext context, Camera renderingCamera)`：
   - 跳过 `renderingCamera == null` 或 `renderingCamera.cameraType == CameraType.Preview`。
   - 解析跟随相机：若 `renderingCamera.cameraType == CameraType.SceneView` 使用 `renderingCamera`；否则使用 `viewCamera != null ? viewCamera : renderingCamera`。
   - 调用 `EnsureGridMesh()` 与 `UpdateOceanProperties(targetCamera)`。
3. 新增 `public void RefreshSurfaceNow(Camera overrideCamera = null)` 供确定性探针与测试显式刷新网格和 `MaterialPropertyBlock`；同时保留 `LateUpdate()` 仅在无 SRP 或未触发渲染回调时确保网格已初始化（避免热路径重复工作，维持零 GC）。
4. 保持既有 `rings` / `sectors` / `radius` / `bands` / `bandWeights` / `viewCamera` 字段名与默认值完全不变。

### 5.4 确定性探针 `Assets/Scripts/Ocean/OceanLookdevProbe.cs`
- 命名空间：`Water.Ocean`；类：`public sealed class OceanLookdevProbe : MonoBehaviour`（不强制要求挂载到场景，也可由静态方法直接驱动场景内现有 `FFTOceanSurface` 与 `InitialSpectrumGenerator`）。
- 提供静态与实例两用入口：
  - `public static bool SeekOceanTo(FFTOceanSurface surface, double targetTimeSeconds, int foamWarmupSteps = 60, float fixedStepSeconds = 1f / 60f, Camera cameraOverride = null)`
  - 内部查找同物体或 `surface` 关联的所有启用的 `InitialSpectrumGenerator`，按固定 `targetTimeSeconds` 依次调用 `SimulateDeterministic(...)`，并调用 `surface.RefreshSurfaceNow(cameraOverride)`。
  - 提供 `public void SeekTo(float seconds)` 实例方法封装（兼容工作流标准探针调用习惯），支持配置 `defaultWarmupSteps = 60`。

### 5.5 自动化测试要求
- **`Assets/Tests/EditMode/OceanFoundationEditModeTests.cs`**：
  1. `WindSpectrum_ShapeAndSpreading_AreFiniteAndClamped`：校验 `WindSpectrum.Shape` 与 `Spreading` 在极端风速/吹程下无 NaN/Inf 且位于安全钳制区间。
  2. `SpectrumScratchSet_AcquireAndRelease_RefCountsAndDisposesCleanly`：校验借用/归还引用计数、跨实例共享与归零退役销毁。
  3. `FFTOceanSurface_RefreshSurfaceNow_BuildsExpectedRadialMesh`：临时创建 GameObject + `FFTOceanSurface`，验证 `rings/sectors` 生成的顶点数 `1 + rings * sectors`、索引格式及 `OnDisable` 后干净释放 Mesh 无泄漏。
  4. `InitialSpectrumGenerator_SimulateDeterministic_IsRepeatable`：若硬件支持 Compute Shader 且能找到 `Assets/Shader/InitialSpectrum.compute`（通过 `AssetDatabase.LoadAssetAtPath`），验证对同一 `seed` 与 `targetTimeSeconds` 执行两次 `SimulateDeterministic` 后输出 RT 均已创建且有效，且 `SimulationTime` 精确等于目标时刻。
- **`Assets/Tests/PlayMode/OceanFoundationPlayModeTests.cs`**：
  1. `FFTOceanSurface_RuntimeAdvance_ProducesZeroErrorsAndValidBounds`：在临时运行时对象上创建单波段 `InitialSpectrumGenerator` + `FFTOceanSurface`（若加载到 `InitialSpectrum.compute`）并步进若干帧，验证 `HasSpectrum == true`、无异常日志且销毁后 `SpectrumScratchSet` 正常释放。

## 6. Codex 提交门槛（Definition of Done）

- [ ] 改动严格落在允许列表内，`git status` 确认零 `.unity`/`.prefab`/`.mat`/`.asset`/`.meta`/`.shader`/`.compute` 违规修改，未执行 `git commit`
- [ ] 已自查 4 层 `.asmdef` 引用关系正确、`Water.Runtime` 无裸 `using UnityEditor;`、所有既有组件类名/命名空间/序列化字段名零改动
- [ ] `Kernel.IsValid` 正确区分 `default(Kernel)`（防 `Index == 0` 误判有效）
- [ ] 已完成 EditMode 与 PlayMode 测试代码，热路径零每帧 GC 分配
- [ ] 已将改动清单、自查结果与 Stage B 核验指引写入 `docs/exec-plans/active/EXECUTION_REPORT.md`

## 7. 阻塞与上报红线（Escalation Rule）

- 若发现任何需要修改场景/材质 YAML、新增未核验 Unity API 或调整既有组件序列化结构的场景：**立即停止编码**，在 `EXECUTION_REPORT.md` 标为 `BLOCKED` 并写明卡点与 2 套可选方案，严禁自行脑补或绕过红线。
