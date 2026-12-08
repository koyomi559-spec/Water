#ifndef WATER_FFT_OCEAN_BRDF_INCLUDED
#define WATER_FFT_OCEAN_BRDF_INCLUDED

struct OceanProjectedAAKernel
{
    float3 tangent;
    float3 bitangent;
    float kXX;
    float kYY;
    float kXY;
    float projectedVariance;
    float projectedAniso;
};

struct OceanSpecularResult
{
    float total;
    float broad;
    float sparkle;
    float multiScatter;
};

static const float kOceanBrdfPi = 3.14159265;

OceanProjectedAAKernel EvaluateOceanProjectedAA(float3 normal, float3 normalDx, float3 normalDy,
    float2 windXZ, float aaVarianceScale, float aaThreshold)
{
    OceanProjectedAAKernel kernel = (OceanProjectedAAKernel)0;
    float3 windDirWS = float3(windXZ.x, 0.0, windXZ.y);
    float3 tangent = windDirWS - normal * dot(windDirWS, normal);
    if (dot(tangent, tangent) <= 1e-6)
    {
        float3 referenceAxis = abs(normal.y) < 0.9 ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
        tangent = cross(referenceAxis, normal);
    }
    kernel.tangent = normalize(tangent);
    kernel.bitangent = normalize(cross(normal, kernel.tangent));
    if (aaVarianceScale <= 1e-6)
        return kernel;

    float2 dndu = float2(dot(normalDx, kernel.tangent), dot(normalDx, kernel.bitangent));
    float2 dndv = float2(dot(normalDy, kernel.tangent), dot(normalDy, kernel.bitangent));
    float rawXX = aaVarianceScale * (dndu.x * dndu.x + dndv.x * dndv.x);
    float rawYY = aaVarianceScale * (dndu.y * dndu.y + dndv.y * dndv.y);
    float rawXY = aaVarianceScale * (dndu.x * dndu.y + dndv.x * dndv.y);

    // Clamp the eigenvalues of the pixel footprint, preserving its axes and positive semidefiniteness.
    float tauMax = max(0.005, aaThreshold);
    float mid = 0.5 * (rawXX + rawYY);
    float halfDiff = 0.5 * (rawXX - rawYY);
    float rad = length(float2(halfDiff, rawXY));
    float lam1 = min(mid + rad, tauMax);
    float lam2 = min(max(0.0, mid - rad), tauMax);
    float newMid = 0.5 * (lam1 + lam2);
    float newRad = 0.5 * (lam1 - lam2);
    float rescale = rad > 1e-7 ? newRad / rad : 0.0;
    kernel.kXX = newMid + halfDiff * rescale;
    kernel.kYY = newMid - halfDiff * rescale;
    kernel.kXY = rawXY * rescale;
    kernel.projectedVariance = newMid;
    kernel.projectedAniso = newRad;
    return kernel;
}

void ResolveOceanSpecularAxes(float leanRoughnessSq, float minRoughnessSq, float anisotropy,
    OceanProjectedAAKernel kernel, out float3 axisT, out float3 axisB, out float2 alpha)
{
    // The wind bias preserves the determinant of the base covariance.
    float factor = 1.0 + clamp(anisotropy, 0.0, 0.6);
    float sXX = leanRoughnessSq * factor + kernel.kXX;
    float sYY = leanRoughnessSq / factor + kernel.kYY;
    float sXY = kernel.kXY;
    float sMid = 0.5 * (sXX + sYY);
    float sDiff = 0.5 * (sXX - sYY);
    float sRad = length(float2(sDiff, sXY));
    alpha = sqrt(clamp(float2(sMid + sRad, sMid - sRad), minRoughnessSq, 1.0));

    // Use the larger eigenvector component to avoid cancellation near either axis.
    float2 axis = float2(1.0, 0.0);
    if (sRad > 1e-7)
        axis = normalize(sDiff >= 0.0 ? float2(sDiff + sRad, sXY) : float2(sXY, sRad - sDiff));
    axisT = axis.x * kernel.tangent + axis.y * kernel.bitangent;
    axisB = -axis.y * kernel.tangent + axis.x * kernel.bitangent;
}

float EvaluateAnisoGgxLobe(float3 normal, float3 axisT, float3 axisB, float3 view, float3 lRep,
    float3 halfVector, float nv, float nlRep, float alphaX, float alphaY, float diskNorm)
{
    float ht = dot(halfVector, axisT);
    float hb = dot(halfVector, axisB);
    float hn = max(dot(halfVector, normal), 0.0);
    float invAX = rcp(max(alphaX, 1e-4));
    float invAY = rcp(max(alphaY, 1e-4));
    float3 stretchedHalf = float3(ht * invAX, hb * invAY, hn);
    float denom = dot(stretchedHalf, stretchedHalf);
    float ndf = rcp(max(kOceanBrdfPi * alphaX * alphaY * denom * denom, 1e-7));

    // Height-correlated Smith G2 with the direct lighting cosine folded into visibility.
    float3 stretchedView = float3(alphaX * dot(view, axisT), alphaY * dot(view, axisB), nv);
    float3 stretchedLight = float3(alphaX * dot(lRep, axisT), alphaY * dot(lRep, axisB), nlRep);
    float lambdaV = nv * length(stretchedLight);
    float lambdaL = nlRep * length(stretchedView);
    float visOver4Nv = nlRep / max(2.0 * (lambdaV + lambdaL), 1e-5);
    return ndf * visOver4Nv * diskNorm;
}

float OceanSunDiskNormalization(float2 alpha, float sinRadius)
{
    float2 alphaPrime = min(1.0, alpha + 0.5 * sinRadius);
    float2 ratio = alpha / alphaPrime;
    return ratio.x * ratio.y;
}

float SoftCompressSpecular(float x, float knee, float peak)
{
    if (x <= knee)
        return x;
    float excess = x - knee;
    float headroom = peak - knee;
    return knee + headroom * excess / (excess + headroom);
}

OceanSpecularResult EvaluateOceanDirectSpecular(float3 normal, float3 view, float3 sunDir,
    float nv, float nl, float broadLeanSq, float sparkleLeanSq, OceanProjectedAAKernel kernel,
    float anisotropy, float sunDiskRadius, float sparkleStrength, float distanceWS,
    float multiScatterStrength, float sunSpecularScale, float f0, float grazingFadeRange, float peak)
{
    float3 reflected = reflect(-view, normal);
    float3 lRep = sunDir;
    float sinRadius = 0.0;
    if (sunDiskRadius > 1e-5)
    {
        float cosRadius;
        sincos(sunDiskRadius, sinRadius, cosRadius);
        float alignment = dot(reflected, sunDir);
        if (alignment >= cosRadius)
        {
            lRep = reflected;
        }
        else
        {
            float3 perp = reflected - alignment * sunDir;
            if (dot(perp, perp) > 1e-6)
                lRep = normalize(cosRadius * sunDir + sinRadius * normalize(perp));
        }
    }

    float3 halfSum = lRep + view;
    float halfLengthSq = dot(halfSum, halfSum);
    float3 halfVector = halfLengthSq > 1e-6 ? halfSum * rsqrt(max(halfLengthSq, 1e-6)) : normal;
    float nlRep = max(saturate(dot(normal, lRep)), 0.001);
    float om = 1.0 - saturate(dot(halfVector, view));
    float om2 = om * om;
    float sunFresnel = f0 + (1.0 - f0) * (om2 * om2 * om);

    float3 broadT, broadB, sparkleT, sparkleB;
    float2 broadAlpha, sparkleAlpha;
    ResolveOceanSpecularAxes(broadLeanSq, 0.0016, anisotropy, kernel, broadT, broadB, broadAlpha);
    ResolveOceanSpecularAxes(sparkleLeanSq, 0.000225, anisotropy, kernel, sparkleT, sparkleB, sparkleAlpha);
    float broadGgx = EvaluateAnisoGgxLobe(normal, broadT, broadB, view, lRep, halfVector,
        nv, nlRep, broadAlpha.x, broadAlpha.y, OceanSunDiskNormalization(broadAlpha, sinRadius));
    float sparkleGgx = EvaluateAnisoGgxLobe(normal, sparkleT, sparkleB, view, lRep, halfVector,
        nv, nlRep, sparkleAlpha.x, sparkleAlpha.y, OceanSunDiskNormalization(sparkleAlpha, sinRadius));
    float broadRaw = SoftCompressSpecular(sunFresnel * broadGgx, peak * 0.45, peak);
    float sparkleRaw = SoftCompressSpecular(sunFresnel * sparkleGgx, peak * 0.55, peak * 1.5);
    float sparkleFade = exp(-distanceWS / 180.0);
    float sparkleWeight = saturate(sparkleStrength * 0.35 * sparkleFade);
    float broadWeight = 1.0 - sparkleWeight;

    float msLobe = 0.0;
    if (multiScatterStrength > 0.0 && nl > 0.0 && (broadLeanSq > 0.0 || kernel.projectedVariance > 0.0))
    {
        float alphaIso = sqrt(broadAlpha.x * broadAlpha.y);
        float grazingV = 1.0 - nv;
        float grazingL = 1.0 - nl;
        float eV = saturate(1.0 - alphaIso * (0.28 + 0.55 * grazingV * grazingV));
        float eL = saturate(1.0 - alphaIso * (0.28 + 0.55 * grazingL * grazingL));
        float eAvg = saturate(1.0 - alphaIso * 0.48);
        float fAvg = f0 + (1.0 - f0) * (1.0 / 21.0);
        float fEff = lerp(fAvg, sunFresnel, 0.75);
        float fMs = (fEff * fEff * eAvg) / max(1.0 - fEff * (1.0 - eAvg), 1e-4);
        float msEnergy = ((1.0 - eV) * (1.0 - eL)) / max(kOceanBrdfPi * (1.0 - eAvg), 1e-4);
        float forwardAlign = saturate(dot(reflected, sunDir));
        msLobe = multiScatterStrength * nl * msEnergy * fMs * (1.0 + 3.0 * forwardAlign * forwardAlign);
    }

    float specularScale = smoothstep(0.0, grazingFadeRange, nl) * sunSpecularScale;
    OceanSpecularResult result;
    result.broad = broadWeight * broadRaw * specularScale;
    result.sparkle = sparkleWeight * sparkleRaw * specularScale;
    result.multiScatter = msLobe * specularScale;
    result.total = SoftCompressSpecular(result.broad + result.sparkle + result.multiScatter,
        peak * 0.65, peak * 1.5);
    return result;
}

#endif
