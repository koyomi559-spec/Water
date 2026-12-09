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

// x = activeWeight, y = invWidth, z = invHeight, w = isRenderingPlanarReflection
float4 _OceanPlanarReflectionParams;

// A zero cloud weight keeps the legacy atmosphere path active.
float4 _OceanCloudParams0;    // weight, coverage, density, altitude in metres
float4 _OceanCloudParams1;    // world scale, softness, shadow strength, silver lining
float4 _OceanCloudWindOffset; // world XZ drift in metres, detail warp, horizon fade
half4 _OceanCloudLightColor;  // sun tint RGB, multi-scatter lift
half4 _OceanCloudShadowColor; // ambient tint RGB, forward phase g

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

half3 UnapplyAtmosphereFogWithSun(half3 foggedColor, float distanceWS, float3 rayToSurface,
    OceanAtmosphere atmosphere, float3 sunDirection, half3 sunColor, half glowStrength)
{
    float3 horizonRay = normalize(float3(rayToSurface.x, max(0.0, rayToSurface.y), rayToSurface.z));
    half3 fogTarget = atmosphere.fogColor
        + EvaluateSunAtmosphereScatter(horizonRay, atmosphere, sunDirection, sunColor, glowStrength);
    float fogDistance = max(distanceWS / max(1.0, atmosphere.fogDistance), 1e-6);
    float fog = 1.0 - exp(-pow(fogDistance, 1.45));
    return max(0.0h, (foggedColor - fogTarget * (half)fog) * (half)rcp(max(0.15, 1.0 - fog)));
}

struct OceanCloudParams
{
    float weight;
    float coverage;
    float density;
    float altitude;
    float worldScale;
    float softness;
    float shadowStrength;
    float silverLining;
    float phaseG;
};

OceanCloudParams ResolveOceanClouds()
{
    OceanCloudParams clouds;
    clouds.weight = saturate(_OceanCloudParams0.x);
    clouds.coverage = saturate(_OceanCloudParams0.y);
    clouds.density = max(0.0, _OceanCloudParams0.z);
    clouds.altitude = max(150.0, _OceanCloudParams0.w > 1.0 ? _OceanCloudParams0.w : 1200.0);
    clouds.worldScale = _OceanCloudParams1.x > 1e-6 ? _OceanCloudParams1.x : 0.00032;
    clouds.softness = clamp(_OceanCloudParams1.y > 1e-4 ? _OceanCloudParams1.y : 0.24, 0.04, 0.65);
    clouds.shadowStrength = saturate(_OceanCloudParams1.z);
    clouds.silverLining = max(0.0, _OceanCloudParams1.w);
    clouds.phaseG = clamp(_OceanCloudShadowColor.a > 0.01 ? _OceanCloudShadowColor.a : 0.68, 0.35, 0.85);
    return clouds;
}

static const float kOceanEarthRadius = 6371000.0;

float ComputeCloudDomeDistance(float rayY, float altitude)
{
    float y = max(rayY, 0.004);
    float r = kOceanEarthRadius;
    float ry = r * y;
    return sqrt(ry * ry + 2.0 * r * altitude + altitude * altitude) - ry;
}

float2 ProjectRayToCloudXZ(float3 originWS, float3 rayDir, float altitude, out float travelDist)
{
    float relAlt = max(50.0, altitude - originWS.y);
    travelDist = ComputeCloudDomeDistance(rayDir.y, relAlt);
    return originWS.xz + rayDir.xz * travelDist;
}

float OceanCloudHash(float2 cell)
{
    float3 hash = frac(float3(cell.xyx) * 0.1031);
    hash += dot(hash, hash.yzx + 33.33);
    return frac((hash.x + hash.y) * hash.z);
}

float OceanCloudValueNoise(float2 p)
{
    float2 cell = floor(p);
    float2 f = frac(p);
    f = f * f * (3.0 - 2.0 * f);
    float left = lerp(OceanCloudHash(cell), OceanCloudHash(cell + float2(0.0, 1.0)), f.y);
    float right = lerp(OceanCloudHash(cell + float2(1.0, 0.0)), OceanCloudHash(cell + 1.0), f.y);
    return lerp(left, right, f.x);
}

float2 RotateCloudOctave(float2 p)
{
    // 37 degrees between octaves keeps the lattice axes from lining up.
    return mul(float2x2(0.798636, -0.601815, 0.601815, 0.798636), p) * 2.03 + float2(13.7, 7.1);
}

float SampleCloudDensityWithDetail(float2 cloudXZ, OceanCloudParams clouds, float detailAmount)
{
    float2 p = (cloudXZ - _OceanCloudWindOffset.xy) * clouds.worldScale;
    float2 macroP = p * 0.42;
    float macro = 0.68 * OceanCloudValueNoise(macroP)
        + 0.32 * OceanCloudValueNoise(RotateCloudOctave(macroP));

    float2 octave1 = RotateCloudOctave(p);
    float2 octave2 = RotateCloudOctave(octave1);
    float noise0 = OceanCloudValueNoise(p);
    float noise1 = OceanCloudValueNoise(octave1);
    float noise2 = OceanCloudValueNoise(octave2);
    float shape = 0.56 * noise0 + 0.29 * noise1 + 0.15 * noise2;
    float field = lerp(shape, macro, 0.30) * lerp(0.78, 1.10, smoothstep(0.17, 0.76, macro));

    UNITY_BRANCH
    if (detailAmount > 0.0)
    {
        float2 warp = (float2(noise1, noise2) - 0.5) * saturate(_OceanCloudWindOffset.z);
        float erosion = OceanCloudValueNoise(RotateCloudOctave(octave2) + warp);
        field -= (1.0 - erosion) * (0.08 * detailAmount);
    }

    float threshold = lerp(0.77, 0.27, clouds.coverage);
    float mask = smoothstep(threshold - clouds.softness * 0.32, threshold + clouds.softness * 0.68, field);
    return mask * min(3.0, clouds.density);
}

float SampleCloudDensity(float2 cloudXZ, OceanCloudParams clouds, bool highDetail)
{
    return SampleCloudDensityWithDetail(cloudXZ, clouds, highDetail ? 1.0 : 0.0);
}

float OceanCloudHenyeyGreenstein(float alignment, float g)
{
    float inverseRoot = rsqrt(max(1e-4, 1.0 + g * g - 2.0 * g * alignment));
    return (1.0 - g * g) * inverseRoot * inverseRoot * inverseRoot;
}

half3 EvaluateSkyClouds(float3 originWS, float3 ray, half3 skyColor, OceanAtmosphere atmosphere,
    float3 sunDirection, half3 sunColor, half detailLevel, OceanCloudParams clouds, out half cloudTransmittance)
{
    cloudTransmittance = 1.0h;
    half3 shadedSky = skyColor;
    UNITY_BRANCH
    if (clouds.weight > 0.0001 && ray.y > 0.005 && clouds.coverage > 0.0)
    {
        float travelDist;
        float2 cloudXZ = ProjectRayToCloudXZ(originWS, ray, clouds.altitude, travelDist);
        float detailAmount = smoothstep(0.35, 1.0, (float)detailLevel);
        float d = SampleCloudDensityWithDetail(cloudXZ, clouds, detailAmount);
        UNITY_BRANCH
        if (d > 0.001)
        {
            float2 sunOffset = sunDirection.xz / max(0.18, sunDirection.y);
            sunOffset *= rsqrt(max(1.0, dot(sunOffset, sunOffset)));
            float worldStep = rcp(clouds.worldScale);
            float d1 = SampleCloudDensity(cloudXZ + sunOffset * (0.13 * worldStep), clouds, false);
            float d2 = SampleCloudDensity(cloudXZ + sunOffset * (0.34 * worldStep), clouds, false);
            float lightOpticalDepth = d1 * 0.55 + d2 * 0.45;
            float beer = exp(-lightOpticalDepth * 1.15);
            float powder = lerp(0.55, 1.0, 1.0 - exp(-d * 2.2));
            float alignment = clamp(dot(ray, sunDirection), -1.0, 1.0);
            float phase = 0.70 * OceanCloudHenyeyGreenstein(alignment, -0.25)
                + 0.065 * clouds.silverLining * OceanCloudHenyeyGreenstein(alignment, clouds.phaseG);
            float multiScatter = saturate(_OceanCloudLightColor.a) * (1.0 - beer) * 0.35;
            half directEnergy = (half)(powder * (beer * phase + multiScatter));

            half sunUp = (half)smoothstep(-0.06, 0.14, sunDirection.y);
            half3 directLight = sunColor * _OceanCloudLightColor.rgb * sunUp * directEnergy;
            half3 skyAmbientRef = lerp(atmosphere.horizonColor, atmosphere.zenithColor, 0.58h) * atmosphere.ambientScale;
            half heightHint = (half)saturate(1.0 - lightOpticalDepth * 0.52);
            half3 ambientLight = skyAmbientRef * _OceanCloudShadowColor.rgb * lerp(0.38h, 0.95h, heightHint);
            half3 cloudColor = directLight + ambientLight;

            float distanceFade = exp(-travelDist / (clouds.altitude * 18.0));
            float aerialPerspective = lerp(1.0, distanceFade, saturate(_OceanCloudWindOffset.w));
            float horizonFade = smoothstep(0.005, 0.035, ray.y);
            float viewOpticalDepth = d * 1.35 * rsqrt(max(0.12, ray.y));
            half cloudAlpha = (half)(clouds.weight * horizonFade * aerialPerspective * (1.0 - exp(-viewOpticalDepth)));
            cloudTransmittance = 1.0h - cloudAlpha;
            shadedSky = lerp(skyColor, cloudColor, cloudAlpha);
        }
    }
    return shadedSky;
}

half EvaluateProceduralCloudTransmittance(float3 positionWS, float3 sunDirection, OceanCloudParams clouds)
{
    half transmittance = 1.0h;
    UNITY_BRANCH
    if (clouds.weight > 0.0001 && clouds.shadowStrength > 0.0001 && clouds.coverage > 0.0
        && sunDirection.y > 0.01)
    {
        half sunUp = (half)smoothstep(0.01, 0.12, sunDirection.y);
        float travelDist;
        float2 cloudXZ = ProjectRayToCloudXZ(positionWS,
            float3(sunDirection.x, max(sunDirection.y, 0.12), sunDirection.z), clouds.altitude, travelDist);
        float d = SampleCloudDensityWithDetail(cloudXZ, clouds, 0.75);
        half rawTrans = (half)exp(-d * 1.90);
        transmittance = lerp(1.0h, rawTrans, (half)(clouds.weight * clouds.shadowStrength) * sunUp);
    }
    return transmittance;
}

half3 SampleAtmosphereSkyWithSunAndClouds(float3 originWS, float3 ray, OceanAtmosphere atmosphere,
    float3 sunDirection, half3 sunColor, half glowStrength, half detailLevel, out half cloudTransmittance)
{
    half3 sky = SampleAtmosphereSkyWithSun(ray, atmosphere, sunDirection, sunColor, glowStrength);
    cloudTransmittance = 1.0h;
    UNITY_BRANCH
    if (_OceanCloudParams0.x > 0.0001)
    {
        sky = EvaluateSkyClouds(originWS, ray, sky, atmosphere, sunDirection, sunColor,
            detailLevel, ResolveOceanClouds(), cloudTransmittance);
    }
    return sky;
}

#endif
