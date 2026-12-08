#ifndef WATER_FFT_OCEAN_RAIN_INCLUDED
#define WATER_FFT_OCEAN_RAIN_INCLUDED

struct OceanRainRipples
{
    float2 slope;
    float splashCrown;
    float variance;
};

static const float kOceanRainWaveNumber = 42.0;
static const float kOceanRainMaxRadius = 0.58;

float OceanRainHash01(uint value)
{
    value = (value ^ (value >> 16u)) * 0x7feb352du;
    value = (value ^ (value >> 15u)) * 0x846ca68bu;
    value ^= value >> 16u;
    return (float)(value >> 8u) * (1.0 / 16777216.0);
}

OceanRainRipples EvaluateOceanRainLayer(float2 uv, float timePhase, float density, float footprintCells)
{
    OceanRainRipples rain = (OceanRainRipples)0;
    // Centers in [0.15, 0.85]^2 leave every unvisited cell at least 0.65 away.
    float2 baseCell = floor(uv - 0.5);
    float splashFilter = 1.0 - smoothstep(0.04, 0.14, footprintCells);

    [unroll]
    for (int oy = 0; oy < 2; oy++)
    {
        [unroll]
        for (int ox = 0; ox < 2; ox++)
        {
            float2 cell = baseCell + float2(ox, oy);
            uint2 cellBits = asuint((int2)cell);
            uint cellKey = (cellBits.x * 0x8da6b343u) ^ (cellBits.y * 0xd8163841u);
            float phase = timePhase + OceanRainHash01(cellKey);
            float cycle = floor(phase);
            uint dropKey = cellKey ^ (asuint((int)cycle) * 0xcb1ab31fu) ^ 0x9e3779b9u;
            if (OceanRainHash01(dropKey) < density)
            {
                float2 hash2 = float2(OceanRainHash01(dropKey ^ 0xb5297a4du),
                    OceanRainHash01(dropKey ^ 0x68e31da4u));
                float2 center = lerp(0.15, 0.85, hash2);
                float2 delta = (uv - cell) - center;
                float radiusSquared = dot(delta, delta);
                if (radiusSquared < kOceanRainMaxRadius * kOceanRainMaxRadius)
                {
                    float radius = sqrt(radiusSquared);
                    float tau = frac(phase);
                    float remaining = 1.0 - tau;
                    float envelope = smoothstep(0.0, 0.08, tau) * remaining * remaining;
                    float front = tau * 0.50;
                    float u = radius - front;
                    float waveSin, waveCos;
                    sincos(kOceanRainWaveNumber * u, waveSin, waveCos);

                    // The height amplitude is normalized by the effective world-space wave number.
                    // Differentiate both the Gaussian envelope and the carrier to get the slope.
                    float gradient = envelope * exp(-36.0 * u * u)
                        * (-waveSin - (72.0 / kOceanRainWaveNumber) * u * waveCos);
                    float radialMask = smoothstep(0.0, 0.03, radius)
                        * (1.0 - smoothstep(0.52, kOceanRainMaxRadius, radius));
                    rain.slope += gradient * radialMask * (delta / max(radius, 1e-4));

                    float splashAge = smoothstep(0.0, 0.02, tau) * (1.0 - smoothstep(0.05, 0.16, tau));
                    float splashRadius = 1.0 - smoothstep(0.0, 0.095, radius);
                    rain.splashCrown += splashAge * splashRadius;
                }
            }
        }
    }

    float filterWidth = footprintCells * (kOceanRainWaveNumber * 0.31830989);
    float bw = rcp(1.0 + filterWidth * filterWidth);
    // Mean squared unit slope integrated over one drop per unit cell and one lifetime.
    const float baseLayerVar = 0.024;
    rain.slope *= bw;
    rain.splashCrown *= splashFilter;
    rain.variance = (1.0 - bw * bw) * baseLayerVar * density;
    return rain;
}

OceanRainRipples EvaluateOceanRainRipples(
    float2 worldXZ, float2 worldDx, float2 worldDy,
    float simTime, float distanceWS,
    float rainStrength, float densityScale, float speed,
    float fadeDistance, float splashStrength)
{
    OceanRainRipples rain = (OceanRainRipples)0;
    float relativeDistance = distanceWS / max(1.0, fadeDistance);
    UNITY_BRANCH
    if (relativeDistance < 4.5)
    {
        // Fade the remaining exponential tail to zero before dropping the primary layer.
        float distFade = exp(-relativeDistance) * (1.0 - smoothstep(3.5, 4.5, relativeDistance));
        float strength = saturate(rainStrength);
        float footprint = max(length(worldDx), length(worldDy));
        float scale1 = densityScale / 0.95;
        float density1 = lerp(0.18, 0.95, pow(strength, 0.7));
        rain = EvaluateOceanRainLayer(worldXZ * scale1, simTime * (0.95 * speed),
            density1, footprint * scale1);

        float density2 = smoothstep(0.15, 0.90, strength) * 0.85;
        float layer2Fade = 1.0 - smoothstep(0.25, 1.0, relativeDistance);
        UNITY_BRANCH
        if (layer2Fade > 0.05 && density2 > 0.0)
        {
            const float2x2 rotation = float2x2(0.798636, -0.601815, 0.601815, 0.798636);
            float scale2 = scale1 * 2.13;
            float2 uv2 = mul(rotation, worldXZ) * scale2 + float2(17.3, 29.1);
            OceanRainRipples fine = EvaluateOceanRainLayer(uv2, simTime * (1.37 * speed),
                density2, footprint * scale2);
            // Remap to zero at the branch cutoff to keep the layer transition continuous.
            float weight = 0.55 * ((layer2Fade - 0.05) / 0.95);
            rain.slope += mul(fine.slope, rotation) * weight;
            rain.splashCrown += fine.splashCrown * weight;
            rain.variance += fine.variance * weight * weight;
        }

        float amplitude = 1.35 * strength * distFade;
        rain.slope *= amplitude;
        rain.splashCrown *= splashStrength * strength * distFade * 1.4;
        rain.variance *= amplitude * amplitude;
    }
    return rain;
}

#endif
