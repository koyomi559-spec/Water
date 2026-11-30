# F003 Stage A 执行报告

- 任务：`BL-A01`，LEAN/Toksvig 远景高光抗锯齿与波峰斜率修正
- 轮次：Round 1 / 2
- 状态：`READY_FOR_REVIEW`
- Git 基线：`master @ 5e73295`（F002）
- 写令牌：交回 Antigravity（Neon），进入 Stage B 验收及里程碑插审。

## 改动清单

| 文件 | 改动 |
| --- | --- |
| `Assets/Shader/InitialSpectrum.compute` | `CS_AssembleOceanMaps` 用 `max(0.25f, 1.0f + scaledHorizontalGradient)` 修正坡度分母，B 写入钳制到 16 的坡度二阶矩，并更新通道注释。Jacobian 继续用于泡沫压缩。 |
| `Assets/Shader/FFTOcean.shader` | 新增 UnityPerMaterial 属性 `_VarianceRoughnessStrength`（0–2，默认 1）。从原有四次采样取得坡度、二阶矩和泡沫。按各波段权重的平方合成 Mip、距离衰减和大波空间调制产生的未解析方差，以同一有效粗糙度驱动 Beckmann/Smith、粗糙度菲涅尔及环境反射模糊度。SlopeVariance 调试视图输出真实方差。 |
| `Assets/Editor/FFTOceanShaderGUI.cs` | 将新属性放在 Roughness & Normals 的 Foam Roughness 之后，为 `SyncKeywords` 增加材质及 Shader 空引用保护。 |
| `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs` | 验证新属性存在且默认值为 1。 |
| `Assets/Tests/EditMode/OceanLeanVarianceEditModeTests.cs` | 以固定种子和时刻模拟 32 × 32 单波段，支持 ARGBHalf 原生半浮点解包与 ARGBFloat 读回。检查 Mip 0 每个纹素的有限性与 B 通道二阶矩，验证 Mip 3（4 × 4）平均未解析方差大于 `1e-4`。临时 GameObject 由 `finally` 销毁。 |

## Stage A 自查

- 全目录严格审计通过。执行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 128 --strict`，退出码 0。7 个文件 **0 Error / 0 Warning**，均无 UTF-8 BOM。海洋 Shader 为 **36 Props / 28 CBUFFER 成员 / 128 理论变体**。
- Compute FXC 探测通过。执行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader/InitialSpectrum.compute --compile-probe fxc --profile cs_5_0`，退出码 0，**0 Error / 0 Warning，6/6 Kernel 编译通过**。对 `5e73295` 使用同一探测，两个 IFFT Kernel 各占 32,768 B 共享内存，与基线一致。`CS_AssembleOceanMaps` 的 FXC 指令槽为 37，与基线一致，临时寄存器从 4 降至 3。
- 主 Shader 使用 Unity 安装内的 D3DCompiler 及项目 URP 14.0.12 源码进行 D3D11 离线探测。128 个片元组合编译无诊断，4 个顶点配置的可执行指令块与输入输出签名均与基线一致。源码核对通过，保留 4 次海洋图采样、1 处场景深度采样和现有关键字声明。
- Compute 的 Jacobian、compression 及泡沫历史更新源码与基线逐行一致。位移图仍写原有 RGBA，坡度图的 A 仍为泡沫。单层预览只读坡度图的 RG。现有运行时 Inspector 中 B 通道的旧 Tooltip 仍为 Jacobian，运行时代码在本单范围外。
- 使用项目 Unity 2022.3.62f3c1 的 Roslyn，以 C# 9 和警告视为错误离线编译 ShaderGUI 与两份 EditMode 测试，均通过。
- `git diff --check` 通过。此次仅修改白名单内的五项源码及本报告，保留开工前已有的任务单和 `feature_list.json` 修改。无场景、Prefab、材质、原生资产、`.meta` 或运行时脚本改动。未执行提交或推送。

Unity 的导入、GPU 读回测试和 Game View 视觉验收待 Stage B。

## Stage B 验收

1. 在 EditMode 核对 Git 改动及 Unity 为新测试自动生成的 `.meta`。执行 `refresh_unity(mode="force", scope="all", compile="request", wait_for_ready=true)`，轮询 `mcpforunity://editor/state` 至域重载完成，确认 Console 零 Error 和 Shader Warning。
2. 运行 `OceanLeanVarianceEditModeTests`、`OceanShaderGuiAndKeywordEditModeTests` 和 `OceanFoundationEditModeTests`。在支持 Compute、所需随机写格式及 AsyncGPUReadback 的 D3D11 编辑器中确认新增 GPU 测试实际通过，包含 Mip 0 的二阶矩精度和 Mip 3 的正方差。核对 Inspector 中 Variance Roughness (LEAN) 的位置、默认值 1 与范围 0–2。
3. 使用 `FFTOcean.unity` 和 F001 的确定性探针，固定相机、模拟时刻（例如 2.5 秒）、种子、预热步数、光照和分辨率。用 F003 临时材质以强度 0 和 1 在同一条件下抓帧，隔离方差粗糙度贡献。强度 0 保留本单的 Compute 坡度修正。再与 F002 画面对照检查完整改动。
4. 优先用 `CAM-02-MidSunPath` 验证近中景的波峰法线和碎光仍可读，并在同一套远景机位参数下检查地平线亮白反光带及海天衔接。结合 `SlopeVariance` 和 `Specular` 两个调试视图定位变化。按视觉规范保留近景主体层次和中景碎光，接受远景高频细节随 LOD 衰减。临时 Game View 输出写入 `Captures/F003/`，抓帧后核对 Git 资产状态。
