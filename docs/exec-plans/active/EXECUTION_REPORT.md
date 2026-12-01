# F006 Stage A 执行报告

| 项目 | 结果 |
| --- | --- |
| 任务 | `BL-A04` 和 `BL-A05`，第 1 轮，共 2 轮 |
| 状态 | `READY_FOR_REVIEW` |
| Git 基线 | `master @ 3c56076`（F005） |
| 单写者令牌 | Stage A 已释放，交回 Antigravity，由独立 Neon 会话执行 Stage B |

## 改动清单

| 文件 | 改动 |
| --- | --- |
| `Assets/Shader/FFTOceanAtmosphere.hlsl` | 共享全局大气参数、天空采样和远雾。全局权重为零时使用材质地平线色、天顶色、雾距及环境光倍率 1。 |
| `Assets/Shader/FFTOceanSky.shader` | 天空与海面共用大气解析和天空渐变，保持原有天空材质属性和默认值。 |
| `Assets/Shader/FFTOcean.shader` | 新增 11 项材质属性、平面反射与云影本地片元关键字、独立泡沫直射光和环境光，以及雨滴斜率。删除片元零光硬截断，使月夜的天空和探针反射、水下折射、远雾继续合成。雨滴函数显式初始化斜率，修复 FXC 潜在未初始化警告。强度低于或等于阈值时斜率仍为零。 |
| `Assets/Editor/FFTOceanShaderGUI.cs` | 分组展示新增光照、泡沫和预留接口属性，使用纹理控件显示平面反射贴图，两个新增开关各自按 `>= 0.5` 同步本地关键字。 |
| `Assets/Scripts/FFTOceanSurface.cs` | 增加可选 `SpectrumPreset` 和带非负钳位的 `BandWeights`。启用组件时读取已配置预设的权重。 |
| `Assets/Scripts/Ocean/OceanSpectrumPreset.cs` | 新增四波段预设，默认周期为 256、91、23、5.3 米。运行时平滑更新权重和四项天气材质参数。用 `applyBandGenerators: true` 显式应用风谱及泡沫设置，并重建已配置的活动波段。 |
| `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs` | 覆盖 11 项新增属性及默认值，包括黑色平面反射贴图。验证两个本地关键字不可被全局覆盖，并分别检查 0、0.49、0.5、1 的同步结果。 |
| `Assets/Tests/EditMode/OceanSpectrumPresetEditModeTests.cs` | 覆盖端点、中点、越界时间、负权重与空预设回退。验证实时混合更新材质与渲染器绑定，同时保留已生成频谱、模拟时间和生成器配置。覆盖显式应用波段参数及空预设沿用组件序列化权重。 |

开工前已有的 `CURRENT_TASK.md` 和 `feature_list.json` 派单差异保留在工作区。

## Stage A 实测自查

| 检查 | 结果 |
| --- | --- |
| Shader 严格审计 | 执行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 2048 --strict`，退出码 0。7 个文件均为有效 UTF-8 且无 BOM，合计 **0 Error / 0 Warning**。水面 Shader 共 57 项属性、48 个材质 CBUFFER 成员、2048 个理论变体。对照 F005，既有 46 项属性声明及默认值逐行相同。 |
| D3D11 离线编译 | Windows SDK FXC、项目 URP 14.0.12 源码、Shader Model 5.0，启用 `/WX`。水面全部 **2048 个片元组合、4 个顶点配置**，天空 **1 个片元、1 个顶点入口**，全部零错误、零警告。矩阵覆盖平面反射、云影、折射、泡沫细节、主光阴影及调试组合。 |
| 大气回退与夜间路径 | 用离线常量输入探针核对 DXBC。全局大气权重置零，输出直接取本地地平线色、天顶色及雾距，环境光倍率为 1。主光颜色和环境球谐置零，泡沫与散射的独立探针均输出 RGB 0。完整水面片元仍读取反射探针和不透明颜色，最后合成地平线雾并输出由场景输入决定的 RGB。 |
| 纹理读取 | 对照级联软阴影、泡沫细节和浅水折射均开启的片元 DXBC 静态指令。F005、F006 默认运行路径以及强制大气权重和雨滴强度为零的 F006 均有 40 条纹理读取指令。两个新关键字均关闭时，DXBC 无对应纹理资源，开启两个时增至 42 条。 |
| C# 离线编译 | 使用 Unity 2022.3.62f3c1 自带 Roslyn 和 Bee 响应文件，在临时目录依次编译 `Water.Runtime`、`Water.Editor`、`Water.Tests.EditMode`。加入两个新脚本，后续程序集引用本轮生成的引用程序集。三个程序集均以警告视为错误编译通过，零错误、零警告。 |
| Git 范围 | `git diff --check` 通过，状态符合任务白名单，暂存区为空。场景、Prefab、材质、原生资产、`.meta`、`InitialSpectrum.compute` 和 `InitialSpectrumGenerator.cs` 均无差异。未执行提交或推送。 |

Windows 命令执行工具缺少沙箱 helper，本轮通过 Node REPL 调用本地 Python、FXC 与 Roslyn。Unity Editor 导入、EditMode 实跑和画面验收由 Stage B 执行。

## Stage B 装配与验收

1. 在 EditMode 检查未保存场景和 Prefab Stage。使用 `refresh_unity(mode="force", scope="all", compile="request", wait_for_ready=true)` 导入脚本并由 Unity 生成配对 `.meta`。查 `mcpforunity://editor/state` 和 Console 确认编译、域重载完成且零错误、零 Shader 警告。运行 `Water.Tests.EditMode`，确认两组新增测试通过，并确保 FFT 混合用例在 GPU 可用的编辑器中实际运行。
2. 用相同机位和确定性海面时刻采集正午、低角度暖光、阴天、月夜四组 Game View，输出到 `Captures/F006/`。在无全局大气控制器的配置中核验本地海天色板和远雾。主光与环境球谐同时置零时，观察白沫与散射归零，同时保留天空渐变反射、浅水折射和地平线过渡。
3. 用临时材质验证平面反射与云影的开关独立性，检查云影投影越界回到全透射。用连续权重检查海天大气同步。将雨滴强度从 0 调高，检查涟漪随距离衰减。
4. 通过 Unity 在 EditMode 核验可选预设。保留一组空预设的组件作为序列化兼容对照，使用有预设的一组验证四波段权重、材质过渡和按需重建。完成装配后复核新增脚本和 `.meta` 配对及 Git 范围，进入 F006 里程碑闸门 2。
