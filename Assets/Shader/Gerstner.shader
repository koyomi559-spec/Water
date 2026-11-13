Shader "Water/Gerstner"
{
    Properties
    {
        [MainTexture] _MainTex ("Main Texture", 2D) = "white" {}
        [MainColor] _MainColor ("Main Color", Color) = (0.26, 0.61, 0.93, 1)
        _PeekSharp ("Wave Steepness", Range(0, 1)) = 0.5
        _Wavelength ("Wavelength", Float) = 3.141593
        _WaveSpeed ("Wave Speed", Range(0, 2)) = 0.5
        _WaveAngle ("Direction Offset (Degrees)", Range(0, 360)) = 0
        _HorizontalStrength ("Horizontal Strength (Q)", Range(0, 1)) = 1
        _WaveAmount ("Wave Amount", Integer) = 1
        _FBM_Amp ("FBM Amplitude", Range(0, 1)) = 0.82
        _FBM_Fre ("FBM Frequency", Range(1, 2)) = 1.18
        _SpecularStrength ("Specular Strength", Range(0, 1)) = 0.35
        _SpecularPower ("Specular Power", Range(1, 256)) = 64
    }

    SubShader
    {
        Tags
        {
            "RenderPipeline" = "UniversalPipeline"
            "RenderType" = "Opaque"
            "Queue" = "Geometry"
        }

        Pass
        {
            Tags
            {
                "LightMode" = "UniversalForward"
            }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex vert
            #pragma fragment frag

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            CBUFFER_START(UnityPerMaterial)
                half4 _MainColor;
                float4 _MainTex_ST;
                float _PeekSharp;
                float _Wavelength;
                float _WaveSpeed;
                float _WaveAngle;
                float _HorizontalStrength;
                int _WaveAmount;
                float _FBM_Amp;
                float _FBM_Fre;
                float _SpecularStrength;
                float _SpecularPower;
            CBUFFER_END

            TEXTURE2D(_MainTex);
            SAMPLER(sampler_MainTex);

            struct Attributes
            {
                float3 positionOS : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 positionWS : TEXCOORD1;
                float3 normalWS : TEXCOORD2;
            };

            void AddGerstnerWave(
                float2 originalXZ, float time,
                float amplitude, float k, float angle,
                inout float3 offset, inout float3 tangentX, inout float3 tangentZ)
            {
                float2 direction = float2(cos(angle), sin(angle));
                float c = sqrt(9.8 / k);
                // 所有波都用同一组变形前坐标计算相位。
                float phase = k * (dot(direction, originalXZ) - c * time * _WaveSpeed);
                float sinPhase = sin(phase);
                float cosPhase = cos(phase);

                offset += float3(
                    _HorizontalStrength * amplitude * direction.x * cosPhase,
                    amplitude * sinPhase,
                    _HorizontalStrength * amplitude * direction.y * cosPhase);

                // 累加每条波对两条切线的影响，单位基底在循环外只加一次。
                float ak = amplitude * k;
                float qakSin = _HorizontalStrength * ak * sinPhase;
                tangentX += float3(
                    -qakSin * direction.x * direction.x,
                    ak * direction.x * cosPhase,
                    -qakSin * direction.x * direction.y);
                tangentZ += float3(
                    -qakSin * direction.x * direction.y,
                    ak * direction.y * cosPhase,
                    -qakSin * direction.y * direction.y);
            }

            Varyings vert(Attributes IN)
            {
                Varyings OUT;
                float3 originalPositionOS = IN.positionOS;
                float3 offset = float3(0.0, 0.0, 0.0);
                float3 tangentX = float3(1.0, 0.0, 0.0);
                float3 tangentZ = float3(0.0, 0.0, 1.0);

                int count = clamp(_WaveAmount, 0, 128);
                float k = 2.0 * PI / max(_Wavelength, 0.001);
                // 对齐教程参数化：A*k = 0.2 * PeekSharp，再逐波衰减。
                float steepness = 0.2 * _PeekSharp;
                float directionOffset = radians(_WaveAngle);
                const float goldenAngle = 2.39996323;

                for (int i = 0; i < count; i++)
                {
                    float angle = directionOffset + (i + 1) * goldenAngle;
                    float amplitude = steepness / k;
                    AddGerstnerWave(originalPositionOS.xz, _Time.y,
                                    amplitude, k, angle, offset, tangentX, tangentZ);

                    // 当前波完成后，再更新下一条波的参数。
                    steepness *= _FBM_Amp;
                    k *= _FBM_Fre;
                }

                // 全部位移相加后只更新一次顶点；全部切线相加后再求法线。
                float3 positionOS = originalPositionOS + offset;
                float3 normalOS = normalize(cross(tangentZ, tangentX));

                OUT.positionWS = TransformObjectToWorld(positionOS);
                OUT.positionCS = TransformWorldToHClip(OUT.positionWS);
                OUT.normalWS = TransformObjectToWorldNormal(normalOS);
                OUT.uv = TRANSFORM_TEX(IN.uv, _MainTex);
                return OUT;
            }

            half4 frag(Varyings IN) : SV_Target
            {
                float3 normalWS = normalize(IN.normalWS);
                Light light = GetMainLight();
                float nDotL = saturate(dot(normalWS, light.direction));

                half3 texColor = SAMPLE_TEXTURE2D(_MainTex, sampler_MainTex, IN.uv).rgb;
                half3 diffuse = _MainColor.rgb * texColor * light.color * nDotL;

                float3 viewDirWS = GetWorldSpaceNormalizeViewDir(IN.positionWS);
                float3 halfDirWS = SafeNormalize(light.direction + viewDirWS);
                float nDotH = saturate(dot(normalWS, halfDirWS));
                half3 specular = light.color * (_SpecularStrength * pow(nDotH, _SpecularPower) * nDotL);

                return half4(diffuse + specular, 1.0);
            }
            ENDHLSL
        }
    }
}