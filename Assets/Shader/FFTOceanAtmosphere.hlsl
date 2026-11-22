#ifndef WATER_FFT_OCEAN_ATMOSPHERE_INCLUDED
#define WATER_FFT_OCEAN_ATMOSPHERE_INCLUDED

// ============================================================================
// FFT 海洋大气共享工具库（FFTOceanAtmosphere.hlsl）
// 作用：被天空盒 Shader（FFTOceanSky.shader）与海面着色器（FFTOcean.shader）共同包含，
//      确保背景天空颜色与水面反射的天空渐变完全一致，海天衔接无色差断层。
// ============================================================================

// 根据视线/反射光线方向计算地平线到天顶的天空渐变色。
// 参数：
//   ray     - 归一化后的方向向量（仅使用其竖直分量 y）
//   horizon - 地平线颜色（y = 0 处）
//   zenith  - 天顶颜色（y = 1 处）
half3 OceanSkyGradient(float3 ray, half3 horizon, half3 zenith)
{
    // 使用 0.46 次幂曲线让地平线附近的亮蓝过渡更柔和、高空更快趋近深蓝天顶
    return lerp(horizon, zenith, pow(saturate(ray.y), 0.46));
}

#endif
