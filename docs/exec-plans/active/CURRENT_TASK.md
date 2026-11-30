# CURRENT_TASK.md｜Unity 双 Agent 执行任务单（Stage A 派发 Codex · 已签发执行）

> 本任务单由 **Antigravity（Neon 主窗口）** 签发。**Codex** 在 Stage A 独持写令牌，须严格按本契约编写 Shader、自定义 `ShaderGUI` 与 EditMode 单元测试，完成后写回 `docs/exec-plans/active/EXECUTION_REPORT.md` 并交回写令牌。

## 1. 任务元信息

- **Feature ID**：`F005`
- **任务标题**：接入 `_CameraOpaqueTexture` 实现浅水折射、前景深度防渗色与 Beer-Lambert 深度吸收（`BL-A03`）
- **分层阶段**：`pass1-logic`
- **里程碑标记（`is_milestone`）**：`true`（完成后触发 Neon 里程碑插审与 **闸门 2**）— 理由：接入 URP `_CameraOpaqueTexture`，需 Stage B 在 EditMode 开启相机级 `RequiresOpaqueTexture` 并核验 `OpaqueDownsampling` 与前景防渗色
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
   - 引入 URP 14.0.12 已核验头文件 `#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"`；
   - 在本地片元关键字 `#pragma shader_feature_local_fragment _OCEAN_REFRACTION` 下实现法线扰动 UV 折射、二次深度采样**前景防渗色回退**（杜绝水面上方航标渗入水体）与 **Beer-Lambert 深度吸收**（浅水清透见水下航标并呈现红光先吸收的蓝绿水色，深海与天空盒背景自动收敛为既有深海体散射）；
   - 关闭 `_OCEAN_REFRACTION` 时**零额外采样、零运行时开销**，与 `F004` 基线逐字节指令等价；
   - 完善 `_DEBUG_MODE_REFRACTIONDEPTH` 调试视图，按 `_RefractionDepthScale` 归一化展示防渗色后的安全水深。
2. 更新 `Assets/Editor/FFTOceanShaderGUI.cs`：新增 `Shallow Refraction` 折叠分组，自定义绘制 `_UseRefraction` 开关并在 `SyncKeywords` 中精确同步 `_OCEAN_REFRACTION`。
3. 更新 `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`：覆盖新增 4 项折射属性、默认关闭、`_OCEAN_REFRACTION` 本地关键字空间与 `0 / 0.49 / 0.5 / 1` 同步断言。

## 3. 范围、资产隔离与严禁触碰清单（Scope & Non-goals）

### 允许改动（Scope — 仅限 Shader、Editor GUI 与 EditMode 测试）
- 修改：`Assets/Shader/FFTOcean.shader`
- 修改：`Assets/Editor/FFTOceanShaderGUI.cs`
- 修改：`Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`
- 写回：`docs/exec-plans/active/EXECUTION_REPORT.md`

### 严禁触碰（Non-goals & Unity 硬红线）
- **严禁手改任何 `.unity` / `.prefab` / `.mat` / `.asset` / `.meta` 文件**（主相机 `RequiresOpaqueTexture`、`URP-HighFidelity.asset` 检查与 `Water_FFTOcean.mat` 启用开关统一由 Stage B Antigravity 在 EditMode 通过 `unityMCP` 完成）。
- **严禁执行 `git commit` 或 `git push`**。
- **严禁改动 `Assets/Shader/InitialSpectrum.compute`、`Assets/Shader/FFTOceanAtmosphere.hlsl`、`Assets/Shader/FFTOceanSky.shader` 或 `Assets/Scripts/` 下任何运行时 C# 文件**。
- **严禁在 `.shader` 文件头写入 UTF-8 BOM**。

## 4. 已核验 URP 14.0.12 API 与数学契约

### 4.1 已核验 HLSL Include
- `#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"`
  - 提供：`float3 SampleSceneColor(float2 uv)`（内部已调用 `UnityStereoTransformScreenSpaceTex(uv)`，无需手动二次变换）。
- 已有 `#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"`
  - 提供：`float SampleSceneDepth(float2 uv)`。

### 4.2 `Assets/Shader/FFTOcean.shader` 精确契约
1. **Properties 新增与 `UnityPerMaterial` CBUFFER**：
   - Properties（紧接泡沫属性之后，保持既有全部 42 项属性名与默认值 100% 不变）：
     - `[Toggle(_OCEAN_REFRACTION)] _UseRefraction ("Enable Shallow Refraction", Float) = 0`
     - `_RefractionStrength ("Refraction Distortion", Range(0, 0.15)) = 0.035`
     - `_RefractionDepthScale ("Refraction Clarity Depth (m)", Range(0.2, 20)) = 4.5`
     - `_RefractionAbsorption ("Depth Absorption (RGB)", Color) = (0.42, 0.16, 0.08, 1)`
   - `CBUFFER_START(UnityPerMaterial)` 新增：
     `float4 _RefractionAbsorption;`
     `float _UseRefraction, _RefractionStrength, _RefractionDepthScale;`
   - Pragma 新增：
     `#pragma shader_feature_local_fragment _OCEAN_REFRACTION`
     （此时 `UniversalForward` 理论本地变体数为 `256 × 2 = 512`，静态审计口径为 `--max-variants 512 --strict`；未开启的本地关键字在发布构建自动裁剪。）
2. **浅水折射、前景防渗色与 Beer-Lambert 深度吸收（全部受 `#if defined(_OCEAN_REFRACTION)` 保护）**：
   - 复用 `Frag` 既有的一次 `sceneDepth = LinearEyeDepth(SampleSceneDepth(screenUV), _ZBufferParams)` 与 `depthGap = sceneDepth - input.viewDepth`：
     ```hlsl
     bool rawValidDepth = (depthGap > 0.002) && (sceneDepth < 0.999 * _ProjectionParams.z);
     float rawWaterDepth = rawValidDepth ? depthGap : 0.0;
     ```
   - 当 `_OCEAN_REFRACTION` 开启时，计算折射扰动与前景深度防渗色：
     ```hlsl
     #if defined(_OCEAN_REFRACTION)
     float2 refractOffset = surface.slope * (_RefractionStrength * saturate(rawWaterDepth / 1.5));
     float2 refractedUV = saturate(screenUV + refractOffset);
     float refractedSceneDepth = LinearEyeDepth(SampleSceneDepth(refractedUV), _ZBufferParams);
     float refractedGap = refractedSceneDepth - input.viewDepth;
     bool validRefract = (refractedGap > 0.002) && (refractedSceneDepth < 0.999 * _ProjectionParams.z);
     float2 safeUV = validRefract ? refractedUV : screenUV;
     float safeDepth = validRefract ? refractedGap : rawWaterDepth;
     float validMask = (validRefract || rawValidDepth) ? 1.0 : 0.0;

     float normalizedDepth = safeDepth / max(0.2, _RefractionDepthScale);
     half3 transmittance = exp(-normalizedDepth * (_RefractionAbsorption.rgb * 4.0 + 0.5)) * validMask;
     float3 refractedColor = SampleSceneColor(safeUV);
     #endif
     ```
   - 在 `EvaluateLitWater` 中将水下折射与水体散射按能量守恒混合（关闭 `_OCEAN_REFRACTION` 时 `underwater = scatter`，与 `F004` 完全一致）：
     ```hlsl
     #if defined(_OCEAN_REFRACTION)
     float3 underwater = refractedColor * transmittance + scatter * (1.0 - transmittance);
     #else
     float3 underwater = scatter;
     #endif
     float3 water = (1.0 - fresnel) * underwater + fresnel * environment + directSpecular;
     ```
   - 注意性能边界：当 `_OCEAN_REFRACTION` 关闭时，**绝不调用 `SampleSceneColor` 或第二次 `SampleSceneDepth`**。
   - **完善 `_DEBUG_MODE_REFRACTIONDEPTH`**：
     - 当 `_OCEAN_REFRACTION` 开启时：`validMask > 0.5 ? half4(saturate(safeDepth / max(0.2, _RefractionDepthScale)).xxx, 1.0) : half4(0.0, 0.05, 0.12, 1.0)`；
     - 当 `_OCEAN_REFRACTION` 关闭时：`rawValidDepth ? half4(saturate(depthGap / max(0.2, _RefractionDepthScale)).xxx, 1.0) : half4(0.0, 0.05, 0.12, 1.0)`。

### 4.3 `Assets/Editor/FFTOceanShaderGUI.cs`
- 在 `Foam & Contact` 与 `Distance & Horizon Fog` 之间新增折叠分组 `"Shallow Refraction"`，包含：`_UseRefraction`、`_RefractionStrength`、`_RefractionDepthScale`、`_RefractionAbsorption`。
- `_UseRefraction` 采用与 `_ReceiveShadows` / `_UseFoamDetail` 一致的自定义 `Toggle` 绘制；在 `SyncKeywords(Material material)` 中按 `>= 0.5f` 同步本地关键字 `_OCEAN_REFRACTION`。

### 4.4 自动化测试要求
- 更新 `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`：
  - 验证新增 4 项折射属性存在及默认值（`_UseRefraction = 0`、`_RefractionStrength = 0.035`、`_RefractionDepthScale = 4.5`、`_RefractionAbsorption = (0.42, 0.16, 0.08, 1)`）；
  - 验证 `_OCEAN_REFRACTION` 位于 `shader.keywordSpace` 且非 overridable；
  - 验证 `FFTOceanShaderGUI.SyncKeywords` 在 `_UseRefraction = 0 / 0.49 / 0.5 / 1` 下的精确切换。

## 5. Codex 提交门槛（Definition of Done）

- [ ] 改动严格落在允许列表内，`git status` 确认零 `.unity`/`.prefab`/`.mat`/`.asset`/`.meta`/`.compute`/Runtime `.cs` 违规修改，未执行 `git commit`
- [ ] 运行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 512 --strict` 确认 **0 Error / 0 Warning**、无 UTF-8 BOM
- [ ] 离线编译全部 512 个 D3D11 片元组合无诊断，且关闭 `_OCEAN_REFRACTION` 时的 256 个片元组合与 `F004` 基线（`4effccb`）指令等价（仅 `_DEBUG_MODE_REFRACTIONDEPTH` 使用 `_RefractionDepthScale` 替代硬编码 6.0 除外）
- [ ] C# 离线编译零警告零错误，将改动清单、自查结果与 Stage B 装配指引写入 `docs/exec-plans/active/EXECUTION_REPORT.md`（状态 `READY_FOR_REVIEW`）并交回写令牌
