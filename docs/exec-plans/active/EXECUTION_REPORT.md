# F004 Stage A 执行报告

- 任务：`BL-A02`，白沫网纹阈值腐蚀与接触泡沫颗粒
- 轮次：Round 1 / 2
- 状态：`READY_FOR_REVIEW`
- Git 基线：`master @ 05b3293`（F003）
- 写令牌：交回 Antigravity（Neon），进入 Stage B 装配与验收。

## 改动清单

| 文件 | 改动 |
| --- | --- |
| `Assets/Shader/FFTOcean.shader` | 新增 `_OCEAN_FOAM_DETAIL` 片元本地变体、默认关闭的材质开关及网纹参数。由静止世界 XZ 坐标调用一次双尺度函数，使用该函数的两次纹理读取为波浪白沫和接触泡沫提供同一个图样。保留接触泡沫内圈与 FoamMask RGB 通道语义。 |
| `Assets/Editor/FFTOceanShaderGUI.cs` | 将六项属性归入 Foam & Contact，使用单行纹理槽和自定义开关。通过 `SyncKeywords` 及 `LocalKeyword` 按 0.5 阈值同步。 |
| `Assets/Editor/OceanFoamTextureGenerator.cs` | 在周期网格上确定性生成 R 网纹及 G 微泡，B 为混合预览，A 恒为 1。提供内存生成与 PNG 菜单导入入口。生成纹理使用线性 RGBA32、Repeat、三线性过滤及 Mipmap。 |
| `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs` | 覆盖新增属性、默认关闭、关键字本地作用域以及 0、0.49、0.5 和 1 的同步状态。 |
| `Assets/Tests/EditMode/OceanFoamDetailEditModeTests.cs` | 仅生成内存纹理，覆盖尺寸、采样设置、双通道动态范围、横纵 Repeat 边界连续性及同种子像素一致性。 |

生成器按纹素中心采样周期域。边缘测试比较跨 Repeat 边界的一步与图内相邻纹素，而两侧边缘纹素属于不同采样位置。PNG 导入设为线性、Repeat、Mipmap、三线性、各向异性 4，并关闭 NPOT 缩放以保留用户传入的非二次幂尺寸。

## Stage A 自查

- 执行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 256 --strict`，退出码 0。全目录 7 文件 **0 Error / 0 Warning**，均无 UTF-8 BOM。主 Shader **42 项属性、34 个 CBUFFER 成员、256 个理论变体**，原 36 项属性声明与默认值一致。
- 用 Unity 安装内的 D3DCompiler 和项目 URP 14.0.12 源码离线编译 **全部 256 个 D3D11 片元组合**，无诊断。关闭泡沫细节时，128 个片元组合及 4 个顶点配置的 DXBC 可执行指令块与输入输出签名均与 `05b3293` 逐字节一致。
- 使用本机 Unity 2022.3.62f3c1 的 Roslyn 和项目 NUnit 引用，以 C# 9 和警告视为错误离线编译两份 Editor 源码与两份测试源码，全部通过。
- 在 Unity 自带 Mono 中以托管替身运行真实生成器源码和纹理测试断言。128 × 128、seed 2026 的 R/G 均值为 0.4394/0.2607，动态范围均为 1.0000。同种子两次像素逐项一致，四组跨边界平均差均小于相应图内相邻差。默认 512 × 512 的两通道动态范围同为 1.0000。该检查覆盖 CPU 像素逻辑，真实 Unity 的纹理创建和导入由 Stage B 实跑。
- `git diff --check` 与 Git 白名单核对通过。保留开工前已有的任务单和 `feature_list.json` 修改。Stage A 未执行生成菜单、未生成 PNG 或 `.meta`、未修改磁盘材质及其他原生资产。未提交或推送。

## Stage B 装配与验收

1. 在 EditMode 过 Unity 编译屏障，执行 `refresh_unity(mode="force", scope="all", compile="request", wait_for_ready=true)`。轮询编辑器状态直到编译及域重载完成，确认 Console 零 Error 和 Shader Warning。核对两份新增 C# 的 Unity 自动生成 `.meta`。
2. 运行 `OceanFoamDetailEditModeTests` 与 `OceanShaderGuiAndKeywordEditModeTests`。确认纹理测试在真实 Unity 中通过，且 Inspector 新开关默认关闭，切换与多选编辑能正确同步本地关键字。
3. 在 EditMode 执行菜单 `Tools/Water/Generate Procedural Foam Detail Texture`，生成 `Assets/Shader/Textures/OceanFoamDetail.png`。检查 512 × 512、Default、sRGB 关闭、Repeat、Mipmap、Trilinear、Aniso 4 及 R/G 通道预览。通过 Unity Inspector 将纹理装配到 `Water_FFTOcean.mat` 的 Foam Detail 槽。
4. 在 `FFTOcean.unity` 使用同一确定性探针时刻、预热步数和机位抓取 Game View。先验证关闭状态与 F003 基线一致，再在近景波峰和航标入水线对照开关。对比时可将 Foam Drift Speed 临时设为 0，检查图样后恢复 0.03 验证缓慢漂移。用 FoamMask 检查 R 的波浪网纹、G 的清晰泡环和破碎外缘、B 的合成结果。临时截图写入 `Captures/F004/`。
5. 通过 Unity 保存确认的材质装配，核对 PNG、相关目录和脚本的 `.meta` 配对及 Git 范围，记录视觉结果。
