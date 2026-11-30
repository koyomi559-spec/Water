# REVIEW.md｜F003 里程碑 Stage B 验收与插审报告

- **Feature ID**：`F003`（`pass1-logic` ｜ **`is_milestone: true`** ｜ `BL-A01`）
- **审核轮次**：`Round 1 / 2`
- **验收结论**：**`PASS`**（0 Blocker / 0 Major / 0 Minor，触发 **【闸门 2】** 待用户确认后提交并推进 `F004`）
- **主审角色**：Antigravity（Neon 主窗口）+ `research` (`flash`) L1 只读静态初检子代理
- **执行方**：Codex（会话 `01a22da4-7c19-7522-bc21-cbf7885ccd99`，报告见 [EXECUTION_REPORT.md](./EXECUTION_REPORT.md)）

---

## 1. L1 静态初检、FXC 探测与 Neon 里程碑插审（`PASS`）

1. **Compute 通道语义变更与 FXC 实测**：
   - `Assets/Shader/InitialSpectrum.compute`（`CS_AssembleOceanMaps`）：
     - 去除斜率分母 `abs` → `heightSlope / max(0.25f, 1.0f + scaledHorizontalGradient)`，恢复波峰压缩处真实尖锐法线且避免折叠奇点；
     - `_SlopeAndJacobian.b` 写入 `min(dot(slope, slope), 16.0f)`（坡度二阶矩 $s_x^2 + s_z^2$）；`jacobian` 与泡沫演化零破坏，`FFTOceanPreview.shader` 仅采 `.rg` 完全兼容。
   - `shader_static_audit.py Assets/Shader/InitialSpectrum.compute --compile-probe fxc --profile cs_5_0`：**6/6 Kernel 全部 `OK`**；`CS_AssembleOceanMaps` 指令槽 `37`（与基线持平）、临时寄存器由 `4` 降至 `3`；横纵 IFFT `groupshared` 维持 `32,768 B` 不变。
2. **主 Shader 审计与变体零膨胀**：
   - `shader_static_audit.py Assets/Shader --max-variants 128 --strict`：**全目录 7 文件 0 Error / 0 Warning，无 UTF-8 BOM**；
   - `FFTOcean.shader` 为 36 Props / 28 CBUFFER 成员 / **128 理论变体（零新增关键字）**；保留原有 4 次海洋坡度采样与 1 次深度采样；
   - `SampleOceanSurface` 严格按波段权重平方 $w_i^2$ 合并 4 波段未解析坡度方差（同步吸收 Mip 滤波与 `detailFade`/空间调制压平损失），`EvaluateLitWater` 以能量守恒平方和驱动 Beckmann/Smith、粗糙度菲涅尔与反射模糊度。
3. **ShaderGUI 同步与空保护**：`_VarianceRoughnessStrength` 已归入 `Roughness & Normals` 分组，`SyncKeywords` 已补空引用保护。

---

## 2. L2 / L3 Unity 实测与 Lookdev 参数校准（`PASS`）

| 验收项 | 执行手段 | 实测结果 |
| :--- | :--- | :--- |
| **Domain Reload 编译屏障** | `refresh_unity(force, all, compile=request)` + `read_console` | `0 Error / 0 Warning` |
| **场景完整性校验** | `manage_scene(validate)` on `FFTOcean.unity` | `totalIssues: 0, missingScripts: 0, brokenPrefabs: 0` |
| **EditMode 全量测试** | `run_tests(mode="EditMode", assembly_names=["Water.Tests.EditMode"])` | **`12 / 12 Passed`**（`0.570s`，新增 `ComputeShader_SlopeSecondMoment_MatchesMip0AndProducesPositiveVarianceAtCoarseMip` 实跑 GPU 读回通过，验证 Mip 0 精度误差 `<= 0.05` 且 Mip 3 平均未解析方差 `> 1e-4`） |
| **PlayMode 回归测试** | `run_tests(mode="PlayMode", assembly_names=["Water.Tests.PlayMode"], init_timeout=120000)` | **`1 / 1 Passed`**（`0.129s`）；退出后已还原 Unity TestRunner 临时改写的 `ProjectSettings/*.asset` |
| **L3 多模态审图与强度校准** | `CAM-02-MidSunPath` + 高空远海机位 `[0, 18, -30]` 对比实拍 | - 初版默认 `_VarianceRoughnessStrength = 1.0`（[lean_ab_comparison.png](../../../Captures/F003/lean_ab_comparison.png) / [horizon_ab_comparison.png](../../../Captures/F003/horizon_ab_comparison.png) / [slope_variance_debug.png](../../../Captures/F003/slope_variance_debug.png)）彻底消除远海反光带，但在 15–30m 中近景因 Band 3 高频进入 Mip 2~3 + `_NormalStrength=1.35` 使粗糙度偏高、近中景碎光偏哑；<br>- 经 `0.15 / 0.25 / 0.40 / 0.60` 四档扫描（[lean_strength_sweep.png](../../../Captures/F003/lean_strength_sweep.png)）实测对比，`0.25–0.30` 为最佳写实平衡点；<br>- Stage B 已在 EditMode 通过 `manage_material` 将 `Assets/Shader/Water_FFTOcean.mat` 校准为 **`_VarianceRoughnessStrength = 0.28`**，实拍 [after_calibrated_028.png](../../../Captures/F003/after_calibrated_028.png) 达成**近中景波峰锐利闪耀 + 远海亮白反光条彻底消失 + 海天过渡自然** |

---

## 3. 下一步动作（【闸门 2】待用户确认）

1. 确认 `F003` 里程碑视觉效果与 `_VarianceRoughnessStrength = 0.28` 校准结果，并批准本地原子 Commit（`feat(ocean): add LEAN slope-variance AA & crest slope fix [F003]`，含校准后的 `Water_FFTOcean.mat` 与成对 `.meta`，不推远端）。
2. 确认后立即派发下一切片 **`F004`**（非里程碑，`BL-A02`：平铺白沫细节网纹贴图腐蚀 + 航标接触泡沫颗粒感升级 + 程序化无缝泡沫贴图生成工具）。
