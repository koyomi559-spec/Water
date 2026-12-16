#ifndef WATER_FFT_OCEAN_ATMOSPHERE_INCLUDED
#define WATER_FFT_OCEAN_ATMOSPHERE_INCLUDED
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"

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
TEXTURE2D(_OceanCloudShadowMap);
float4x4 _OceanCloudShadowMatrix;
float4 _OceanCloudShadowParams; // strength, ready, half extent (m), base altitude (m)
float _OceanVolumetricCloudWeight;
float _OceanCloudDebugMode;
float _OceanVolCloudCameraReady;
float4 _OceanVolCloudLayerParams;  // bottom (m), thickness (m), type, erosion
float4 _OceanVolCloudCirrusParams; // coverage, density, altitude (m), scale (1/m)
float4 _OceanVolCloudLightParams;  // powder strength, scattering octave gain, wind shear (m/s), reserved
float4 _OceanVolCloudWindOffset;   // main wind displacement XZ (m), cirrus displacement XZ (m)

half GetOceanVolumetricCloudWeight()
{
    return saturate((half)_OceanVolumetricCloudWeight);
}

// A zero cloud weight keeps the legacy atmosphere path active.
float4 _OceanCloudParams0; // weight, coverage, density, altitude in metres
float4 _OceanCloudParams1; // world scale, softness, shadow strength, silver lining
float4 _OceanCloudWindOffset; // world XZ drift in metres, detail warp, horizon fade
half4 _OceanCloudLightColor; // sun tint RGB, multi-scatter lift
half4 _OceanCloudShadowColor; // ambient tint RGB, forward phase g

TEXTURE2D(_OceanTransmittanceLut);
TEXTURE2D(_OceanSkyViewLut);
TEXTURE2D(_OceanSkyEnvMap);
TEXTURE3D(_OceanAerialPerspectiveLut);
float _OceanPhysAtmosphereWeight;
float _OceanSkyDebugMode;
float4 _OceanAtmoRayleighMie; // Rayleigh, Mie, Mie anisotropy, ozone
float4 _OceanAtmoFogParams; // salt density, height falloff, exposure, sun disk intensity
half4 _OceanAtmoSkyTint;
half4 _OceanAtmoNightColor;
float4 _OceanAtmoSunDirection;
float4 _OceanSkyEnvParams; // ready, clouds baked, max mip, view height km
float4 _OceanAerialParams; // ready, max distance m, reciprocal max distance, reserved
float4x4 _OceanAerialViewProj;
float4 _OceanAerialCamPos;

TEXTURE3D(_OceanSeaMistFroxelTex);
float4 _OceanSeaMistParams; // ready, near (m), far (m), weight
float4x4 _OceanSeaMistViewProj;
float4 _OceanSeaMistCamPos;
float _MistDebugMode;

static const float kOceanAtmospherePi = 3.14159265359;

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

half3 SampleLegacyAtmosphereSkyWithSun(float3 ray, OceanAtmosphere atmosphere, float3 sunDirection,
                                       half3 sunColor, half glowStrength)
{
    return SampleAtmosphereSky(ray, atmosphere)
        + EvaluateSunAtmosphereScatter(ray, atmosphere, sunDirection, sunColor, glowStrength);
}

half GetOceanPhysicalAtmosphereWeight()
{
    return saturate((half)_OceanPhysAtmosphereWeight) * (_OceanSkyEnvParams.x > 0.5 ? 1.0h : 0.0h);
}

float3 ResolveOceanPhysicalSunDirection(float3 sunDirection)
{
    return _OceanAtmoSunDirection.w > 0.5 ? _OceanAtmoSunDirection.xyz : sunDirection;
}

float2 OceanOctahedralSign(float2 value)
{
    return step(0.0, value) * 2.0 - 1.0;
}

float2 EncodeOceanOctahedral(float3 n)
{
    n /= abs(n.x) + abs(n.y) + abs(n.z);
    float2 p = n.xz;
    if (n.y < 0.0)
        p = (1.0 - abs(p.yx)) * OceanOctahedralSign(p);
    return p * 0.5 + 0.5;
}

float3 DecodeOceanOctahedral(float2 uv)
{
    float2 p = uv * 2.0 - 1.0;
    float3 n = float3(p.x, 1.0 - abs(p.x) - abs(p.y), p.y);
    if (n.y < 0.0)
        n.xz = (1.0 - abs(p.yx)) * OceanOctahedralSign(p);
    return normalize(n);
}

half3 SampleOceanTransmittance(float viewHeightKm, float cosZenith)
{
    const float planetRadius = 6360.0;
    const float atmosphereRadius = 6460.0;
    const float horizonDistance = sqrt((6460.0 - 6360.0) * (6460.0 + 6360.0));
    float r = planetRadius + clamp(viewHeightKm, 0.0, 100.0);
    float rho = sqrt(max(0.0, (r - planetRadius) * (r + planetRadius)));
    float mu = clamp(cosZenith, -1.0, 1.0);
    float projection = r * mu;
    float dMin = atmosphereRadius - r;
    float d = max(0.0, sqrt(max(0.0, projection * projection + dMin * (atmosphereRadius + r))) - projection);
    float2 uv = saturate(float2((d - dMin) / max(rho + horizonDistance - dMin, 1e-5), rho / horizonDistance));
    uv = (0.5 + uv * float2(255.0, 63.0)) / float2(256.0, 64.0);
    return SAMPLE_TEXTURE2D_LOD(_OceanTransmittanceLut, sampler_LinearClamp, uv, 0).rgb;
}

half3 SampleOceanSkyViewLut(float3 ray, float3 sunDirection)
{
    float2 rayH = ray.xz * rsqrt(max(1e-8, dot(ray.xz, ray.xz)));
    float2 sunH = sunDirection.xz * rsqrt(max(1e-8, dot(sunDirection.xz, sunDirection.xz)));
    float u = acos(clamp(dot(rayH, sunH), -1.0, 1.0)) / kOceanAtmospherePi;
    float beta = asin(clamp(ray.y, -1.0, 1.0));
    float v = 0.5 + 0.5 * sign(beta) * sqrt(abs(beta) / (0.5 * kOceanAtmospherePi));
    float2 uv = float2((0.5 + u * 191.0) / 192.0, clamp(v, 0.5 / 108.0, 1.0 - 0.5 / 108.0));
    return SAMPLE_TEXTURE2D_LOD(_OceanSkyViewLut, sampler_LinearClamp, uv, 0).rgb;
}

half3 SampleOceanSkyEnvMap(float3 ray, float roughnessRoot)
{
    return SAMPLE_TEXTURE2D_LOD(_OceanSkyEnvMap, sampler_LinearClamp,
        EncodeOceanOctahedral(ray), saturate(roughnessRoot) * _OceanSkyEnvParams.z).rgb;
}

void EvaluateOceanSeaMistFroxel(float3 positionWS, float distanceWS, out half mistTrans, out half3 mistInscatter)
{
    mistTrans = 1.0h;
    mistInscatter = 0.0h;
    UNITY_BRANCH
    if (_OceanSeaMistParams.x < 0.5 || _OceanSeaMistParams.w <= 0.0 || _OceanPlanarReflectionParams.w > 0.5)
        return;

    float cameraMatch = 1.0 - smoothstep(0.01, 0.05, distance(GetCameraPositionWS(), _OceanSeaMistCamPos.xyz));
    float nearDepth = _OceanSeaMistParams.y;
    float farDepth = _OceanSeaMistParams.z;
    float4 clip = mul(_OceanSeaMistViewProj, float4(positionWS, 1.0));
    if (cameraMatch <= 0.0 || distanceWS <= nearDepth || clip.w <= 1e-5)
        return;

    float2 uv = clip.xy / clip.w * 0.5 + 0.5;
    float2 edge = min(uv, 1.0 - uv);
    float viewMatch = smoothstep(-0.015, 0.0, min(edge.x, edge.y));
    if (viewMatch <= 0.0)
        return;

    // Each integrated voxel stores the result at the end of its depth interval.
    // The near boundary is transparent and the far boundary keeps the accumulated mist.
    const float sliceCount = 64.0;
    float w = log(clamp(distanceWS, nearDepth, farDepth) / nearDepth) / log(farDepth / nearDepth);
    bool densityDebug = _MistDebugMode > 0.5 && _MistDebugMode < 1.5;
    float z = densityDebug ? w : w - 0.5 / sliceCount;
    half4 mist = SAMPLE_TEXTURE3D_LOD(_OceanSeaMistFroxelTex, sampler_LinearClamp, float3(uv, z), 0);
    half weight = (half)(saturate(_OceanSeaMistParams.w) * cameraMatch * viewMatch * saturate(w * sliceCount));
    mistTrans = lerp(1.0h, saturate(mist.a), weight);
    mistInscatter = mist.rgb * weight;
}

void EvaluateOceanSeaMistHorizon(float3 rayDir, out half mistTrans, out half3 mistInscatter)
{
    // A nearby depth section shows the density field in the sky debug view.
    float depth = _MistDebugMode > 0.5 && _MistDebugMode < 1.5 ? 40.0 : _OceanSeaMistParams.z;
    EvaluateOceanSeaMistFroxel(GetCameraPositionWS() + rayDir * depth, depth, mistTrans, mistInscatter);
}

bool OceanSeaMistDebugEnabled()
{
    return _OceanSeaMistParams.x > 0.5 && _OceanSeaMistParams.w > 0.0
        && _MistDebugMode > 0.5 && _OceanPlanarReflectionParams.w < 0.5
        && distance(GetCameraPositionWS(), _OceanSeaMistCamPos.xyz) < 0.05;
}

half3 EvaluateOceanSeaMistDebug(half transmittance, half3 inscatter)
{
    if (_MistDebugMode < 1.5) // DensitySlice
        return saturate(inscatter * 16.0h);
    if (_MistDebugMode < 2.5) // InscatterOnly
        return inscatter;
    if (_MistDebugMode < 3.5) // Transmittance
        return transmittance.xxx;
    return inscatter; // PointLightHalo, isolated during injection
}

void EvaluateOceanFarFogTerms(float3 positionWS, float distanceWS, float3 rayToSurface, float3 sunDirection,
                              out half froxelTrans, out half3 froxelInscatter,
                              out half saltTrans, out half3 saltInscatter)
{
    froxelInscatter = 0.0h;
    froxelTrans = 1.0h;
    UNITY_BRANCH
    if (_OceanAerialParams.x > 0.5 && _OceanPlanarReflectionParams.w < 0.5
        && all(abs(GetCameraPositionWS() - _OceanAerialCamPos.xyz) < 0.01))
    {
        float4 clip = mul(_OceanAerialViewProj, float4(positionWS, 1.0));
        if (clip.w > 1e-5)
        {
            float2 uv = saturate(clip.xy / clip.w * 0.5 + 0.5);
            float linearDepth = saturate(distanceWS * _OceanAerialParams.z);
            float z = sqrt(linearDepth) - 0.5 / 32.0;
            half4 froxel = SAMPLE_TEXTURE3D_LOD(_OceanAerialPerspectiveLut, sampler_LinearClamp, float3(uv, z), 0);
            half start = (half)saturate(linearDepth * (32.0 * 32.0));
            froxelInscatter = froxel.rgb * start;
            froxelTrans = lerp(1.0h, saturate(froxel.a), start);
        }
    }

    float yCam = max(0.0, GetCameraPositionWS().y);
    float yTgt = max(0.0, positionWS.y);
    float b = max(0.005, _OceanAtmoFogParams.y);
    float x = b * (yTgt - yCam);
    // Integrate from the lower endpoint to avoid exp(-x) overflow on descending rays.
    float delta = abs(x);
    float heightFactor = delta < 1e-4
                             ? (1.0 - 0.5 * delta + delta * delta * (1.0 / 6.0))
                             : (1.0 - exp(-delta)) / delta;
    float tauSalt = max(0.0, _OceanAtmoFogParams.x) * max(0.0, distanceWS)
        * exp(-b * min(yCam, yTgt)) * max(0.0, heightFactor);
    saltTrans = (half)exp(-tauSalt);
    float3 horizonRay = normalize(float3(rayToSurface.x, max(0.002, rayToSurface.y), rayToSurface.z));
    saltInscatter = SampleOceanSkyViewLut(horizonRay, ResolveOceanPhysicalSunDirection(sunDirection)) * (1.0h -
        saltTrans);
}

void EvaluateOceanAerialFogTerms(float3 positionWS, float distanceWS, float3 rayToSurface,
                                 OceanAtmosphere atmosphere, float3 sunDirection, half3 sunColor, half glowStrength,
                                 out half totalTransmittance, out half3 totalInscatter, out half froxelTrans,
                                 out half saltTrans)
{
    half mistTrans;
    half3 mistInscatter, froxelInscatter, saltInscatter;
    EvaluateOceanSeaMistFroxel(positionWS, distanceWS, mistTrans, mistInscatter);
    EvaluateOceanFarFogTerms(positionWS, distanceWS, rayToSurface, sunDirection,
        froxelTrans, froxelInscatter, saltTrans, saltInscatter);
    totalTransmittance = mistTrans * froxelTrans * saltTrans;
    totalInscatter = mistInscatter + mistTrans * (froxelInscatter + froxelTrans * saltInscatter);
}

half3 ApplyOceanAerialFog(half3 color, half totalTransmittance, half3 totalInscatter)
{
    return color * totalTransmittance + totalInscatter;
}

half3 InvertOceanAerialFog(half3 foggedColor, half totalTransmittance, half3 totalInscatter)
{
    return max(0.0h, (foggedColor - totalInscatter) * (half)rcp(max(0.15, (float)totalTransmittance)));
}

half3 SampleAtmosphereSkyWithSun(float3 ray, OceanAtmosphere atmosphere, float3 sunDirection,
                                 half3 sunColor, half glowStrength)
{
    half physWeight = GetOceanPhysicalAtmosphereWeight();
    UNITY_BRANCH
    if (physWeight >= 0.9999h)
        return SampleOceanSkyViewLut(ray, ResolveOceanPhysicalSunDirection(sunDirection));

    half3 result = SampleLegacyAtmosphereSkyWithSun(ray, atmosphere, sunDirection, sunColor, glowStrength);
    UNITY_BRANCH
    if (physWeight > 0.0001h)
        result = lerp(result, SampleOceanSkyViewLut(ray, ResolveOceanPhysicalSunDirection(sunDirection)),
                      physWeight);
    return result;
}

// 与天空盒同源的远雾：雾目标色叠加水平化视线方向上的太阳大气散射，保证太阳下方海平线无色差。
void EvaluateOceanLegacyFogWithSunTerms(float distanceWS, float3 rayToSurface, OceanAtmosphere atmosphere,
    float3 sunDirection, half3 sunColor, half glowStrength, out half3 fogTarget, out float fog)
{
    float3 horizonRaw = float3(rayToSurface.x, max(0.0, rayToSurface.y), rayToSurface.z);
    float horizonLenSq = dot(horizonRaw, horizonRaw);
    float3 horizonRay = horizonLenSq > 1e-8 ? horizonRaw * rsqrt(horizonLenSq) : float3(1.0, 0.0, 0.0);
    fogTarget = atmosphere.fogColor
        + EvaluateSunAtmosphereScatter(horizonRay, atmosphere, sunDirection, sunColor, glowStrength);
    float fogDistance = max(distanceWS / max(1.0, atmosphere.fogDistance), 1e-6);
    fog = 1.0 - exp(-pow(fogDistance, 1.45));
}

void ResolveOceanFogWithSunTerms(float3 positionWS, float distanceWS, float3 rayToSurface, float3 sunDirection,
    half3 fogTarget, float fog, half physWeight, half mistTrans, half3 mistInscatter,
    out half totalTrans, out half3 totalInscatter)
{
    half farTrans = (half)(1.0 - fog);
    half3 farInscatter = fogTarget * (half)fog;
    UNITY_BRANCH
    if (physWeight > 0.0001h)
    {
        half froxelTrans, saltTrans;
        half3 froxelInscatter, saltInscatter;
        EvaluateOceanFarFogTerms(positionWS, distanceWS, rayToSurface, sunDirection,
            froxelTrans, froxelInscatter, saltTrans, saltInscatter);
        farTrans = lerp(farTrans, froxelTrans * saltTrans, physWeight);
        farInscatter = lerp(farInscatter, froxelInscatter + froxelTrans * saltInscatter, physWeight);
    }
    totalTrans = mistTrans * farTrans;
    totalInscatter = mistInscatter + mistTrans * farInscatter;
}

half3 EvaluateAtmosphereFogWithSun(half3 color, float distanceWS, float3 rayToSurface,
                                   OceanAtmosphere atmosphere, float3 sunDirection, half3 sunColor, half glowStrength)
{
    float3 positionWS = GetCameraPositionWS() + rayToSurface * distanceWS;
    half mistTrans, totalTrans;
    half3 mistInscatter, totalInscatter;
    EvaluateOceanSeaMistFroxel(positionWS, distanceWS, mistTrans, mistInscatter);
    half3 result;
    UNITY_BRANCH
    if (OceanSeaMistDebugEnabled())
    {
        result = EvaluateOceanSeaMistDebug(mistTrans, mistInscatter);
    }
    else
    {
        half3 fogTarget;
        float fog;
        EvaluateOceanLegacyFogWithSunTerms(distanceWS, rayToSurface, atmosphere, sunDirection, sunColor, glowStrength,
            fogTarget, fog);
        half physWeight = GetOceanPhysicalAtmosphereWeight();
        UNITY_BRANCH
        if (physWeight <= 0.0001h && mistTrans == 1.0h && all(mistInscatter == 0.0h))
        {
            result = lerp(color, fogTarget, (half)fog);
        }
        else
        {
            ResolveOceanFogWithSunTerms(positionWS, distanceWS, rayToSurface, sunDirection, fogTarget, fog,
                physWeight, mistTrans, mistInscatter, totalTrans, totalInscatter);
            result = ApplyOceanAerialFog(color, totalTrans, totalInscatter);
        }
    }
    return result;
}

half3 UnapplyAtmosphereFogWithSun(half3 foggedColor, float distanceWS, float3 rayToSurface,
                                  OceanAtmosphere atmosphere, float3 sunDirection, half3 sunColor, half glowStrength)
{
    float3 positionWS = GetCameraPositionWS() + rayToSurface * distanceWS;
    half mistTrans, totalTrans;
    half3 mistInscatter, totalInscatter;
    EvaluateOceanSeaMistFroxel(positionWS, distanceWS, mistTrans, mistInscatter);
    half3 fogTarget;
    float fog;
    EvaluateOceanLegacyFogWithSunTerms(distanceWS, rayToSurface, atmosphere, sunDirection, sunColor, glowStrength,
        fogTarget, fog);
    half physWeight = GetOceanPhysicalAtmosphereWeight();
    UNITY_BRANCH
    if (physWeight <= 0.0001h && mistTrans == 1.0h && all(mistInscatter == 0.0h))
    {
        foggedColor = max(0.0h, (foggedColor - fogTarget * (half)fog) * (half)rcp(max(0.15, 1.0 - fog)));
        totalTrans = 1.0h;
        totalInscatter = 0.0h;
    }
    else
    {
        ResolveOceanFogWithSunTerms(positionWS, distanceWS, rayToSurface, sunDirection, fogTarget, fog,
            physWeight, mistTrans, mistInscatter, totalTrans, totalInscatter);
    }
    return InvertOceanAerialFog(foggedColor, totalTrans, totalInscatter);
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

// The shadow pass writes UVs using the same platform Y convention.
float3 ProjectOceanCloudShadow(float3 positionWS)
{
    float3 ndc = mul(_OceanCloudShadowMatrix, float4(positionWS, 1.0)).xyz;
    float2 uv = ndc.xy * 0.5 + 0.5;
#if UNITY_UV_STARTS_AT_TOP
    uv.y = 1.0 - uv.y;
#endif
    return float3(uv, ndc.z);
}

half SampleOceanCloudShadowTransmittance(float3 positionWS, float3 sunDirection)
{
    half result = 1.0h;
    UNITY_BRANCH
    if (_OceanCloudShadowParams.y > 0.5)
    {
        float3 projection = ProjectOceanCloudShadow(positionWS);
        float2 edge = min(projection.xy, 1.0 - projection.xy);
        float edgeDistance = min(edge.x, edge.y);
        if (edgeDistance > 0.0 && projection.z >= 0.0 && projection.z <= 1.0)
        {
            half transmittance = SAMPLE_TEXTURE2D_LOD(_OceanCloudShadowMap, sampler_LinearClamp, projection.xy, 0).r;
            half strength = saturate((half)_OceanCloudShadowParams.x) * (half)smoothstep(0.0, 0.08, edgeDistance);
            result = lerp(1.0h, saturate(transmittance), strength);
        }
    }
    else
    {
        result = EvaluateProceduralCloudTransmittance(positionWS, sunDirection, ResolveOceanClouds());
    }
    return result;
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
