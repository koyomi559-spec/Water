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
                // 仰角因子：地平线以下为 0，用于压制海平面以下不应出现的太阳光晕
                float up = saturate(ray.y);
                // 与海面共享同一天空渐变函数
                OceanAtmosphere atmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, 420.0);
                half3 sky = SampleAtmosphereSky(ray, atmosphere);
                // 读取场景主方向光（太阳方向与颜色）
                Light sun = GetMainLight();
                // 视线方向与太阳方向的余弦夹角（越接近 1 越正对太阳）
                float alignment = saturate(dot(ray, sun.direction));
                // 太阳周围的大气前向散射柔和光晕
                float glow = pow(alignment, 96.0) * up * 0.28;
                // 高阈值平滑阶跃形成锐利的太阳圆盘轮廓
                float disk = smoothstep(0.99989, 0.99996, alignment);
                return half4(sky + sun.color * (glow + disk * 1.5), 1.0);
            }
            ENDHLSL
        }
    }
}
