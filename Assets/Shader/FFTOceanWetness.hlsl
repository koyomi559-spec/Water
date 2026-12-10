#ifndef WATER_FFT_OCEAN_WETNESS_INCLUDED
#define WATER_FFT_OCEAN_WETNESS_INCLUDED

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"
#include "FFTOceanCoastalField.hlsl"
#include "FFTOceanRain.hlsl"

// Water level, swell lift, splash multiplier, rain intensity.
float4 _OceanWetnessGlobalParams;
TEXTURE2D(_OceanMainDisplacementTex);
float4 _OceanMainWaveParams; // Tiling, half texel, band weight, active.

struct OceanWetnessParams
{
    float wetnessHeight;
    float splashHeight;
    half wetDarkening;
    half wetSmoothness;
    half streakStrength;
    half wetnessEnabled;
    half porosity;
    half filmStrength;
    half puddleStrength;
    half rainRippleStrength;
    float rainRippleScale;
    float rainRippleSpeed;
    float rainRippleDistance;
    half swashDryTime;
    float intertidalHeight;
    half intertidalMossStrength;
    half saltEdgeStrength;
    half3 intertidalMossColor;
    half3 saltEdgeColor;
};

struct OceanWetnessResult
{
    half3 albedo;
    half smoothness;
    float3 normalWS;
    half wetnessMask;
    half poreWetness;
    half filmMask;
    half puddleMask;
    half filmSmoothness;
    float3 filmNormalWS;
    half rainRippleMask;
    half intertidalMask;
    float dynamicWaterLevel;
    half swashHysteresis;
    half rainSplashCrown;
};

OceanWetnessParams CreateDefaultOceanWetnessParams(float wetnessHeight = 0.65, float splashHeight = 0.45,
                                                   half wetDarkening = 0.56h, half wetSmoothness = 0.82h,
                                                   half streakStrength = 0.12h)
{
    OceanWetnessParams wetness;
    wetness.wetnessHeight = wetnessHeight;
    wetness.splashHeight = splashHeight;
    wetness.wetDarkening = wetDarkening;
    wetness.wetSmoothness = wetSmoothness;
    wetness.streakStrength = streakStrength;
    wetness.wetnessEnabled = 1.0h;
    wetness.porosity = 0.65h;
    wetness.filmStrength = 1.0h;
    wetness.puddleStrength = 0.65h;
    wetness.rainRippleStrength = 0.75h;
    wetness.rainRippleScale = 3.2;
    wetness.rainRippleSpeed = 1.0;
    wetness.rainRippleDistance = 42.0;
    wetness.swashDryTime = 0.72h;
    wetness.intertidalHeight = 0.85;
    wetness.intertidalMossStrength = 0.0h;
    wetness.saltEdgeStrength = 0.0h;
    wetness.intertidalMossColor = half3(0.14h, 0.21h, 0.11h);
    wetness.saltEdgeColor = half3(0.78h, 0.77h, 0.72h);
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

float GetOceanWetnessTime()
{
    return (_OceanMainWaveParams.w > 0.5 || _OceanCoastalFieldParams.x > 0.5) ? _OceanSimulationTime : _Time.y;
}

void EvaluateOceanWetnessWaterline(float2 worldXZ, float simTime, float dryTime,
                                   out float waveLift, out float riseToSwashPeak, out half swashHysteresis)
{
    waveLift = 0.0;
    riseToSwashPeak = 0.0;
    swashHysteresis = 0.0h;
    UNITY_BRANCH
    if (_OceanMainWaveParams.w > 0.5 && _OceanMainWaveParams.x > 0.0)
    {
        float2 uv = worldXZ * _OceanMainWaveParams.x + _OceanMainWaveParams.y;
        waveLift = SAMPLE_TEXTURE2D_LOD(_OceanMainDisplacementTex, sampler_LinearRepeat, uv, 3.0).y
            * _OceanMainWaveParams.z;
    }

    UNITY_BRANCH
    if (_OceanCoastalFieldParams.x <= 0.5)
        return;

    OceanCoastalSample field = SampleOceanCoastalField(worldXZ);
    float dampDepth = max(0.01, _OceanCoastalWaveParams.w);
    float sdfDamp = smoothstep(0.0, max(24.0, dampDepth * 4.0), max(0.0, field.sdf));
    waveLift *= lerp(1.0, lerp(0.12, 1.0, sdfDamp), field.domainMask);

    float height = _OceanCoastalWaveParams.z;
    float swashStrength = max(0.0, _OceanCoastalFieldParams.w);
    UNITY_BRANCH
    if (field.domainMask <= 0.0 || height <= 0.0 || swashStrength <= 0.0
        || dot(field.inwardNormalXZ, field.inwardNormalXZ) < 0.5)
        return;

    float wavelength = max(0.1, _OceanCoastalWaveParams.x);
    float speed = max(0.0, _OceanCoastalWaveParams.y);
    float effectiveDepth = min(max(0.0, field.waterDepth), max(0.0, field.sdf) * 0.25 + 0.1);
    float breakingDepth = max(0.05, height / 0.78);
    float collapse = smoothstep(0.12 * breakingDepth, breakingDepth, effectiveDepth);
    float2 alongshore = float2(-field.inwardNormalXZ.y, field.inwardNormalXZ.x);
    float dryCycles = lerp(0.22, 1.15, saturate(dryTime));

    float instantSwashLift = 0.0;
    float peakSwashLift = 0.0;
    float tailSwashLift = 0.0;
    // Match E01's two phase origins and retain the crest footprint as the water drains.
    [unroll]
    for (int group = 0; group < 2; group++)
    {
        float groupWeight = group == 0 ? 0.68 : 0.32;
        float groupWaveNumber = TWO_PI / (wavelength * (group == 0 ? 1.0 : 0.71));
        float phaseOffset = group == 0 ? 0.0 : 1.9 + dot(worldXZ - _OceanCoastalFieldBounds.xy, alongshore) * 0.07;
        float coastPhase = phaseOffset - simTime * speed * groupWaveNumber;
        float pulseNow = smoothstep(0.0, 1.0, sin(coastPhase) * 0.5 + 0.5);
        float phaseSincePeak = frac((HALF_PI - coastPhase) * (1.0 / TWO_PI));
        float dryDecay = exp(-phaseSincePeak / dryCycles);
        float swashTailPulse = max(pulseNow, dryDecay);
        float slope, front;
        float swashNow = EvaluateCoastalSwash(field.waterDepth, field.sdf, coastPhase, wavelength, height, slope,
                                              front);
        float swashPeak = EvaluateCoastalSwash(field.waterDepth, field.sdf, HALF_PI, wavelength, height, slope, front);
        float swashWeight = groupWeight * swashStrength * field.domainMask * (1.0 - collapse);
        instantSwashLift += swashNow * swashWeight;
        peakSwashLift += swashPeak * swashWeight;
        tailSwashLift += swashPeak * swashTailPulse * swashWeight;
    }

    waveLift += instantSwashLift;
    riseToSwashPeak = max(0.0, peakSwashLift - instantSwashLift);
    swashHysteresis = (half)saturate(tailSwashLift / max(0.03, height * 0.22));
}

float EvaluateOceanWetnessTotal(float3 positionWS, float normalY, OceanWetnessParams wetness,
                                float4 globalParams, float simTime, out float waterLevel, out half swashHysteresis)
{
    float waveLift, riseToSwashPeak;
    EvaluateOceanWetnessWaterline(positionWS.xz, simTime, wetness.swashDryTime, waveLift, riseToSwashPeak, swashHysteresis);
    waterLevel = globalParams.x + globalParams.y + waveLift;

    float heightAboveWater = positionWS.y - waterLevel;
    float scale = globalParams.z > 0.0 ? globalParams.z : 1.0;
    float bandHeight = max(0.0, wetness.wetnessHeight) * scale;
    float splashHeight = max(0.0, wetness.splashHeight) * scale;
    float bandWetness = 1.0 - smoothstep(0.0, max(0.001, bandHeight), heightAboveWater);
    UNITY_BRANCH
    if (heightAboveWater > 0.0 && heightAboveWater < bandHeight + splashHeight)
    {
        float noise = SampleOceanWetnessNoise(positionWS * 2.4);
        float localBand = bandHeight * lerp(0.78, 1.0, noise);
        float damp = 1.0 - smoothstep(0.0, max(0.001, localBand), heightAboveWater);
        float splash = lerp(0.18, 0.50, noise) * (1.0 - smoothstep(0.0, max(0.001, splashHeight),
                                                                   max(0.0, heightAboveWater - localBand)));
        bandWetness = lerp(damp, 1.0, splash);
    }

    // The residual reaches the previous crest's wet footprint while the live waterline retreats.
    float heightAbovePeak = heightAboveWater - riseToSwashPeak;
    float heightFade = 1.0 - smoothstep(0.0, max(0.001, bandHeight + splashHeight), heightAbovePeak);
    float surfaceWetness = max(bandWetness, swashHysteresis * heightFade);
    float rainWet = saturate(globalParams.w * lerp(0.55, 1.0, saturate(normalY * 0.5 + 0.5)));
    return (1.0 - (1.0 - surfaceWetness) * (1.0 - rainWet)) * saturate(wetness.wetnessEnabled);
}

half EvaluateOceanWetnessMask(float3 positionWS, OceanWetnessParams wetness, float4 globalParams)
{
    float waterLevel;
    half swashHysteresis;
    // The compatibility overload has no surface normal, so use neutral rain exposure.
    return (half)EvaluateOceanWetnessTotal(positionWS, 0.0, wetness, globalParams, GetOceanWetnessTime(),
                                           waterLevel, swashHysteresis);
}

OceanWetnessResult ApplyOceanWetness(float3 positionWS, float3 normalWS, half3 baseAlbedo,
                                     half baseSmoothness, OceanWetnessParams wetness, float4 globalParams,
                                     float distanceWS)
{
    // Evaluate derivatives before any divergent wetness or rain branch.
    float2 worldDx = ddx(positionWS.xz);
    float2 worldDy = ddy(positionWS.xz);

    OceanWetnessResult result = (OceanWetnessResult)0;
    float3 unitNormal = SafeNormalize(normalWS);
    float simTime = GetOceanWetnessTime();
    float rainIntensity = saturate(globalParams.w);
    float totalWetness = EvaluateOceanWetnessTotal(positionWS, unitNormal.y, wetness, globalParams, simTime,
                                                   result.dynamicWaterLevel, result.swashHysteresis);
    result.wetnessMask = (half)totalWetness;

    half porosity = saturate(wetness.porosity);
    result.poreWetness = (half)smoothstep(0.0, 0.58, totalWetness);
    half poreFill = porosity * result.poreWetness;
    half luminance = dot(baseAlbedo, half3(0.2126h, 0.7152h, 0.0722h));
    half3 wetAlbedo = max(0.0h, lerp(luminance.xxx, baseAlbedo, 1.18h)) * saturate(wetness.wetDarkening);
    result.albedo = lerp(baseAlbedo, wetAlbedo, poreFill * poreFill);
    result.smoothness = baseSmoothness + max(0.0h, saturate(wetness.wetSmoothness) - baseSmoothness)
        * (0.35h * poreFill);

    float relativeHeight = positionWS.y - result.dynamicWaterLevel;
    float intertidalStrength = max(wetness.intertidalMossStrength, wetness.saltEdgeStrength);
    UNITY_BRANCH
    if (wetness.wetnessEnabled > 0.0h && intertidalStrength > 0.0 && wetness.intertidalHeight > 0.0)
    {
        float tideHeight = relativeHeight / wetness.intertidalHeight;
        float zone = 1.0 - smoothstep(0.05, 1.0, abs(tideHeight));
        float breakup = CoastalValueNoise(positionWS.xz * 1.2);
        half moss = (half)(zone * breakup * totalWetness * wetness.intertidalMossStrength);
        half salt = (half)(smoothstep(0.0, 0.30, tideHeight) * (1.0 - smoothstep(0.60, 1.0, tideHeight))
            * breakup * (1.0 - totalWetness) * wetness.saltEdgeStrength * saturate(wetness.wetnessEnabled));
        result.intertidalMask = saturate(moss + salt);
        result.albedo = lerp(lerp(result.albedo, wetness.intertidalMossColor, moss), wetness.saltEdgeColor, salt);
    }

    result.filmMask = (half)saturate(smoothstep(lerp(0.22, 0.45, (float)porosity), 0.95, totalWetness)
        * wetness.filmStrength);
    result.filmSmoothness = saturate(wetness.wetSmoothness);
    float streakWeight = result.wetnessMask * wetness.streakStrength * saturate(1.0 - abs(unitNormal.y));
    UNITY_BRANCH
    if (streakWeight > 0.0)
    {
        float3 horizontal = SafeNormalize(cross(float3(0.0, 1.0, 0.0), unitNormal));
        // Rain sets the rate. A bounded phase offset advances the flow as the wall gets wetter.
        float flow = simTime * lerp(0.15, 0.75, rainIntensity) + 0.45 * totalWetness;
        float3 streakUV = positionWS * float3(9.0, 0.7, 9.0) + float3(0.0, flow, 0.0);
        const float stepSize = 0.36;
        float3 offset = horizontal * stepSize;
        float gradient = (SampleOceanWetnessNoise(streakUV + offset)
            - SampleOceanWetnessNoise(streakUV - offset)) / (2.0 * stepSize);
        unitNormal = SafeNormalize(unitNormal - horizontal * (gradient * streakWeight));
    }
    result.normalWS = unitNormal;

    float upward = smoothstep(0.62, 0.92, unitNormal.y);
    UNITY_BRANCH
    if (upward * result.filmMask * wetness.puddleStrength > 0.0)
    {
        float basin = 1.0 - smoothstep(0.22, 0.68, CoastalValueNoise(positionWS.xz * 0.65));
        result.puddleMask = (half)saturate(upward * basin * result.filmMask * wetness.puddleStrength);
    }
    result.filmNormalWS = SafeNormalize(lerp(unitNormal, float3(0.0, 1.0, 0.0), result.puddleMask));

    float rippleWeight = result.puddleMask * saturate(wetness.rainRippleStrength);
    UNITY_BRANCH
    if (rippleWeight * rainIntensity > 0.001)
    {
        OceanRainRipples rain = EvaluateOceanRainRipples(positionWS.xz, worldDx, worldDy, simTime, distanceWS,
                                                         rainIntensity, wetness.rainRippleScale,
                                                         wetness.rainRippleSpeed, wetness.rainRippleDistance, 1.0);
        result.filmNormalWS = SafeNormalize(
            result.filmNormalWS - float3(rain.slope.x, 0.0, rain.slope.y) * rippleWeight);
        float roughness = 1.0 - result.filmSmoothness;
        result.filmSmoothness = (half)(1.0 - saturate(sqrt(roughness * roughness
            + rain.variance * rippleWeight * rippleWeight)));
        result.rainRippleMask = (half)saturate(length(rain.slope) * rippleWeight);
        result.rainSplashCrown = (half)saturate(rain.splashCrown * rippleWeight);
    }

    return result;
}

OceanWetnessResult ApplyOceanWetness(float3 positionWS, float3 normalWS, half3 baseAlbedo,
                                     half baseSmoothness, OceanWetnessParams wetness, float4 globalParams)
{
    return ApplyOceanWetness(positionWS, normalWS, baseAlbedo, baseSmoothness, wetness, globalParams,
                             distance(positionWS, GetCameraPositionWS()));
}

#endif
