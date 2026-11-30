# ARCHITECTURE.md｜Water（FFTOcean）Unity URP 工程架构与接口契约

> **状态**：`FROZEN（闸门 1 已确认）` ｜ **架构负责人**：Antigravity（Neon）
> **引擎基线**：Unity `2022.3.62f3c1` ｜ URP `14.0.12` ｜ Windows `D3D11` ｜ Color Space `Linear`
> **关联文档**：[AGENTS.md](./AGENTS.md) · [VISUAL_SPEC.md](./docs/design-system/VISUAL_SPEC.md) · [SHADER_SPEC.md](./docs/graphics-lab/SHADER_SPEC.md) · [URP_14_API_CONTRACTS.md](./docs/design-docs/URP_14_API_CONTRACTS.md) · [feature_list.json](./docs/exec-plans/active/feature_list.json)

---

## 1. 架构目标与分期边界

本架构服务于 **Phase A（写实海洋升级 + 5 项体积云/天气/ToD 预留接口）**，并保证向后平滑承接 **Phase B（ToD/天气/体积云）** 与 **Track B（`gpu-perf-lab` 单变量 GPU 性能优化）**：

1. **零断引用渐进演进**：在不搬移现有脚本路径、不改名既有已序列化组件类名与字段名的前提下，建立 4 层 `.asmdef` 编译边界与自动化测试底座。
2. **开发与优化解耦**：Phase A 优先保证物理数学正确性（LEAN/Toksvig 抗锯齿、Beer-Lambert 折射防渗色、黑夜泡沫不自发光）与可诊断性（`_DEBUG_MODE` + `ShaderGUI`），保留全部波段/特性开关以无缝移交 Track B。
3. **零开销前向扩展**：5 项面向体积云/天气/ToD 的渲染与数据接口在未启用 Phase B 控制器时自动回退至材质本地参数，不增加多余纹理采样或全局变体爆炸。

---

## 2. 四层 `.asmdef` 编译边界与零断引用策略

为保护 `Assets/Scenes/FFTOcean.unity`、`Assets/Scenes/SampleScene.unity` 中既有 `MonoBehaviour`（`FFTOceanSurface`、`InitialSpectrumGenerator`、`WaterPlaneCreator`）的 GUID 与序列化引用，**不搬移现有 `.cs` 文件，不修改其现有全局命名空间与类名**，直接就地建立 4 层程序集边界：

```text
Assets/
├── Scripts/
│   ├── Water.Runtime.asmdef                 # 运行时核心（FFTOceanSurface、InitialSpectrumGenerator、SpectrumScratchSet、OceanSpectrumPreset 等）
│   ├── AssemblyInfo.cs                      # InternalsVisibleTo("Water.Editor", "Water.Tests.EditMode", "Water.Tests.PlayMode")
│   ├── FFTOceanSurface.cs                   # 保持原路径与全局命名空间，零断引用
│   ├── InitialSpectrumGenerator.cs          # 保持原路径与全局命名空间，零断引用
│   ├── SpectrumScratchSet.cs
│   ├── WaterPlaneCreator.cs
│   └── Ocean/                               # Phase A 新增脚本（如 OceanSpectrumPreset.cs、OceanLookdevProbe.cs，命名空间 Water.Ocean）
├── Editor/
│   ├── Water.Editor.asmdef                  # includePlatforms: ["Editor"]，引用 Water.Runtime
│   ├── UnitySourceGeneratorProjectFix.cs    # 既有文件，原位保留
│   ├── FFTOceanShaderGUI.cs                 # Phase A F002：自定义分组 ShaderGUI
│   └── OceanFoamTextureGenerator.cs         # Phase A F004：一次性程序化无缝泡沫网纹生成菜单工具
├── Shader/                                  # 全部 .shader / .hlsl / .compute（严禁 UTF-8 BOM）
└── Tests/
    ├── EditMode/
    │   └── Water.Tests.EditMode.asmdef      # Editor-only + TestAssemblies，测数学/契约/探针/资源生命周期
    └── PlayMode/
        └── Water.Tests.PlayMode.asmdef      # Runtime + TestAssemblies，测多帧 FFT 调度、渲染回调与零报错冒烟
```

### 程序集依赖矩阵

| 程序集 | 路径 | 平台限制 | 引用程序集 | 严禁违例 |
| :--- | :--- | :--- | :--- | :--- |
| `Water.Runtime` | `Assets/Scripts/Water.Runtime.asmdef` | 全平台 | `Unity.RenderPipelines.Core.Runtime`、`Unity.RenderPipelines.Universal.Runtime` | 严禁无 `#if UNITY_EDITOR` 保护地 `using UnityEditor;` |
| `Water.Editor` | `Assets/Editor/Water.Editor.asmdef` | `["Editor"]` | `Water.Runtime`、`Unity.RenderPipelines.Core.Runtime`、`Unity.RenderPipelines.Universal.Runtime` | 仅存放 `ShaderGUI`、一次性 `[MenuItem("Tools/Water/...")]` 装配/生成工具 |
| `Water.Tests.EditMode` | `Assets/Tests/EditMode/Water.Tests.EditMode.asmdef` | `["Editor"]` | `Water.Runtime`、`Water.Editor`、`UnityEngine.TestRunner`、`UnityEditor.TestRunner`、`nunit.framework.dll` | `defineConstraints: ["UNITY_INCLUDE_TESTS"]` |
| `Water.Tests.PlayMode` | `Assets/Tests/PlayMode/Water.Tests.PlayMode.asmdef` | 全平台 | `Water.Runtime`、`Unity.RenderPipelines.Universal.Runtime`、`UnityEngine.TestRunner`、`UnityEditor.TestRunner`、`nunit.framework.dll` | `defineConstraints: ["UNITY_INCLUDE_TESTS"]`；运行必设 `init_timeout=120000` |

> 注：`Assets/TutorialInfo/` 保留于默认 `Assembly-CSharp`，与 `Water.Runtime` 零耦合，不予改动。

---

## 3. 四层 Shader 与渲染管线架构（`ta-shader-dev` 落地）

```mermaid
flowchart TD
    subgraph L1["Layer 1: URP 管线接入层"]
        CAM["Main Camera / SceneView<br/>RequiresDepth=On, RequiresOpaque=On(F005)"]
        RPM["RenderPipelineManager.beginCameraRendering"]
        RPQ["Queue=Transparent-50, ZWrite On<br/>UniversalForward Only"]
    end
    subgraph L2["Layer 2: 计算与数据生产层 (Compute)"]
        CS["InitialSpectrum.compute (6 Kernels)"]
        DISP["DisplacementAndFoam (ARGBHalf, 9 Mips)<br/>RGB=Displacement, A=Foam"]
        SLOPE["SlopeAndJacobian (ARGBHalf, 9 Mips)<br/>RG=Slope, B=SlopeSecondMoment(sx²+sz²), A=Foam"]
    end
    subgraph L3["Layer 3: 几何与空间 LOD 层"]
        GRID["FFTOceanSurface 极坐标径向网格<br/>192×256, 跟随渲染相机 XZ"]
        VTF["Vert: log2(cellsPerVertex) VTF 采样 4 波段"]
    end
    subgraph L4["Layer 4: 模块化 HLSL 库与着色层"]
        ATMO["FFTOceanAtmosphere.hlsl<br/>ResolveAtmosphere / SampleAtmosphereSky / EvaluateAtmosphereFog"]
        SH["FFTOcean.shader<br/>LEAN 粗糙度 + 泡沫网纹 + 浅水折射 + 5 项预留接口 + _DEBUG_MODE"]
        SKY["FFTOceanSky.shader<br/>共享大气库, 海天零色差"]
    end

    CS --> DISP
    CS --> SLOPE
    RPM --> GRID
    DISP --> VTF
    SLOPE --> SH
    CAM --> RPQ
    VTF --> SH
    ATMO --> SH
    ATMO --> SKY
```

### 3.1 渲染队列、辅助 Pass 与深度/颜色纹理契约
- **`FFTOcean.shader` Tags**：`"RenderPipeline" = "UniversalPipeline"`、`"Queue" = "Transparent-50"`、`"RenderType" = "Transparent"`，`ZWrite On`。
- **仅保留 `UniversalForward` Pass**：
  - 刻意省略 `ShadowCaster`（海面不向其他物体投射阴影）。
  - 刻意省略 `DepthOnly` / `DepthNormals`（海面在 Opaque 阶段之后读取 `_CameraDepthTexture` 与 `_CameraOpaqueTexture` 完成接触泡沫与浅水折射）。
- **SRP Batcher 与 `MaterialPropertyBlock` 边界**：
  - 所有材质标量/颜色/向量及纹理派生变量（如 `_FoamDetailTex_ST`）**必须全部声明于 `CBUFFER_START(UnityPerMaterial) ... CBUFFER_END`**。
  - 运行时 8 张波段 RT 与 4 个波段向量继续经 `FFTOceanSurface` 的 `MaterialPropertyBlock` 注入（全场景仅单一海面对象，可接受退出 SRP Batcher 以换取零材质资产变脏）。
- **变体卫生与 Rendering Debugger 边界**：
  - 全部自定义特性与 `_DEBUG_MODE` 均采用 **`#pragma shader_feature_local_fragment`**，未开启时零运行时开销、零全局变体膨胀。
  - **不引入 `#pragma multi_compile_fragment _ DEBUG_DISPLAY`**：避免使海面变体翻倍；URP 原生 `Window > Analysis > Rendering Debugger`（Stats / Overdraw / Mipmaps）保持正常可用，海面专项通道检查统一走 `_DEBUG_MODE` 与 `FFTOceanShaderGUI`。

---

## 4. Phase A 关键数学升级与 5 项未来接口冻结契约

> 详细已核验 URP 14.0.12 API 签名、HLSL 宏名与公式推导见 [URP_14_API_CONTRACTS.md](./docs/design-docs/URP_14_API_CONTRACTS.md)。

### 4.1 核心写实海洋数学升级（`F003` ~ `F005`）
1. **波峰斜率修正 + LEAN/Toksvig 抗锯齿（`F003` / `BL-A01`）**：
   - `InitialSpectrum.compute` 去除斜率分母 `abs(...)`：`float2 slope = heightSlope / max(0.25f, 1.0f + scaledHorizontalGradient);`
   - 复用闲置的 `_SlopeAndJacobian.b` 写入 `min(dot(slope, slope), 16.0f)`（坡度二阶矩 $s_x^2 + s_z^2$）。
   - `FFTOcean.shader` 按波段计算 Mip 滤波损失 + `detailFade` 衰减转移的未解析坡度方差 $\sigma_{\text{unresolved}}^2$，并按 $\alpha_{\text{eff}} = \sqrt{\text{clamp}(\alpha_{\text{base}}^2 + k \cdot \sigma_{\text{unresolved}}^2, 0.04^2, 1.0)}$ 驱动 Beckmann NDF 与粗糙度菲涅尔，根除远海地平线亮白反光带。
2. **平铺白沫网纹与接触泡沫颗粒腐蚀（`F004` / `BL-A02`）**：
   - 新增 `_FoamDetailTex`（受 `#pragma shader_feature_local_fragment _OCEAN_FOAM_DETAIL` 控制），采用双尺度错位 UV 与缓慢流向漂移对 Jacobian 白沫及航标接触泡沫边缘进行网纹腐蚀，保留近景气泡质感且不破坏远距衰减。
3. **`_CameraOpaqueTexture` 浅水折射与深度防渗色（`F005` / `BL-A03`）**：
   - 受 `#pragma shader_feature_local_fragment _OCEAN_REFRACTION` 控制；包含 `DeclareOpaqueTexture.hlsl`。
   - 扰动 UV 后二次采样 `SampleSceneDepth(refractedUV)`；若 `refractedEyeDepth - viewDepth <= 0.002`（命中前景航标/物体）或接近远裁剪面，强制回退未扰动 `screenUV`，零前景渗色。
   - 按 Beer-Lambert 物理透射 $T(d) = \exp(-d \cdot \sigma_{\text{ext}})$ 混合：`refractedColor * T(d) + scatter * (1 - T(d))`，深海自然退化为已校准的深海散射基准（`81f5b4c`）。

### 4.2 面向体积云 / 天气 / ToD 的 5 项冻结接口（`F006` / `BL-A04` + `BL-A05`）

| # | 接口模块 | 承载文件 | 冻结符号 / 机制 | 未启用 Phase B 时的零成本回退 |
| :-: | :--- | :--- | :--- | :--- |
| **1** | **全局大气与远雾** | `FFTOceanAtmosphere.hlsl`、`FFTOcean.shader`、`FFTOceanSky.shader` | 全局变量 `_OceanGlobalAtmosphereWeight`、`_OceanGlobalHorizonColor`、`_OceanGlobalZenithColor`、`_OceanGlobalFogColor`、`_OceanGlobalFogDistance`、`_OceanGlobalAmbientScale`；共享函数 `ResolveOceanAtmosphere` / `SampleAtmosphereSky` / `EvaluateAtmosphereFog` | `_OceanGlobalAtmosphereWeight == 0` 时直接返回材质本地 `_HorizonColor` / `_ZenithColor` / `_FogDistance`，0 额外变体 |
| **2** | **可插拔反射源** | `FFTOcean.shader` | 暴露 `_SkyProbeBlend`（默认 `0.32`）；封装 `EvaluateOceanReflection(...)`；预留 `_PlanarReflectionTex`、`_PlanarReflectionBlend`、`_PlanarReflectionDistortion` 与 `#pragma shader_feature_local_fragment _OCEAN_PLANAR_REFLECTION` | 宏关闭时零平面反射采样，行为与当前 Sky + ReflectionProbe 一致 |
| **3** | **云影透射率钩子** | `FFTOcean.shader` | 封装 `half SampleCloudTransmittance(float3 positionWS)`；预留全局 `_OceanCloudShadowMap`、`_OceanCloudShadowMatrix`、`_OceanCloudShadowParams` 与 `#pragma shader_feature_local_fragment _OCEAN_CLOUD_SHADOW`；在 `EvaluateLitWater` 中汇入 `directVisibility = visibility * cloudVisibility` | 宏关闭时内联返回 `1.0h`，零开销 |
| **4** | **昼夜/阴天动态光比 + 雨滴钩子** | `FFTOcean.shader` | 去硬编码 `kScatterInShadow` / `kFoamInShadow` / `kFoamNeutralLight`，暴露 `_ScatterShadowFloor`、`_FoamShadowFloor`、`_FoamAmbientTint`、`_FoamSunDesaturation`；泡沫直接光与 `ambientSH` 分离计算确保黑夜零自发光；预留 `_RainRippleStrength` 与 `EvaluateRainRippleSlope(...)` | 默认参数还原日间基准；`sun.color = 0` 且 `ambientSH = 0` 时水体与泡沫严格归零 |
| **5** | **队列排序、渲染回调与频谱预设 SO** | `FFTOceanSurface.cs`、`InitialSpectrumGenerator.cs`、`OceanSpectrumPreset.cs`、`SHADER_SPEC.md` | 明确体积云渲染点（云影 `BeforeRenderingOpaques`，云层 `AfterRenderingSkybox` 早于 `Transparent-50` 海面）；`FFTOceanSurface` 迁至 `RenderPipelineManager.beginCameraRendering`；新增 `OceanSpectrumPreset`（`ScriptableObject`）集中描述 4 波段风场与 `BandWeights` | 不改变现有场景组件字段序列化；`preset == null` 时继续沿用组件自身序列化的波段参数 |

---

## 5. 序列化保护、确定性视觉探针与场景对象规范

### 5.1 序列化保护铁律
- `FFTOceanSurface`、`InitialSpectrumGenerator`（含内嵌 `WindSpectrum` struct）、`WaterPlaneCreator` 的所有既有 `public` / `[SerializeField]` 字段与类名**严禁裸改名或删改类型**。
- 后续确需重命名已序列化字段，必须标注 `[UnityEngine.Serialization.FormerlySerializedAs("oldName")]` 并通过 `manage_scene(validate)` 核查。
- `Water_FFTOcean.mat` 已在校准提交 `81f5b4c` 中保存 16 项标量与 5 项颜色属性，Shader 新增属性一律提供合理默认值且不得修改既有属性名。

### 5.2 确定性视觉探针契约（`probe_mode`）
- `InitialSpectrumGenerator` 在升级 `double simulationTime`、钳制 `foamStep` 与增加 `Kernel.IsValid` 的同时，暴露确定性推进接口：
  - `public void SimulateDeterministic(double targetTimeSeconds, int foamWarmupSteps = 0, float fixedStepSeconds = 1f / 60f)`
  - 行为：强制使用固定 `seed` 初始化静态频谱 → 若 `foamWarmupSteps > 0`，从 `targetTimeSeconds - foamWarmupSteps * fixedStepSeconds` 以固定步长推进累积稳定泡沫历史；否则直接在 `targetTimeSeconds` 执行首帧演化。
- `Assets/Scripts/Ocean/OceanLookdevProbe.cs`（挂于可选调试节点或由 EditMode/PlayMode 脚本调用，`#if UNITY_EDITOR || DEVELOPMENT_BUILD`）：
  - 提供 `SeekTo(double seconds, int warmupSteps = 60)` 一次性同步驱动 4 个 `InitialSpectrumGenerator` 并刷新 `FFTOceanSurface` 绑定，实现 **EditMode 零竞态确定性 `game_view` 抓帧**（`editmode_simulate`），为 `F003`/`F004`/`F005`/`F007` 与后续 Track B `image_diff_gate.py` 提供毫秒级可复现画面锚点。

### 5.3 场景参考实体与三层 Prefab 约定
- 当前 `Assets/Scenes/FFTOcean.unity` 为 Lookdev 主测试场景（7 个根节点：`Main Camera`、`Directional Light`、`Global Volume`、`FFTOcean`、`Navigation Marker`、`Marker Mast`、`Marker Beacon`）。
- 后续若在 Phase B 或扩展场景中新增可替换漂浮物/船只/航标 Prefab，一律按 `Root / VisualRoot / Anchors / Colliders` 三层解耦骨架构建，并通过 `MaterialPropertyBlock` 驱动表现。

---

## 6. 质量与验证门禁总览

- **L1 静态审计**：每次改 Shader/Compute 后执行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader`（必须 `0 Error`，无 UTF-8 BOM）；Compute 变动必跑 `--compile-probe fxc --profile cs_5_0`。
- **编译屏障**：每次 Codex 交回写令牌后执行 `refresh_unity(mode="force", scope="all", compile="request")` + `mcpforunity://editor/state` 就绪轮询 + `read_console` 零 Error/Shader Warning。
- **自动化测试**：`Water.Tests.EditMode` 覆盖数学公式/参数钳制/资源释放/SO 预设/接口回退；`Water.Tests.PlayMode`（`init_timeout=120000`）覆盖多帧 FFT 调度、渲染回调与场景零报错。
- **L2 / L3 视觉验收**：统一通过 `manage_camera` 输出 `capture_source="game_view"` 至 `Captures/<FeatureID>/`（绝不写入 `Assets/`），对照 [VISUAL_SPEC.md](./docs/design-system/VISUAL_SPEC.md) 的 4 时段矩阵与反面清单逐项核查。
