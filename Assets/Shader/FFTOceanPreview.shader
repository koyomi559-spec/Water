
// ============================================================================
// 单层 FFT 海洋调试预览着色器（FFTOceanPreview.shader）
// 作用：供单个 InitialSpectrumGenerator 直接绑定单层位移图与坡度图进行快速预览与回归验证
//      （例如 EP07 单层 Jacobian 泡沫调试），使用轻量级漫反射 + Blinn-Phong 高光着色。
// ============================================================================
Shader "Water/FFT Ocean Preview"
{
    Properties
    {
        // 基础水体颜色
        _WaterColor ("Water Color", Color) = (0.05, 0.26, 0.38, 1)
        // 白沫颜色
        _FoamColor ("Foam Color", Color) = (0.92, 0.97, 1, 1)
        // 单层位移与泡沫贴图（由 InitialSpectrumGenerator 通过 MaterialPropertyBlock 注入）：RGB = 位移，A = 泡沫
        [HideInInspector] _DisplacementAndFoam ("Displacement and Foam", 2D) = "black" {}
        // 单层坡度与雅可比贴图：RG = 修正坡度，B = 原始 Jacobian，A = 泡沫
        [HideInInspector] _SlopeAndJacobian ("Slopes and Jacobian", 2D) = "black" {}
        // 单层网格参数：x = 1/lengthScale，y = 半纹素偏移 0.5/resolution，z = 贴图就绪标志 (0 或 1)
        [HideInInspector] _OceanGrid ("Ocean Grid", Vector) = (0, 0, 0, 0)
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" }

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"

            // 位移/泡沫贴图及其采样器
            TEXTURE2D(_DisplacementAndFoam);
            SAMPLER(sampler_DisplacementAndFoam);
            // 坡度/雅可比贴图及其采样器
            TEXTURE2D(_SlopeAndJacobian);
             SAMPLER(sampler_SlopeAndJacobian);

            // 材质常量缓冲区
            CBUFFER_START(UnityPerMaterial)
                half4 _WaterColor; // 基础水色
                half4 _FoamColor;  // 泡沫颜色
                float4 _OceanGrid; // (1/lengthScale, 0.5/resolution, mapsReady, 0)
            CBUFFER_END

            // 顶点着色器输入：仅需模型局部坐标
            struct Attributes
            {
                float3 positionOS : POSITION; // 平面网格局部顶点坐标
            };

            // 顶点着色器输出到片元着色器的数据
            struct Varyings
            {
                float4 positionCS : SV_POSITION; // 裁剪空间位置
                float2 spectrumUV : TEXCOORD0;   // 频谱贴图采样 UV
                float3 positionWS : TEXCOORD1;   // 位移后的世界空间位置
            };

            // 顶点着色器：根据平面 XZ 坐标采样单层三维波浪位移并推动顶点
            Varyings Vert(Attributes input)
            {
                Varyings output;
                // 由局部 XZ 坐标换算频谱贴图平铺 UV，并补偿 IFFT 零点的半纹素偏移
                output.spectrumUV = input.positionOS.xz * _OceanGrid.x + _OceanGrid.y;
                // 顶点阶段使用 LOD 0 直接采样三维波浪位移 (Dx, H, Dz)
                float3 offset = SAMPLE_TEXTURE2D_LOD(_DisplacementAndFoam, sampler_DisplacementAndFoam,
                    output.spectrumUV, 0).rgb;
                output.positionWS = TransformObjectToWorld(input.positionOS + offset);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                return output;
            }

            // 片元着色器：由坡度重建法线，计算简化主光照、高光并与单层泡沫混合
            half4 Frag(Varyings input) : SV_Target
            {
                // 读取表面坡度 (∂H/∂x, ∂H/∂z) 并重建世界空间法线 (-sx, 1, -sz)
                float2 slope = SAMPLE_TEXTURE2D(_SlopeAndJacobian, sampler_SlopeAndJacobian, input.spectrumUV).rg;
                float3 normal = TransformObjectToWorldNormal(float3(-slope.x, 1.0, -slope.y));
                // 指向相机的世界空间归一化视线方向
                float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                // 获取场景主方向光
                Light light = GetMainLight();
                // 带基础环境底色的简易漫反射项（范围 0.55 ~ 1.0）
                half diffuse = 0.55h + 0.45h * saturate(dot(normal, light.direction));
                // 简易 Blinn-Phong 镜面高光
                half highlight = pow(saturate(dot(normal, SafeNormalize(light.direction + view))), 64.0) * 0.18h;
                // 从位移图 Alpha 通道读取泡沫强度，乘以就绪标志避免未初始化时误显泡沫
                half foam = SAMPLE_TEXTURE2D(_DisplacementAndFoam, sampler_DisplacementAndFoam, input.spectrumUV).a
                    * _OceanGrid.z;
                // 合成水体底色与高光，最后按泡沫权重混合泡沫颜色
                half3 water = _WaterColor.rgb * diffuse + light.color * highlight;
                return half4(lerp(water, _FoamColor.rgb * diffuse, foam), 1.0h);
            }
            ENDHLSL
        }
    }
}
