# REVIEW.md｜F002 Stage B 验收报告

- **Feature ID**：`F002`（`pass1-logic` ｜ `is_milestone: false`）
- **审核轮次**：`Round 1 / 2`
- **验收结论**：**`PASS`**（0 Blocker / 0 Major / 1 Minor 观察项）
- **主审角色**：Antigravity（Neon 主窗口）+ `research` (`flash`) L1 只读静态初检子代理
- **执行方**：Codex（会话 `01a22da4-7c19-7522-bc21-cbf7885ccd99`，报告见 [EXECUTION_REPORT.md](./EXECUTION_REPORT.md)）

---

## 1. L1 静态初检与 Shader 审计（`PASS`）

1. **Git 范围与资产隔离**：
   - 仅修改 `Assets/Shader/FFTOcean.shader`，新增 `Assets/Editor/FFTOceanShaderGUI.cs`、`Assets/Tests/EditMode/OceanShaderGuiAndKeywordEditModeTests.cs` 及 Unity 自动生成的 2 个成对 `.meta`（`Missing meta: []`，`Orphan meta: []`）；
   - 磁盘上的 `Assets/Shader/Water_FFTOcean.mat`、所有 `.unity`/`.compute`/运行时 `.cs` 零污染、零改动。
2. **`shader_static_audit.py` 严格审计**：
   - 执行 `python C:\Users\33749\.gemini\config\skills\ta-shader-dev\scripts\shader_static_audit.py Assets/Shader --max-variants 128 --strict`：**`PASS`**（全目录 7 文件 **0 Error / 0 Warning**，全无 UTF-8 BOM）。
   - `FFTOcean.shader`：35 Props / 27 CBUFFER 成员 / 128 理论本地片元组合（8 阴影 × 2 `_RECEIVE_SHADOWS_OFF` × 8 `_DEBUG_MODE`），`Vert()` 未引入任何 `_DEBUG_MODE_*` 分支；全片元仅保留 1 次 `SampleSceneDepth`。
3. **`FFTOceanShaderGUI` 实现质量**：
   - 主动规避了 Unity 内置 `[KeywordEnum]` / `[ToggleOff]` 按属性名推导 `_DEBUGMODE_*` / `_RECEIVESHADOWS_OFF`（漏下划线）的坑，自定义绘制控件并通过 `LocalKeywordSpace.FindKeyword` + `Material.SetKeyword` 精确互斥同步；
   - 无过时 `MaterialEditor` 方法调用；提供 6 分组折叠 + `Additional Properties` 兜底 + `Advanced`（默认折叠）+ 调试视图激活警告条。
   - *Minor（非阻塞）*：`SyncKeywords(Material)` 可按需在后续顺手补一行 `if (material == null || material.shader == null) return;`。

---

## 2. L2 / L3 Unity 实测与 9 视图抓帧核验（`PASS`）

| 验收项 | 执行手段 | 实测结果 |
| :--- | :--- | :--- |
| **Domain Reload 编译屏障** | `refresh_unity(force, all, compile=request)` + `read_console` | `0 Error / 0 Warning` |
| **场景完整性校验** | `manage_scene(validate)` on `FFTOcean.unity` | `totalIssues: 0, missingScripts: 0, brokenPrefabs: 0` |
| **EditMode 全量回归测试** | `run_tests(mode="EditMode", assembly_names=["Water.Tests.EditMode"])` | **`11 / 11 Passed`**（`0.546s`，含 `F001` 原有 7 项 + `F002` 新增 4 项属性/关键字空间/互斥同步用例） |
| **默认路径零回归实拍** | 确定性探针 `t=2.5s, warmup=60` + `manage_camera(game_view)` | [00_default_none.png](../../../Captures/F002/00_default_none.png) 与 `F001` [probe_t2_5.png](../../../Captures/F001/probe_t2_5.png) 视觉完全一致 |
| **7 调试视图 + 阴影关闭实拍** | 内存克隆临时材质渲染九宫格（`finally` 还原原材质，零资产污染） | [debug_views_grid.png](../../../Captures/F002/debug_views_grid.png) 9 格全绿：<br>- `WorldNormal` 法线渐变平滑无 NaN；<br>- `SlopeVariance` 干净黑色占位待 `F003`；<br>- `FoamMask` 清晰分离波浪白沫(R)与航标接触(G)；<br>- `ScatterSplit` 清晰分离深海体散射与逆光波峰青绿；<br>- `Specular` 精准暴露远海亮白反光条（为 `F003` 提供直接对照锚点）；<br>- `RefractionDepth` 深海蓝黑与航标浅水深度区清晰可读；<br>- `BandLOD` 近景白→远海绿衰减平滑；<br>- `ReceiveShadows=Off` 航标投射到海面的阴影干净关闭 |

---

## 3. 下一步动作

1. 展示原子 Commit 摘要并经用户确认后执行本地 Commit（`feat(shader): add _DEBUG_MODE views, _RECEIVE_SHADOWS_OFF & FFTOceanShaderGUI [F002]`）。
2. 随即起草并派发里程碑切片 **`F003`**（`BL-A01`：`_SlopeAndJacobian.b` 坡度二阶矩 $s_x^2+s_z^2$ + 波峰斜率去 `abs` + LEAN/Toksvig 远海高光抗锯齿）。
