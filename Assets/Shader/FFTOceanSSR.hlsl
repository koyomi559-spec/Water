#ifndef FFT_OCEAN_SSR_INCLUDED
#define FFT_OCEAN_SSR_INCLUDED

// URP 14 Core provides PointClamp and LinearClamp. Unity resolves this shared inline sampler by name.
SamplerState sampler_TrilinearClamp;

struct OceanSSRResult
{
    half3 color;
    float confidence;
    float colorMip;
};

float2 ProjectOceanSSR(float3 positionVS)
{
    float4 screen = ComputeScreenPos(mul(UNITY_MATRIX_P, float4(positionVS, 1.0)));
    return screen.xy / screen.w;
}

bool OceanSSRIsSky(float rawDepth)
{
#if UNITY_REVERSED_Z
    return rawDepth <= 1e-6;
#else
    return rawDepth >= 1.0 - 1e-6;
#endif
}

float SampleOceanSSRFullDepth(float2 uv)
{
    return SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_PointClamp, uv, 0).r;
}

OceanSSRResult EvaluateOceanSSR(float3 positionWS, float3 view, float3 ssrNormal,
    float envRoughness, float distanceWS)
{
    OceanSSRResult result = (OceanSSRResult)0;
    UNITY_BRANCH
    if (_SSRStrength > 0.001 && _OceanSSRParams.x > 0.5 && distanceWS < _SSRMaxDistance)
    {
        float3 rawReflected = reflect(-view, ssrNormal);
        float3 posVS = TransformWorldToView(positionWS);
        float3 reflVS = mul((float3x3)UNITY_MATRIX_V, rawReflected);
        if (reflVS.z <= 0.25 && rawReflected.y >= -0.25 && dot(ssrNormal, view) > 0.0)
        {
            float rayLength = _SSRMaxDistance;
            if (reflVS.z > 1e-5)
                rayLength = min(rayLength, (-_ProjectionParams.y - 0.001 - posVS.z) / reflVS.z);
            float3 endVS = posVS + reflVS * rayLength;
            float2 uvStart = saturate(ProjectOceanSSR(posVS));
            float2 uvDelta = ProjectOceanSSR(endVS) - uvStart;
            float2 fullSize = _OceanSSRFullSize.xy;
            float2 pixelDelta = abs(uvDelta) * fullSize;
            float spanPixels = max(pixelDelta.x, pixelDelta.y);
            if (rayLength > 0.001 && spanPixels > 1.0)
            {
                float2 forwardAxis = step(0.0, uvDelta);
                float2 invDelta = (2.0 * forwardAxis - 1.0) / max(abs(uvDelta), 1e-7);
                float2 screenExit = (forwardAxis - uvStart) * invDelta;
                screenExit = lerp(1.0, screenExit, step(1e-7, abs(uvDelta)));
                float clipT = min(1.0, min(screenExit.x, screenExit.y));
                uvDelta *= clipT;
                pixelDelta = abs(uvDelta) * fullSize;
                spanPixels = max(pixelDelta.x, pixelDelta.y);
                if (clipT > 1e-6 && spanPixels > 1.0)
                {
                    invDelta = (2.0 * forwardAxis - 1.0) / max(abs(uvDelta), 1e-7);
                    // Reciprocal eye depth is affine along a projected perspective ray.
                    float startInvDepth = rcp(-posVS.z);
                    float endInvDepth = lerp(startInvDepth, rcp(-endVS.z), clipT);
                    float pixelStep = rcp(spanPixels);
                    float t = max(2.0 * pixelStep, 1e-4);
                    float safeStep = max(0.25 * pixelStep, 1e-5);
                    float traceEnd = 1.0;
                    float lastClearT = 0.0;
                    int maxHiZMip = min((int)_OceanSSRParams.y, 7);
                    int hizMip = min(2, maxHiZMip);
                    int maxSteps = clamp((int)_SSRMaxSteps, 8, 64);
                    int consecutiveRejects = 0;

                    [loop]
                    for (int i = 0; i < maxSteps && t < traceEnd; ++i)
                    {
                        // Traverse exclusively in half-res Hi-Z space starting at mip 2 (8x8 conservative cell)
                        // so clear/sky rays skip low-mip serial fetches while occluded rays descend immediately.
                        float2 uv = saturate(uvStart + uvDelta * min(t + safeStep, traceEnd));
                        uint2 mipSize = max(1u, (uint2)_OceanSSRHiZSize.xy >> hizMip);
                        uint shift = (uint)(hizMip + 1);
                        uint footprint = 1u << shift;
                        uint2 cell = min((uint2)(uv * fullSize) >> shift, mipSize - 1u);
                        uint2 exitCell = cell + (uint2)forwardAxis;
                        float2 exitUV = float2(exitCell * footprint) * _OceanSSRFullSize.zw;
                        exitUV = lerp(exitUV, 1.0, step(float2(mipSize), float2(exitCell)));
                        float2 cellExit = (exitUV - uvStart) * invDelta;
                        cellExit = lerp(traceEnd, cellExit, step(1e-7, abs(uvDelta)));
                        float nextT = min(traceEnd, max(t + safeStep, min(cellExit.x, cellExit.y)));
                        float insideEnd = max(t, nextT - safeStep);
                        float2 cellUV = (float2(cell) + 0.5) * rcp(float2(mipSize));
                        float rawDepth = SAMPLE_TEXTURE2D_LOD(_OceanHiZDepthTex, sampler_PointClamp, cellUV, hizMip).r;

                        if (!OceanSSRIsSky(rawDepth))
                        {
                            float rayDepth = rcp(lerp(startInvDepth, endInvDepth, t));
                            float endDepth = rcp(lerp(startInvDepth, endInvDepth, insideEnd));
                            float sceneDepth = LinearEyeDepth(rawDepth, _ZBufferParams);
                            if (max(rayDepth, endDepth) > sceneDepth)
                            {
                                if (hizMip > 0)
                                {
                                    --hizMip;
                                    continue;
                                }

                                // 限制 stepDelta 上限，避免掠射角单步跨度 10~50m 过度放大 thickness 引发拖曳伪反射（C-36）。
                                float stepDelta = min(abs(endDepth - rayDepth), max(1.5, 0.25 * sceneDepth));
                                float thickness = _SSRThickness + 0.08 * sceneDepth + stepDelta;
                                bool behindAtEntry = rayDepth > sceneDepth;
                                float depthGap = (behindAtEntry ? rayDepth : endDepth) - sceneDepth;
                                if (depthGap > 0.0 && depthGap < thickness)
                                {
                                    float low = behindAtEntry ? max(lastClearT, t - 2.0 * pixelStep) : t;
                                    float high = behindAtEntry ? min(t + safeStep, insideEnd) : insideEnd;
                                    [unroll]
                                    for (int refinement = 0; refinement < 2; ++refinement)
                                    {
                                        float middle = (low + high) * 0.5;
                                        float middleRaw = SampleOceanSSRFullDepth(saturate(uvStart + uvDelta * middle));
                                        float middleScene = LinearEyeDepth(middleRaw, _ZBufferParams);
                                        float middleRay = rcp(lerp(startInvDepth, endInvDepth, middle));
                                        if (!OceanSSRIsSky(middleRaw) && middleRay > middleScene)
                                            high = middle;
                                        else
                                            low = middle;
                                    }

                                    float2 hitUV = saturate(uvStart + uvDelta * high);
                                    float hitRaw = SampleOceanSSRFullDepth(hitUV);
                                    float hitLinearDepth = LinearEyeDepth(hitRaw, _ZBufferParams);
                                    float hitGap = rcp(lerp(startInvDepth, endInvDepth, high)) - hitLinearDepth;
                                    // 删除天空命中强退回 cellUV 的分支（C-10）：全分辨率采到天空应直接判未命中并继续步进，消除剪影增粗光晕。
                                    float hitStepDelta = min(stepDelta, max(1.5, 0.25 * hitLinearDepth));
                                    thickness = _SSRThickness + 0.08 * hitLinearDepth + hitStepDelta;
                                    if (!OceanSSRIsSky(hitRaw) && hitGap > 0.0 && hitGap < thickness)
                                    {
                                        float clipDepth = hitRaw;
                                    #if !UNITY_REVERSED_Z
                                        clipDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, clipDepth);
                                    #endif
                                        float3 hitPosWS = ComputeWorldSpacePosition(hitUV, clipDepth, UNITY_MATRIX_I_VP);
                                        // 限制反射命中点不得低于海面基准高度，防止大浪波谷误反射水下浅滩海床（C-36）。
                                        if (hitPosWS.y >= max(positionWS.y, _GridCenter.y) - 0.05)
                                        {
                                            float hitDist = distance(hitPosWS, positionWS);
                                            float ggxAlpha = envRoughness * envRoughness;
                                            float coneRadiusPx = ggxAlpha * _SSRConeStretch
                                                * (hitDist * abs(UNITY_MATRIX_P[1][1]) * 0.5 * _OceanSSRParams.w)
                                                / max(1.0, hitLinearDepth);
                                            result.colorMip = clamp(log2(max(1.0, coneRadiusPx)), 0.0, _OceanSSRParams.z);
                                            half3 color = SAMPLE_TEXTURE2D_LOD(_OceanSSRColorTex,
                                                sampler_TrilinearClamp, hitUV, result.colorMip).rgb;
                                            if (result.colorMip < 1.0 && envRoughness < 0.20)
                                            {
                                                float sharpWeight = (1.0 - smoothstep(0.0, 1.0, result.colorMip))
                                                    * (1.0 - smoothstep(0.05, 0.20, envRoughness));
                                                // 清洗全分辨率不透明颜色，防止 NaN/Inf 或超 half 上限污染反射（C-36）。
                                                float3 sharpRaw = SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_LinearClamp,
                                                    hitUV, 0).rgb;
                                                sharpRaw = any(!isfinite(sharpRaw)) ? float3(color) : clamp(sharpRaw, 0.0, 65504.0);
                                                color = lerp(color, (half3)sharpRaw, (half)sharpWeight);
                                            }

                                            float2 edgeDist = min(hitUV, 1.0 - hitUV);
                                            float edgeFade = smoothstep(0.0, _SSREdgeFade, min(edgeDist.x, edgeDist.y));
                                            float facingFade = smoothstep(0.0, 0.1, dot(ssrNormal, view))
                                                * (1.0 - smoothstep(0.05, 0.25, reflVS.z));
                                            float distFade = 1.0 - smoothstep(0.78 * _SSRMaxDistance, _SSRMaxDistance,
                                                max(distanceWS, hitDist));
                                            float thicknessFade = 1.0 - smoothstep(thickness * 0.65, thickness, hitGap);
                                            result.color = color;
                                            result.confidence = saturate(_SSRStrength) * edgeFade * facingFade * distFade
                                                * thicknessFade;
                                            break;
                                        }
                                    }
                                }

                                ++consecutiveRejects;
                                float rejectStride = float(2u << min(consecutiveRejects, 4)) * pixelStep;
                                t = min(traceEnd, max(nextT, t + rejectStride));
                                hizMip = min(consecutiveRejects, min(2, maxHiZMip));
                                continue;
                            }
                        }

                        consecutiveRejects = 0;
                        lastClearT = insideEnd;
                        t = nextT;
                        hizMip = min(hizMip + 1, maxHiZMip);
                    }
                }
            }
        }
    }
    return result;
}

#endif
