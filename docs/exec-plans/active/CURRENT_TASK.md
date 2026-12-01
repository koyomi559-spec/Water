# CURRENT_TASK.md｜Unity 双 Agent 执行任务单（Stage A 派发 Codex · 已签发执行）

> 本任务单由 **Antigravity** 签发。**Codex** 在 Stage A 独持写令牌，须严格按本契约编写 HLSL / Shader / C# / EditMode 测试，完成后写回 `docs/exec-plans/active/EXECUTION_REPORT.md` 并交回写令牌。

## 1. 任务元信息

- **Feature ID**：`F006`
- **任务标题**：落地 5 项体积云/天气/ToD 预留接口、根除黑夜白沫自发光与新增 `OceanSpectrumPreset`（`BL-A04` + `BL-A05`）
- **分层阶段**：`pass1-logic`
- **里程碑标记（`is_milestone`）**：`true`（完成后触发里程碑插审与 **闸门 2**）— 理由：冻结 5 项跨系统渲染接口契约（全局大气/反射/云影/昼夜光比/雨滴钩子）与 `OceanSpectrumPreset` ScriptableObject Schema
- **视觉与试玩要求**：`requires_visual_review`: `true` ｜ `requires_playtest_gate`: `false` ｜ `probe_mode`: `editmode_simulate`
- **当前轮次**：`Round 1 / 2`
- **参考真相文件**：
  - `AGENTS.md`
  - `ARCHITECTURE.md`
  - `docs/design-docs/URP_14_API_CONTRACTS.md`
  - `docs/design-system/VISUAL_SPEC.md`
  - `docs/graphics-lab/SHADER_SPEC.md`

## 2. 本单目标（Goal）

1. 升级 `Assets/Shader/FFTOceanAtmosphere.hlsl` 与 `Assets/Shader/FFTOceanSky.shader`（**严禁 UTF-8 BOM**）：
   - 在 `FFTOceanAtmosphere.hlsl` 中落地全局大气/远雾接口（`_OceanGlobalAtmosphereWeight`、`_OceanGlobalHorizonColor`、`_OceanGlobalZenithColor`、`_OceanGlobalFogColor`、`_OceanGlobalFogDistance`、`_OceanGlobalAmbientScale`）及共享结构体与函数 `ResolveOceanAtmosphere`、`SampleAtmosphereSky`、`EvaluateAtmosphereFog`（同时保留 `OceanSkyGradient` 兼容）；
   - 当 `_OceanGlobalAtmosphereWeight == 0` 时零额外变体、精确回退至材质本地 `_HorizonColor` / `_ZenithColor` / `_FogDistance` 与 `ambientScale = 1.0`；
   - 更新 `FFTOceanSky.shader` 改用 `ResolveOceanAtmosphere` + `SampleAtmosphereSky`，确保海天全局大气同步切换。
2. 升级 `Assets/Shader/FFTOcean.shader`（**严禁 UTF-8 BOM**）：
   - **接口 1**：接入 `ResolveOceanAtmosphere`、`SampleAtmosphereSky`、`EvaluateAtmosphereFog`，并将 `atmosphere.ambientScale` 传入次表面环境散射与泡沫环境光；
   - **接口 2**：暴露 `_SkyProbeBlend`（默认 `0.32`）取代硬编码 `kSkyProbeBlend`；将 `EvaluateEnvironment` 重构为 `EvaluateOceanReflection`，并预留 `_UsePlanarReflection`（`#pragma shader_feature_local_fragment _OCEAN_PLANAR_REFLECTION`）、`_PlanarReflectionTex`、`_PlanarReflectionBlend`、`_PlanarReflectionDistortion`；
   - **接口 3**：新增 `half SampleCloudTransmittance(float3 positionWS)` 与 `#pragma shader_feature_local_fragment _OCEAN_CLOUD_SHADOW`（配套材质开关 `[Toggle(_OCEAN_CLOUD_SHADOW)] _UseCloudShadow` 与全局 `_OceanCloudShadowMap` / `_OceanCloudShadowMatrix` / `_OceanCloudShadowParams`），在 `EvaluateLitWater` 中汇总 `directVisibility = visibility * cloudVisibility`；关键字关闭时内联返回 `1.0h`，零运行时开销；
   - **接口 4**：废除硬编码 `kScatterInShadow` / `kFoamInShadow` / `kFoamNeutralLight`，暴露 `_ScatterShadowFloor`（`0.23`）、`_FoamShadowFloor`（`0.27`）、`_FoamAmbientTint`（`0.45`）、`_FoamSunDesaturation`（`0.35`）与 `_RainRippleStrength`（`0.0`）+ `EvaluateRainRippleSlope(...)`；泡沫采用直接光与 `ambientSH` 分离公式，确保 `sun.color = 0` 且 `ambientSH = 0` 时水体与白沫亮度严格归零，根除黑夜白沫自发光。
3. 更新 `Assets/Editor/FFTOceanShaderGUI.cs`：将新增材质属性编入分组并同步 `_OCEAN_PLANAR_REFLECTION` 与 `_OCEAN_CLOUD_SHADOW` 本地关键字。
4. **接口 5（`BL-A05`）**：新建 `Assets/Scripts/Ocean/OceanSpectrumPreset.cs`（`ScriptableObject`，命名空间 `Water.Ocean`）并在 `Assets/Scripts/FFTOceanSurface.cs` 增加可选 `[SerializeField] private OceanSpectrumPreset spectrumPreset;` 与 `BandWeights` 访问器，提供运行时平滑混合（仅插值 `BandWeights` 与材质天气参数，运行时绝不重算 $H_0(k)$）与按需全量应用接口，**严禁改名或破坏任何既有序列化字段**。
5. 新增/更新 EditMode 单元测试（`Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs` 及 `OceanSpectrumPresetEditModeTests.cs`）验证属性默认值、本地关键字同步、无全局控制器本地回退、夜间零光比白沫归零（可通过材质/GPU 渲染或指令/行为契约核验）与 `OceanSpectrumPreset` 应用及插值逻辑。

## 3. 范围、资产隔离与严禁触碰清单（Scope & Non-goals）

### 允许改动（Scope — 仅限 Shader/HLSL、C# 与测试）
- 修改：`Assets/Shader/FFTOceanAtmosphere.hlsl`
- 修改：`Assets/Shader/FFTOceanSky.shader`
- 修改：`Assets/Shader/FFTOcean.shader`
- 修改：`Assets/Editor/FFTOceanShaderGUI.cs`
- 修改：`Assets/Scripts/FFTOceanSurface.cs`
- 新增：`Assets/Scripts/Ocean/OceanSpectrumPreset.cs`
- 修改：`Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`
- 新增：`Assets/Tests/EditMode/OceanSpectrumPresetEditModeTests.cs`
- 写回：`docs/exec-plans/active/EXECUTION_REPORT.md`

### 严禁触碰（Non-goals & Unity 硬红线）
- **严禁手改任何 `.unity` / `.prefab` / `.mat` / `.asset` / `.meta` 文件**（包括不得手建 `OceanSpectrumPreset` 的 `.asset` 文件或修改 `Water_FFTOcean.mat`；所有资产创建与材质/场景核验由 Stage B Antigravity 在 EditMode 通过 `unityMCP` 完成）。
- **严禁执行 `git commit` 或 `git push`**。
- **严禁改动 `Assets/Shader/InitialSpectrum.compute`、`Assets/Scripts/InitialSpectrumGenerator.cs`（已有序列化结构保护）或其他学习示例 Shader（`Gerstner.shader`、`SunOfSines.shader`、`FFTOceanPreview.shader`）**。
- **严禁在 `Water.Runtime`（含 `OceanSpectrumPreset.cs` 与 `FFTOceanSurface.cs`）中无 `#if UNITY_EDITOR` 保护地 `using UnityEditor;`**。
- **严禁无 `[FormerlySerializedAs]` 裸改名 `FFTOceanSurface` 既有字段（`viewCamera`、`bands`、`bandWeights`、`rings`、`sectors`、`radius`）或修改既有 46 项 Shader 属性名与默认值**。
- **严禁在 `.shader` / `.hlsl` 文件头写入 UTF-8 BOM**。

## 4. 已核验 Unity API 与精确接口契约

### 4.1 `Assets/Shader/FFTOceanAtmosphere.hlsl`
- 全局变量（**严禁放入 `UnityPerMaterial` CBUFFER**，由 Phase B 全局控制器通过 `Shader.SetGlobal*` 驱动）：
  ```hlsl
  float _OceanGlobalAtmosphereWeight;
  half4 _OceanGlobalHorizonColor;
  half4 _OceanGlobalZenithColor;
  half4 _OceanGlobalFogColor;
  float _OceanGlobalFogDistance;
  float _OceanGlobalAmbientScale;
  ```
- 结构体与共享函数：
  ```hlsl
  struct OceanAtmosphere
  {
      half3 horizonColor;
      half3 zenithColor;
      half3 fogColor;
      float fogDistance;
      half ambientScale;
  };

  half3 OceanSkyGradient(float3 ray, half3 horizon, half3 zenith);

  OceanAtmosphere ResolveOceanAtmosphere(half3 localHorizon, half3 localZenith, float localFogDistance)
  {
      half weight = saturate((half)_OceanGlobalAtmosphereWeight);
      OceanAtmosphere atmo;
      atmo.horizonColor = lerp(localHorizon, _OceanGlobalHorizonColor.rgb, weight);
      atmo.zenithColor = lerp(localZenith, _OceanGlobalZenithColor.rgb, weight);
      atmo.fogColor = lerp(localHorizon, _OceanGlobalFogColor.rgb, weight);
      atmo.fogDistance = lerp(localFogDistance, max(1.0, _OceanGlobalFogDistance), (float)weight);
      atmo.ambientScale = lerp(1.0h, max(0.0h, (half)_OceanGlobalAmbientScale), weight);
      return atmo;
  }

  half3 SampleAtmosphereSky(float3 ray, OceanAtmosphere atmosphere)
  {
      return OceanSkyGradient(ray, atmosphere.horizonColor, atmosphere.zenithColor);
  }

  half3 EvaluateAtmosphereFog(half3 color, float distanceWS, OceanAtmosphere atmosphere)
  {
      float fogDistance = max(distanceWS / max(1.0, atmosphere.fogDistance), 1e-6);
      float fog = 1.0 - exp(-pow(fogDistance, 1.45));
      return lerp(color, atmosphere.fogColor, (half)fog);
  }
  ```
- 要求：不得引入任何新 `#pragma` 变体；当 `_OceanGlobalAtmosphereWeight == 0` 时所有字段精确等于本地值且 `ambientScale == 1.0h`。

### 4.2 `Assets/Shader/FFTOceanSky.shader`
- 在 `Frag` 中调用 `OceanAtmosphere atmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, 420.0);` 并以 `SampleAtmosphereSky(ray, atmosphere)` 替代直接调用 `OceanSkyGradient`；保持 `Properties` 与 `UnityPerMaterial` 原样兼容现有 `Sky_FFTOcean.mat`。

### 4.3 `Assets/Shader/FFTOcean.shader`
1. **Properties 新增（既有 46 项属性名称、类型与默认值 100% 保持不变）与 `UnityPerMaterial` CBUFFER**：
   - Lighting & Reflection：
     - `_ScatterShadowFloor ("Scatter Shadow Floor", Range(0, 1)) = 0.23`
     - `_SkyProbeBlend ("Sky / Probe Blend", Range(0, 1)) = 0.32`
   - Foam Lighting：
     - `_FoamShadowFloor ("Foam Shadow Floor", Range(0, 1)) = 0.27`
     - `_FoamAmbientTint ("Foam Ambient Tint", Range(0, 2)) = 0.45`
     - `_FoamSunDesaturation ("Foam Sun Desaturation", Range(0, 1)) = 0.35`
   - Future Hooks (Planar Reflection / Cloud Shadow / Rain)：
     - `[Toggle(_OCEAN_PLANAR_REFLECTION)] _UsePlanarReflection ("Enable Planar Reflection", Float) = 0`
     - `_PlanarReflectionTex ("Planar Reflection Texture", 2D) = "black" {}`
     - `_PlanarReflectionBlend ("Planar Reflection Blend", Range(0, 1)) = 1.0`
     - `_PlanarReflectionDistortion ("Planar Reflection Distortion", Range(0, 0.2)) = 0.04`
     - `[Toggle(_OCEAN_CLOUD_SHADOW)] _UseCloudShadow ("Enable Cloud Shadow", Float) = 0`
     - `_RainRippleStrength ("Rain Ripple Strength", Range(0, 1)) = 0.0`
   - **`UnityPerMaterial` CBUFFER** 必须完整覆盖上述所有非纹理标量/开关属性（含 `_UsePlanarReflection`、`_PlanarReflectionBlend`、`_PlanarReflectionDistortion`、`_UseCloudShadow`、`_RainRippleStrength`、`_SkyProbeBlend`、`_ScatterShadowFloor`、`_FoamShadowFloor`、`_FoamAmbientTint`、`_FoamSunDesaturation`，**不含** `_PlanarReflectionTex` 贴图对象本身，也不含全局 `_OceanCloudShadow*` / `_OceanGlobal*`）。
   - **Pragma 新增（仅局部片元变体）**：
     - `#pragma shader_feature_local_fragment _OCEAN_PLANAR_REFLECTION`
     - `#pragma shader_feature_local_fragment _OCEAN_CLOUD_SHADOW`
     （`UniversalForward` 理论本地变体总数：`512 × 2 × 2 = 2048`，静态审计口径 `--max-variants 2048 --strict`。）
2. **可插拔反射 `EvaluateOceanReflection`**：
   - `#if defined(_OCEAN_PLANAR_REFLECTION)` 下声明 `TEXTURE2D(_PlanarReflectionTex); SAMPLER(sampler_PlanarReflectionTex);`。
   - 重构 `EvaluateEnvironment` 为 `EvaluateOceanReflection(float3 normal, float3 view, float3 positionWS, float2 screenUV, float roughnessRoot, OceanAtmosphere atmosphere)`：
     - 天空渐变改用 `SampleAtmosphereSky(reflected, atmosphere)`；
     - 用 `saturate((half)_SkyProbeBlend)` 混合 `sky` 与 `probe`；
     - 仅在 `#if defined(_OCEAN_PLANAR_REFLECTION)` 时采样 `_PlanarReflectionTex`（`planarUV = saturate(screenUV + normal.xz * _PlanarReflectionDistortion)`）并按 `saturate((half)_PlanarReflectionBlend)` 混入；最后乘以 `_ReflectionStrength`。
3. **云影透射率钩子 `SampleCloudTransmittance`**：
   - `#if defined(_OCEAN_CLOUD_SHADOW)` 下声明全局（非 `UnityPerMaterial`）`TEXTURE2D(_OceanCloudShadowMap); SAMPLER(sampler_OceanCloudShadowMap); float4x4 _OceanCloudShadowMatrix; float4 _OceanCloudShadowParams;`。
   - `half SampleCloudTransmittance(float3 positionWS)`：当 `_OCEAN_CLOUD_SHADOW` 关闭时直接 `return 1.0h;`；开启时投影至 `_OceanCloudShadowMatrix`，越界返回 `1.0h`，否则采样 `_OceanCloudShadowMap.r` 并按 `saturate((half)_OceanCloudShadowParams.x)` 混合（兼顾 `#if UNITY_UV_STARTS_AT_TOP`）。
   - 在 `EvaluateLitWater` 中：`half cloudVisibility = SampleCloudTransmittance(input.positionWS); float directVisibility = visibility * cloudVisibility;`，统一驱动 `EvaluateScatter(..., directVisibility)`、`directSpecular = sun.color * specular * directVisibility` 与泡沫直射分量。
4. **昼夜/阴天阴影底亮、泡沫防自发光与雨滴钩子**：
   - 删除静态常量 `kScatterInShadow`、`kFoamInShadow`、`kFoamNeutralLight`、`kSkyProbeBlend`、`kFogExponent`（雾幂次已迁入 `FFTOceanAtmosphere.hlsl`）。
   - `EvaluateScatter`：
     - `scatter *= sun.color * lerp(_ScatterShadowFloor, 1.0, visibility);`
     - `return scatter + _ScatterColor.rgb * input.ambientSH * (_AmbientScatter * atmosphere.ambientScale);`
   - `litFoam`（严格按 `URP_14_API_CONTRACTS.md` §4.3）：
     ```hlsl
     float sunLum = Luminance(sun.color);
     float3 foamSunTint = lerp(sun.color, sunLum.xxx, _FoamSunDesaturation);
     float3 foamDirect = foamSunTint * lerp(_FoamShadowFloor, 1.0, nl * directVisibility);
     float3 foamAmbient = input.ambientSH * (_FoamAmbientTint * atmosphere.ambientScale);
     float3 litFoam = _FoamColor.rgb * (foamDirect + foamAmbient);
     ```
     保证 `sun.color == 0 && ambientSH == 0` 时 `litFoam == 0`！
   - `EvaluateRainRippleSlope(float2 worldXZ, float distanceWS)`：当 `_RainRippleStrength <= 0.0001` 时立即返回 `0.0`，否则叠加随距离衰减的轻微双频涟漪斜率至 `surface.slope`（与 `SampleOceanSurface` 返回前融合，不影响 `surface.slopeVariance` 为负）。

### 4.4 `Assets/Editor/FFTOceanShaderGUI.cs`
- 将 `_ScatterShadowFloor`、`_SkyProbeBlend` 纳入 `Lighting & Scatter`；
- 将 `_FoamShadowFloor`、`_FoamAmbientTint`、`_FoamSunDesaturation` 纳入 `Foam & Contact`；
- 在 `Distance & Horizon Fog` 之后、`Debug & Diagnostics` 之前新增分组 `"Future Hooks (Planar / Cloud / Rain)"`（默认可折叠），包含 `_UsePlanarReflection`、`_PlanarReflectionTex`、`_PlanarReflectionBlend`、`_PlanarReflectionDistortion`、`_UseCloudShadow`、`_RainRippleStrength`；
- `_PlanarReflectionTex` 用 `editor.TexturePropertySingleLine(...)` 绘制；`_UsePlanarReflection` 与 `_UseCloudShadow` 走与 `_UseFoamDetail` / `_UseRefraction` 一致的自定义 `EditorGUI.Toggle` 路径，并在 `SyncKeywords` 中按 `>= 0.5f` 同步 `_OCEAN_PLANAR_REFLECTION` 与 `_OCEAN_CLOUD_SHADOW`。

### 4.5 `OceanSpectrumPreset` 与 `FFTOceanSurface`（`BL-A05`）
- 新建 `Assets/Scripts/Ocean/OceanSpectrumPreset.cs`（命名空间 `Water.Ocean`）：
  - `[CreateAssetMenu(fileName = "OceanSpectrumPreset", menuName = "Water/Ocean Spectrum Preset")]`
  - 定义 `[Serializable] public struct BandSettings`（`lengthScale`、`waveSharpness`、`foamBias`、`foamPower`、`foamAdd`、`foamDecayRate`）及 `CreateDefault()` 工厂或合理默认值（默认对应当前 `FFTOcean.unity` 4 波段基线：`256 / 91 / 23 / 5.3 m`）。
  - 字段：`bandWeights`（`Vector4.one`）、`useWindSpectrum`（`true`）、`primaryWind`、`secondaryWind`、`bandBlend`（`0.16f`）、`bands`（长度固定 4 的 `BandSettings[]`）、以及天气配套材质建议值（`foamOpacity = 0.78f`、`normalStrength = 1.35f`、`rainRippleStrength = 0f`、`fogDistance = 360f`）。
  - 定义 `public readonly struct RuntimeBlendState`（含 `Vector4 BandWeights`、`float FoamOpacity`、`float NormalStrength`、`float RainRippleStrength`、`float FogDistance`）：
    - `public static RuntimeBlendState EvaluateBlend(OceanSpectrumPreset from, OceanSpectrumPreset to, float t)`：对 `t` 做 `Mathf.Clamp01`，线性插值 `bandWeights`（钳位非负）及 4 项材质参数（对 null 做安全回退）。
    - `public static void ApplyRuntimeBlend(FFTOceanSurface surface, OceanSpectrumPreset from, OceanSpectrumPreset to, float t, Material oceanMaterial = null)`：仅更新 `surface.BandWeights` 并调用 `surface.RefreshSurfaceNow()`（可选更新 `oceanMaterial` 对应材质属性），**运行时绝不调用 `InitialSpectrumGenerator.Generate()` 重算 $H_0(k)$**。
    - `public void ApplyToSurface(FFTOceanSurface surface, Material oceanMaterial = null, bool applyBandGenerators = false)`：默认仅应用 `BandWeights` 与材质参数；仅当显式传入 `applyBandGenerators = true`（初始化/EditMode 预设切换）时同步 4 个波段的风谱与泡沫参数并标记/触发重建。
- 修改 `Assets/Scripts/FFTOceanSurface.cs`：
  - 新增可选 `[SerializeField] private OceanSpectrumPreset spectrumPreset;`（默认 `null`，保留全部既有序列化字段名不变）；
  - 暴露 `public OceanSpectrumPreset SpectrumPreset { get => spectrumPreset; set => spectrumPreset = value; }` 与 `public Vector4 BandWeights { get => bandWeights; set => SetBandWeights(value); }`；
  - 若 `spectrumPreset != null`，在 `OnEnable` 或 `UpdateBandBindings` 仅使用其 `bandWeights`（或当 `spectrumPreset == null` 时 100% 沿用组件自身序列化的 `bandWeights`）。

### 4.6 自动化测试要求
- 更新 `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`：
  - 核验新增 11 项 Shader 属性存在及默认值、`_OCEAN_PLANAR_REFLECTION` 与 `_OCEAN_CLOUD_SHADOW` 位于 `shader.keywordSpace` 且非 overridable；
  - 核验 `FFTOceanShaderGUI.SyncKeywords` 在 `0 / 0.49 / 0.5 / 1` 下正确切换 `_OCEAN_PLANAR_REFLECTION` 与 `_OCEAN_CLOUD_SHADOW`。
- 新增 `Assets/Tests/EditMode/OceanSpectrumPresetEditModeTests.cs`：
  - 验证 `OceanSpectrumPreset.EvaluateBlend` 在 `t = 0 / 0.5 / 1` 与越界 `t = -1 / 2` 下的夹紧与插值正确性（含负数权重钳位）；
  - 验证 `OceanSpectrumPreset.ApplyRuntimeBlend` 正确更新 `FFTOceanSurface.BandWeights`（及临时测试 `Material` 属性）且不会触发或强改 `InitialSpectrumGenerator` 的 `HasSpectrum` / 重算 $H_0(k)$；
  - 验证 `FFTOceanSurface` 在 `spectrumPreset == null` 时完整保留自身序列化 `BandWeights`。

## 5. Codex 提交门槛（Definition of Done）

- [ ] 改动严格落在允许列表内，`git status` 确认零 `.unity`/`.prefab`/`.mat`/`.asset`/`.meta`/`.compute` 违规修改，未执行 `git commit`
- [ ] 运行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 2048 --strict` 确认 **0 Error / 0 Warning**、无 UTF-8 BOM
- [ ] 离线编译 `FFTOcean.shader`（含代表性关键字组合与 `_OCEAN_PLANAR_REFLECTION` / `_OCEAN_CLOUD_SHADOW` / 夜间零光比路径）与 `FFTOceanSky.shader` 无 D3D11 编译错误/警告；核验关闭 `_OCEAN_PLANAR_REFLECTION`、`_OCEAN_CLOUD_SHADOW` 且 `_OceanGlobalAtmosphereWeight = 0`、`_RainRippleStrength = 0` 时零多余纹理采样
- [ ] C# 离线编译（`Water.Runtime`、`Water.Editor`、`Water.Tests.EditMode`）零警告零错误，将改动清单、自查结果与 Stage B 装配/验证指引写入 `docs/exec-plans/active/EXECUTION_REPORT.md`（状态 `READY_FOR_REVIEW`）并交回写令牌
