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

// 太阳大气前向（米氏）散射：宽晕 + 中晕，地平线附近偏暖；太阳落入地平线以下时严格归零。
half3 EvaluateSunAtmosphereScatter(float3 ray, OceanAtmosphere atmosphere, float3 sunDirection,
    half3 sunColor, half glowStrength)
{
    half sunUp = (half)smoothstep(-0.08, 0.18, sunDirection.y);
    half horizonBand = (half)pow(1.0 - saturate(ray.y), 3.5);
    float alignment = saturate(dot(ray, sunDirection));
    half broadMie = (half)pow(alignment, 5.0) * (0.020h + 0.055h * horizonBand);
    half midMie = (half)pow(alignment, 42.0) * (0.055h + 0.040h * horizonBand);
    half3 mieTint = sunColor * lerp(half3(0.86h, 0.91h, 1.0h), half3(1.08h, 0.96h, 0.82h), horizonBand);
    return mieTint * ((broadMie + midMie) * sunUp * max(0.0h, glowStrength));
}

half3 SampleAtmosphereSkyWithSun(float3 ray, OceanAtmosphere atmosphere, float3 sunDirection,
    half3 sunColor, half glowStrength)
{
    return SampleAtmosphereSky(ray, atmosphere)
        + EvaluateSunAtmosphereScatter(ray, atmosphere, sunDirection, sunColor, glowStrength);
}

// 与天空盒同源的远雾：雾目标色叠加水平化视线方向上的太阳大气散射，保证太阳下方海平线无色差。
half3 EvaluateAtmosphereFogWithSun(half3 color, float distanceWS, float3 rayToSurface,
    OceanAtmosphere atmosphere, float3 sunDirection, half3 sunColor, half glowStrength)
{
    float3 horizonRay = normalize(float3(rayToSurface.x, max(0.0, rayToSurface.y), rayToSurface.z));
    half3 fogTarget = atmosphere.fogColor
        + EvaluateSunAtmosphereScatter(horizonRay, atmosphere, sunDirection, sunColor, glowStrength);
    float fogDistance = max(distanceWS / max(1.0, atmosphere.fogDistance), 1e-6);
    float fog = 1.0 - exp(-pow(fogDistance, 1.45));
    return lerp(color, fogTarget, (half)fog);
}

#endif
