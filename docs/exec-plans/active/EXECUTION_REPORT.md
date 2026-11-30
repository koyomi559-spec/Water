# F001 Stage A 执行报告

## 状态

- 任务轮次：Round 1 / 2
- 交付状态：`READY_FOR_REVIEW`
- Git 基线：`master @ 658883c`
- 写令牌：交回 Antigravity（Neon），由 Stage B 执行编译屏障与全量验收。

## 改动清单

| 文件 | 改动 |
| --- | --- |
| `Assets/Scripts/Water.Runtime.asmdef` | 建立 Runtime 边界，引用 URP Core 和 Universal Runtime。 |
| `Assets/Editor/Water.Editor.asmdef` | 建立 Editor 边界，原位纳入既有的 `UnitySourceGeneratorProjectFix`。 |
| `Assets/Tests/EditMode/Water.Tests.EditMode.asmdef` | 建立 Editor 平台测试程序集，引用 Runtime 和 Editor。 |
| `Assets/Tests/PlayMode/Water.Tests.PlayMode.asmdef` | 建立 PlayMode 测试程序集，引用 Runtime 和 URP Universal Runtime。 |
| `Assets/Scripts/AssemblyInfo.cs` | 向 Editor 和两个测试程序集开放内部成员。 |
| `Assets/Scripts/InitialSpectrumGenerator.cs` | 双精度时钟、泡沫步长钳制、Kernel 有效性检查、暂停帧自动调度、固定时刻与固定预热步数的模拟。 |
| `Assets/Scripts/FFTOceanSurface.cs` | 迁移至 SRP 的逐相机回调，SceneView 按当前相机跟随，过滤 Preview，新增 `RefreshSurfaceNow`。 |
| `Assets/Scripts/Ocean/OceanLookdevProbe.cs` | 在 Editor 和 Development Build 提供静态及实例入口，按顺序推进海面的关联波段和同物体活动波段，重复引用只推进一次。 |
| `Assets/Tests/EditMode/OceanFoundationEditModeTests.cs` | 测试风谱极值、Scratch 池引用计数及回收、16/32 位网格索引及释放、零步和多步预热的重复模拟。GPU 支持读回时逐字节比较两张输出纹理的 Mip 0。 |
| `Assets/Tests/PlayMode/OceanFoundationPlayModeTests.cs` | 临时单波段测试多帧推进、暂停及恢复、有限且为正的网格包围盒尺寸、MPB 输出绑定与销毁后的资源退役。 |

## Stage A 自查

- `git diff --check` 通过。以开工前的工作树为基线，代码与文档变动均在白名单内。Unity 编辑器检测文件变动后自动导入产生 12 个配对的新增 `.meta`（含目录）。现有 `.meta` 和既有组件脚本 GUID 未变。Codex 未写入任何 `.meta`、场景、材质或 Shader，也未执行提交或推送。
- 保留所有既有组件路径、全局命名空间、类型和序列化字段。Runtime 无未受保护的 `UnityEditor` 引用。预览材质的旧绑定入口继续使用。
- `default(Kernel)` 的线程组尺寸为 0，因而无效。两个 IFFT kernel 在绑定和派发前检查，网格派发在计算线程组除法前检查。
- 运行帧循环复用 Compute 参数 ID、纹理和 MPB，逐相机回调复用 Mesh 和绑定缓存。首次构建、网格参数变更及显式探针有分配。稳态 GC 字节数待 Stage B 采样。
- 使用本机 Unity 2022.3.62f3c1、URP 14.0.12 和 NUnit 引用离线编译。Runtime 的 Editor 和 Windows Player 分支、Editor 工具、EditMode 源码以及 PlayMode 的 Editor 和 Player 分支均无 C# 编译错误。Runtime 只有 Inspector 注入字段的离线 `CS0649` 提示。离线编译不经过 Unity 的程序集导入器。
- Neon 批准移除两个测试程序集的 `optionalUnityReferences`，解决旧字段与显式 TestRunner 引用重复的问题。已验证其余配置原样保留，包括 `UnityEngine.TestRunner`、`UnityEditor.TestRunner`、`overrideReferences`、`nunit.framework.dll` 和 `UNITY_INCLUDE_TESTS`。Unity 导入结果待 Stage B 编译屏障确认。

## Stage B 验收

1. 检查 `git status --porcelain` 与 `git diff --check`。核对新增源文件及目录的 `.meta` 配对和现有资产的状态。
2. 在编辑器处于 EditMode 时执行 `refresh_unity(mode="force", scope="all", compile="request", wait_for_ready=true)`。轮询 `mcpforunity://editor/state` 确认编译与域重载完成，再用 `read_console` 核对零 Error。
3. 分别运行 `OceanFoundationEditModeTests` 和 `OceanFoundationPlayModeTests`，PlayMode 使用 `init_timeout=120000`。在带 Compute 的 Unity Editor 中执行可覆盖 `AssetDatabase` 加载。无对应 GPU 能力时记录 Ignore。核对默认网格 49,153 顶点、UInt16，256 × 256 网格 65,537 顶点、UInt32，以及每次清理后的纹理和 Mesh 生命周期。
4. 打开 `Assets/Scenes/FFTOcean.unity` 后检查原组件引用，并验证移动 SceneView 时按该视图的 XZ 重定位，GameView 优先使用配置的 `viewCamera`，Preview 回调不修改包围盒与 MPB。此轮无需装配组件或保存场景。用 Profiler 核对稳定帧中海洋代码的 `GC.Alloc`。
5. 可在 EditMode 对场景中的海面调用 `Water.Ocean.OceanLookdevProbe.SeekOceanTo(surface, 2.5d, 60)`，核对所有活动波段均满足 `SimulationTime == 2.5d`。时钟在启用或 `Generate()` 时归零。需要在 PlayMode 保持指定时刻时，调用前给波段设置 `PauseAutomaticSimulation = true`，结束后恢复原值。若通过程序直接修改频谱字段，沿用 `Generate()` 显式重建；Inspector 的 `OnValidate` 会标记重建。
6. 退出 PlayMode 后确认资产状态，无意外改动后进入 F001 的 Neon 里程碑插审。正式编译屏障、测试实跑、相机走查和 Profiler 尚待 Stage B。
