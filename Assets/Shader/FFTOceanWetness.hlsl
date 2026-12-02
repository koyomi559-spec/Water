#ifndef WATER_FFT_OCEAN_WETNESS_INCLUDED
#define WATER_FFT_OCEAN_WETNESS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

// Optional global water level, swell lift, strength multiplier and rain wetness.
float4 _OceanWetnessGlobalParams;

struct OceanWetnessParams
{
    float wetnessHeight;
    float splashHeight;
    half wetDarkening;
    half wetSmoothness;
    half streakStrength;
};

struct OceanWetnessResult
{
    half3 albedo;
    half smoothness;
    float3 normalWS;
    half wetnessMask;
};

OceanWetnessParams CreateDefaultOceanWetnessParams(float wetnessHeight = 0.65, float splashHeight = 0.45,
    half wetDarkening = 0.56h, half wetSmoothness = 0.82h, half streakStrength = 0.12h)
{
    OceanWetnessParams wetness;
    wetness.wetnessHeight = wetnessHeight;
    wetness.splashHeight = splashHeight;
    wetness.wetDarkening = wetDarkening;
    wetness.wetSmoothness = wetSmoothness;
    wetness.streakStrength = streakStrength;
    return wetness;
}

float OceanWetnessHash(float3 cell)
{
    float3 hash = frac(cell * 0.1031);
    hash += dot(hash, hash.yzx + 33.33);
    return frac((hash.x + hash.y) * hash.z);
}

float SampleOceanWetnessNoise(float3 position)
{
    float3 cell = floor(position);
    float3 f = frac(position);
    f = f * f * (3.0 - 2.0 * f);
    float4 lower = float4(OceanWetnessHash(cell), OceanWetnessHash(cell + float3(1, 0, 0)),
        OceanWetnessHash(cell + float3(0, 1, 0)), OceanWetnessHash(cell + float3(1, 1, 0)));
    cell.z += 1.0;
    float4 upper = float4(OceanWetnessHash(cell), OceanWetnessHash(cell + float3(1, 0, 0)),
        OceanWetnessHash(cell + float3(0, 1, 0)), OceanWetnessHash(cell + float3(1, 1, 0)));
    float4 plane = lerp(lower, upper, f.z);
    float2 rows = lerp(plane.xz, plane.yw, f.x);
    return lerp(rows.x, rows.y, f.y);
}

half EvaluateOceanWetnessMask(float3 positionWS, OceanWetnessParams wetness)
{
    float waterLevel = _OceanWetnessGlobalParams.x + _OceanWetnessGlobalParams.y;
    float heightAboveWater = positionWS.y - waterLevel;
    float mask = 1.0;
    UNITY_BRANCH
    if (heightAboveWater > 0.0)
    {
        float scale = _OceanWetnessGlobalParams.z > 0.0 ? _OceanWetnessGlobalParams.z : 1.0;
        float rain = saturate(_OceanWetnessGlobalParams.w * scale);
        float bandHeight = max(0.0, wetness.wetnessHeight) * scale;
        float splashHeight = max(0.0, wetness.splashHeight) * scale;
        mask = rain;

        UNITY_BRANCH
        if (heightAboveWater < bandHeight + splashHeight)
        {
            float swell = sin(dot(positionWS.xz, float2(0.31, 0.19)) - _Time.y * 0.7);
            float noise = SampleOceanWetnessNoise(positionWS * 2.4);
            float localBand = bandHeight * (0.78 + 0.17 * noise + 0.05 * swell);
            float damp = 1.0 - smoothstep(0.0, max(0.001, localBand), heightAboveWater);
            float splash = (0.18 + 0.32 * noise)
                * (1.0 - smoothstep(0.0, max(0.001, splashHeight), max(0.0, heightAboveWater - localBand)));
            mask = lerp(saturate(damp + (1.0 - damp) * splash), 1.0, rain);
        }
    }

    return (half)mask;
}

OceanWetnessResult ApplyOceanWetness(float3 positionWS, float3 normalWS, half3 baseAlbedo,
    half baseSmoothness, OceanWetnessParams wetness)
{
    OceanWetnessResult result;
    result.wetnessMask = EvaluateOceanWetnessMask(positionWS, wetness);
    half luminance = dot(baseAlbedo, half3(0.2126h, 0.7152h, 0.0722h));
    half3 wetAlbedo = max(0.0h, lerp(luminance.xxx, baseAlbedo, 1.18h)) * saturate(wetness.wetDarkening);
    result.albedo = lerp(baseAlbedo, wetAlbedo, result.wetnessMask);
    result.smoothness = lerp(baseSmoothness, saturate(wetness.wetSmoothness), result.wetnessMask);

    float3 unitNormal = SafeNormalize(normalWS);
    float streakWeight = result.wetnessMask * wetness.streakStrength * saturate(1.0 - abs(unitNormal.y));
    UNITY_BRANCH
    if (streakWeight > 0.0)
    {
        // Squash noise vertically and move its features down the wall.
        float3 streakUV = positionWS * float3(9.0, 0.7, 9.0) + float3(0.0, _Time.y * 0.15, 0.0);
        float streak = SampleOceanWetnessNoise(streakUV) * 2.0 - 1.0;
        float3 acrossStreak = cross(unitNormal, float3(0.0, 1.0, 0.0));
        unitNormal = SafeNormalize(unitNormal + acrossStreak * (streak * streakWeight));
    }
    result.normalWS = unitNormal;
    return result;
}

#endif
