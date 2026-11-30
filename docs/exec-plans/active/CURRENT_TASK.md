# CURRENT_TASK.md｜Unity 双 Agent 执行任务单（Stage A 派发 Codex · 已签发执行）

> 本任务单由 **Antigravity（Neon 主窗口）** 签发。**Codex** 在 Stage A 独持写令牌，须严格按本契约编写 Compute Shader、主海洋 Shader、检视器分组与 EditMode 自动化测试，完成后写回 `docs/exec-plans/active/EXECUTION_REPORT.md` 并交回写令牌。

## 1. 任务元信息

- **Feature ID**：`F003`
- **任务标题**：`_SlopeAndJacobian.b` LEAN / Toksvig 远景高光抗锯齿与波峰斜率去 `abs` 修正（`BL-A01`）
- **分层阶段**：`pass1-logic`
- **里程碑标记（`is_milestone`）**：`true`（完成后触发 Neon 里程碑插审与 **闸门 2**）— 理由：变更 `_SlopeAndJacobian.b` GPU 纹理通道语义（由未读的原始 Jacobian 变更为坡度二阶矩 $s_x^2 + s_z^2$）并升级核心高光 BRDF 粗糙度抗锯齿模型
- **视觉与试玩要求**：`requires_visual_review`: `true` ｜ `requires_playtest_gate`: `false` ｜ `probe_mode`: `editmode_simulate`
- **当前轮次**：`Round 1 / 2`
- **参考真相文件**：
  - `AGENTS.md`
  - `ARCHITECTURE.md`
  - `docs/design-docs/URP_14_API_CONTRACTS.md`
  - `docs/design-system/VISUAL_SPEC.md`
  - `docs/graphics-lab/SHADER_SPEC.md`

## 2. 本单目标（Goal）

1. 升级 `Assets/Shader/InitialSpectrum.compute`（**严禁 UTF-8 BOM**）：
   - 在 `CS_AssembleOceanMaps` 中去除波峰斜率分母的 `abs(...)`，改为 `float2 slope = heightSlope / max(0.25f, 1.0f + scaledHorizontalGradient);` 恢复真实尖锐波峰法线且防止折叠奇点；
   - 将坡度二阶矩 `float slopeSecondMoment = min(dot(slope, slope), 16.0f);` 写入闲置的 `_SlopeAndJacobian.b` 通道（保持 `jacobian` 与时域泡沫演化逻辑不变，且保持 `FFTOceanPreview.shader` 兼容）。
2. 升级 `Assets/Shader/FFTOcean.shader`（**严禁 UTF-8 BOM**）：
   - 新增 `_VarianceRoughnessStrength ("Variance Roughness (LEAN)", Range(0, 2)) = 1.0` 并纳入 `UnityPerMaterial` CBUFFER；
   - 在 `SampleOceanSurface` 按 4 波段逐层计算 Mip 滤波损失 + `detailFade`/空间调制压平转移的未解析坡度方差 `slopeVariance`，在 `EvaluateLitWater` 中按能量守恒平方和公式驱动 Beckmann/Smith 高光粗糙度、粗糙度菲涅尔与环境反射模糊度，彻底消除远海地平线亮白反光带；
   - 接入真实 `surface.slopeVariance` 到 `_DEBUG_MODE_SLOPEVARIANCE` 视图（替换 `F002` 的黑色占位）。
3. 更新 `Assets/Editor/FFTOceanShaderGUI.cs`：将 `_VarianceRoughnessStrength` 归入 `Roughness & Normals` 折叠组，并在 `SyncKeywords` 入口补空引用防护。
4. 补齐自动化测试：更新 `OceanShaderGuiAndKeywordEditModeTests.cs` 并新建 `Assets/Tests/EditMode/OceanLeanVarianceEditModeTests.cs`，实测验证 Mip 0 二阶矩精度与高 Mip 正方差产出。

## 3. 范围、资产隔离与严禁触碰清单（Scope & Non-goals）

### 允许改动（Scope — 仅限 Compute、Shader、Editor GUI 与 EditMode 测试）
- 修改：`Assets/Shader/InitialSpectrum.compute`
- 修改：`Assets/Shader/FFTOcean.shader`
- 修改：`Assets/Editor/FFTOceanShaderGUI.cs`
- 修改：`Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs`
- 新建：`Assets/Tests/EditMode/OceanLeanVarianceEditModeTests.cs`
- 写回：`docs/exec-plans/active/EXECUTION_REPORT.md`

### 严禁触碰（Non-goals & Unity 硬红线）
- **严禁手改任何 `.unity` / `.prefab` / `.mat` / `.asset` 原生 YAML 文件**（含 `Water_FFTOcean.mat`）。
- **严禁手建、删改或伪造任何 `.meta` 文件**（由 Stage B Unity `refresh_unity` 自动生成）。
- **严禁执行 `git commit` 或 `git push`**。
- **严禁改动 `Assets/Scripts/` 运行时 C# 文件**，严禁提前改白沫细节贴图（`F004`）、浅水折射（`F005`）或 5 项全局接口（`F006`）。
- **严禁在 `.compute` / `.shader` 文件头写入 UTF-8 BOM**。

## 4. 已核验数学与通道契约（按 `URP_14_API_CONTRACTS.md` §4.1 执行）

### 4.1 `Assets/Shader/InitialSpectrum.compute` (`CS_AssembleOceanMaps`)
```hlsl
// 去除 abs 恢复波峰压缩处更陡峭的真实斜率，同时用 max(0.25f, ...) 防止波峰折叠处除零或法线翻转
float2 slope = heightSlope / max(0.25f, 1.0f + scaledHorizontalGradient);
// 将坡度二阶矩 sx^2 + sz^2 钳制在 16 以内（兼顾 ARGBHalf 动态范围与极端离群点抑制）写入 .b 通道
float slopeSecondMoment = min(dot(slope, slope), 16.0f);
_DisplacementAndFoam[id.xy] = float4(horizontal.x, height, horizontal.y, foam);
_SlopeAndJacobian[id.xy] = float4(slope, slopeSecondMoment, foam);
```
- 同步更新文件头注释中 `_SlopeAndJacobian` 的通道说明（`RG = 修正坡度, B = 坡度二阶矩 min(sx²+sz², 16), A = 泡沫`）。
- `jacobian` 与 `compression` / `_FoamHistory` 演化逻辑保持完全不变。

### 4.2 `Assets/Shader/FFTOcean.shader`
1. **属性与 CBUFFER**：
   - Properties（紧接 `_FoamRoughness` 后）：
     `_VarianceRoughnessStrength ("Variance Roughness (LEAN)", Range(0, 2)) = 1.0`
   - `CBUFFER_START(UnityPerMaterial)`：补入 `float _VarianceRoughnessStrength;`（总计 36 Props / 28 CBUFFER 成员，**不新增任何 Shader Keyword / 变体**，理论变体数仍为 `128`）。
2. **`OceanSample` 与 `SampleOceanSurface`**：
   - `OceanSample` 新增 `float slopeVariance;`。
   - **重要**：采样原始 `raw0..3 = SAMPLE_TEXTURE2D(_OceanSlope0..3, sampler_OceanSlope0, BandUV(xz, i));` 时，`.b` 通道是**二阶矩**，必须按权重的**平方** $w_i^2$ 缩放（严禁按线性 $w_i$ 缩放！）。
   - 同时覆盖 Mip 滤波损失与 `detailFade` / 远距空间调制压平转移，保证近景 Mip 0 无多余粗糙度、远海地平线自然获得完整波浪坡度方差：
     ```hlsl
     float4 raw0 = SAMPLE_TEXTURE2D(_OceanSlope0, sampler_OceanSlope0, BandUV(xz, 0));
     float4 raw1 = SAMPLE_TEXTURE2D(_OceanSlope1, sampler_OceanSlope0, BandUV(xz, 1));
     float4 raw2 = SAMPLE_TEXTURE2D(_OceanSlope2, sampler_OceanSlope0, BandUV(xz, 2));
     float4 raw3 = SAMPLE_TEXTURE2D(_OceanSlope3, sampler_OceanSlope0, BandUV(xz, 3));

     float2 largeSlope = raw0.rg * _BandWeight.x + raw1.rg * _BandWeight.y;
     float2 fineSlope = raw2.rg * _BandWeight.z + raw3.rg * _BandWeight.w;
     float variation = 0.5 + 0.5 * cos(dot(xz, kNormalModFreqA)) * cos(dot(xz, kNormalModFreqB));
     float fadeIn = 1.0 - exp(-distanceWS / kNormalVariationDistance);
     float detailFade = exp(-distanceWS / max(1.0, _DetailDistance));
     float largeBlend = 1.0 - variation * _NormalVariation * fadeIn;

     OceanSample surface;
     surface.slope = (largeSlope * largeBlend + fineSlope) * (_NormalStrength * detailFade);

     float largeScale2 = (detailFade * largeBlend) * (detailFade * largeBlend);
     float fineScale2 = detailFade * detailFade;
     float4 w2 = _BandWeight * _BandWeight;
     float v0 = w2.x * max(0.0, raw0.b - largeScale2 * dot(raw0.rg, raw0.rg));
     float v1 = w2.y * max(0.0, raw1.b - largeScale2 * dot(raw1.rg, raw1.rg));
     float v2 = w2.z * max(0.0, raw2.b - fineScale2 * dot(raw2.rg, raw2.rg));
     float v3 = w2.w * max(0.0, raw3.b - fineScale2 * dot(raw3.rg, raw3.rg));
     surface.slopeVariance = (v0 + v1 + v2 + v3) * (_NormalStrength * _NormalStrength);

     float waveFoam = raw0.a * _BandWeight.x + raw1.a * _BandWeight.y + raw2.a * _BandWeight.z + raw3.a * _BandWeight.w;
     surface.foam = saturate(waveFoam * _FoamOpacity) * exp(-distanceWS / max(1.0, _FoamDistance));
     ```
   - 注意代数等价检查：`lerp(largeSlope + fineSlope, fineSlope, t) == largeSlope * (1 - t) + fineSlope`，与旧公式 100% 连续一致。
3. **`EvaluateLitWater` 有效粗糙度**：
   ```hlsl
   float baseRoughness = clamp(_Roughness + foam * _FoamRoughness, 0.04, 1.0);
   float roughnessSq = clamp(baseRoughness * baseRoughness + slopeVariance * _VarianceRoughnessStrength, 0.0016, 1.0);
   float roughness = sqrt(roughnessSq);
   ```
   - 当 `_VarianceRoughnessStrength == 0` 时，精确退化为 `baseRoughness`（便于 A/B 对比诊断）。
   - 该 `roughness` 同步驱动 `Beckmann(nh, roughness)`、`SmithLambda(..., roughness)`、粗糙度菲涅尔（`fresnelExponent` / `grazingScale`）与环境反射 `roughnessRoot = sqrt(roughness)`。
4. **Debug View 接线**：
   - `_DEBUG_MODE_SLOPEVARIANCE` 改为输出 `half4(saturate(surface.slopeVariance * 4.0).xxx, 1.0)`。

### 4.3 `Assets/Editor/FFTOceanShaderGUI.cs`
- 在 `Roughness & Normals` 分组中加入 `_VarianceRoughnessStrength`（排在 `_FoamRoughness` 之后）。
- 在 `SyncKeywords(Material material)` 开头补充空保护：`if (material == null || material.shader == null) return;`。

### 4.4 自动化测试要求
- **`OceanShaderGuiAndKeywordEditModeTests.cs`**：补充断言 `_VarianceRoughnessStrength` 存在且默认值为 `1.0f`。
- **`Assets/Tests/EditMode/OceanLeanVarianceEditModeTests.cs`**（归属 `Water.Tests.EditMode`）：
  1. `ComputeShader_SlopeSecondMoment_MatchesMip0AndProducesPositiveVarianceAtCoarseMip`：
     - 若硬件支持 Compute + `ARGBFloat`/`RFloat` 随机写 + `AsyncGPUReadback` 且能加载 `Assets/Shader/InitialSpectrum.compute`，创建临时单波段 `InitialSpectrumGenerator`（`resolution = 32`，`lengthScale = 32f`，`filterOceanMaps = true`，`waveSharpness = Vector2.one`，`seed = 2026`）调用 `SimulateDeterministic(2.5d, 2)`；
     - 读回 `SlopeAndJacobian` 的 **Mip 0**（支持 `ARGBHalf` 经 `Mathf.HalfToFloat` 解包或 `ARGBFloat` 直接读 `float`）：断言所有纹素有限、`b >= 0f`、`b <= 16.05f`，且每个纹素 `b` 与 `Mathf.Min(sx * sx + sz * sz, 16f)` 误差在半浮点合理容差内（如 `<= 0.05f`）；
     - 读回 **Mip 3**（`4×4`）：断言所有纹素有限，且平均未解析方差 `mean(max(0, b - (sx^2 + sz^2))) > 1e-4f`（证明 Mipmap 滤波确实产出了严格为正的 LEAN 次像素方差）；
     - `finally` 中销毁临时 GameObject 确保无 RT 泄漏。

## 5. Codex 提交门槛（Definition of Done）

- [ ] 改动严格落在允许列表内，`git status` 确认零 `.unity`/`.prefab`/`.mat`/`.asset`/`.meta`/Runtime `.cs` 违规修改，未执行 `git commit`
- [ ] 运行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 128 --strict` 确认 **0 Error / 0 Warning**、无 UTF-8 BOM
- [ ] 运行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader/InitialSpectrum.compute --compile-probe fxc --profile cs_5_0` 确认 6 个 Kernel 全部编译通过
- [ ] `OceanLeanVarianceEditModeTests.cs` 与 `FFTOceanShaderGUI.cs` 通过离线编译且自查无警告
- [ ] 将改动清单、自查结果与 Stage B 验收指引写入 `docs/exec-plans/active/EXECUTION_REPORT.md`（状态 `READY_FOR_REVIEW`）并交回写令牌

## 6. 阻塞与上报红线（Escalation Rule）

- 若发现任何需修改 `.mat` 资产、Compute 寄存器/共享内存超限或与 `ARCHITECTURE.md` 冲突之处：**立即停止编码**，在 `EXECUTION_REPORT.md` 标为 `BLOCKED` 并给 2 套可选方案。
