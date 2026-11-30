# F002 Stage A 执行报告

- 轮次：Round 1 / 2
- 状态：`READY_FOR_REVIEW`
- 工作区基线：`ae49df9`。默认 Shader 对照基线：`81f5b4c`。
- 写令牌：交回 Antigravity（Neon），由 Stage B 完成 Unity 编译屏障、EditMode 测试和视觉验收。

## 改动清单

| 文件 | 改动 |
| --- | --- |
| `Assets/Shader/FFTOcean.shader` | 新增 `_DebugMode`、`_ReceiveShadows`、对应的片元本地关键字及 `UnityPerMaterial` 成员，绑定 `Water.Editor.FFTOceanShaderGUI`。七种视图均在片元阶段输出。折射深度与接触泡沫共用一次深度采样，`SlopeVariance` 为待 F003 接入真实 LEAN 方差的黑色占位。 |
| `Assets/Editor/FFTOceanShaderGUI.cs` | 按任务单分组折叠，记忆展开状态，显示调试告警，并通过 `Additional Properties` 保留未来可视属性。普通属性使用 `ShaderProperty`，Advanced 默认关闭并提供 Render Queue。 `ValidateMaterial` 和多选编辑共用 `SyncKeywords`，以 `LocalKeyword` 逐材质同步。 |
| `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs` | 验证 Shader 加载、21 项既有可视属性、两项新增属性及其默认值和 8 个本地关键字。测试两个阴影设置下的全部调试模式，从冲突的关键字状态验证互斥，并验证返回 None 会清空调试关键字。测试材质在 `finally` 中释放。 |

保留任务单规定的 ShaderLab 属性注解。自定义检视器直接绘制调试枚举和接收阴影开关。Unity 内置绘制器会根据属性名推导 `_DEBUGMODE_*` 与 `_RECEIVESHADOWS_OFF`，实际声明使用带下划线分隔的名称。自定义控件与同步方法共用枚举取整与阴影阈值，混合选择逐材质判定。取整后超出 0–7 的调试值回退到 None。[Unity 2022.3 属性绘制器源码](https://raw.githubusercontent.com/Unity-Technologies/UnityCsReference/2022.3/Editor/Mono/Inspector/MaterialPropertyDrawer.cs)

## Stage A 自查

- **静态审计通过。** 执行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 128 --strict`，退出码 0。全目录 7 个文件，**0 Error / 0 Warning**，均无 UTF-8 BOM。主海洋 Shader 为 35 项属性、27 个 CBUFFER 成员、128 个理论变体。保留现有 URP 阴影 pragma。
- **默认路径离线对比通过。** 使用本机 Unity 的 `D3DCompiler_47.dll`、项目 URP 14.0.12 源码和 D3D11 Shader Model 5 环境编译全部 128 个片元组合及 4 个顶点配置，均无编译诊断。默认 None、接收阴影开启时，8 个片元阴影组合及 4 个顶点配置的 DXBC 可执行指令块和输入输出签名均与 `81f5b4c` 逐字节一致。
- **既有属性与顶点路径保持一致。** 21 项既有可视属性及 12 项隐藏属性的声明和默认值与 `81f5b4c` 一致。顶点结构、`Vert` 和插值器一致。源码仅有一处 `SampleSceneDepth` 调用。
- **C# 离线编译通过。** 使用 Unity 2022.3.62f3c1 的 Roslyn、Unity 引用程序集和项目 NUnit 引用，按 C# 9 分别编译两个新增源文件。开启警告视为错误后，两次编译均通过。
- **改动范围核对通过。** `git diff --check` 通过。工作区已有的任务单与 `feature_list.json` 修改已保留。此次改动限于三项源码及本报告。按 Git 状态核对资产红线，本轮无场景、Prefab、材质、原生资产、Compute、运行时 C# 或 `.meta` 变更，未执行提交或推送。

Unity 导入、NUnit 测试实跑、Inspector 交互和 Game View 像素对比仍待 Stage B。

## Stage B 验收

1. 在 EditMode 检查 `git status` 和 `git diff --check`。执行 `refresh_unity(mode="force", scope="all", compile="request", wait_for_ready=true)`，轮询 `mcpforunity://editor/state`，待编译及域重载完成后用 `read_console` 确认零 Error 和 Shader Warning。核对两个新增 C# 文件与 Unity 自动生成的 `.meta` 配对。
2. 运行 `OceanShaderGuiAndKeywordEditModeTests` 并核对结果。用临时材质打开 Inspector，检查分组、Advanced 默认折叠、调试警告、多选值及关键字同步。核对两项默认值为 `None` 与接收阴影开启。
3. 使用 `FFTOcean.unity` 的 `CAM-02-MidSunPath` 与 F001 确定性探针，在相同场景、运行时代码、材质参数、光照、相机、分辨率、种子、模拟时刻和预热步数下，对照 `81f5b4c` 的 Shader 捕获 A/B Game View。逐像素比较默认 None、接收阴影开启的画面，期望差异为零。临时图写到 `Captures/F002/`。
4. 检查 7 个调试输出。重点核对黑色 LEAN 占位、泡沫 RGB 的波浪／接触贡献／合成顺序、有效浅水灰度和天空／无效深度蓝黑色，以及 BandLOD 的细节／位移／泡沫衰减。用航标附近海面验证接收阴影切换，再恢复 None 和接收阴影开启，核对磁盘材质的 Git 状态。
