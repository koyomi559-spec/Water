# F005 Stage A 执行报告

- 任务：`BL-A03`，浅水折射、前景深度防渗色和 Beer-Lambert 吸收
- 轮次：Round 1 / 2
- 状态：`READY_FOR_REVIEW`
- Git 基线：`master @ 4effccb`（F004）
- 写令牌：交回 Antigravity（Neon），进入 Stage B 装配、验收与里程碑插审。

## 改动清单

| 文件 | 改动 |
| --- | --- |
| `Assets/Shader/FFTOcean.shader` | 接入 URP 不透明颜色读取入口、`_OCEAN_REFRACTION` 本地片元变体和四项 UnityPerMaterial 属性。复用未扰动深度，验证扰动后水深，命中前景或远裁剪面时回退到原 UV 和原深度。用 Beer-Lambert 透射混合场景颜色与体散射，双深度无效时透射归零。RefractionDepth 使用材质深度尺度归一化。 |
| `Assets/Editor/FFTOceanShaderGUI.cs` | 在 Foam & Contact 之后加入 Shallow Refraction 折叠组，以自定义 Toggle 绘制 `_UseRefraction`，并在 `SyncKeywords` 用本地关键字同步 0.5 阈值。 |
| `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs` | 验证四项属性及默认值，覆盖本地关键字存在且不可由全局覆盖，以及 0、0.49、0.5、1 的同步结果。 |

折射关闭时保留 F004 原有的体散射、高光和反射合成表达式。RefractionDepth 仍能查看未扰动深度，并统一使用 `_RefractionDepthScale`。

## Stage A 自查

- 执行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 512 --strict`，退出码 0。全目录 7 文件 **0 Error / 0 Warning**，均无 UTF-8 BOM。主 Shader **46 项属性、38 个 CBUFFER 成员、512 个理论变体**。既有 42 项属性声明与默认值逐行一致。
- 使用 Unity 2022.3.62f3c1 安装内的 D3DCompiler 和项目 URP 14.0.12 源码，离线编译 **512 个 D3D11 片元组合**，无诊断。关闭折射时，224 个片元组合和全部 4 个顶点配置的 DXBC 可执行指令块与输入输出签名均与 `4effccb` 逐字节一致。另外 32 个深度调试片元组合与仅调整深度归一化及所需 CBUFFER 声明的 F004 对照逐字节一致。
- 反汇编核对了泡沫细节开启时的典型组合。常规片元关闭折射为 1 次场景深度、0 次不透明颜色，开启为 2 次深度、1 次不透明颜色。RefractionDepth 关闭折射为 1 次深度，开启为 2 次深度，两者均为 0 次不透明颜色。
- 用本机 Unity Roslyn 和项目 NUnit 引用按 C# 9 离线编译改动的 ShaderGUI 与 EditMode 测试，开启警告视为错误，均无诊断。真实 Unity 导入、EditMode 实跑和 Game View 视觉核验由 Stage B 完成。
- `git diff --check` 及白名单核对通过。本单只有三个源码文件和本报告被修改，保留开工前已有的任务单和 `feature_list.json` 变更。未修改场景、材质、URP 资产、Prefab、Compute、`.meta` 或运行时脚本。未提交或推送。

## Stage B 装配与验收

1. 在 EditMode 执行 `refresh_unity(mode="force", scope="all", compile="request", wait_for_ready=true)`，轮询 `mcpforunity://editor/state` 至编译和域重载完成。用 `read_console` 核对零 Error、零 Shader Warning，运行 `OceanShaderGuiAndKeywordEditModeTests`，确认默认关闭及阈值测试通过。
2. 当前项目资产全局 Opaque Texture 关闭，场景主相机的 Opaque Texture 使用管线设置。通过 Unity 在 `FFTOcean.unity` 的 Main Camera 启用相机级 Opaque Texture（`UniversalAdditionalCameraData.requiresColorOption = CameraOverrideOption.On`），核对 Depth Texture 保持开启。确认 `URP-HighFidelity.asset` 当前 `OpaqueDownsampling` 为 `_2xBilinear`，若近景航标轮廓出现颜色混边，在闸门 2 对照 `None` 再裁决采样设置。
3. 在同一固定机位和确定性海面时刻获取 Game View。先验证折射关闭与 F004 对照一致，再通过 Unity Inspector 启用 `Water_FFTOcean.mat` 的 Shallow Refraction，以默认参数观察航标入水线。把航标水上边缘置于折射偏移可跨越的屏幕区域，检查水上轮廓是否保持干净，水下轮廓随深度变软并保留近浅远深的青蓝吸收。用 RefractionDepth 检查回退后的安全水深和天空／无效深度的蓝黑输出。
4. 在中远景检查深海、天空边界、近景泡沫与 LEAN 高光，确认无渗色或突变。临时 Game View 抓帧写入 `Captures/F005/`。只通过 Unity 在 EditMode 保存通过验收的装配，复核 Git 资产状态并进入里程碑闸门 2。
