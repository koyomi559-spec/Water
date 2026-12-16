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

        [NoScaleOffset] _BumpMap ("Normal Map (Optional)", 2D) = "bump" {}
        _BumpScale ("Normal Scale", Range(0, 2)) = 1
        [NoScaleOffset] _MaskMap ("Mask Map (R=Met G=AO B=Por A=Smooth)", 2D) = "white" {}
        _MaskMapBlend ("Mask Map Blend", Range(0, 1)) = 0
        _TriplanarBlend ("Triplanar Blend", Range(0, 1)) = 0
        _TriplanarScale ("Triplanar Scale", Range(0.05, 4)) = 0.35

        [ToggleUI] _WetnessEnabled ("Enable Wetness", Float) = 1
        _Porosity ("Surface Porosity", Range(0, 1)) = 0.65
        _WaterFilmStrength ("Water Film Clear Coat", Range(0, 1)) = 1
        _WaterFilmEnvStrength ("Water Film Sky Reflection", Range(0, 2)) = 1
        _PuddleStrength ("Puddle Accumulation", Range(0, 1)) = 0.65
        _RainRippleStrength ("Rain Ripple Strength", Range(0, 1)) = 0.75
        _RainRippleScale ("Rain Ripple Scale", Range(0.5, 10)) = 3.2
        _RainRippleSpeed ("Rain Ripple Speed", Range(0.1, 3)) = 1.0
        _RainRippleDistance ("Rain Ripple Distance (m)", Float) = 42
        _SwashDryTime ("Swash Dry Hysteresis", Range(0, 1)) = 0.72
        _IntertidalHeight ("Intertidal Zone Height (m)", Range(0, 2)) = 0.85
        _IntertidalMossStrength ("Intertidal Moss Strength", Range(0, 1)) = 0
        _IntertidalMossColor ("Intertidal Moss Color", Color) = (0.14, 0.21, 0.11, 1)
        _SaltEdgeStrength ("Dry Salt Edge Strength", Range(0, 1)) = 0
        _SaltEdgeColor ("Dry Salt Edge Color", Color) = (0.78, 0.77, 0.72, 1)
        [Enum(None,0,WetnessSplit,1,WaterlineAndSwash,2,WetNormalsAndRain,3)] _CoastalDebugMode ("Coastal Debug View", Float) = 0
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
            half4 _IntertidalMossColor, _SaltEdgeColor;
            half _BumpScale, _MaskMapBlend, _TriplanarBlend, _WetnessEnabled, _Porosity;
            half _WaterFilmStrength, _WaterFilmEnvStrength, _PuddleStrength, _RainRippleStrength;
            half _SwashDryTime, _IntertidalMossStrength, _SaltEdgeStrength;
            float _TriplanarScale, _RainRippleScale, _RainRippleSpeed, _RainRippleDistance;
            float _IntertidalHeight, _CoastalDebugMode;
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
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "FFTOceanWetness.hlsl"
            #include "FFTOceanAtmosphere.hlsl"

            TEXTURE2D(_BaseMap);
            TEXTURE2D(_BumpMap);
            TEXTURE2D(_MaskMap);
            SAMPLER(sampler_BaseMap);

            struct CoastalAttributes
            {
                float3 positionOS : POSITION;
                float3 normalOS : NORMAL;
                float4 tangentOS : TANGENT;
                float2 uv : TEXCOORD0;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct CoastalVaryings
            {
                float4 positionCS : SV_POSITION;
                float3 positionWS : TEXCOORD0;
                float3 normalWS : TEXCOORD1;
                float2 uv : TEXCOORD2;
                float4 tangentWS : TEXCOORD3;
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
                output.tangentWS = float4(TransformObjectToWorldDir(input.tangentOS.xyz),
                    input.tangentOS.w * GetOddNegativeScale());
                output.uv = TRANSFORM_TEX(input.uv, _BaseMap);
                return output;
            }

            struct CoastalMaterialMaps
            {
                half3 baseColor;
                float3 normalWS;
                half4 mask;
            };

            CoastalMaterialMaps SampleCoastalMaterialMaps(CoastalVaryings input, float3 geometricNormalWS)
            {
                CoastalMaterialMaps maps;
                maps.baseColor = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, input.uv).rgb;
                maps.normalWS = geometricNormalWS;
                half4 dryMask = half4(_Metallic, 1.0h, _Porosity, _Smoothness);
                maps.mask = dryMask;
                half maskBlend = saturate(_MaskMapBlend);
                half triplanarBlend = saturate(_TriplanarBlend);

                UNITY_BRANCH
                if (_BumpScale > 0.0h)
                {
                    float3 tangent = input.tangentWS.xyz - geometricNormalWS
                        * dot(input.tangentWS.xyz, geometricNormalWS);
                    float3 unitTangent = SafeNormalize(tangent);
                    float3 bitangent = cross(geometricNormalWS, unitTangent) * input.tangentWS.w;
                    half3 bump = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BaseMap, input.uv), _BumpScale);
                    // A missing mesh tangent leaves the geometric normal as the UV fallback.
                    float3 bumpOffset = unitTangent * bump.x + bitangent * bump.y;
                    maps.normalWS = SafeNormalize(geometricNormalWS * max(0.001, bump.z) + bumpOffset);
                }
                UNITY_BRANCH
                if (maskBlend > 0.001h)
                    maps.mask = SAMPLE_TEXTURE2D(_MaskMap, sampler_BaseMap, input.uv);

                UNITY_BRANCH
                if (triplanarBlend > 0.001h)
                {
                    float3 uvw = input.positionWS * _TriplanarScale;
                    float3 weights = abs(geometricNormalWS);
                    weights *= weights;
                    weights *= weights;
                    weights /= max(0.001, weights.x + weights.y + weights.z);
                    half3 baseTriplanar = SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uvw.zy).rgb * weights.x
                        + SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uvw.xz).rgb * weights.y
                        + SAMPLE_TEXTURE2D(_BaseMap, sampler_BaseMap, uvw.xy).rgb * weights.z;
                    maps.baseColor = lerp(maps.baseColor, baseTriplanar, triplanarBlend);

                    UNITY_BRANCH
                    if (_BumpScale > 0.0h)
                    {
                        half3 bumpX = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BaseMap, uvw.zy), _BumpScale);
                        half3 bumpY = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BaseMap, uvw.xz), _BumpScale);
                        half3 bumpZ = UnpackNormalScale(SAMPLE_TEXTURE2D(_BumpMap, sampler_BaseMap, uvw.xy), _BumpScale);
                        // Reorient each projection around the geometric normal. Flat maps stay flat across seams.
                        float3 normalX = float3(geometricNormalWS.x * bumpX.z,
                            geometricNormalWS.yz + bumpX.yx);
                        float3 normalY = float3(geometricNormalWS.x + bumpY.x,
                            geometricNormalWS.y * bumpY.z, geometricNormalWS.z + bumpY.y);
                        float3 normalZ = float3(geometricNormalWS.xy + bumpZ.xy, geometricNormalWS.z * bumpZ.z);
                        float3 projectedNormal = SafeNormalize(normalX * weights.x + normalY * weights.y + normalZ * weights.z);
                        maps.normalWS = SafeNormalize(lerp(maps.normalWS, projectedNormal, triplanarBlend));
                    }
                    UNITY_BRANCH
                    if (maskBlend > 0.001h)
                    {
                        half4 triplanarMask = SAMPLE_TEXTURE2D(_MaskMap, sampler_BaseMap, uvw.zy) * weights.x
                            + SAMPLE_TEXTURE2D(_MaskMap, sampler_BaseMap, uvw.xz) * weights.y
                            + SAMPLE_TEXTURE2D(_MaskMap, sampler_BaseMap, uvw.xy) * weights.z;
                        maps.mask = lerp(maps.mask, triplanarMask, triplanarBlend);
                    }
                }

                maps.mask = lerp(dryMask, maps.mask, maskBlend);
                return maps;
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

            static const float kCoastalWaterF0 = 0.02;

            float EvaluateCoastalWaterFresnel(float cosine)
            {
                float grazing = 1.0 - saturate(cosine);
                return kCoastalWaterF0 + (1.0 - kCoastalWaterF0) * Pow4(grazing) * grazing;
            }

            half3 EvaluateCoastalDirectLight(BRDFData brdfData, Light light, InputData inputData,
                OceanWetnessResult wetSurface, bool specularHighlightsOff)
            {
                half3 baseLighting = LightingPhysicallyBased(brdfData, light, inputData.normalWS,
                    inputData.viewDirectionWS, specularHighlightsOff);
                UNITY_BRANCH
                if (wetSurface.filmMask > 0.001h && !specularHighlightsOff)
                {
                    float3 halfway = SafeNormalize(light.direction + inputData.viewDirectionWS);
                    float reflectance = EvaluateCoastalWaterFresnel(dot(inputData.viewDirectionWS, halfway))
                        * wetSurface.filmMask;
                    float ndotl = saturate(dot(wetSurface.filmNormalWS, light.direction));
                    float ndotv = saturate(dot(wetSurface.filmNormalWS, inputData.viewDirectionWS));
                    float ndoth = saturate(dot(wetSurface.filmNormalWS, halfway));
                    float filmRoughness = max(0.02, Sq(1.0 - wetSurface.filmSmoothness));
                    float filmGGX = DV_SmithJointGGX(ndoth, ndotl, ndotv, filmRoughness);
                    float3 filmLighting = light.color * (light.distanceAttenuation * light.shadowAttenuation * ndotl)
                        * (filmGGX * reflectance);
                    baseLighting = baseLighting * (1.0 - reflectance) + filmLighting;
                }

                return baseLighting;
            }

            half4 EvaluateCoastalPBR(InputData inputData, SurfaceData surfaceData, OceanWetnessResult wetSurface,
                OceanAtmosphere atmosphere, Light sun)
            {
                BRDFData brdfData;
                InitializeBRDFData(surfaceData, brdfData);
                const BRDFData noClearCoat = (BRDFData)0;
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
                lightingData.giColor = GlobalIllumination(brdfData, noClearCoat, 0.0,
                    inputData.bakedGI, aoFactor.indirectAmbientOcclusion, inputData.positionWS,
                    inputData.normalWS, inputData.viewDirectionWS, inputData.normalizedScreenSpaceUV);

                UNITY_BRANCH
                if (wetSurface.filmMask > 0.001h)
                {
                    float ndotv = saturate(dot(wetSurface.filmNormalWS, inputData.viewDirectionWS));
                    half reflectance = (half)(EvaluateCoastalWaterFresnel(ndotv) * wetSurface.filmMask);
                    lightingData.giColor *= 1.0h - reflectance;
                    UNITY_BRANCH
                    if (_WaterFilmEnvStrength > 0.0h)
                    {
                        float3 skyR = reflect(-inputData.viewDirectionWS, wetSurface.filmNormalWS);
                        float filmRough = 1.0 - wetSurface.filmSmoothness;
                        half3 sky;
                        UNITY_BRANCH
                        if (_OceanSkyEnvParams.x > 0.5)
                            sky = SampleOceanSkyEnvMap(skyR, filmRough);
                        else
                            sky = SampleAtmosphereSkyWithSun(skyR, atmosphere, sun.direction, sun.color, _SunAtmosphereGlow);
                        lightingData.giColor += sky * (reflectance * _WaterFilmEnvStrength * aoFactor.indirectAmbientOcclusion);
                    }
                    lightingData.giColor += inputData.bakedGI
                        * (wetSurface.rainSplashCrown * aoFactor.indirectAmbientOcclusion);
                }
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
                    lightingData.mainLightColor = EvaluateCoastalDirectLight(brdfData, mainLight, inputData,
                        wetSurface, specularHighlightsOff);
                    half crownIrradiance = saturate(dot(wetSurface.filmNormalWS, mainLight.direction))
                        * mainLight.shadowAttenuation * mainLight.distanceAttenuation;
                    lightingData.mainLightColor += mainLight.color * (crownIrradiance * wetSurface.rainSplashCrown);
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
                        lightingData.additionalLightsColor += EvaluateCoastalDirectLight(brdfData, light, inputData,
                            wetSurface, specularHighlightsOff);
                }
                #endif
                uint pixelLightCount = GetAdditionalLightsCount();
                LIGHT_LOOP_BEGIN(pixelLightCount)
                    Light light = GetAdditionalLight(lightIndex, inputData, shadowMask, aoFactor);
                    #if defined(_LIGHT_LAYERS)
                    if (IsMatchingLightLayer(light.layerMask, meshRenderingLayers))
                    #endif
                        lightingData.additionalLightsColor += EvaluateCoastalDirectLight(brdfData, light, inputData,
                            wetSurface, specularHighlightsOff);
                LIGHT_LOOP_END
            #endif
            #if defined(_ADDITIONAL_LIGHTS_VERTEX)
                lightingData.vertexLightingColor += inputData.vertexLighting * brdfData.diffuse;
            #endif
                half4 color = CalculateFinalColor(lightingData, surfaceData.alpha);
                color.rgb += _EmissionColor.rgb;
            #if REAL_IS_HALF
                color = min(color, HALF_MAX);
            #endif
                return color;
            }

            half4 CoastalFragment(CoastalVaryings input) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
                float3 normalWS = NormalizeNormalPerPixel(input.normalWS);
                float topWeight = smoothstep(0.35, 0.88, normalWS.y) * _SlopeBlend;
                float3 detailPosition = input.positionWS * _DetailScale;
                float detail = SampleOceanWetnessNoise(detailPosition);
                float variation = lerp(detail, SampleOceanWetnessNoise(detailPosition * 0.31 + 12.8), 0.6);
                CoastalMaterialMaps maps = SampleCoastalMaterialMaps(input, normalWS);
                half3 albedo = maps.baseColor
                    * lerp(_BaseColor.rgb, _SlopeTopColor.rgb, topWeight)
                    * (1.0 + (variation - 0.5) * _DetailStrength);
                normalWS = EvaluateCoastalDetailNormal(detailPosition, maps.normalWS, detail);
                float distanceWS = distance(input.positionWS, GetCameraPositionWS());

                OceanWetnessParams wetness = CreateDefaultOceanWetnessParams(_WetnessHeight, _SplashHeight,
                    _WetDarkening, _WetSmoothness, _WetStreakStrength);
                wetness.wetnessEnabled = (_WetnessHeight > 0.0 || _OceanWetnessGlobalParams.w > 0.0)
                    ? _WetnessEnabled : 0.0h;
                wetness.porosity = maps.mask.b;
                wetness.filmStrength = _WaterFilmStrength;
                wetness.puddleStrength = _PuddleStrength;
                wetness.rainRippleStrength = _RainRippleStrength;
                wetness.rainRippleScale = _RainRippleScale;
                wetness.rainRippleSpeed = _RainRippleSpeed;
                wetness.rainRippleDistance = _RainRippleDistance;
                wetness.swashDryTime = _SwashDryTime;
                wetness.intertidalHeight = _IntertidalHeight;
                wetness.intertidalMossStrength = _IntertidalMossStrength;
                wetness.intertidalMossColor = _IntertidalMossColor.rgb;
                wetness.saltEdgeStrength = _SaltEdgeStrength;
                wetness.saltEdgeColor = _SaltEdgeColor.rgb;
                OceanWetnessResult wetSurface = ApplyOceanWetness(input.positionWS, normalWS, albedo,
                    maps.mask.a, wetness, _OceanWetnessGlobalParams, distanceWS);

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
                surfaceData.metallic = maps.mask.r;
                surfaceData.normalTS = half3(0, 0, 1);
                surfaceData.occlusion = maps.mask.g;
                surfaceData.alpha = 1.0h;
                Light sun = GetMainLight();
                OceanAtmosphere atmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, _FogDistance);
                half4 color = EvaluateCoastalPBR(inputData, surfaceData, wetSurface, atmosphere, sun);
                UNITY_BRANCH
                if (_OceanPlanarReflectionParams.w < 0.5)
                {
                    color.rgb = EvaluateAtmosphereFogWithSun(color.rgb, distanceWS, -inputData.viewDirectionWS,
                        atmosphere, sun.direction, sun.color, _SunAtmosphereGlow);
                }

                UNITY_BRANCH
                if (_CoastalDebugMode > 0.5)
                {
                    if (_CoastalDebugMode < 1.5)
                    {
                        return half4(wetSurface.poreWetness, max(wetSurface.filmMask, wetSurface.puddleMask),
                            saturate(wetSurface.intertidalMask + wetSurface.rainRippleMask), 1.0h);
                    }
                    if (_CoastalDebugMode < 2.5)
                    {
                        half submerged = (half)step(input.positionWS.y, wetSurface.dynamicWaterLevel);
                        float restWaterLevel = _OceanWetnessGlobalParams.x + _OceanWetnessGlobalParams.y;
                        half dynamicWaveVis = (half)saturate(abs(wetSurface.dynamicWaterLevel - restWaterLevel)
                            / max(0.1, _WetnessHeight));
                        return half4(submerged, wetSurface.swashHysteresis, dynamicWaveVis, 1.0h);
                    }
                    return half4(wetSurface.filmNormalWS * 0.5 + 0.5, 1.0h);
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
