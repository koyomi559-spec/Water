# FFTOcean 视觉优先级与 Golden Visual Baseline 交接单

- **目标场景**：`Assets/Scenes/FFTOcean.unity`
- **核心 Shader / 计算文件**：`Assets/Shader/FFTOcean.shader`、`Assets/Shader/FFTOceanAtmosphere.hlsl`、`Assets/Shader/InitialSpectrum.compute`
- **画质基线**：Unity `2022.3.62f3c1` ｜ URP `14.0.12`（`URP-HighFidelity`）｜ `Linear` ｜ `1920×1080`
- **黄金图冻结状态**：`PENDING_CAPTURE`（下一步在 `FFTOcean.unity` 锁定固定机位与确定性时刻 `t` 后补齐截图路径与坐标）

---

## 1. 视觉优先级清单（P0 / P1 / P2）

| 优先级 | 视觉要素 | 具体检查要点 | 优化期约束 |
| :--- | :--- | :--- | :--- |
| **P0（核心灵魂）** | 近景主波轮廓（Band 0/1 位移与坡度）、太阳镜面高光光路（Beckmann/Smith）、基础菲涅尔天空反射、近景 Jacobian 白沫与航标接触泡沫可读性 | 波形剪影无相位错位或 NaN 撕裂；太阳光路连续不爆闪；航标入水线接触泡沫过渡自然 | **严禁破坏**，任何劣化直接 `REJECT` |
| **P1（重要氛围）** | 波峰逆光次表面散射（`_CrestScatter`）、迎光/俯视水体散射层次、主方向光阴影接收（航标投射到海面）、远海地平线雾与天空色衔接 | 逆光波峰保留通透青绿层次；航标阴影边缘稳定；海天交界无硬切线 | 优先通过等效算法/数据重排保住；若做近似须达 `near_lossless` 并人工/AI 审图签字 |
| **P2（可退化细节）** | 远景 Band 2/3 高频微涟漪法线细节、远距离白沫拖尾、远海径向网格细分密度、远处空间法线打破平铺调制 | 远处不出现明显周期格栅感与高频摩尔纹闪烁即可 | 算力吃紧时优先做远景距离衰减、LOD 简化或低画质降级 |

---

## 2. 特性独立开关与归因接口（已验证）

- **单波段贡献隔离**：`FFTOceanSurface` 的 `Band Weights`（对应 `_BandWeight` 四维向量，可单独置 0 或孤立任意波段）。
- **模拟 vs 绘制隔离**：支持暂停四波段 FFT Compute 调度（0 Dispatch）但沿用最后一帧位移/坡度贴图继续绘制海面。
- **材质分层归零**：`Water_FFTOcean.mat` 的 `_SunSpecular`、`_CrestScatter`、`_ReflectionStrength`、`_FoamOpacity`、`_ContactFoam` 均可独立归零核查单层贡献。

---

## 3. 固定机位与确定性探针基线（待冻结实拍填入）

| 机位 ID | 观测焦点 | 相机坐标 `(x, y, z)` | 欧拉角 `(rx, ry, rz)` | FOV | 确定性探针时刻 `t` / 步长 | 黄金基准图路径（`baselines/`） |
| :--- | :--- | :---: | :---: | :---: | :---: | :--- |
| `CAM-01-CloseBuoy` | 近景主波 + 航标阴影 + 接触泡沫（P0+P1） | `<待锁定>` | `<待锁定>` | `<待锁定>` | `<待锁定>` | `docs/graphics-lab/baselines/cam01-close-buoy.png` |
| `CAM-02-MidSunPath` | 中景大面 + 太阳光路 + 菲涅尔 + 白沫（P0+P1） | `<待锁定>` | `<待锁定>` | `<待锁定>` | `<待锁定>` | `docs/graphics-lab/baselines/cam02-mid-sunpath.png` |
| `CAM-03-HorizonLOD` | 远景地平线雾 + 远海平铺抑制 + 远景 LOD（P1+P2） | `<待锁定>` | `<待锁定>` | `<待锁定>` | `<待锁定>` | `docs/graphics-lab/baselines/cam03-horizon-lod.png` |

> 冻结提示：临时试验抓帧统一输出到 `/Captures/baseline-draft/`，确认无误后再将最终 3 张 PNG 拷贝至 `docs/graphics-lab/baselines/` 并填写本表坐标与源码 commit SHA。
