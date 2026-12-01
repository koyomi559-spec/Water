# FFTOcean 视觉优先级与 Golden Visual Baseline 交接单

- **目标场景**：`Assets/Scenes/FFTOcean.unity`
- **核心 Shader / 计算文件**：`Assets/Shader/FFTOcean.shader`、`Assets/Shader/FFTOceanAtmosphere.hlsl`、`Assets/Shader/InitialSpectrum.compute`
- **画质基线**：Unity `2022.3.62f3c1` ｜ URP `14.0.12`（`URP-HighFidelity`）｜ `Linear` ｜ 抓帧 `2331×1311`（Editor Game View `superSize=3`）
- **黄金图冻结状态**：**`FROZEN`**（2026-12-01，`F007` Phase A 终审基准，代码基线 `master @ 6742f2c`）

---

## 1. 视觉优先级清单（P0 / P1 / P2）

| 优先级 | 视觉要素 | 具体检查要点 | 优化期约束 |
| :--- | :--- | :--- | :--- |
| **P0（核心灵魂）** | 近景主波轮廓（Band 0/1 位移与坡度）、太阳镜面高光光路（Beckmann/Smith + LEAN）、基础菲涅尔天空反射、近景 Jacobian 白沫细节网纹、航标接触泡沫与浅水折射可读性 | 波形剪影无相位错位或 NaN 撕裂；太阳光路连续不爆闪；航标入水线接触泡沫与水下折射过渡自然、水上零前景渗色 | **严禁破坏**，任何劣化直接 `REJECT` |
| **P1（重要氛围）** | 波峰逆光次表面散射（`_CrestScatter`）、迎光/俯视水体散射层次、主方向光阴影接收（航标投射到海面）、远海地平线雾与天空色衔接、4 时段/夜间白沫无自发光 | 逆光波峰保留通透青绿层次；航标阴影边缘稳定；海天交界无硬切线；黑夜零光比下泡沫亮度随光比压暗归零 | 优先通过等效算法/数据重排保住；若做近似须达 `near_lossless` 并人工/AI 审图签字 |
| **P2（可退化细节）** | 远景 Band 2/3 高频微涟漪法线细节、远距离白沫拖尾、远海径向网格细分密度、远处空间法线打破平铺调制 | 远处不出现明显周期格栅感与高频摩尔纹闪烁即可 | 算力吃紧时优先做远景距离衰减、LOD 简化或低画质降级 |

---

## 2. 特性独立开关与归因接口（已验证）

- **单波段贡献隔离**：`FFTOceanSurface` 的 `Band Weights`（对应 `_BandWeight` 四维向量，可单独置 0 或孤立任意波段，亦可通过 `OceanSpectrumPreset` 运行时平滑混合）。
- **模拟 vs 绘制隔离**：支持暂停四波段 FFT Compute 调度（`InitialSpectrumGenerator.PauseAutomaticSimulation = true`，0 Dispatch）但沿用最后一帧位移/坡度贴图继续绘制海面。
- **材质分层归零与本地关键字**：
  - `Water_FFTOcean.mat` 的 `_SunSpecular`、`_CrestScatter`、`_ReflectionStrength`、`_FoamOpacity`、`_ContactFoam`、`_VarianceRoughnessStrength` 均可独立归零；
  - 本地关键字开关 `_RECEIVE_SHADOWS_OFF`、`_OCEAN_FOAM_DETAIL`、`_OCEAN_REFRACTION`、`_OCEAN_PLANAR_REFLECTION`、`_OCEAN_CLOUD_SHADOW` 均通过 `FFTOceanShaderGUI` 精确隔离；
  - 全局大气开关 `_OceanGlobalAtmosphereWeight == 0` 时零成本回退材质本地色板。

---

## 3. 固定机位与确定性探针基线（已冻结）

- **确定性复现入口**：`Water.Ocean.OceanLookdevProbe.SeekOceanTo(surface, 4.0d, foamWarmupSteps: 60, fixedStepSeconds: 1f / 60f)`（固定随机种子，4 波段 `t = 4.0s` 含 60 步泡沫预热）。
- **基准场景光照**：`Directional Light` 欧拉角 `(11, 160, 0)`、`intensity = 1.85`、颜色 `(1.0, 0.935, 0.84, 1.0)`；`Ambient = Trilight`；`_OceanGlobalAtmosphereWeight = 0`。

| 机位 ID | 观测焦点 | 相机坐标 `(x, y, z)` | 欧拉角 `(rx, ry, rz)` | FOV | 确定性探针时刻 `t` / 步长 | 黄金基准图路径（`baselines/`） |
| :--- | :--- | :---: | :---: | :---: | :---: | :--- |
| `CAM-01-CloseBuoy` | 近景主波 + 航标阴影 + 接触泡沫 + 浅水折射（P0+P1） | `(5.0, 3.0, 4.5)` | `(17.564, 42.709, 0.0)` | `60` | `t = 4.0s` / `60 steps` (`1/60s`) | [cam01-close-buoy.png](./baselines/cam01-close-buoy.png) |
| `CAM-02-MidSunPath` | 中景大面 + 太阳光路 + 菲涅尔 + 白沫（P0+P1） | `(0.0, 5.4, -16.0)` | `(10.0, 0.0, 0.0)` | `60` | `t = 4.0s` / `60 steps` (`1/60s`) | [cam02-mid-sunpath.png](./baselines/cam02-mid-sunpath.png) |
| `CAM-03-HorizonLOD` | 远景地平线雾 + LEAN 抗锯齿 + 远海去平铺 + 远景 LOD（P1+P2） | `(-8.0, 14.0, -34.0)` | `(8.0, 342.0, 0.0)` | `60` | `t = 4.0s` / `60 steps` (`1/60s`) | [cam03-horizon-lod.png](./baselines/cam03-horizon-lod.png) |
