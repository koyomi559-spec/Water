Shader "Water/Coastal Surface"
{
    Properties
    {
        _BaseMap ("Base Map", 2D) = "white" {}
        _BaseColor ("Base Color", Color) = (0.21, 0.23, 0.24, 1)
        _SlopeTopColor ("Weathered Top Color", Color) = (0.38, 0.36, 0.31, 1)
        _SlopeBlend ("Weathered Top Blend", Range(0, 1)) = 0.7
        _Smoothness ("Dry Smoothness", Range(0, 1)) = 0.28
        _Metallic ("Metallic", Range(0, 1)) = 0
        _DetailScale ("World Detail Scale", Range(0.1, 12)) = 2.5
        _DetailStrength ("Color Detail", Range(0, 1)) = 0.32
        _DetailNormalStrength ("Normal Detail", Range(0, 1)) = 0.18

        _WetnessHeight ("Wetness Height (m)", Range(0, 3)) = 0.65
        _SplashHeight ("Splash Height (m)", Range(0, 3)) = 0.45
        _WetDarkening ("Wet Albedo Multiplier", Range(0, 1)) = 0.56
        _WetSmoothness ("Wet Smoothness", Range(0, 1)) = 0.82
        _WetStreakStrength ("Wet Streak Normal", Range(0, 1)) = 0.12
        _CloudShadowStrength ("Cloud Shadow Strength", Range(0, 1)) = 1

        [HDR] _EmissionColor ("Emission Color", Color) = (0, 0, 0, 1)
        _HorizonColor ("Fallback Horizon Fog", Color) = (0.40, 0.55, 0.62, 1)
        _ZenithColor ("Fallback Zenith Color", Color) = (0.07, 0.23, 0.40, 1)
        _FogDistance ("Fallback Fog Distance (m)", Float) = 420
        _SunAtmosphereGlow ("Sun Atmosphere Glow", Range(0, 2)) = 1
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" "Queue" = "Geometry" }

        HLSLINCLUDE
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/CommonMaterial.hlsl"

        CBUFFER_START(UnityPerMaterial)
            float4 _BaseMap_ST;
            half4 _BaseColor, _SlopeTopColor, _EmissionColor, _HorizonColor, _ZenithColor;
            half _SlopeBlend, _Smoothness, _Metallic, _DetailStrength, _DetailNormalStrength;
            half _WetDarkening, _WetSmoothness, _WetStreakStrength, _CloudShadowStrength, _SunAtmosphereGlow;
            float _DetailScale, _WetnessHeight, _SplashHeight, _FogDistance;
        CBUFFER_END
        ENDHLSL

        Pass
        {
            Name "UniversalForward"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex CoastalVertex
            #pragma fragment CoastalFragment
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "FFTOceanWetness.hlsl"
            #include "FFTOceanAtmosphere.hlsl"

            TEXTURE2D(_BaseMap);
            SAMPLER(sampler_BaseMap);

            struct CoastalAttributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct CoastalVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CoastalVaryings CoastalVertex(CoastalAttributes input)
            {
                CoastalVaryings output = (CoastalVaryings)0;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
                output.positionWS = TransformObjectToWorld(input.positionOS);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.normalWS = TransformObjectToWorldNormal(input.normalOS);
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            float3 EvaluateCoastalDetailNormal(float3 detailPosition, float3 normalWS, float detail)
            {
                const float offset = 0.08;
                float3 gradient = float3(
                    SampleOceanWetnessNoise(detailPosition + float3(offset, 0, 0)),
                    SampleOceanWetnessNoise(detailPosition + float3(0, offset, 0)),
                    SampleOceanWetnessNoise(detailPosition + float3(0, 0, offset))) - detail;
                float3 tangentGradient = gradient - normalWS * dot(gradient, normalWS);
                return SafeNormalize(normalWS - tangentGradient * (_DetailNormalStrength / offset));
            }

            half4 CoastalFragment(CoastalVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
                float topWeight = smoothstep(0.35, 0.88, normalWS.y) * _SlopeBlend;
                float3 detailPosition = input.positionWS * _DetailScale;
                float detail = SampleOceanWetnessNoise(detailPosition);
                float variation = lerp(detail, SampleOceanWetnessNoise(detailPosition * 0.31 + 12.8), 0.6);
                half3 albedo = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb
                    * lerp(_BaseColor.rgb, _SlopeTopColor.rgb, topWeight)
                    * (1.0 + (variation - 0.5) * _DetailStrength);
                normalWS = EvaluateCoastalDetailNormal(detailPosition, normalWS, detail);

                OceanWetnessParams wetness = CreateDefaultOceanWetnessParams(_WetnessHeight, _SplashHeight,
                    _WetDarkening, _WetSmoothness, _WetStreakStrength);
                // The existing coastal pass uses neutral weather inputs until the E12 integration.
                OceanWetnessResult wetSurface = ApplyOceanWetness(input.positionWS, normalWS, albedo,
                    _Smoothness, wetness, float4(0.0, 0.0, 0.0, 0.0));

                InputData inputData = (InputData)0;
                inputData.positionWS = input.positionWS;
                inputData.positionCS = input.positionCS;
                inputData.normalWS = wetSurface.normalWS;
                inputData.viewDirectionWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                inputData.shadowCoord = TransformWorldToShadowCoord(input.positionWS);
                inputData.bakedGI = SampleSH(inputData.normalWS);
                inputData.normalizedScreenSpaceUV = GetNormalizedScreenSpaceUV(input.positionCS);
                inputData.shadowMask = half4(1, 1, 1, 1);

                SurfaceData surfaceData = (SurfaceData)0;
                surfaceData.albedo = wetSurface.albedo;
                surfaceData.smoothness = wetSurface.smoothness;
                surfaceData.metallic = _Metallic;
                surfaceData.normalTS = half3(0, 0, 1);
                surfaceData.occlusion = 1.0h;
                surfaceData.emission = _EmissionColor.rgb;
                surfaceData.alpha = 1.0h;
                BRDFData brdfData;
                InitializeBRDFData(surfaceData, brdfData);
                BRDFData clearCoat = CreateClearCoatBRDFData(surfaceData, brdfData);
                half4 shadowMask = CalculateShadowMask(inputData);
                AmbientOcclusionFactor aoFactor = CreateAmbientOcclusionFactor(inputData, surfaceData);
                Light mainLight = GetMainLight(inputData, shadowMask, aoFactor);

                half cloudVis = 1.0h;
                UNITY_BRANCH
                if (_CloudShadowStrength > 0.0001h && _OceanCloudParams0.x > 0.0001h)
                    cloudVis = lerp(1.0h, SampleOceanCloudShadowTransmittance(inputData.positionWS,
                        mainLight.direction), _CloudShadowStrength);
                mainLight.shadowAttenuation *= cloudVis;
                MixRealtimeAndBakedGI(mainLight, inputData.normalWS, inputData.bakedGI);

                LightingData lightingData = CreateLightingData(inputData, surfaceData);
                lightingData.giColor = GlobalIllumination(brdfData, clearCoat, surfaceData.clearCoatMask,
                    inputData.bakedGI, aoFactor.indirectAmbientOcclusion, inputData.positionWS,
                    inputData.normalWS, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV);
            #if defined(_SPECULARHIGHLIGHTS_OFF)
                const bool specularHighlightsOff = true;
            #else
                const bool specularHighlightsOff = false;
            #endif
            #if defined(_LIGHT_LAYERS)
                uint meshRenderingLayers = GetMeshRenderingLayer();
                if (IsMatchingLightLayer(mainLight.layerMask, meshRenderingLayers))
            #endif
                {
                    lightingData.mainLightColor = LightingPhysicallyBased(brdfData, clearCoat, mainLight,
                        inputData.normalWS, inputData.viewDirectionWS, surfaceData.clearCoatMask, specularHighlightsOff);
                }

            #if defined(_ADDITIONAL_LIGHTS)
                #if USE_FORWARD_PLUS
                for (uint lightIndex = 0; lightIndex < min(URP_FP_DIRECTIONAL_LIGHTS_COUNT, MAX_VISIBLE_LIGHTS); ++lightIndex)
                {
                    FORWARD_PLUS_SUBTRACTIVE_LIGHT_CHECK
                    Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
                    #if defined(_LIGHT_LAYERS)
                    if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
                    #endif
                        lightingData.additionalLightsColor += LightingPhysicallyBased(brdfData, clearCoat, light,
                            inputData.normalWS, inputData.viewDirectionWS, surfaceData.clearCoatMask, specularHighlightsOff);
                }
                #endif
                uint pixelLightCount = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(pixelLightCount)
                    Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
                    #if defined(_LIGHT_LAYERS)
                    if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
                    #endif
                        lightingData.additionalLightsColor += LightingPhysicallyBased(brdfData, clearCoat, light,
                            inputData.normalWS, inputData.viewDirectionWS, surfaceData.clearCoatMask, specularHighlightsOff);
                LIGHT_LOOP_END
            #endif
            #if defined(_ADDITIONAL_LIGHTS_VERTEX)
                lightingData.vertexLightingColor += inputData.vertexLighting * brdfData.diffuse;
            #endif
                half4 color = CalculateFinalColor(lightingData, surfaceData.alpha);
            #if REAL_IS_HALF
                color = min(color, HALF_MAX);
            #endif

                Light sun = GetMainLight();
                OceanAtmosphere atmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, _FogDistance);
                float distanceWS = distance(input.positionWS, GetCameraPositionWS());
                UNITY_BRANCH
                if (_OceanPlanarReflectionParams.w < 0.5)
                {
                    color.rgb = EvaluateAtmosphereFogWithSun(color.rgb, distanceWS, -inputData.viewDirectionWS,
                        atmosphere, sun.direction, sun.color, _SunAtmosphereGlow);
                }
                return color;
            }
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ZTest LEqual
            ColorMask 0

            HLSLPROGRAM
            #pragma vertex ShadowPassVertex
            #pragma fragment ShadowPassFragment
            #include "Packages/com.unity.render-pipelines.universal/Shaders/ShadowCasterPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma vertex DepthOnlyVertex
            #pragma fragment DepthOnlyFragment
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthOnlyPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma vertex DepthNormalsVertex
            #pragma fragment DepthNormalsFragment
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include "Packages/com.unity.render-pipelines.universal/Shaders/DepthNormalsPass.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "MotionVectors"
            Tags { "LightMode" = "MotionVectors" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex CoastalMotionVertex
            #pragma fragment CoastalMotionFragment
            #pragma multi_compile_instancing

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/UnityInput.hlsl"

            struct CoastalMotionAttributes
            {
                float3 positionOS : POSITION;
                float3 positionOld : TEXCOORD4;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct CoastalMotionVaryings
            {
                float4 positionCS : SV_POSITION;
                float4 positionCSNoJitter : TEXCOORD0;
                float4 previousPositionCSNoJitter : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
                UNITY_VERTEX_OUTPUT_STEREO
            };

            CoastalMotionVaryings CoastalMotionVertex(CoastalMotionAttributes input)
            {
                CoastalMotionVaryings output;
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_TRANSFER_INSTANCE_ID(input, output);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);

                output.positionCS = GetVertexPositionInputs(input.positionOS).positionCS;
                // Match the URP object motion-vector depth bias.
                #if defined(UNITY_REVERSED_Z)
                    output.positionCS.z -= unity_MotionVectorsParams.z * output.positionCS.w;
                #else
                    output.positionCS.z += unity_MotionVectorsParams.z * output.positionCS.w;
                #endif

                float4 curPos = float4(input.positionOS, 1.0);
                output.positionCSNoJitter = mul(_NonJitteredViewProjMatrix, mul(UNITY_MATRIX_M, curPos));
                float4 prevPos = (unity_MotionVectorsParams.x == 1.0) ? float4(input.positionOld, 1.0) : curPos;
                output.previousPositionCSNoJitter = mul(_PrevViewProjMatrix, mul(UNITY_PREV_MATRIX_M, prevPos));
                return output;
            }

            half4 CoastalMotionFragment(CoastalMotionVaryings input) : SV_Target
            {
                UNITY_SETUP_INSTANCE_ID(input);
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                if (unity_MotionVectorsParams.y == 0.0)
                    return half4(0.0h, 0.0h, 0.0h, 0.0h);

                float2 posNDC = input.positionCSNoJitter.xy * rcp(input.positionCSNoJitter.w);
                float2 prevPosNDC = input.previousPositionCSNoJitter.xy * rcp(input.previousPositionCSNoJitter.w);
                half2 velocity = (half2)(posNDC - prevPosNDC);
                #if UNITY_UV_STARTS_AT_TOP
                    velocity.y = -velocity.y;
                #endif
                velocity *= 0.5h;
                return half4(velocity, 0.0h, 0.0h);
            }
            ENDHLSL
        }
    }
}
