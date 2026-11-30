# CURRENT_TASK.md｜Unity 双 Agent 执行任务单（Stage A 派发 Codex · 已签发执行）

> 本任务单由 **Antigravity（Neon 主窗口）** 签发。**Codex** 在 Stage A 独持写令牌，须严格按本契约编写 Shader、自定义 `ShaderGUI`、无缝泡沫程序化生成工具与 EditMode 测试，完成后写回 `docs/exec-plans/active/EXECUTION_REPORT.md` 并交回写令牌。

## 1. 任务元信息

- **Feature ID**：`F004`
- **任务标题**：平铺白沫网纹细节贴图阈值腐蚀与航标接触泡沫颗粒感升级（`BL-A02`）
- **分层阶段**：`pass1-logic`
- **里程碑标记（`is_milestone`）**：`false` — 理由：材质片元局部关键字增强与 Editor 程序化贴图工具，不改 Compute 通道语义、不改 URP 管线设置
- **视觉与试玩要求**：`requires_visual_review`: `true` ｜ `requires_playtest_gate`: `false` ｜ `probe_mode`: `editmode_simulate`
- **当前轮次**：`Round 1 / 2`
- **参考真相文件**：
  - `AGENTS.md`
  - `ARCHITECTURE.md`
  - `docs/design-docs/URP_14_API_CONTRACTS.md`
  - `docs/design-system/VISUAL_SPEC.md`
  - `docs/graphics-lab/SHADER_SPEC.md`

## 2. 本单目标（Goal）

1. 升级 `Assets/Shader/FFTOcean.shader`（**严禁 UTF-8 BOM**）：
   - 在本地片元关键字 `#pragma shader_feature_local_fragment _OCEAN_FOAM_DETAIL` 下接入平铺无缝泡沫网纹细节贴图 `_FoamDetailTex`（`R = 气泡网纹筋络`，`G = 细碎微泡颗粒`），关闭时**零额外采样与零开销**；
   - 使用双尺度非整数倍世界空间 UV（基于 `input.restPosition` 防波浪滑动 + 柔和漂移）对 Jacobian 白沫边缘做**阈值腐蚀（Threshold Erosion）**，将均匀白雾状拖尾转为自然碎裂的气泡蕾丝网纹；
   - 同步增强航标/岸边接触泡沫颗粒感（保留紧贴入水线的锐利泡环并让外缘自然破碎成网纹颗粒）。
2. 更新 `Assets/Editor/FFTOceanShaderGUI.cs`：将新增的泡沫细节参数归入 `Foam & Contact` 折叠组，并在 `SyncKeywords` 中精确同步 `_OCEAN_FOAM_DETAIL` 本地关键字。
3. 新建 `Assets/Editor/OceanFoamTextureGenerator.cs`（命名空间 `Water.Editor`）：提供确定性、周期无缝（Torus 域）的程序化泡沫网纹纹理生成工具与 `[MenuItem("Tools/Water/Generate Procedural Foam Detail Texture")]` 菜单（**Stage A 严禁执行菜单产出 `.png`/`.meta` 资产，资产生成与材质装配由 Stage B Antigravity 在 EditMode 完成**）。
4. 补齐自动化测试：更新 `OceanShaderGuiAndKeywordEditModeTests.cs` 并新建 `Assets/Tests/EditMode/OceanFoamDetailEditModeTests.cs`，验证 `_OCEAN_FOAM_DETAIL` 关键字同步与程序化生成纹理的动态范围和四边无缝周期连续性。

## 3. 范围、资产隔离与严禁触碰清单（Scope & Non-goals）

### 允许改动（Scope — 仅限 Shader、Editor C# 与 EditMode 测试）
- 修改：`Assets/Shader/FFTOcean.shader`
- 修改：`Assets/Editor/FFTOceanShaderGUI.cs`
- 新建：`Assets/Editor/OceanFoamTextureGenerator.cs`
- 修改：`Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`
- 新建：`Assets/Tests/EditMode/OceanFoamDetailEditModeTests.cs`
- 写回：`docs/exec-plans/active/EXECUTION_REPORT.md`

### 严禁触碰（Non-goals & Unity 硬红线）
- **严禁手改任何 `.unity` / `.prefab` / `.mat` / `.asset` / `.png` 资产**（尤其严禁在 Stage A 生成 `OceanFoamDetail.png` 或修改 `Water_FFTOcean.mat`）。
- **严禁手建、删改或伪造任何 `.meta` 文件**。
- **严禁执行 `git commit` 或 `git push`**。
- **严禁改动 `Assets/Shader/InitialSpectrum.compute`、`Assets/Shader/FFTOceanAtmosphere.hlsl`、`Assets/Shader/FFTOceanSky.shader` 或 `Assets/Scripts/` 下任何运行时脚本**。
- **严禁在 `.shader` 文件头写入 UTF-8 BOM**。

## 4. 具体实现契约

### 4.1 `Assets/Shader/FFTOcean.shader`
1. **Properties 新增与 `UnityPerMaterial` CBUFFER**：
   - Properties（归入泡沫区，保持既有全部 36 项属性名与默认值 100% 不变）：
     - `[Toggle(_OCEAN_FOAM_DETAIL)] _UseFoamDetail ("Enable Foam Detail Texture", Float) = 0`
     - `_FoamDetailTex ("Foam Detail (R=Web, G=Bubbles)", 2D) = "white" {}`
     - `_FoamDetailTiling ("Foam Detail Tiling", Range(0.02, 1.0)) = 0.14`
     - `_FoamDetailStrength ("Foam Detail Erosion", Range(0, 1)) = 0.72`
     - `_FoamEdgeSoftness ("Foam Edge Softness", Range(0.02, 0.5)) = 0.18`
     - `_FoamFlowSpeed ("Foam Drift Speed", Range(0, 0.2)) = 0.03`
   - 声明纹理与采样器：
     `TEXTURE2D(_FoamDetailTex); SAMPLER(sampler_FoamDetailTex);`
   - `CBUFFER_START(UnityPerMaterial)` 新增：
     `float4 _FoamDetailTex_ST;`
     `float _UseFoamDetail, _FoamDetailTiling, _FoamDetailStrength, _FoamEdgeSoftness, _FoamFlowSpeed;`
   - Pragma 新增（紧随既有 local fragment pragmas）：
     `#pragma shader_feature_local_fragment _OCEAN_FOAM_DETAIL`
     （此时 `UniversalForward` 理论本地变体数为 `128 × 2 = 256`，发布构建自动裁剪未用本地关键字；静态审计口径为 `--max-variants 256 --strict`。）
2. **双尺度网纹采样与阈值腐蚀逻辑（全部包裹于 `#if defined(_OCEAN_FOAM_DETAIL)` 内，关闭时零指令、零纹理采样）**：
   - 新增辅助函数 `float SampleFoamDetailPattern(float2 restXZ)`：
     ```hlsl
     #if defined(_OCEAN_FOAM_DETAIL)
     float SampleFoamDetailPattern(float2 restXZ)
     {
         float drift = _Time.y * _FoamFlowSpeed;
         float2 uvA = restXZ * _FoamDetailTiling + float2(0.07, 0.04) * drift;
         float2 uvB = restXZ * (_FoamDetailTiling * 2.37) + float2(-0.05, 0.09) * drift;
         half2 sampleA = SAMPLE_TEXTURE2D(_FoamDetailTex, sampler_FoamDetailTex, uvA).rg;
         half2 sampleB = SAMPLE_TEXTURE2D(_FoamDetailTex, sampler_FoamDetailTex, uvB).rg;
         return saturate(sampleA.r * 0.65 + sampleB.r * 0.35 + (sampleB.g - 0.5) * 0.35);
     }
     #endif
     ```
   - 在 `Frag` / `EvaluateContactFoam` 中（仅采一次 `SampleFoamDetailPattern(input.restPosition)`，同时复用于波浪白沫与接触泡沫，避免重复采样）：
     - **波浪白沫阈值腐蚀**（保持 `surface.foam == 0` 处严格为 0，薄边缘被腐蚀为清晰网纹，厚波峰核保留丰富微泡孔隙）：
       ```hlsl
       #if defined(_OCEAN_FOAM_DETAIL)
       float foamPattern = SampleFoamDetailPattern(input.restPosition);
       float softness = max(0.02, _FoamEdgeSoftness);
       float waveThreshold = saturate(1.0 - surface.foam);
       float erodedWave = smoothstep(waveThreshold - softness, waveThreshold + softness, foamPattern)
           * saturate(surface.foam * 2.2);
       surface.foam = lerp(surface.foam, erodedWave, _FoamDetailStrength);
       #endif
       ```
     - **接触泡沫颗粒感升级**（紧贴航标入水线保留清晰泡环，外缘经网纹腐蚀自然散开，杜绝呆板等宽白边）：
       ```hlsl
       // contactBase 为原有平滑深度掩码 ∈ [0, 1]
       #if defined(_OCEAN_FOAM_DETAIL)
       float contactThreshold = saturate(1.0 - contactBase);
       float erodedContact = smoothstep(contactThreshold - softness, contactThreshold + softness, foamPattern)
           * saturate(contactBase * 2.0);
       float innerRing = smoothstep(0.65, 0.98, contactBase);
       float shapedContact = lerp(contactBase, saturate(max(erodedContact, innerRing * (0.45 + 0.55 * foamPattern))), _FoamDetailStrength);
       #else
       float shapedContact = contactBase;
       #endif
       ```
     - 保持 `contactContribution = shapedContact * _ContactFoam * lerp(0.25, 1.0, foamDetail)` 与 `finalFoam = saturate(surface.foam + contactContribution)`，并继续兼容 `_DEBUG_MODE_FOAMMASK`（R=waveFoam, G=contactContribution, B=finalFoam）。
     - **关闭 `_OCEAN_FOAM_DETAIL` 时**：编译产物与 `F003` 保持完全等价（零额外采样、零视觉偏移）。

### 4.2 `Assets/Editor/FFTOceanShaderGUI.cs`
- 在 `Foam & Contact` 分组中补充：`_UseFoamDetail`、`_FoamDetailTex`、`_FoamDetailTiling`、`_FoamDetailStrength`、`_FoamEdgeSoftness`、`_FoamFlowSpeed`。
- `_UseFoamDetail` 使用与 `_ReceiveShadows` 一致的自定义 `Toggle` 绘制（避免内置 `[Toggle(...)]` 绘制器与手动 `SyncKeywords` 冲突），在 `SyncKeywords(Material material)` 中同步 `_OCEAN_FOAM_DETAIL`（`material.GetFloat("_UseFoamDetail") >= 0.5f` 时开启，否则关闭）。
- 当 `_UseFoamDetail` 关闭时，仍可在折叠组内折叠/灰显细节参数或正常显示并提示启用开关，使用 `materialEditor.TexturePropertySingleLine` 或 `materialEditor.ShaderProperty`（严禁调用过时 API）。

### 4.3 `Assets/Editor/OceanFoamTextureGenerator.cs`（命名空间 `Water.Editor`）
- 提供确定性纯 C# 生成器，**100% 周期无缝（Torus 域取模距离）**：
  - `public static Texture2D GenerateSeamlessFoamTexture(int size = 512, int seed = 2026)`：
    - `size` 钳制至合法范围（如 `[32, 1024]`）；
    - **R 通道（海沫蕾丝网纹）**：2–3 层周期无缝 Worley Cellular 边距离（`F2 - F1`）经轻度周期 Domain Warp 扭曲后转为锐利网纹筋络（细丝亮、泡腔暗，兼顾大泡孔 ~10 格与中泡网 ~24 格），再做分位数/区间拉伸使直方图饱满（覆盖接近 `[0, 1]`，不过白也不全黑）；
    - **G 通道（细碎微泡颗粒）**：高频周期无缝 Worley / 泡点噪声（~44 格 + 88 格），用于打破平直边缘；
    - **B 通道**：`saturate(r * 0.7f + g * 0.3f)` 便于 Project 面板直观预览；**A = 1**；
    - 返回 `Texture2D(size, size, TextureFormat.RGBA32, mipChain: true, linear: true)`（`wrapMode = TextureWrapMode.Repeat`, `filterMode = FilterMode.Trilinear`）。
  - `public static string GenerateAndImportDefaultAsset(string assetPath = "Assets/Shader/Textures/OceanFoamDetail.png", int size = 512, int seed = 2026)`：
    - 自动创建父目录，写出 PNG 后调用 `AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceUpdate)`，通过 `AssetImporter.GetAtPath(assetPath) as TextureImporter` 设为：`textureType = TextureImporterType.Default`、`sRGBTexture = false`、`wrapMode = TextureWrapMode.Repeat`、`mipmapEnabled = true`、`filterMode = FilterMode.Trilinear`、`anisoLevel = 4`、`maxTextureSize = size`，并 `SaveAndReimport()`；返回 `assetPath`；注意 `finally` 中 `Object.DestroyImmediate(tex)` 防编辑器内存泄漏。
  - `[MenuItem("Tools/Water/Generate Procedural Foam Detail Texture")]` 调用 `GenerateAndImportDefaultAsset()` 并打印一条清晰日志。

### 4.4 自动化测试要求
- **`OceanShaderGuiAndKeywordEditModeTests.cs`**：补充验证新增 6 项泡沫属性、`_OCEAN_FOAM_DETAIL` 位于 `shader.keywordSpace`，以及 `FFTOceanShaderGUI.SyncKeywords` 在 `_UseFoamDetail = 0 / 1` 下的精确切换。
- **`Assets/Tests/EditMode/OceanFoamDetailEditModeTests.cs`**（归属 `Water.Tests.EditMode`）：
  1. `GenerateSeamlessFoamTexture_HasRichDynamicRangeAndPeriodicBorders`：
     - 调用 `OceanFoamTextureGenerator.GenerateSeamlessFoamTexture(128, 2026)`（在 `try/finally` 中 `Object.DestroyImmediate`）；
     - 断言尺寸为 `128×128`，R 与 G 通道均值处于合理区间（例如 `0.15 ~ 0.85`）、动态范围 `max - min > 0.5`（非纯白/纯黑退化图）；
     - 断言四边无缝连续性：比较第 `0` 列与第 `127` 列、第 `0` 行与第 `127` 行的平均绝对色差，应显著小于随机行/列差值或严格符合相邻纹素渐变阈值（且验证同种子两次生成逐像素完全一致，保证 100% 确定性！）。

## 5. Codex 提交门槛（Definition of Done）

- [ ] 改动严格落在允许列表内，`git status` 确认零 `.unity`/`.prefab`/`.mat`/`.asset`/`.png`/`.meta`/`.compute`/Runtime `.cs` 违规修改，未执行 `git commit`
- [ ] 运行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 256 --strict` 确认 **0 Error / 0 Warning**、无 UTF-8 BOM
- [ ] 离线编译全部 256 个片元变体（确认 `_OCEAN_FOAM_DETAIL` 关闭时与 `F003` 指令等价）及全部 C# 新增/修改文件零诊断
- [ ] 将改动清单、自查结果与 Stage B 装配/验收指引写入 `docs/exec-plans/active/EXECUTION_REPORT.md`（状态 `READY_FOR_REVIEW`）并交回写令牌
