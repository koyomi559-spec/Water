# DELTA_TASK.md｜Quick Lookdev 轻量增量微调任务单

> 适用于日常高频视觉微调。本单仅调整已有材质、天空、灯光与 Volume 参数（Path A），未触碰任何 4 项升级红线。

## 1. 任务元信息

- **Delta ID / Slug**：`delta-20261128-realistic-ocean`
- **改动主体**：纯参数（Antigravity EditMode 通过 `unityMCP` 直调）
- **目标场景 / 资产**：
  - `Assets/Scenes/FFTOcean.unity`（`Directional Light`、`RenderSettings`）
  - `Assets/Shader/Water_FFTOcean.mat`
  - `Assets/Shader/Sky_FFTOcean.mat`
  - `Assets/Scenes/FFTOcean/GlobalVolumeProfile.asset`
- **当前轮次**：`Round 2 / 2`（已完成 Round 1 与 Round 2 对比抓帧，待用户确认保留与提交）

## 2. 调整目标与量化预期

- **现状痛点**：当前海面水体色彩偏高饱和荧光青（`_ScatterColor`/`_CrestColor` 偏亮）、表面偏塑料（`_Roughness=0.19` 偏糊）、`Neutral` Tonemapping + `Bloom(threshold=0.9, intensity=1.0)` 导致高光与地平线发白、太阳压得过平（`x=2.4°`）立体层次不足。
- **目标调整**：
  1. 切换 `GlobalVolumeProfile` 至 `ACES` Tonemapping，并将 `Bloom` 阈值抬高至 `1.25`、强度降至 `0.32`；
  2. 将 `Water_FFTOcean.mat` 调为深沉写实海洋色板（压低体散射与波峰荧光饱和度、收紧粗糙度至 `~0.095`、增强高光与航标接触泡沫可读性）；
  3. 同步更新 `Sky_FFTOcean.mat` 与 `Water_FFTOcean.mat` 的 `_HorizonColor`/`_ZenithColor`，适度抬高 `Directional Light` 角度（约 `11°`）并微调环境光以塑造写实光比。
- **预期视觉变化**：暗部波谷沉稳深蓝、高光碎光带锐利闪耀、波峰透射克制自然、海天颜色融合无缝且无糊白泛光。

## 3. 固定对比机位、探针时刻与性能底线

- **固定验收机位（`capture_source="game_view"`）**：`Main Camera`，位置 `(0, 5.4, -16)`，欧拉角 `(10, 0, 0)`，FOV `60`
- **确定性探针时刻**：EditMode `t=0` 静态基线帧（`InitialSpectrumGenerator` `[ExecuteAlways]` 确定性初态）
- **截图输出目录**：`Captures/delta-20261128-realistic-ocean/`（`before.png` & `after.png`）
- **性能不退化底线**：未改动 Shader 指令数、Pass、纹理数量或网格拓扑（仅调参）

## 4. 四项升级红线自检（全部未触碰）

- [x] **未触碰管线设置**：不增删重排 URP `ScriptableRendererFeature`，不改 URP Asset 及 Graphics/Quality Settings
- [x] **未触碰公共数据契约**：不改已有 `ScriptableObject` 字段名/类型、事件签名或 C# Interface/Struct
- [x] **未触碰全局框架/依赖**：不改 `Time.timeScale`、Physics、Input Action 或 `manifest.json`
- [x] **未触碰范围溢出红线**：修改代码文件数为 `0`，仅涉及 `FFTOcean.unity` 场景参数与关联材质/Volume

## 5. 验收与原子 Commit 草案

- [x] Pre-flight 卫生守卫通过
- [x] 同机位 `game_view` `before.png` 与 `after-r2.png` 已并排对照，Console 零编译/Shader Error（仅留存 2 条早期 MCP 参数格式提示）
- [x] 确认保留，已保存场景/资产并提交（`lookdev(ocean): calibrate realistic water palette, sky sync, and ACES bloom`）
- **拟用原子 Commit 前缀**：`lookdev(ocean): calibrate realistic water palette, sky sync, and ACES bloom`
