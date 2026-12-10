Shader "Water/Ocean Spray GPU"
{
    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent+10"
            "RenderType" = "Transparent" "IgnoreProjector" = "True"
        }

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode" = "UniversalForward" }
            ZWrite Off
            ZTest LEqual
            Cull Off
            Blend One OneMinusSrcAlpha

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "FFTOceanAtmosphere.hlsl"

            struct SprayParticle
            {
                float4 posAndAge;
                float4 velAndLife;
                float4 sizeRotType;
                float4 meta;
                float4 surfaceInfo;
            };

            StructuredBuffer<SprayParticle> _SprayParticles;
            StructuredBuffer<uint> _SprayAliveList;
            TEXTURE2D(_SprayFlipbook);
            float _SprayFlipbookReady, _SprayDebugMode, _OceanGpuSprayWeight;
            float4 _OceanSprayAppearance, _OceanSprayTint, _OceanSprayLayerScales;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float2 uv : TEXCOORD1;
                nointerpolation float4 particleData : TEXCOORD2; // layer, age fraction, emission heat, wave Y
                nointerpolation float4 basis : TEXCOORD3; // right and up in the view plane
                nointerpolation float viewDepth : TEXCOORD4;
            };

            static const float2 QuadUV[6] =
            {
                float2(0.0, 0.0), float2(1.0, 0.0), float2(0.0, 1.0),
                float2(0.0, 1.0), float2(1.0, 0.0), float2(1.0, 1.0)
            };

            Varyings Vert(uint vertexID : SV_VertexID, uint instanceID : SV_InstanceID)
            {
                SprayParticle particle = _SprayParticles[_SprayAliveList[instanceID]];
                float3 centerVS = TransformWorldToView(particle.posAndAge.xyz);
                float viewDepth = -centerVS.z;
                float age = saturate(particle.posAndAge.w / max(1e-4, particle.velAndLife.w));
                float projectionY = max(1e-4, abs(UNITY_MATRIX_P[1][1]));
                float viewHeight = 2.0 * max(viewDepth, _ProjectionParams.y) / projectionY;
                float width = particle.sizeRotType.x;
                float height;
                float2 up;
                if (particle.sizeRotType.w < 0.5)
                {
                    float3 velocityVS = mul((float3x3)UNITY_MATRIX_V, particle.velAndLife.xyz);
                    float2 projectedVelocity = velocityVS.xy + centerVS.xy * velocityVS.z
                        / max(_ProjectionParams.y, viewDepth);
                    float speedSq = dot(projectedVelocity, projectedVelocity);
                    up = speedSq > 1e-6 ? projectedVelocity * rsqrt(max(speedSq, 1e-6)) : float2(0.0, 1.0);
                    width = max(width * 0.75, viewHeight * 1.0 / max(1.0, min(_ScreenParams.y, _ScaledScreenParams.y)));
                    height = min(width * 3.2, max(width * 1.3, sqrt(speedSq) * 0.010));
                }
                else
                {
                    sincos(particle.sizeRotType.y, up.x, up.y);
                    float verticalExtent = abs(up.x) + abs(up.y);
                    width = min(width * lerp(0.50, 1.25, age), 0.22 * viewHeight / verticalExtent);
                    height = width;
                }

                Varyings output;
                output.uv = QuadUV[vertexID];
                float2 right = float2(up.y, -up.x);
                float2 quad = output.uv - 0.5;
                float2 offset = right * (quad.x * width) + up * (quad.y * height);
                output.positionCS = mul(UNITY_MATRIX_P, float4(centerVS + float3(offset, 0.0), 1.0));
                output.positionWS = particle.posAndAge.xyz + mul((float3x3)UNITY_MATRIX_I_V, float3(offset, 0.0));
                output.particleData = float4(particle.sizeRotType.w, age, particle.meta.y, particle.surfaceInfo.x);
                output.basis = float4(right, up);
                output.viewDepth = viewDepth;
                return output;
            }

            float2 FlipbookUV(float frame, float2 localUV)
            {
                float row = floor(frame / 8.0);
                float col = frame - row * 8.0;
                return float2(col + localUV.x, 7.0 - row + localUV.y) / 8.0;
            }

            float4 SampleFlipbook(float age, float2 localUV, float lod)
            {
                // Keep both taps inside the tile, including the coarser trilinear footprint.
                float inset = 0.5 * exp2(ceil(lod)) / 256.0;
                localUV = lerp(inset, 1.0 - inset, localUV);
                float frame = age * 63.0;
                float lower = floor(frame);
                float2 uv0 = FlipbookUV(lower, localUV);
                float2 uv1 = FlipbookUV(min(lower + 1.0, 63.0), localUV);
                return lerp(SAMPLE_TEXTURE2D_LOD(_SprayFlipbook, sampler_LinearClamp, uv0, lod),
                    SAMPLE_TEXTURE2D_LOD(_SprayFlipbook, sampler_LinearClamp, uv1, lod), frac(frame));
            }

            float HenyeyGreenstein(float mu, float g)
            {
                float denom = max(1e-4, 1.0 + g * g - 2.0 * g * mu);
                return (1.0 - g * g) / (4.0 * PI * denom * sqrt(denom));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float layer = input.particleData.x;
                float age = input.particleData.y;
                if (_OceanGpuSprayWeight <= 0.0 || (layer < 0.5 ? _OceanSprayLayerScales.x : _OceanSprayLayerScales.y) <= 0.0)
                    return 0.0h;
                if (_SprayDebugMode >= 3.5)
                    return half4(0.16, 0.05, 0.02, 0.0);

                float2 quad = input.uv * 2.0 - 1.0;
                float radiusSq = dot(quad, quad);
                float density = 1.0 - smoothstep(0.15, 1.0, radiusSq);
                float2 tangentNormal = quad;
                float footprint = 256.0 * max(length(ddx(input.uv)), length(ddy(input.uv)));
                float lod = clamp(log2(max(1.0, footprint)), 0.0, 5.0);
                if (layer >= 0.5)
                {
                    if (_SprayFlipbookReady >= 0.5)
                    {
                        float4 plume = SampleFlipbook(age, input.uv, lod);
                        float droplets = smoothstep(lerp(0.25, 0.75, age), 0.95, plume.a);
                        float radialSoft = 1.0 - smoothstep(0.18, 0.92, radiusSq);
                        density = saturate((plume.r * lerp(0.40, 0.80, plume.a) + 0.22 * droplets) * radialSoft);
                        tangentNormal = lerp(quad, plume.gb * 2.0 - 1.0, 0.65);
                    }
                    else
                    {
                        float microdrops = OceanCloudValueNoise(input.uv * 31.0 + float2(age, -age) * 3.0);
                        density *= smoothstep(0.25, 0.85, microdrops);
                    }
                }

                float waveFade = saturate((input.positionWS.y - input.particleData.w) / 0.85);
                float nearFade = smoothstep(_ProjectionParams.y, _ProjectionParams.y + 1.0, input.viewDepth);
                float rawDepth = SampleSceneDepth(GetNormalizedScreenSpaceUV(input.positionCS));
                #if UNITY_REVERSED_Z
                    bool hasSceneDepth = rawDepth > 1e-6;
                #else
                    bool hasSceneDepth = rawDepth < 1.0 - 1e-6;
                #endif
                float depthFade = hasSceneDepth
                    ? saturate((LinearEyeDepth(rawDepth, _ZBufferParams) - input.viewDepth) / 0.75) : 1.0;
                float birthFade = layer >= 0.5 ? smoothstep(0.0, 0.22, age) : smoothstep(0.0, 0.08, age);
                float lifeFade = birthFade * (1.0 - smoothstep(0.68, 1.0, age));
                float layerAlphaBoost = layer < 0.5 ? 0.35 : 0.72;
                half alpha = (half)saturate(density * waveFade * nearFade * depthFade * lifeFade
                    * _OceanGpuSprayWeight * _OceanSprayAppearance.w * _OceanSprayTint.a * layerAlphaBoost);

                if (_SprayDebugMode >= 0.5 && _SprayDebugMode < 1.5)
                {
                    float heat = input.particleData.z;
                    float3 heatColor = saturate(1.5 - abs(4.0 * heat - float3(3.0, 2.0, 1.0)));
                    return half4(heatColor * alpha, alpha);
                }
                if (_SprayDebugMode >= 1.5 && _SprayDebugMode < 2.5)
                    return half4(float3(1.0 - layer, layer, age) * alpha, alpha);

                float2 planarNormal = input.basis.xy * tangentNormal.x + input.basis.zw * tangentNormal.y;
                float3 normalVS = normalize(float3(planarNormal, sqrt(max(0.04, 1.0 - dot(tangentNormal, tangentNormal)))));
                float3 normalWS = mul((float3x3)UNITY_MATRIX_I_V, normalVS);
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                Light sun = GetMainLight();
                half3 direct = sun.color * SampleOceanCloudShadowTransmittance(input.positionWS, sun.direction);
                half directLum = Luminance(direct);
                half3 sprayDirect = lerp(direct, directLum.xxx, 0.45h);
                float mu = clamp(dot(-sun.direction, viewDirWS), -1.0, 1.0);
                float phase = min(2.4, (4.0 * PI) * (0.65 * HenyeyGreenstein(mu, 0.52) + 0.35 * HenyeyGreenstein(mu, -0.15)));
                half3 backlit = sprayDirect * (half)(phase * _OceanSprayAppearance.z);
                if (_SprayDebugMode >= 2.5)
                    return half4(backlit * alpha, alpha);

                OceanAtmosphere atmosphere = ResolveOceanAtmosphere(half3(0.42, 0.60, 0.72),
                    half3(0.15, 0.34, 0.54), 220.0);
                half3 ambient = max(0.0h, SampleSH(normalWS)) * (atmosphere.ambientScale * 0.85h);
                half wrapDiffuse = (half)saturate((dot(normalWS, sun.direction) + 0.25) / 1.25) * 0.75h;
                half3 incident = ambient + sprayDirect * wrapDiffuse + backlit;
                incident *= (half)rcp(1.0 + Luminance(incident) * 0.35);
                half3 litColor = (half3)_OceanSprayTint.rgb * incident;
                if (any(incident > 0.0h))
                    litColor = EvaluateAtmosphereFogWithSun(litColor, distance(GetCameraPositionWS(), input.positionWS),
                        -viewDirWS, atmosphere, sun.direction, direct, 1.0h);
                return half4(litColor * alpha, alpha);
            }
            ENDHLSL
        }
    }
}
