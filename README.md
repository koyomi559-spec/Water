# 水体渲染学习

本项目用于学习和实践 Unity 中的水体渲染，通过编写 Shader、调整材质参数和观察渲染效果，逐步理解水面的表现方式与实现原理。

## 学习方向

- 波浪运动与水面顶点变形。
- 水面法线与光照表现。
- 水体颜色、透明度与深度效果。
- 反射、折射与泡沫等水面细节。

以上内容作为后续学习方向，随学习进度逐步探索和实现。

## 开发环境

- Unity：2022.3.62f3c1。

项目以个人学习和实验为主，用于积累水体渲染相关知识与实践经验。

## 运行 FFT 海洋

使用 Unity 2022.3.62f3c1 打开 `Assets/Scenes/FFTOcean.unity`，进入 Play Mode。最终场景在四个尺度上运行 JONSWAP、二维 IFFT 和 Jacobian 泡沫，使用跟随相机的径向网格与 URP 水面材质。

- 通过 `Initial Spectrum Generator` 调整各尺度的风速、风区长度和泡沫。
- 通过 `FFT Ocean Surface` 的 `Band Weights` 查看单个尺度的贡献。
- 通过 `Water_FFTOcean` 材质调整散射、反射、高光、泡沫和远雾。场景中的航标用于观察阴影和接触泡沫。

`FFTOcean` 是构建的首个场景，正弦波与 Gerstner 示例在 `SampleScene`。
