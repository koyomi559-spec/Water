Shader "Water/Ocean Spray & Mist"
{
    Properties
    {
        [MainTexture] _BaseMap ("Base Map", 2D) = "white" {}
        [MainColor] _BaseColor ("Particle Tint", Color) = (0.94, 0.96, 0.98, 1)
        _HorizonColor ("Horizon Color", Color) = (0.42, 0.60, 0.72, 1)
        _ZenithColor ("Zenith Color", Color) = (0.15, 0.34, 0.54, 1)
        _SoftFadeDistance ("Soft Fade Distance (m)", Float) = 1.2
        _DirectDiffuse ("Direct Diffuse", Range(0, 2)) = 0.72
        _ForwardScatterStrength ("Forward Scatter Strength", Range(0, 3)) = 1.35
        _ForwardScatterPower ("Forward Scatter Power", Range(1, 12)) = 4.5
        _AmbientStrength ("Ambient Strength", Range(0, 2)) = 0.65
        _NoiseScale ("Noise Scale", Float) = 3.2
        _NoiseContrast ("Noise Contrast", Range(0, 1)) = 0.65
        _EdgeSoftness ("Edge Softness", Range(0.01, 1)) = 0.45
        _FogDistance ("Fog Distance (m)", Float) = 220
        _SunAtmosphereGlow ("Sun Atmosphere Glow", Range(0, 2)) = 1
    }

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
            Blend SrcAlpha OneMinusSrcAlpha
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "FFTOceanAtmosphere.hlsl"

            CBUFFER_START(UnityPerMaterial)
                float4 _BaseMap_ST;
                half4 _BaseColor;
                half4 _HorizonColor;
                half4 _ZenithColor;
                float _SoftFadeDistance;
                half _DirectDiffuse;
                half _ForwardScatterStrength;
                half _ForwardScatterPower;
                half _AmbientStrength;
                float _NoiseScale;
                half _NoiseContrast;
                half _EdgeSoftness;
                float _FogDistance;
                half _SunAtmosphereGlow;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                half4 color : COLOR;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float viewDepth : TEXCOORD2;
            };

            Varyings Vert(Attributes input)
            {
                VertexPositionInputs position = GetVertexPositionInputs(input.positionOS);
                Varyings output;
                output.positionCS = position.positionCS;
                output.positionWS = position.positionWS;
                output.viewDepth = -position.positionVS.z;
                output.color = input.color;
                output.uv = input.uv;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float radius = length(input.uv * 2.0 - 1.0);
                float radial = saturate(1.0 - radius);
                float softCore = pow(radial, lerp(1.6, 3.0, _EdgeSoftness));

                float2 baseUV = (input.uv * _BaseMap_ST.xy + _BaseMap_ST.zw) * _NoiseScale + input.positionWS.xz * 0.22;
                float n0 = OceanCloudValueNoise(baseUV);
                float2 warp = float2(n0 - 0.5, OceanCloudValueNoise(baseUV * 1.37 + float2(7.3, 4.1)) - 0.5) * 1.1;
                float n1 = OceanCloudValueNoise(baseUV * 2.03 + warp + float2(11.7, 3.9));
                float n2 = OceanCloudValueNoise(baseUV * 4.11 - warp * 0.7 + float2(23.1, 17.4));
                float fbm = 0.50 * n0 + 0.32 * n1 + 0.18 * n2;
                float wisp = smoothstep(0.24, 0.84, fbm * (0.45 + 0.95 * radial));
                half shape = (half)(softCore * lerp(1.0, wisp, _NoiseContrast));
                half nearFade = (half)saturate((input.viewDepth - 1.8) / 4.5);

                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                float rawDepth = SampleSceneDepth(screenUV);
                #if UNITY_REVERSED_Z
                    bool hasSceneDepth = rawDepth > 1e-6;
                #else
                    bool hasSceneDepth = rawDepth < 1.0 - 1e-6;
                #endif
                half depthFade = 1.0h;
                if (hasSceneDepth)
                {
                    float sceneEyeDepth = IsPerspectiveProjection()
                        ? LinearEyeDepth(rawDepth, _ZBufferParams)
                        : LinearDepthToEyeDepth(rawDepth);
                    depthFade = (half)saturate((sceneEyeDepth - input.viewDepth) / max(0.05, _SoftFadeDistance));
                }

                half alpha = _BaseColor.a * input.color.a * shape * nearFade * depthFade;
                OceanAtmosphere atmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, _FogDistance);
                Light sun = GetMainLight();
                half cloudVis = EvaluateProceduralCloudTransmittance(input.positionWS, sun.direction, ResolveOceanClouds());
                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(input.positionWS);
                half forwardScatter = (half)(pow(saturate(dot(viewDirWS, -sun.direction)),
                    _ForwardScatterPower) * _ForwardScatterStrength);
                half3 directLight = sun.color * cloudVis * (_DirectDiffuse + forwardScatter);
                half3 ambientLight = SampleSH(half3(0.0, 1.0, 0.0)) * (atmosphere.ambientScale * _AmbientStrength);
                half3 litColor = _BaseColor.rgb * input.color.rgb * (directLight + ambientLight);
                // The shared fog target is an authored sky color and needs an illumination guard for particles.
                if (any(directLight + ambientLight > 0.0h))
                {
                    litColor = EvaluateAtmosphereFogWithSun(litColor, distance(GetCameraPositionWS(), input.positionWS),
                        -viewDirWS, atmosphere, sun.direction, sun.color * cloudVis, _SunAtmosphereGlow);
                }

                return half4(litColor, alpha);
            }
            ENDHLSL
        }
    }
}
