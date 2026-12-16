// ============================================================================
// FFT 海洋程序化天空盒着色器（FFTOceanSky.shader）
// 作用：绘制与海面反射颜色保持一致的天空渐变，并在主方向光方向叠加太阳光晕与日盘。
// ============================================================================
Shader "Water/FFT Ocean Sky"
{
    Properties
    {
        // 地平线天空颜色（应与海面材质的 _HorizonColor 保持一致以实现无缝远雾）
        _HorizonColor ("Horizon", Color) = (0.58, 0.74, 0.88, 1)
        // 天顶天空颜色（应与海面材质的 _ZenithColor 保持一致）
        _ZenithColor ("Zenith", Color) = (0.035, 0.3, 0.68, 1)
    }

    SubShader
    {
        // 归入背景队列，关闭背面剔除与深度写入（标准天空盒渲染状态）
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #pragma target 3.5
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "FFTOceanAtmosphere.hlsl"

            // 材质常量缓冲区（兼容 SRP Batcher）
            CBUFFER_START(UnityPerMaterial)
                half4 _HorizonColor, _ZenithColor; // 地平线颜色、天顶颜色
            CBUFFER_END

            // 顶点着色器传递给片元着色器的数据
            struct Varyings
            {
                float4 positionCS : SV_POSITION; // 裁剪空间顶点坐标
                float3 direction : TEXCOORD0;    // 天空盒局部空间视线方向（未归一化）
            };

            // 顶点着色器：将天空盒立方体顶点变换到裁剪空间，并传递局部坐标作为采样方向
            Varyings Vert(float4 positionOS : POSITION)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(positionOS.xyz);
                output.direction = positionOS.xyz;
                return output;
            }

            // 片元着色器：合成天空渐变 + 太阳散射光晕 + 清晰太阳圆盘
            half4 Frag(Varyings input) : SV_Target
            {
                // 归一化天空视线方向
                float3 ray = normalize(input.direction);
                half mistTrans;
                half3 mistInscatter;
                EvaluateOceanSeaMistHorizon(ray, mistTrans, mistInscatter);
                UNITY_BRANCH
                if (OceanSeaMistDebugEnabled())
                    return half4(EvaluateOceanSeaMistDebug(mistTrans, mistInscatter), 1.0h);
                // 与海面共享同一天空渐变函数
                OceanAtmosphere atmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, 420.0);
                // 读取场景主方向光（太阳方向与颜色）
                Light sun = GetMainLight();
                float3 physicalSun = ResolveOceanPhysicalSunDirection(sun.direction);
                UNITY_BRANCH
                if (_OceanSkyEnvParams.x > 0.5 && _OceanSkyDebugMode > 0.5)
                {
                    if (_OceanSkyDebugMode < 1.5)
                        return half4(SampleOceanSkyViewLut(ray, physicalSun), 1.0h);
                    if (_OceanSkyDebugMode < 2.5)
                        return half4(SampleOceanTransmittance(_OceanSkyEnvParams.w, ray.y), 1.0h);
                    if (_OceanSkyDebugMode < 3.5)
                        return half4(SampleOceanSkyEnvMap(ray, 0.0), 1.0h);
                }
                // 与海面反射/远雾共用的太阳大气米氏散射
                half cloudTransmittance;
                half3 sky;
                bool useVolumetricClouds = GetOceanVolumetricCloudWeight() > 0.0001h
                    && _OceanPlanarReflectionParams.w < 0.5 && _OceanVolCloudCameraReady > 0.5;
                UNITY_BRANCH
                if (useVolumetricClouds)
                {
                    sky = SampleAtmosphereSkyWithSun(ray, atmosphere, sun.direction, sun.color, 1.0h);
                    cloudTransmittance = 1.0h;
                }
                else
                {
                    sky = SampleAtmosphereSkyWithSunAndClouds(_WorldSpaceCameraPos, ray, atmosphere,
                        sun.direction, sun.color, 1.0h, 1.0h, cloudTransmittance);
                }
                // 视线方向与太阳方向的余弦夹角（越接近 1 越正对太阳）
                float alignment = saturate(dot(ray, sun.direction));
                float upFade = smoothstep(-0.02, 0.06, ray.y);
                half sunUp = (half)smoothstep(-0.08, 0.12, sun.direction.y);
                // 内晕 + 日盘边缘 + HDR 日盘核心（触发高阈值 Bloom，夜间随太阳落下归零）
                float innerCorona = pow(alignment, 800.0) * 0.24;
                float diskCore = smoothstep(0.999950, 0.999980, alignment);
                half t = saturate(cloudTransmittance);
                half t2 = t * t;
                half diskMask = (t2 * t2) * (half)smoothstep(0.35, 0.85, (float)t);
                diskMask *= (half)(1.0 - saturate(_OceanPlanarReflectionParams.w));
                half coronaMask = (half)pow(max((float)t, 1e-4), 1.4);
                coronaMask *= (half)(1.0 - saturate(_OceanPlanarReflectionParams.w));
                half3 sunRadiance = sun.color * (((half)innerCorona * coronaMask
                    + (half)(diskCore * 2.4) * diskMask) * (half)upFade * sunUp);
                half physWeight = GetOceanPhysicalAtmosphereWeight();
                UNITY_BRANCH
                if (physWeight > 0.0001h)
                {
                    float physicalAlignment = dot(ray, physicalSun);
                    float physicalDisk = smoothstep(0.999965, 0.999989, physicalAlignment);
                    float physicalSunUp = smoothstep(-0.08, 0.12, physicalSun.y);
                    half3 physicalRadiance = SampleOceanTransmittance(_OceanSkyEnvParams.w, physicalSun.y)
                        * (half)(max(0.0, _OceanAtmoFogParams.w) * physicalDisk * upFade * physicalSunUp) * diskMask;
                    sunRadiance = lerp(sunRadiance, physicalRadiance, physWeight);
                }
                half3 skyColor = sky + sunRadiance;
                // When volumetric clouds composite over the sky at Event 402, defer near-field SeaMist
                // to OceanCloudComposite so 0.5-200m mist physically attenuates 1.3-9km clouds.
                if (!useVolumetricClouds)
                    skyColor = ApplyOceanAerialFog(skyColor, mistTrans, mistInscatter);
                return half4(skyColor, 1.0h);
            }
            ENDHLSL
        }
    }
}
