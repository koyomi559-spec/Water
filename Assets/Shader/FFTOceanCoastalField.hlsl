#ifndef FFT_OCEAN_COASTAL_FIELD_INCLUDED
#define FFT_OCEAN_COASTAL_FIELD_INCLUDED

TEXTURE2D(_OceanCoastalFieldTex);
float4 _OceanCoastalFieldBounds; // minX, minZ, reciprocal size X/Z
float4 _OceanCoastalFieldParams; // active, maxDepth, breakerStrength, swashStrength
float4 _OceanCoastalWaveParams;  // wavelength, speed, height, shoreDampDepth
float _OceanSimulationTime;

struct OceanCoastalSample
{
    float waterDepth;
    float sdf;
    float2 inwardNormalXZ;
    float domainMask;
};

struct OceanCoastalWave
{
    float3 displacementWS;
    float2 highFreqSlope;
    float breakerFoam;
    float swashHeight;
    float fftAttenuation;
};

OceanCoastalSample SampleOceanCoastalField(float2 worldXZ)
{
    OceanCoastalSample field = (OceanCoastalSample)0;
    float2 uv = (worldXZ - _OceanCoastalFieldBounds.xy) * _OceanCoastalFieldBounds.zw;
    float2 edge = min(uv, 1.0 - uv);
    field.domainMask = smoothstep(0.0, 0.08, min(edge.x, edge.y));
    UNITY_BRANCH
    if (field.domainMask > 0.0)
    {
        float4 texel = SAMPLE_TEXTURE2D_LOD(_OceanCoastalFieldTex, sampler_LinearClamp, uv, 0);
        field.waterDepth = texel.r;
        field.sdf = texel.g;
        float2 inward = texel.ba;
        float lengthSq = dot(inward, inward);
        field.inwardNormalXZ = lengthSq > 1e-6 ? inward * rsqrt(max(lengthSq, 1e-6)) : 0.0;
    }
    return field;
}

float EvaluateCoastalSwash(float depth, float sdf, float coastPhase, float wavelength, float height,
    out float inwardSlope, out float swashFront)
{
    // Each crest feeds a thin film whose run-up front advances, peaks and drains back.
    float pulse = smoothstep(0.0, 1.0, sin(coastPhase) * 0.5 + 0.5);
    float runup = wavelength * lerp(0.03, 0.20, pulse);
    float runupFraction = saturate(abs(sdf) / runup);
    float ribbon = 1.0 - smoothstep(0.0, 1.0, runupFraction);
    float terrainLimit = 1.0 - smoothstep(0.0, max(0.03, height * 0.50), max(0.0, -depth));
    float amplitude = height * 0.22 * pulse * terrainLimit;
    inwardSlope = amplitude * sign(sdf) * (4.0 * runupFraction * (1.0 - runupFraction) / runup);
    swashFront = smoothstep(0.55, 0.98, 1.0 - runupFraction) * pulse * terrainLimit;
    return amplitude * ribbon;
}

float CoastalHash21(float2 cell)
{
    float3 hash = frac(cell.xyx * 0.1031);
    hash += dot(hash, hash.yzx + 33.33);
    return frac((hash.x + hash.y) * hash.z);
}

float CoastalValueNoise(float2 p)
{
    float2 cell = floor(p);
    float2 blend = frac(p);
    blend = blend * blend * (3.0 - 2.0 * blend);
    float lower = lerp(CoastalHash21(cell), CoastalHash21(cell + float2(1.0, 0.0)), blend.x);
    float upper = lerp(CoastalHash21(cell + float2(0.0, 1.0)),
        CoastalHash21(cell + float2(1.0, 1.0)), blend.x);
    return lerp(lower, upper, blend.y);
}

OceanCoastalWave EvaluateCoastalBreakerAndSwash(float2 worldXZ, float simTime, OceanCoastalSample field)
{
    OceanCoastalWave wave = (OceanCoastalWave)0;
    wave.fftAttenuation = 1.0;
    if (field.domainMask <= 0.0)
        return wave;

    float depth = max(0.0, field.waterDepth);
    float dampDepth = max(0.01, _OceanCoastalWaveParams.w);
    // Use Lipschitz-continuous JFA SDF so finite seabed mesh edges never tear a cliff in FFT waves.
    float sdfDamp = smoothstep(0.0, max(24.0, dampDepth * 4.0), max(0.0, field.sdf));
    wave.fftAttenuation = lerp(0.12, 1.0, sdfDamp);
    if (dot(field.inwardNormalXZ, field.inwardNormalXZ) < 0.5)
        return wave;

    float wavelength = max(0.1, _OceanCoastalWaveParams.x);
    float speed = max(0.0, _OceanCoastalWaveParams.y);
    float height = max(0.0, _OceanCoastalWaveParams.z);
    float breakerStrength = max(0.0, _OceanCoastalFieldParams.z);
    float swashStrength = max(0.0, _OceanCoastalFieldParams.w);
    float effectiveDepth = min(depth, max(0.0, field.sdf) * 0.25 + 0.1);
    float breakingDepth = max(0.05, height / 0.78);
    float collapse = smoothstep(0.12 * breakingDepth, breakingDepth, effectiveDepth);
    float shoal = 1.0 - smoothstep(breakingDepth, max(1.01 * breakingDepth, dampDepth), effectiveDepth);
    float shoreReach = 1.0 - smoothstep(wavelength, 2.2 * wavelength, max(0.0, field.sdf));
    if (height <= 0.0 || shoreReach <= 0.0 || (shoal <= 0.0 && collapse >= 1.0))
        return wave;

    float breakerMask = shoal * shoreReach * field.domainMask;
    float2 alongshore = float2(-field.inwardNormalXZ.y, field.inwardNormalXZ.x);

    // Approximate the travel phase over a locally linear beach. The local wavelength
    // follows shallow-water c ~ sqrt(g * h), with a finite minimum at the waterline.
    const float minimumSpeedRatio = 0.28;
    float speedRatio = sqrt(lerp(minimumSpeedRatio * minimumSpeedRatio, 1.0, saturate(effectiveDepth / dampDepth)));
    float shoreWarp = (CoastalValueNoise(worldXZ * 0.085 + float2(3.1, 7.7)) - 0.5) * 2.8;
    float phaseDistance = -2.0 * max(0.0, field.sdf + shoreWarp) / (minimumSpeedRatio + speedRatio);
    float horizontal = 0.0;
    float vertical = 0.0;
    float slope = 0.0;
    float swashLip = 0.0;

    [unroll]
    for (int group = 0; group < 2; group++)
    {
        float groupWeight = group == 0 ? 0.68 : 0.32;
        float groupWaveNumber = TWO_PI / (wavelength * (group == 0 ? 1.0 : 0.71));
        float phaseOffset = group == 0 ? 0.0 : 1.9 + dot(worldXZ - _OceanCoastalFieldBounds.xy, alongshore) * 0.07;
        float coastPhase = phaseOffset - simTime * speed * groupWaveNumber;
        float phase = coastPhase + groupWaveNumber * phaseDistance;
        float s, c;
        sincos(phase, s, c);
        float skew = lerp(0.09, 0.28, shoal);
        float amplitude = height * 0.55 * groupWeight * collapse * breakerMask * breakerStrength;
        float waveNumber = groupWaveNumber / speedRatio;
        vertical += amplitude * (s + skew * 2.0 * s * c);
        horizontal += min(amplitude * 0.55, 0.45 / waveNumber) * c;
        slope += amplitude * waveNumber * (c + 2.0 * skew * (c * c - s * s));

        float swashSlope, swashFront;
        float swash = EvaluateCoastalSwash(field.waterDepth, field.sdf, coastPhase, wavelength, height,
            swashSlope, swashFront);
        float swashWeight = groupWeight * swashStrength * field.domainMask * (1.0 - collapse);
        wave.swashHeight += swash * swashWeight;
        slope += swashSlope * swashWeight;
        swashLip += swashFront * swashWeight;
        float crest = smoothstep(0.38, 0.94, s + skew * 2.0 * s * c);
        float spill = collapse * (1.0 - smoothstep(breakingDepth, 2.2 * breakingDepth, effectiveDepth));
        wave.breakerFoam += groupWeight * crest * spill * breakerMask * breakerStrength;
    }

    slope = clamp(slope, -0.45, 0.45);
    float2 offsetXZ = field.inwardNormalXZ * horizontal;
    wave.displacementWS = float3(offsetXZ.x, vertical + wave.swashHeight, offsetXZ.y);
    wave.highFreqSlope = field.inwardNormalXZ * slope;
    float2 breakupPos = worldXZ * 0.16 - field.inwardNormalXZ * (simTime * 0.25);
    float breakupNoise = CoastalValueNoise(breakupPos) * 0.65
        + CoastalValueNoise(worldXZ * 0.37 + float2(7.3, 11.9)) * 0.35;
    float foamBreakup = smoothstep(0.18, 0.82, breakupNoise);
    wave.breakerFoam = saturate((wave.breakerFoam * 0.65 + swashLip * 0.42) * lerp(0.20, 1.15, foamBreakup));
    return wave;
}

#endif
