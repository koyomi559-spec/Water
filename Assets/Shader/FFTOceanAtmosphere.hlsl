#ifndef WATER_FFT_OCEAN_ATMOSPHERE_INCLUDED
#define WATER_FFT_OCEAN_ATMOSPHERE_INCLUDED

// ============================================================================
// FFT 海洋大气共享工具库（FFTOceanAtmosphere.hlsl）
// 作用：被天空盒 Shader（FFTOceanSky.shader）与海面着色器（FFTOcean.shader）共同包含，
//      确保背景天空颜色与水面反射的天空渐变完全一致，海天衔接无色差断层。
// ============================================================================

// 由全局大气控制器设置，独立于海面与天空盒的材质常量缓冲区。
float _OceanGlobalAtmosphereWeight;
half4 _OceanGlobalHorizonColor;
half4 _OceanGlobalZenithColor;
half4 _OceanGlobalFogColor;
float _OceanGlobalFogDistance;
float _OceanGlobalAmbientScale;

struct OceanAtmosphere
{
    half3 horizonColor;
    half3 zenithColor;
    half3 fogColor;
    float fogDistance;
    half ambientScale;
};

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

OceanAtmosphere ResolveOceanAtmosphere(half3 localHorizon, half3 localZenith, float localFogDistance)
{
    half weight = saturate((half)_OceanGlobalAtmosphereWeight);
    OceanAtmosphere atmo;
    atmo.horizonColor = lerp(localHorizon, _OceanGlobalHorizonColor.rgb, weight);
    atmo.zenithColor = lerp(localZenith, _OceanGlobalZenithColor.rgb, weight);
    atmo.fogColor = lerp(localHorizon, _OceanGlobalFogColor.rgb, weight);
    atmo.fogDistance = lerp(localFogDistance, max(1.0, _OceanGlobalFogDistance), (float)weight);
    atmo.ambientScale = lerp(1.0h, max(0.0h, (half)_OceanGlobalAmbientScale), weight);
    return atmo;
}

half3 SampleAtmosphereSky(float3 ray, OceanAtmosphere atmosphere)
{
    return OceanSkyGradient(ray, atmosphere.horizonColor, atmosphere.zenithColor);
}

half3 EvaluateAtmosphereFog(half3 color, float distanceWS, OceanAtmosphere atmosphere)
{
    float fogDistance = max(distanceWS / max(1.0, atmosphere.fogDistance), 1e-6);
    float fog = 1.0 - exp(-pow(fogDistance, 1.45));
    return lerp(color, atmosphere.fogColor, (half)fog);
}

#endif
