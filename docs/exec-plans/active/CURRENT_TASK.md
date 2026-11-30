# CURRENT_TASK.md｜Unity 双 Agent 执行任务单（Stage A 派发 Codex · 已签发执行）

> 本任务单由 **Antigravity（Neon 主窗口）** 签发。**Codex** 在 Stage A 独持写令牌，须严格按本契约编写 Shader、自定义 `ShaderGUI` 与 EditMode 自动化测试，完成后写回 `docs/exec-plans/active/EXECUTION_REPORT.md` 并交回写令牌。

## 1. 任务元信息

- **Feature ID**：`F002`
- **任务标题**：为 `FFTOcean.shader` 接入 `_DEBUG_MODE`（7 项本地关键字调试视图）与 `_RECEIVE_SHADOWS_OFF` 阴影接收开关，并实现分组折叠 `FFTOceanShaderGUI`
- **分层阶段**：`pass1-logic`
- **里程碑标记（`is_milestone`）**：`false` — 理由：纯材质调试与检视器增强，不改 GPU 贴图通道语义、不改 URP 管线配置、不改既有默认着色数学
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
   - 接入 `[KeywordEnum(None, WorldNormal, SlopeVariance, FoamMask, ScatterSplit, Specular, RefractionDepth, BandLOD)] _DebugMode ("Debug View", Float) = 0` 与 `#pragma shader_feature_local_fragment`；
   - 接入 `[ToggleOff] _ReceiveShadows ("Receive Shadows", Float) = 1.0` 与 `#pragma shader_feature_local_fragment _RECEIVE_SHADOWS_OFF`（对齐 URP 14.0.12 `Shadows.hlsl`）；
   - 绑定 `CustomEditor "Water.Editor.FFTOceanShaderGUI"`；
   - 保持默认 `_DebugMode = None` 且 `_ReceiveShadows = 1` 时的最终着色数学与既有 `81f5b4c` **像素级完全一致**、零额外运行时开销。
2. 新建 `Assets/Editor/FFTOceanShaderGUI.cs`（命名空间 `Water.Editor`）：实现清晰分组折叠检视器、`DebugMode != None` 醒目提示条与 `ValidateMaterial(Material)` 本地关键字同步。
3. 新建 `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`：使用临时内存材质验证 Shader 加载、既有属性无缺失、本地关键字空间完整及 `FFTOceanShaderGUI.ValidateMaterial` 关键字同步正确性。

## 3. 范围、资产隔离与严禁触碰清单（Scope & Non-goals）

### 允许改动（Scope — 仅限 Shader、Editor C# 与 EditMode 测试）
- 修改：`Assets/Shader/FFTOcean.shader`
- 新建：`Assets/Editor/FFTOceanShaderGUI.cs`
- 新建：`Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`
- 写回：`docs/exec-plans/active/EXECUTION_REPORT.md`

### 严禁触碰（Non-goals & Unity 硬红线）
- **严禁手改任何 `.unity` / `.prefab` / `.mat` / `.asset` 原生 YAML 文件**（尤其严禁手改 `Assets/Shader/Water_FFTOcean.mat`）。
- **严禁手建、删改或伪造任何 `.meta` 文件**（由 Stage B Unity `refresh_unity` 自动生成）。
- **严禁执行 `git commit` 或 `git push`**。
- **严禁改动 `Assets/Shader/InitialSpectrum.compute`、`Assets/Shader/FFTOceanAtmosphere.hlsl`、`Assets/Shader/FFTOceanSky.shader` 或任何 `Assets/Scripts/` 运行时 C# 文件**（LEAN/泡沫/折射/5 项接口分别归 `F003`~`F006`）。
- **严禁在 `FFTOcean.shader` 引入 `#pragma multi_compile_fragment _ DEBUG_DISPLAY` 或任何全局 `multi_compile` 自定义开关**。
- **严禁在 `.shader` 文件头写入 UTF-8 BOM**（Windows FXC `X3000` 红线）。

## 4. 已核验 Unity API 与 URP 14.0.12 契约（直接按此签名编码）

| 目标类型 / Shader / 成员 | 已核验命名空间 / 路径 / 精确签名 | 使用注意 |
| :--- | :--- | :--- |
| URP `Shadows.hlsl` | `#if !defined(_RECEIVE_SHADOWS_OFF)` | 已实查 URP 14.0.12 `Shadows.hlsl` L12-L19；配合 `[ToggleOff] _ReceiveShadows` + `#pragma shader_feature_local_fragment _RECEIVE_SHADOWS_OFF` 原生生效 |
| `UnityEditor.ShaderGUI` | `public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)`<br>`public override void ValidateMaterial(Material material)`<br>`protected static MaterialProperty FindProperty(string propertyName, MaterialProperty[] properties, bool propertyIsMandatory)` | `propertyIsMandatory: false` 查找属性以兼容后续切片新增属性 |
| `UnityEditor.MaterialEditor` | `materialEditor.ShaderProperty(MaterialProperty prop, GUIContent label)`<br>`materialEditor.RenderQueueField()` | **严禁调用已过时的 `FloatProperty` / `RangeProperty` / `ColorProperty` / `VectorProperty`** |
| `LocalKeyword` & `Material.SetKeyword` | `UnityEngine.Rendering.LocalKeyword kw = shader.keywordSpace.FindKeyword(name);`<br>`if (kw.isValid) material.SetKeyword(in kw, enabled);` | 零字符串 GC 同步本地关键字 |

## 5. 具体实现约束

### 5.1 `Assets/Shader/FFTOcean.shader` 约束
1. **Properties 新增与既有保留**：
   - **全部既有 21 项可视属性与 12 项 `[HideInInspector]` 运行时属性名称与默认值保持 100% 不变**。
   - 新增：
     - `[ToggleOff] _ReceiveShadows ("Receive Shadows", Float) = 1.0`
     - `[KeywordEnum(None, WorldNormal, SlopeVariance, FoamMask, ScatterSplit, Specular, RefractionDepth, BandLOD)] _DebugMode ("Debug View", Float) = 0`
   - 将 `float _ReceiveShadows, _DebugMode;` 一并声明在 `CBUFFER_START(UnityPerMaterial) ... CBUFFER_END` 内，保证 SRP Batcher 与 `shader_static_audit.py` 100% 合规。
2. **局部关键字声明（严禁放错阶段）**：
   - `#pragma shader_feature_local_fragment _RECEIVE_SHADOWS_OFF`
   - `#pragma shader_feature_local_fragment _ _DEBUG_MODE_WORLDNORMAL _DEBUG_MODE_SLOPEVARIANCE _DEBUG_MODE_FOAMMASK _DEBUG_MODE_SCATTERSPLIT _DEBUG_MODE_SPECULAR _DEBUG_MODE_REFRACTIONDEPTH _DEBUG_MODE_BANDLOD`
   - **关键陷阱规避**：由于以上是 `shader_feature_local_fragment`（仅片元阶段编译变体），**顶点着色器 `Vert()` 内严禁使用 `#if defined(_DEBUG_MODE_...)`**，所有 7 个调试视图均在片元阶段计算，不新增顶点插值器。
3. **7 项调试视图输出约定**（仅在对应 `_DEBUG_MODE_*` 宏开启时编译输出；`_DebugMode = None` 时零额外分支与指令）：
   - `_DEBUG_MODE_WORLDNORMAL`：`half4(normal * 0.5 + 0.5, 1.0)`
   - `_DEBUG_MODE_SLOPEVARIANCE`：`half4(saturate(slopeVariance * 4.0).xxx, 1.0)`（本单 `slopeVariance = 0.0` 占位并加注释标明 `F003` 填入真实 LEAN 方差）
   - `_DEBUG_MODE_FOAMMASK`：`half4(surface.foam, contactContribution, finalFoam, 1.0)`（R=波浪白沫，G=接触泡沫贡献，B=合成泡沫）
   - `_DEBUG_MODE_SCATTERSPLIT`：`half4(scatter, 1.0)`（纯水体次表面+波峰+环境散射）
   - `_DEBUG_MODE_SPECULAR`：`half4(directSpecular, 1.0)`（纯太阳直接高光 `sun.color * specular * visibility`）
   - `_DEBUG_MODE_REFRACTIONDEPTH`：用当前 `EvaluateContactFoam` 已采样的 `sceneDepth` 与 `depthGap = sceneDepth - input.viewDepth` 计算有效浅水深度：`bool validDepth = (depthGap > 0.002) && (sceneDepth < 0.999 * _ProjectionParams.z);` 有效时输出 `half4(saturate(depthGap / 6.0).xxx, 1.0)`，天空盒/无效深度输出 `half4(0.0, 0.05, 0.12, 1.0)`（避免重复采样 `_CameraDepthTexture`！）
   - `_DEBUG_MODE_BANDLOD`：片元直接计算 `detailFade = exp(-distanceWS / max(1.0, _DetailDistance))`、`fadeRange = kDisplacementFadeRange * _ProjectionParams.z`、`displacementFade = 1.0 - smoothstep(fadeRange.x, fadeRange.y, length(input.restPosition - _GridCenter.xz))`、`foamFade = exp(-distanceWS / max(1.0, _FoamDistance))`，输出 `half4(detailFade, displacementFade, foamFade, 1.0)`。
4. **CustomEditor**：在 `Shader "Water/FFT Ocean"` 末尾声明 `CustomEditor "Water.Editor.FFTOceanShaderGUI"`。

### 5.2 `Assets/Editor/FFTOceanShaderGUI.cs` 约束
- 命名空间：`Water.Editor`；类：`public sealed class FFTOceanShaderGUI : ShaderGUI`（放入 `Assets/Editor/` 自动归属 `Water.Editor.asmdef`）。
- 分组折叠面板（使用 `EditorGUILayout.BeginFoldoutHeaderGroup` / `EndFoldoutHeaderGroup`，用静态或 `SessionState` 记忆展开状态）：
  1. `Colors & Atmosphere`（`_ScatterColor`, `_CrestColor`, `_FoamColor`, `_HorizonColor`, `_ZenithColor`）
  2. `Lighting & Scatter`（`_CrestScatter`, `_ViewScatter`, `_LightScatter`, `_AmbientScatter`, `_ReflectionStrength`, `_SunSpecular`, `_ReceiveShadows`）
  3. `Roughness & Normals`（`_Roughness`, `_FoamRoughness`, `_NormalStrength`, `_NormalVariation`）
  4. `Foam & Contact`（`_FoamOpacity`, `_ContactFoam`, `_ContactWidth`）
  5. `Distance & Horizon Fog`（`_DetailDistance`, `_FoamDistance`, `_FogDistance`）
  6. `Debug & Diagnostics`（`_DebugMode`；当 `_DebugMode` 非 0 时显示 `MessageType.Warning` 的 `HelpBox` 提醒当前处于调试视图）
  7. `Advanced`（默认折叠，提供 `materialEditor.RenderQueueField()`）
- 兜底兼容：遍历 `properties` 若存在未归类且无 `HideInInspector` 标记的未来属性，按原样绘制在 `Additional Properties` 折叠组内，防止后续切片加属性时在 Inspector 中失踪。
- `ValidateMaterial(Material material)`：
  - 根据 `_ReceiveShadows`（`< 0.5f` 时开启 `_RECEIVE_SHADOWS_OFF`）与 `_DebugMode`（`Mathf.RoundToInt` 映射到 `0..7`，仅开启对应单个 `_DEBUG_MODE_*` 关键字并关闭其余 6 个）同步本地关键字；
  - 全部通过 `shader.keywordSpace.FindKeyword(...)` + `if (kw.isValid) material.SetKeyword(in kw, ...)` 执行；同时暴露 `public static void SyncKeywords(Material material)` 供 `ValidateMaterial` 与单元测试复用。
  - 在 `OnGUI` 内修改属性触发 `EditorGUI.EndChangeCheck()` 时对 `materialEditor.targets` 中所有 `Material` 调用 `SyncKeywords`。

### 5.3 自动化测试与静态审计要求
- `Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`（归属 `Water.Tests.EditMode`，注意 `Water.Tests.EditMode.asmdef` 已引用 `Water.Editor`）：
  1. `FFTOceanShader_ExistsAndPreservesCoreProperties`：验证 `Shader.Find("Water/FFT Ocean")` 非空，且包含全部既有 21 项材质属性及新增的 `_ReceiveShadows`、`_DebugMode`。
  2. `FFTOceanShader_KeywordSpace_ContainsReceiveShadowsAndAllDebugModes`：验证 `shader.keywordSpace` 存在 `_RECEIVE_SHADOWS_OFF` 与全部 7 个 `_DEBUG_MODE_*` 本地关键字。
  3. `FFTOceanShaderGUI_ValidateMaterial_SyncsReceiveShadowsAndExclusiveDebugKeywords`：对临时内存材质（`try/finally` 中 `Object.DestroyImmediate`）分别测试 `_ReceiveShadows = 0/1` 以及 `_DebugMode = 0..7`，断言关键字互斥且状态精确匹配（**严禁改动磁盘上的 `Water_FFTOcean.mat`**）。
- Codex 自查必跑：
  `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 128 --strict`
  确认全目录 **0 Error / 0 Warning** 且无 UTF-8 BOM（说明：URP 主光阴影 8 × `_RECEIVE_SHADOWS_OFF` 2 × `_DEBUG_MODE` 8 = 128 理论局部组合，均为 `shader_feature_local_fragment`，发布构建自动裁剪未用调试变体）。

## 6. Codex 提交门槛（Definition of Done）

- [ ] 改动严格落在允许列表内，`git status` 确认零 `.unity`/`.prefab`/`.mat`/`.asset`/`.meta`/`.compute`/Runtime `.cs` 违规修改，未执行 `git commit`
- [ ] `shader_static_audit.py Assets/Shader` 报告 0 Error、0 Warning、无 UTF-8 BOM、`UnityPerMaterial` 完整、仅使用本地关键字
- [ ] `FFTOceanShaderGUI.cs` 无过时 `MaterialEditor` 方法调用，正确实现分组折叠与 `ValidateMaterial` 关键字同步
- [ ] 已编写 `OceanShaderGuiAndKeywordEditModeTests.cs` 覆盖 Shader 属性、关键字空间与互斥同步
- [ ] 已将改动清单、自查结果与 Stage B 验收指引写入 `docs/exec-plans/active/EXECUTION_REPORT.md`

## 7. 阻塞与上报红线（Escalation Rule）

- 若发现任何需修改 `.mat` 资产、未核验 API 或与 `ARCHITECTURE.md` 冲突之处：**立即停止编码**，在 `EXECUTION_REPORT.md` 标为 `BLOCKED` 并给 2 套可选方案。
