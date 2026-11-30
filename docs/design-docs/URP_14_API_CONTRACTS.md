# URP 14.0.12 已核验 API 清单与 Phase A 技术契约

> **核验日期**：2026-11-28 ｜ **核验环境**：Unity `2022.3.62f3c1` / URP `14.0.12` / 实例 `Water@4c3c902307b0684c`
> **核验手段**：`unity_reflect`（类型/成员反射）+ `unity_docs`（2022.3 & URP 14.0 官方文档）+ `Library/PackageCache/com.unity.render-pipelines.universal@14.0.12/ShaderLibrary/` 源码实查 + `manage_asset(search, Shader)`。
> **用途**：阶段 4 直接摘入 `CURRENT_TASK.md`，供 Codex 照抄精确命名空间与签名，严禁凭记忆猜写表外 API。

---

## 1. 工程现有 Shader 资产实查清单

经 `manage_asset(action="search", path="Assets", filter_type="Shader", generate_preview=false)` 核实，当前工程内真实存在的 `.shader` 资产如下：

| 资产路径 | Shader 名 | 管线状态 |
| :--- | :--- | :--- |
| `Assets/Shader/FFTOcean.shader` | `Water/FFT Ocean` | 主四波段 URP 海洋着色器（`Queue="Transparent-50"`） |
| `Assets/Shader/FFTOceanSky.shader` | `Water/FFT Ocean Sky` | 程序化天空盒（共用 `FFTOceanAtmosphere.hlsl`） |
| `Assets/Shader/FFTOceanPreview.shader` | `Water/FFT Ocean Preview` | 单层 FFT 调试预览着色器 |
| `Assets/Shader/Gerstner.shader` | `Water/Gerstner` | 学习示例（不动） |
| `Assets/Shader/SunOfSines.shader` | `Water/Sum of Sines` | 学习示例（不动） |

---

## 2. 已核验 C# API 清单（`unity_reflect` + `unity_docs` 实盘确认）

### 2.1 相机渲染回调（`FFTOceanSurface` 迁移）

| API | 已核验完整签名与命名空间 | 工程使用注意 |
| :--- | :--- | :--- |
| `RenderPipelineManager.beginCameraRendering` | `UnityEngine.Rendering.RenderPipelineManager.beginCameraRendering`<br>类型：`static event Action<ScriptableRenderContext, Camera>` | 在 `OnEnable` 订阅、`OnDisable` 退订；回调内跳过 `CameraType.Preview`；统一只跟随 Game 主相机（`viewCamera != null ? viewCamera : Camera.main`），便于在 SceneView 自由俯视观察海面径向网格跟随效果 |

### 2.2 URP OpaqueTexture 与 DepthTexture 控制（浅水折射）

| API | 已核验完整签名与命名空间 | 工程使用注意 |
| :--- | :--- | :--- |
| `UniversalAdditionalCameraData.requiresColorOption` | `UnityEngine.Rendering.Universal.UniversalAdditionalCameraData`<br>属性：`CameraOverrideOption requiresColorOption { get; set; }` | `CameraOverrideOption` 枚举值：`Off`, `On`, `UsePipelineSettings`；推荐使用相机级 `On` 开启主相机 OpaqueTexture，避免污染无关场景 |
| `UniversalAdditionalCameraData.requiresColorTexture` | 同上；属性：`bool requiresColorTexture { get; set; }` | 读写便捷属性 |
| `UniversalRenderPipelineAsset.supportsCameraOpaqueTexture` | `UnityEngine.Rendering.Universal.UniversalRenderPipelineAsset`<br>属性：`bool supportsCameraOpaqueTexture` | 当前 `URP-HighFidelity.asset` 为 `m_RequireOpaqueTexture: 0`、`m_OpaqueDownsampling: 1` |
| `UniversalRenderPipelineAsset.opaqueDownsampling` | 同上；枚举 `UnityEngine.Rendering.Universal.Downsampling` | 枚举值：`None`, `_2xBilinear`, `_4xBox`, `_4xBilinear`；若浅水折射下航标轮廓因 2x 降采样偏糊，F005 闸门 2 可评估设为 `None` |

### 2.3 Shader 关键字、Custom `ShaderGUI` 与 `ScriptableObject`

| API | 已核验完整签名与命名空间 | 工程使用注意 |
| :--- | :--- | :--- |
| `Shader.keywordSpace` | `UnityEngine.Shader.keywordSpace`（返回 `UnityEngine.Rendering.LocalKeywordSpace`） | 用 `shader.keywordSpace.FindKeyword(string)` 获取 `LocalKeyword`，先判 `keyword.isValid` 再设置 |
| `Material.SetKeyword` | `void UnityEngine.Material.SetKeyword(in LocalKeyword keyword, bool value)`（反射签名 `ref LocalKeyword`） | 零字符串 GC 切换材质本地关键字 |
| `GlobalKeyword.Create` & `Shader.SetKeyword` | `UnityEngine.Rendering.GlobalKeyword.Create(string)`<br>`static void UnityEngine.Shader.SetKeyword(in GlobalKeyword keyword, bool value)` | 若未来 Phase B 需全局关键字控制云影/大气时使用 |
| `ShaderGUI` | `abstract class UnityEditor.ShaderGUI`（程序集 `UnityEditor.CoreModule`）<br>`public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)`<br>`public override void ValidateMaterial(Material material)`<br>`protected static MaterialProperty FindProperty(string propertyName, MaterialProperty[] properties, bool propertyIsMandatory)` | `FFTOceanShaderGUI` 放在 `Assets/Editor/`（`Water.Editor.asmdef`）；绘图一律用 `materialEditor.ShaderProperty(MaterialProperty, GUIContent)` 与 `materialEditor.TexturePropertySingleLine(...)`，**避免已过时的 `FloatProperty` / `ColorProperty` / `RangeProperty`** |
| `ScriptableObject` | `UnityEngine.ScriptableObject` + `[CreateAssetMenu(fileName = ..., menuName = "Water/...")]` | 用于 `OceanSpectrumPreset`（`F006`），数据资产统一由 Stage B Antigravity 在 EditMode 创建 |

### 2.4 URP Rendering Debugger 与 Phase B 体积云扩展点

| API | 已核验完整签名与命名空间 | 工程使用注意 |
| :--- | :--- | :--- |
| `DebugManager.instance.GetPanel` | `UnityEngine.Rendering.DebugManager`（`Unity.RenderPipelines.Core.Runtime`）<br>`DebugUI.Panel GetPanel(string displayName, bool createIfNull = false, int groupIndex = 0, bool overrideIfExist = false)` | Phase A 仅保留兼容边界，不强绑 `DEBUG_DISPLAY` 变体；按需在 Phase B 注册 `"Water"` 运行时调试面板 |
| `ScriptableRendererFeature` | `UnityEngine.Rendering.Universal.ScriptableRendererFeature`（`Create`, `AddRenderPasses`, `SetupRenderPasses`, `Dispose`） | Phase B 体积云 Feature 的标准基类（URP 14.0.12 非 RenderGraph 路径） |
| `RenderPassEvent` | `UnityEngine.Rendering.Universal.RenderPassEvent` | 关键排序点：`BeforeRenderingOpaques`（云影图 `_OceanCloudShadowMap`）、`AfterRenderingSkybox` / `BeforeRenderingTransparents`（背景体积云，早于海面 `Queue="Transparent-50"`） |

- **Test Framework `.asmdef`（Unity 2022.3 + `com.unity.test-framework` 1.1.33 实测修正）**：
  - 使用显式 `"references": ["UnityEngine.TestRunner", "UnityEditor.TestRunner"]` + `"overrideReferences": true` + `"precompiledReferences": ["nunit.framework.dll"]` + `"defineConstraints": ["UNITY_INCLUDE_TESTS"]`；
  - **严禁同时保留旧字段 `"optionalUnityReferences": ["TestAssemblies"]`**，否则 Unity 2022.3 导入器会报 `Assembly has duplicate references: UnityEngine.TestRunner,UnityEditor.TestRunner`。

---

## 3. 已核验 URP 14.0.12 HLSL Include 与宏契约

实盘读取 `Library/PackageCache/com.unity.render-pipelines.universal@14.0.12/ShaderLibrary/` 核验如下：

1. **深度纹理（`DeclareDepthTexture.hlsl`）**：
   - `#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"`
   - 提供：`SampleSceneDepth(float2 uv)`（已封装 `UnityStereoTransformScreenSpaceTex`）、`LoadSceneDepth(uint2 uv)`。
2. **不透明颜色纹理（`DeclareOpaqueTexture.hlsl`）**：
   - `#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"`
   - 提供：`TEXTURE2D_X(_CameraOpaqueTexture)`、`SampleSceneColor(float2 uv)`（已封装 `UnityStereoTransformScreenSpaceTex`）、`LoadSceneColor(uint2 uv)`。
3. **主光阴影与 `_RECEIVE_SHADOWS_OFF`（`Shadows.hlsl` L12-L19）**：
   - URP `Shadows.hlsl` 原生检查 `#if !defined(_RECEIVE_SHADOWS_OFF)` 来决定是否定义 `MAIN_LIGHT_CALCULATE_SHADOWS`。
   - 配合 `#define _SURFACE_TYPE_TRANSPARENT 1`（已在 `FFTOcean.shader` 中定义），在 `FFTOcean.shader` 增加：
     - Properties：`[ToggleOff] _ReceiveShadows ("Receive Shadows", Float) = 1.0`
     - Pragma：`#pragma shader_feature_local_fragment _RECEIVE_SHADOWS_OFF`
   - 当材质关闭 `Receive Shadows` 时，`GetMainLight(shadowCoord)` 自动跳过阴影采样并令 `shadowAttenuation = 1.0h`。

---

## 4. Phase A 精确数学与 Shader 通道契约

### 4.1 `_SlopeAndJacobian` 通道更新契约（`F003` / `BL-A01`）
- **Compute 写入（`InitialSpectrum.compute` → `CS_AssembleOceanMaps`）**：
  ```hlsl
  float2 slope = heightSlope / max(0.25f, 1.0f + scaledHorizontalGradient);
  float slopeSecondMoment = min(dot(slope, slope), 16.0f);
  _SlopeAndJacobian[id.xy] = float4(slope, slopeSecondMoment, foam);
  ```
- **片元 LEAN/Toksvig 能量守恒方差（`FFTOcean.shader`）**：
  - 对 4 个波段 $i \in \{0,1,2,3\}$，设采样原始值为 `raw_i = SAMPLE_TEXTURE2D(_OceanSlope_i, ...)`，权重 $w_i = \text{\_BandWeight}[i]$，距离法线衰减因子 $f = \exp(-\text{distanceWS} / \max(1.0, \text{\_DetailDistance}))$：
  - 每波段未解析坡度方差（同时覆盖 Mip 滤波损失与 `detailFade` 压平转移，且在近景 Mip 0 / $f=1$ 时精确为 0）：
    $$v_i = w_i^2 \cdot \max\Big(0,\; \text{raw}_i.\text{b} - f^2 \cdot \text{dot}(\text{raw}_i.\text{rg}, \text{raw}_i.\text{rg})\Big)$$
  - 总未解析方差与有效粗糙度：
    $$\sigma_{\text{unresolved}}^2 = (v_0 + v_1 + v_2 + v_3) \cdot \text{\_NormalStrength}^2$$
    $$\alpha_{\text{eff}} = \sqrt{\text{clamp}\Big(\alpha_{\text{base}}^2 + \text{\_VarianceRoughnessStrength} \cdot \sigma_{\text{unresolved}}^2,\; 0.04^2,\; 1.0\Big)}$$
  - 其中 $\alpha_{\text{base}} = \text{clamp}(\text{\_Roughness} + \text{foam} \cdot \text{\_FoamRoughness}, 0.04, 1.0)$；`_VarianceRoughnessStrength` 暴露于 `UnityPerMaterial`（默认 `1.0`，范围 `0 ~ 2`）。

### 4.2 浅水折射与深度防渗色契约（`F005` / `BL-A03`）
- Pragma：`#pragma shader_feature_local_fragment _OCEAN_REFRACTION`
- `UnityPerMaterial` 属性：
  - `_RefractionStrength ("Refraction Distortion", Range(0, 0.15)) = 0.035`
  - `_RefractionDepthScale ("Refraction Clarity Depth (m)", Range(0.2, 20)) = 4.5`
  - `_RefractionAbsorption ("Depth Absorption (RGB)", Color) = (0.42, 0.16, 0.08, 1)`（红光吸收最快，蓝绿穿透更深）
- 防渗色判定：
  ```hlsl
  float2 refractOffset = surface.slope * (_RefractionStrength * saturate(rawWaterDepth / 1.5));
  float2 refractedUV = saturate(screenUV + refractOffset);
  float refractedSceneDepth = LinearEyeDepth(SampleSceneDepth(refractedUV), _ZBufferParams);
  float refractedGap = refractedSceneDepth - input.viewDepth;
  bool validRefract = (refractedGap > 0.002) && (refractedSceneDepth < 0.999 * _ProjectionParams.z);
  float2 safeUV = validRefract ? refractedUV : screenUV;
  float safeDepth = validRefract ? refractedGap : max(0.0, rawWaterDepth);
  ```
- Beer-Lambert 透射与散射合成：
  ```hlsl
  half3 transmittance = exp(-safeDepth * (_RefractionAbsorption.rgb / max(0.2, _RefractionDepthScale)));
  // 若目标像素为天空盒远裁剪面，透射率归零（纯深海散射，零穿帮）
  transmittance *= validDepthMask;
  float3 underwater = SampleSceneColor(safeUV) * transmittance + scatter * (1.0 - transmittance);
  ```

### 4.3 昼夜/阴天泡沫与阴影底亮防自发光契约（`F006` / `BL-A04`）
- 废除旧式 `lerp(kFoamNeutralLight, 1.0, sun.color)`（该式在 `sun.color == 0` 的夜晚会残留 `0.62` 常量造成白沫自发光）。
- 新物理光照公式：
  ```hlsl
  float sunLum = Luminance(sun.color);
  float3 foamSunTint = lerp(sun.color, sunLum.xxx, _FoamSunDesaturation);
  float3 foamDirect = foamSunTint * lerp(_FoamShadowFloor, 1.0, nl * directVisibility);
  float3 foamAmbient = input.ambientSH * (_FoamAmbientTint * atmosphereAmbientScale);
  float3 litFoam = _FoamColor.rgb * (foamDirect + foamAmbient);
  ```
- 性质验证：当夜间 `sun.color == 0` 且 `ambientSH == 0` 时，`litFoam == 0`（严格无自发光）；正午强光时由 `foamDirect + foamAmbient` 维持干净通透白沫；阴天/蓝调时刻平滑受天光 `ambientSH` 主导。

### 4.4 `_DEBUG_MODE` 关键字枚举契约（`F002` / `BL-A00`）
- Property：
  `[KeywordEnum(None, WorldNormal, SlopeVariance, FoamMask, ScatterSplit, Specular, RefractionDepth, BandLOD)] _DebugMode ("Debug View", Float) = 0`
- Pragma：
  `#pragma shader_feature_local_fragment _ _DEBUG_MODE_WORLDNORMAL _DEBUG_MODE_SLOPEVARIANCE _DEBUG_MODE_FOAMMASK _DEBUG_MODE_SCATTERSPLIT _DEBUG_MODE_SPECULAR _DEBUG_MODE_REFRACTIONDEPTH _DEBUG_MODE_BANDLOD`
- 各视图输出定义：
  - `WorldNormal`：`normal * 0.5 + 0.5`
  - `SlopeVariance`：热力灰度/伪彩显示 `saturate(slopeVariance * 4.0)`（`F002` 先占位输出 `0`，`F003` 填入真实方差）
  - `FoamMask`：`float3(waveFoam, contactFoam, finalFoam)`（RGB 分通道同时定位波浪白沫与接触泡沫）
  - `ScatterSplit`：纯次表面散射 `scatter`（检查波峰青绿与深海体散射）
  - `Specular`：纯太阳直接镜面高光 `sun.color * specular * directVisibility`
  - `RefractionDepth`：归一化浅水深度 `saturate(waterDepth / max(0.2, _RefractionDepthScale))`（未命中有效水底显示蓝黑）
  - `BandLOD`：顶点/片元估算的 Band 0~3 Mip/细节衰减热力分布（`float3(detailFade, displacementFade, mipNorm)`）
