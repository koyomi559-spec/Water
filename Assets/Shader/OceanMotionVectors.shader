Shader "Hidden/Water/Ocean Motion Vectors"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Transparent" }

        Pass
        {
            Name "OceanMotionVectors"
            ZWrite Off
            ZTest LEqual
            Cull Back
            ColorMask RG

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"
            #include "FFTOceanCoastalField.hlsl"

            TEXTURE2D(_OceanDisplacement0);
            SAMPLER(sampler_OceanDisplacement0);
            TEXTURE2D(_OceanDisplacement1);
            TEXTURE2D(_OceanDisplacement2);
            TEXTURE2D(_OceanDisplacement3);
            TEXTURE2D(_OceanDynamicWaveTex);

            float4 _OceanShoreDampZone;
            float4 _OceanShoreDampParams;
            float4 _OceanDynamicWaveBounds;
            float4 _OceanDynamicWaveParams;
            float _DynamicWaveHeightStrength;

            CBUFFER_START(UnityPerMaterial)
                float4 _BandTiling, _BandTexelOffset, _BandWeight, _GridCenter;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 sampling : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float4 positionCSNoJitter : TEXCOORD0;
                float4 previousPositionCSNoJitter : TEXCOORD1;
            };

            float2 BandUV(float2 xz, int band)
            {
                return xz * _BandTiling[band] + _BandTexelOffset[band];
            }

            float EvaluateShoreDampFactor(float2 worldXZ)
            {
                float shoreMask = 1.0;
                UNITY_BRANCH
                if (_OceanShoreDampParams.z > 0.5)
                {
                    float inner = _OceanShoreDampZone.z;
                    float outer = max(inner + 1.0, _OceanShoreDampZone.w);
                    shoreMask = smoothstep(inner, outer, distance(worldXZ, _OceanShoreDampZone.xy));
                }
                return shoreMask;
            }

            float OceanSimulationTime()
            {
                return any(_BandTiling > 0.0) ? _OceanSimulationTime : _TimeParameters.x;
            }

            Varyings Vert(Attributes input)
            {
                Varyings output;
                // Match the forward pass displacement in FFTOcean.shader for the camera depth test.
                float3 rest = _GridCenter.xyz + input.positionOS;
                float4 cellsPerVertex = input.sampling.x * _BandTiling / max(2.0 * _BandTexelOffset, 1e-6);
                float4 mip = log2(max(cellsPerVertex, 1.0));
                float3 d0 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement0, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 0), mip.x).rgb;
                float3 d1 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement1, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 1), mip.y).rgb;
                float3 d2 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement2, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 2), mip.z).rgb;
                float3 d3 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement3, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 3), mip.w).rgb;

                float gridRadius = _GridCenter.w > 1.0 ? _GridCenter.w : 1200.0;
                float2 fadeRange = float2(0.18, 0.62) * gridRadius;
                float vertexDist = length(input.positionOS.xz);
                float displacementFade = 1.0 - smoothstep(fadeRange.x, fadeRange.y, vertexDist);
                float3 offset = d0 * _BandWeight.x + d1 * _BandWeight.y + d2 * _BandWeight.z + d3 * _BandWeight.w;

                float shoreFactor = EvaluateShoreDampFactor(rest.xz);
                float waveScale = lerp(_OceanShoreDampParams.z > 0.5 ? saturate(_OceanShoreDampParams.x) : 1.0,
                    1.0, shoreFactor);
                float3 coastalOffset = 0.0;
                UNITY_BRANCH
                if (_OceanCoastalFieldParams.x > 0.5)
                {
                    OceanCoastalSample field = SampleOceanCoastalField(rest.xz);
                    OceanCoastalWave coastalWave = EvaluateCoastalBreakerAndSwash(rest.xz, OceanSimulationTime(), field);
                    waveScale = lerp(waveScale, coastalWave.fftAttenuation, field.domainMask);
                    coastalOffset = coastalWave.displacementWS * displacementFade;
                }

                float displacementScale = displacementFade * waveScale;
                float3 basePositionWS = rest + offset * displacementScale + coastalOffset;
                float3 positionWS = basePositionWS;
                UNITY_BRANCH
                if (_OceanDynamicWaveParams.x > 0.5 && _OceanDynamicWaveParams.y > 0.001
                    && _DynamicWaveHeightStrength > 0.001)
                {
                    float2 uv = (basePositionWS.xz - _OceanDynamicWaveBounds.xy) * _OceanDynamicWaveBounds.zw;
                    float2 edge = min(uv, 1.0 - uv);
                    float fade = smoothstep(0.0, 0.08, min(edge.x, edge.y));
                    if (fade > 0.0)
                        positionWS.y += SAMPLE_TEXTURE2D_LOD(_OceanDynamicWaveTex, sampler_LinearClamp, uv, 0).r
                            * (_OceanDynamicWaveParams.y * _DynamicWaveHeightStrength * fade) * displacementFade;
                }
                output.positionCS = TransformWorldToHClip(positionWS);
                // Both projections use the current displaced surface to measure camera motion.
                output.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, float4(positionWS, 1.0));
                output.previousPositionCSNoJitter = mul(_PrevViewProjMatrix, float4(positionWS, 1.0));
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 posNDC = input.positionCSNoJitter.xy * rcp(input.positionCSNoJitter.w);
                float2 prevPosNDC = input.previousPositionCSNoJitter.xy * rcp(input.previousPositionCSNoJitter.w);
                half2 velocity = (half2)(posNDC - prevPosNDC);
                #if UNITY_UV_STARTS_AT_TOP
                    velocity.y = -velocity.y;
                #endif
                return half4(velocity * 0.5h, 0.0h, 0.0h);
            }
            ENDHLSL
        }
    }
}
