// ============================================================================
// URP 四波段 FFT 海洋主渲染着色器（FFTOcean.shader）
// 作用：配合 FFTOceanSurface 挂载的近密远疏径向网格，完成四尺度海面的最终着色：
//   - 顶点阶段：按局部网格间距自适应选择 Mip 等级，叠加四层三维波浪位移并向地平线平滑衰减；
//              同时传递视空间深度、波峰突起度、波谷凹度与波浪自阴影。
//   - 片元阶段：仅采样 4 次 _OceanSlope0..3 同时取得四层坡度、二阶矩与白沫；叠加相机深度接触泡沫、
//              投影空间 AA 与双瓣 GGX 太阳高光、波峰次表面散射、粗糙度菲涅尔、天空+探针反射、主光阴影与远雾。
// ============================================================================
Shader "Water/FFT Ocean"
{
    Properties
    {
        // ==================== 水体颜色与天空反射色 ====================
        _ScatterColor ("Body Scatter", Color) = (0.055, 0.43, 0.66, 1)       // 深水体内部散射基础色
        _CrestColor ("Crest Scatter", Color) = (0.11, 0.74, 0.68, 1)         // 逆光波峰薄水层透射/散射亮青色
        _FoamColor ("Foam", Color) = (0.91, 0.97, 1, 1)                      // 白沫与接触泡沫颜色
        _HorizonColor ("Horizon", Color) = (0.58, 0.74, 0.88, 1)             // 地平线天空色与远雾目标色
        _ZenithColor ("Reflected Sky Zenith", Color) = (0.035, 0.3, 0.68, 1) // 反射天空天顶深蓝色

        // ==================== 次表面散射与光照强度 ====================
        _CrestScatter ("Crest Scatter Strength", Range(0, 3)) = 0.46         // 波峰逆光透射散射强度
        _CrestScatterPower ("Crest Forward Focus", Range(1.5, 8)) = 3.8
        _CrestAbsorptionShift ("Crest Thin-Thick Shift", Range(0, 3)) = 1.15
        _ViewScatter ("View Scatter Strength", Range(0, 1)) = 0.62           // 俯视角度（近垂直视角）的水体散射权重
        _LightScatter ("Lit Scatter Strength", Range(0, 1)) = 0.16           // 朝向太阳的迎光面水体散射权重
        _AmbientScatter ("Ambient Scatter Strength", Range(0, 1)) = 0.28     // 环境球谐（SH）漫反射补光强度
        _ReflectionStrength ("Environment Reflection", Range(0, 2)) = 1      // 天空与反射探针综合反射强度
        _SunSpecular ("Sun Specular", Range(0, 2)) = 0.7                     // 太阳直接镜面高光强度

        _ScatterShadowFloor ("Scatter Shadow Floor", Range(0, 1)) = 0.23
        _SkyProbeBlend ("Sky / Probe Blend", Range(0, 1)) = 0.32
        _TroughAOStrength ("Wave Trough AO Strength", Range(0, 0.85)) = 0.38
        _TroughAODepth ("Wave Trough AO Depth (m)", Range(0.5, 8)) = 2.6
        _WaveSelfShadowStrength ("Wave Self-Shadow Strength", Range(0, 1)) = 0.65
        _WaveSelfShadowSoftness ("Wave Self-Shadow Softness", Range(0.04, 0.5)) = 0.18
        [ToggleOff] _ReceiveShadows ("Receive Shadows", Float) = 1.0

        // ==================== 粗糙度与法线细节 ====================
        _Roughness ("Surface Roughness", Range(0.04, 0.8)) = 0.19            // 清水表面基础微表面粗糙度
        _FoamRoughness ("Foam Roughness", Range(0, 1)) = 0.34                // 泡沫覆盖区域额外增加的粗糙度
        _VarianceRoughnessStrength ("Variance Roughness (LEAN)", Range(0, 2)) = 1.0
        _SpecularAAVariance ("Specular AA Variance", Range(0, 1)) = 0.35
        _SpecularAAThreshold ("Specular AA Threshold", Range(0.02, 0.5)) = 0.18
        _SpecularAnisotropy ("Specular Wind Anisotropy", Range(0, 0.6)) = 0.22
        _NormalStrength ("Normal Strength", Range(0, 3)) = 1.25              // 波浪法线坡度整体缩放倍数
        _NormalVariation ("Spatial Normal Variation", Range(0, 1)) = 0.4     // 远处打破周期平铺感的空间法线调制强度

        _CapillaryNormalStrength ("Capillary Normal Strength", Range(0, 1)) = 0.22
        _CapillaryTiling ("Capillary Tiling", Range(0.5, 12)) = 3.2
        _CapillarySpeed ("Capillary Flow Speed", Range(0, 2)) = 0.45
        _CapillaryDistance ("Capillary Fade Distance", Float) = 55
        _CapillaryCatsPawStrength ("Capillary Cat's Paw Contrast", Range(0, 1)) = 0.35
        _CapillaryCatsPawScale ("Capillary Cat's Paw Scale (m)", Range(5, 80)) = 24.0
        _CapillaryTroughDamp ("Capillary Trough Leeward Damp", Range(0, 1)) = 0.55
        _CapillaryFoamDamp ("Capillary Foam Viscosity Damp", Range(0, 1)) = 0.85

        // ==================== 泡沫与距离衰减 ====================
        _FoamOpacity ("Whitecap Strength", Range(0, 2)) = 0.72               // 波峰 Jacobian 白沫不透明度缩放
        _ContactFoam ("Contact Foam Strength", Range(0, 1)) = 0.8            // 物体入水线接触泡沫强度
        _ContactWidth ("Contact Foam Depth", Range(0.05, 4)) = 1.2           // 接触泡沫过渡深度宽度（米）
        _FoamShadowFloor ("Foam Shadow Floor", Range(0, 1)) = 0.27
        _FoamAmbientTint ("Foam Ambient Tint", Range(0, 2)) = 0.45
        _FoamSunDesaturation ("Foam Sun Desaturation", Range(0, 1)) = 0.35
        [Toggle(_OCEAN_FOAM_DETAIL)] _UseFoamDetail ("Enable Foam Detail Texture", Float) = 0
        _FoamDetailTex ("Foam Multi-Channel (R=Cap, G=Lace, B=Micro, A=Height)", 2D) = "white" {}
        _FoamDetailTiling ("Foam Detail Tiling", Range(0.02, 1.0)) = 0.14
        _FoamDetailStrength ("Foam Detail Erosion", Range(0, 1)) = 0.72
        _FoamEdgeSoftness ("Foam Edge Softness", Range(0.02, 0.5)) = 0.18
        _FoamFlowSpeed ("Foam Drift Speed", Range(0, 0.2)) = 0.03
        _SubsurfaceFoamColor ("Subsurface Foam Tint", Color) = (0.24, 0.54, 0.56, 1)
        _FoamWindDirection ("Foam Streak Dir (XZ, Stretch, Mix)", Vector) = (-0.31, -0.95, 2.4, 0.55)
        _FoamCapThreshold ("Whitecap Core Threshold", Range(0.1, 0.95)) = 0.48
        _FoamChurnStrength ("Subsurface Churn Strength", Range(0, 1)) = 0.62
        _FoamLaceStrength ("Surface Lace Strength", Range(0, 1.5)) = 0.85
        _FoamSlopeWarp ("Foam Slope UV Warp", Range(0, 0.5)) = 0.14
        _FoamReliefStrength ("Foam 3D Relief Normal", Range(0, 2)) = 0.85
        _FoamBacklightWarmth ("Foam Thin-Edge Backlight", Range(0, 1.5)) = 0.55
        _FoamWetSpecular ("Foam Wet Micro-Sheen", Range(0, 1)) = 0.28
        _SunAtmosphereGlow ("Sun Atmosphere Glow", Range(0, 2)) = 1.0
        _SparkleStrength ("Sun Sparkle Lobe", Range(0, 2)) = 0.65
        _SparkleRoughness ("Sun Sparkle Roughness", Range(0.015, 0.12)) = 0.032
        _SunDiskAngularRadius ("Sun Disk Radius (rad)", Range(0, 0.05)) = 0.012
        _SpecularMultiScatter ("Specular Multi-Scatter", Range(0, 1)) = 0.35
        _SpecularMaxPeak ("Specular Soft Peak (HDR)", Range(2, 24)) = 10.0

        [Toggle(_OCEAN_REFRACTION)] _UseRefraction ("Enable Shallow Refraction", Float) = 0
        _RefractionStrength ("Refraction Distortion", Range(0, 0.15)) = 0.035
        _RefractionCapillaryScale ("Refraction Capillary Scale", Range(0, 1)) = 0.15
        _RefractionDepthScale ("Refraction Clarity Depth (m)", Range(0.2, 20)) = 4.5
        _RefractionAbsorption ("Depth Absorption (RGB)", Color) = (0.42, 0.16, 0.08, 1)
        _ShallowScatterColor ("Shallow Body Scatter", Color) = (0.09, 0.58, 0.56, 1)
        _ShallowScatterDepth ("Shallow Scatter Transition (m)", Range(0.5, 16)) = 4.0
        _RefractionSunAbsorption ("Downward Sun Absorption", Range(0, 1)) = 0.85

        _CausticsStrength ("Caustics Strength", Range(0, 3)) = 1.15
        _CausticsScale ("Caustics World Scale", Range(0.1, 4)) = 0.65
        _CausticsSpeed ("Caustics Flow Speed", Range(0, 2)) = 0.42
        _CausticsChromaticSplit ("Caustics RGB Dispersion", Range(0, 0.15)) = 0.032
        _CausticsDepthFade ("Caustics Depth Fade (m)", Range(0.5, 16)) = 4.8
        _CausticsDistance ("Caustics Fade Distance (m)", Float) = 65

        _DetailDistance ("Normal Detail Distance", Float) = 280              // 法线细节随距离指数衰减的特征距离（米）
        _FoamDistance ("Foam Distance", Float) = 250                         // 波浪白沫随距离指数衰减的特征距离（米）
        _FogDistance ("Horizon Fog Distance", Float) = 420                   // 远海地平线雾化特征距离（米）

        _SSRStrength ("SSR Strength", Range(0, 1)) = 1.0
        _SSRMaxDistance ("SSR Max Distance (m)", Range(10, 400)) = 180.0
        _SSRThickness ("SSR Depth Thickness (m)", Range(0.05, 4.0)) = 0.65
        _SSRMaxSteps ("SSR Max Steps", Range(8, 64)) = 32
        _SSRCapillaryScale ("SSR Capillary Normal Scale", Range(0, 1)) = 0.4
        _SSRRainScale ("SSR Rain Normal Scale", Range(0, 1.5)) = 1.0
        _SSREdgeFade ("SSR Screen Edge Fade", Range(0.01, 0.25)) = 0.08
        _SSRConeStretch ("SSR Vertical Stretch", Range(0.5, 2.5)) = 1.25
        _SSRBackfaceBounce ("Steep Backface Bounce", Range(0, 1)) = 0.85
        _SSRMacroNormalScale ("SSR Macro Normal Scale", Range(0, 1)) = 0.35
        _SSRFresnelBoost ("SSR Reflection Visibility", Range(0, 1)) = 0.55

        [Toggle(_OCEAN_PLANAR_REFLECTION)] _UsePlanarReflection ("Enable Planar Reflection", Float) = 0
        _PlanarReflectionTex ("Planar Reflection Texture", 2D) = "black" {}
        _PlanarReflectionBlend ("Planar Reflection Blend", Range(0, 1)) = 1.0
        _PlanarReflectionDistortion ("Planar Reflection Distortion", Range(0, 0.2)) = 0.04
        _PlanarCapillaryScale ("Planar Reflection Capillary Scale", Range(0, 1)) = 0.4
        _PlanarReflectionRoughnessFade ("Planar Roughness Fade", Range(0.1, 1)) = 0.52
        _PlanarReflectionEdgeFade ("Planar Screen Edge Fade", Range(0.01, 0.25)) = 0.08
        [Toggle(_OCEAN_CLOUD_SHADOW)] _UseCloudShadow ("Enable Cloud Shadow", Float) = 0
        _RainRippleStrength ("Rain Ripple Strength", Range(0, 1)) = 0.0
        _RainRippleScale ("Rain Ripple Density Scale", Range(0.4, 2.5)) = 1.0
        _RainRippleSpeed ("Rain Ripple Speed", Range(0.2, 2.5)) = 1.0
        _RainRippleDistance ("Rain Ripple Fade Distance (m)", Float) = 32.0
        _RainSplashStrength ("Rain Splash Crown Strength", Range(0, 1)) = 0.35
        _RainPlanarScale ("Rain Planar Reflection Scale", Range(0, 1.5)) = 1.0

        _DynamicWaveHeightStrength ("Dynamic Wave Height Scale", Range(0, 2)) = 1.0
        _DynamicWaveSlopeStrength ("Dynamic Wave Slope Scale", Range(0, 2)) = 1.0
        _DynamicWaveFoamStrength ("Dynamic Wave Wake Foam", Range(0, 2)) = 1.0

        [KeywordEnum(None, WorldNormal, SlopeVariance, FoamMask, ScatterSplit, Specular, RefractionDepth, BandLOD)] _DebugMode ("Debug View", Float) = 0
        [HideInInspector] _DebugSubMode ("Debug Sub-Mode", Float) = 0

        // ==================== 由 FFTOceanSurface 运行时通过 MaterialPropertyBlock 注入 ====================
        [HideInInspector] _OceanDisplacement0 ("Displacement 0", 2D) = "black" {} // 第 0 层位移图（最大尺度涌浪）
        [HideInInspector] _OceanDisplacement1 ("Displacement 1", 2D) = "black" {} // 第 1 层位移图（中大尺度波浪）
        [HideInInspector] _OceanDisplacement2 ("Displacement 2", 2D) = "black" {} // 第 2 层位移图（中小尺度碎浪）
        [HideInInspector] _OceanDisplacement3 ("Displacement 3", 2D) = "black" {} // 第 3 层位移图（高频细节涟漪）
        [HideInInspector] _OceanSlope0 ("Slope 0", 2D) = "black" {}               // 第 0 层坡度与泡沫图（RG=坡度, A=泡沫）
        [HideInInspector] _OceanSlope1 ("Slope 1", 2D) = "black" {}               // 第 1 层坡度与泡沫图
        [HideInInspector] _OceanSlope2 ("Slope 2", 2D) = "black" {}               // 第 2 层坡度与泡沫图
        [HideInInspector] _OceanSlope3 ("Slope 3", 2D) = "black" {}               // 第 3 层坡度与泡沫图
        [HideInInspector] _BandTiling ("Band Tiling", Vector) = (0, 0, 0, 0)      // 四层 1 / lengthScale
        [HideInInspector] _BandTexelOffset ("Band Texel Offset", Vector) = (0, 0, 0, 0) // 四层半纹素偏移 0.5 / resolution
        [HideInInspector] _BandWeight ("Band Weight", Vector) = (0, 0, 0, 0)      // 四层叠加权重
        [HideInInspector] _GridCenter ("Grid Center", Vector) = (0, 0, 0, 0)      // 径向网格跟随相机的世界中心
    }

    SubShader
    {
        // 排在 URP 拷贝不透明深度纹理（_CameraDepthTexture）之后渲染，确保片元可读取水下/航标深度计算接触泡沫
        Tags { "RenderPipeline" = "UniversalPipeline" "Queue" = "Transparent-50" "RenderType" = "Transparent" }

        Pass
        {
            Tags { "LightMode" = "UniversalForward" }
            // 水面自身输出完全不透明颜色，开启深度写入以保证波浪前后遮挡正确
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            // 支持 URP 主方向光阴影（含级联阴影与屏幕空间阴影）及软阴影
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile_fragment _ _SHADOWS_SOFT
            #pragma shader_feature_local_fragment _RECEIVE_SHADOWS_OFF
            #pragma shader_feature_local_fragment _ _DEBUG_MODE_WORLDNORMAL _DEBUG_MODE_SLOPEVARIANCE _DEBUG_MODE_FOAMMASK _DEBUG_MODE_SCATTERSPLIT _DEBUG_MODE_SPECULAR _DEBUG_MODE_REFRACTIONDEPTH _DEBUG_MODE_BANDLOD
            #pragma shader_feature_local_fragment _OCEAN_FOAM_DETAIL
            #pragma shader_feature_local_fragment _OCEAN_REFRACTION
            #pragma shader_feature_local_fragment _OCEAN_PLANAR_REFLECTION
            #pragma shader_feature_local_fragment _OCEAN_CLOUD_SHADOW
            #define _SURFACE_TYPE_TRANSPARENT 1
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/ShaderLibrary/GlobalSamplers.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #include "FFTOceanAtmosphere.hlsl"
            #include "FFTOceanCoastalField.hlsl"
            #include "FFTOceanRain.hlsl"
            #include "FFTOceanBrdf.hlsl"

            // 顶点阶段使用的 4 张位移贴图（共用同一个线性/三线性循环采样器）
            TEXTURE2D(_OceanDisplacement0);
            SAMPLER(sampler_OceanDisplacement0);
            TEXTURE2D(_OceanDisplacement1);
            TEXTURE2D(_OceanDisplacement2);
            TEXTURE2D(_OceanDisplacement3);

            // 片元阶段使用的 4 张坡度+泡沫贴图（共用同一个三线性循环采样器，片元海洋采样仅 4 次）
            TEXTURE2D(_OceanSlope0);
            SAMPLER(sampler_OceanSlope0);
            TEXTURE2D(_OceanSlope1);
            TEXTURE2D(_OceanSlope2);
            TEXTURE2D(_OceanSlope3);
            TEXTURE2D(_OceanCausticsTex);
            float4 _OceanCausticsParams; // x = active, y = invPatchLength, z = focusDepth, w = resolution

            TEXTURE2D_ARRAY(_OceanCapillaryArray);
            SAMPLER(sampler_OceanCapillaryArray);
            float4 _OceanCapillaryArrayParams; // x = active, y = invPatchLength, z = invLoopPeriod, w = sliceCount
            float4 _OceanWindDirection; // xy = unit wind XZ, z = windSpeed (m/s), w = gust
            float _OceanWaveHeightScale;

            #if defined(_OCEAN_FOAM_DETAIL)
            TEXTURE2D(_FoamDetailTex);
            SAMPLER(sampler_FoamDetailTex);
            #endif

            #if defined(_OCEAN_PLANAR_REFLECTION)
            TEXTURE2D(_OceanPlanarReflectionTex);
            #endif

            TEXTURE2D(_OceanHiZDepthTex);
            TEXTURE2D(_OceanSSRColorTex);
            float4 _OceanSSRParams; // x = active, y = max Hi-Z texture mip, z = max color mip, w = half height
            float4 _OceanSSRHiZSize; // xy = half size, zw = reciprocal half size
            float4 _OceanSSRFullSize; // xy = full size, zw = reciprocal full size
            float _OceanLocalProbeWeight;

            float4 _OceanShoreDampZone;   // xy = center XZ, z = inner radius, w = outer radius
            float4 _OceanShoreDampParams; // x = min wave scale, y = foam scale, z = active

            TEXTURE2D(_OceanDynamicWaveTex);
            float4 _OceanDynamicWaveBounds; // xy = minXZ, zw = reciprocal size XZ
            float4 _OceanDynamicWaveParams; // x = active, y = heightScale, z = slopeScale, w = foamScale

            // 材质常量缓冲区（SRP Batcher 布局）
            CBUFFER_START(UnityPerMaterial)
                float4 _ScatterColor, _CrestColor, _FoamColor, _HorizonColor, _ZenithColor;
                float4 _BandTiling, _BandTexelOffset, _BandWeight, _GridCenter;
                float _CrestScatter, _ViewScatter, _LightScatter, _AmbientScatter;
                float _ReflectionStrength, _SunSpecular, _Roughness, _FoamRoughness;
                float _NormalStrength, _NormalVariation, _FoamOpacity, _ContactFoam, _ContactWidth;
                float _DetailDistance, _FoamDistance, _FogDistance;
                float _ReceiveShadows, _DebugMode;
                float _VarianceRoughnessStrength;
                float4 _FoamDetailTex_ST;
                float _UseFoamDetail, _FoamDetailTiling, _FoamDetailStrength, _FoamEdgeSoftness, _FoamFlowSpeed;
                float4 _RefractionAbsorption;
                float _UseRefraction, _RefractionStrength, _RefractionDepthScale;
                float4 _ShallowScatterColor;
                float _ShallowScatterDepth, _RefractionSunAbsorption;
                float _CausticsStrength, _CausticsScale, _CausticsSpeed;
                float _CausticsChromaticSplit, _CausticsDepthFade, _CausticsDistance;
                float _ScatterShadowFloor, _SkyProbeBlend;
                float _FoamShadowFloor, _FoamAmbientTint, _FoamSunDesaturation;
                float _UsePlanarReflection, _PlanarReflectionBlend, _PlanarReflectionDistortion;
                float _PlanarReflectionRoughnessFade, _PlanarReflectionEdgeFade;
                float _UseCloudShadow, _RainRippleStrength;
                float _RainRippleScale, _RainRippleSpeed, _RainRippleDistance;
                float _RainSplashStrength, _RainPlanarScale;
                float4 _SubsurfaceFoamColor, _FoamWindDirection;
                float _FoamCapThreshold, _SunAtmosphereGlow;
                float _SparkleStrength, _SparkleRoughness;
                float _CapillaryNormalStrength, _CapillaryTiling, _CapillarySpeed, _CapillaryDistance;
                float _CapillaryCatsPawStrength, _CapillaryCatsPawScale, _CapillaryTroughDamp, _CapillaryFoamDamp;
                float _RefractionCapillaryScale, _PlanarCapillaryScale;
                float _TroughAOStrength, _TroughAODepth, _DebugSubMode;
                float _SpecularAAVariance, _SpecularAAThreshold, _SpecularAnisotropy;
                float _SunDiskAngularRadius, _SpecularMultiScatter, _SpecularMaxPeak;
                float _CrestScatterPower, _CrestAbsorptionShift;
                float _WaveSelfShadowStrength, _WaveSelfShadowSoftness;
                float _FoamChurnStrength, _FoamLaceStrength, _FoamSlopeWarp;
                float _FoamReliefStrength, _FoamBacklightWarmth, _FoamWetSpecular;
                float _SSRStrength, _SSRMaxDistance, _SSRThickness, _SSRMaxSteps;
                float _SSRCapillaryScale, _SSRRainScale, _SSREdgeFade, _SSRConeStretch, _SSRBackfaceBounce;
                float _SSRMacroNormalScale, _SSRFresnelBoost;
                float _DynamicWaveHeightStrength, _DynamicWaveSlopeStrength, _DynamicWaveFoamStrength;
            CBUFFER_END

            #include "FFTOceanSSR.hlsl"

            // ==================== 语义化渲染常量（按来源与可调性分类） ====================

            // [1] 物理推导 / 论文拟合常量（理论内核，通常无需修改）
            static const float kWaterF0 = 0.02037;               // 空气-水界面垂直入射反射率 F0 = ((1-1.333)/(1+1.333))^2
            static const float kFresnelRoughnessFade = 2.69;     // Bruneton et al. (EG 2010) Eq.26：粗糙度对菲涅尔掠射指数的拟合衰减系数
            static const float kFresnelRoughnessScale = 22.7;    // Bruneton et al. (EG 2010) Eq.26：粗糙度对菲涅尔掠射幅度的拟合抑制系数

            // [2] 工程护栏与数值稳定常量（防 HDR 爆闪、远景网格抖动与掠射断层，仅在出现瑕疵时微调）
            // 位移衰减起止比例（相对海面网格外圈半径 _GridCenter.w，与相机远裁面 _ProjectionParams.z 解耦），保持多相机一致与远海平线笔直
            static const float2 kDisplacementFadeRange = float2(0.18, 0.62);
            static const float kFallbackGridRadius = 1200.0;
            static const float kSunGrazingFade = 0.08;           // 太阳接近掠射地平线（N·L -> 0）时的高光平滑淡出范围

            // [3] 美术经验 / 风格化手调常量（Look-dev 参数，可按项目波高、光照色温与场景风格自由调整）
            static const float2 kNormalModFreqA = float2(0.12, 0.087);       // 去平铺低频余弦波频率 A（与 B 非正交且频率比互不整除）
            static const float2 kNormalModFreqB = float2(-0.063, 0.14);      // 去平铺低频余弦波频率 B（用于在远处打散周期重复感）
            static const float kNormalVariationDistance = 35.0;              // 法线空间去平铺调制随距离渐入的特征距离（米）

            // 顶点着色器输入结构体（对应 FFTOceanSurface.CreateGrid 生成的径向网格数据）
            struct Attributes
            {
                float3 positionOS : POSITION; // 相对网格中心的局部水平坐标（Y = 0）
                float2 sampling : TEXCOORD0;  // x = 该顶点处相邻网格的最大间距（米），用于选位移 Mip
            };

            // 顶点着色器传递到片元着色器的插值数据
            struct Varyings
            {
                float4 positionCS : SV_POSITION; // 裁剪空间顶点坐标
                float3 positionWS : TEXCOORD0;   // 施加波浪位移后的世界空间坐标
                float2 restPosition : TEXCOORD1; // 未位移前的静止海面世界 XZ 坐标（用于采样法线与泡沫，确保相位稳定）
                float4 waveMetrics : TEXCOORD2;  // x = height, y = crest prominence, z = sun visibility, w = trough concavity
                float viewDepth : TEXCOORD3;     // 水面在相机视空间中的线性深度（顶点预计算以省片元矩阵乘法）
            };

            // 根据未位移的世界 XZ 坐标和波段索引（0~3），计算对应频谱贴图的采样 UV。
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
                // A ready FFT band supplies the clock, including an explicit simulation time of zero.
                return any(_BandTiling > 0.0) ? _OceanSimulationTime : _TimeParameters.x;
            }

            float ResolveOceanWaveHeightScale()
            {
                float fallbackScale = max(0.5, _TroughAODepth);
                return (any(_BandTiling > 0.0) && _OceanWaveHeightScale > 0.05)
                    ? max(0.35, _OceanWaveHeightScale)
                    : fallbackScale;
            }

            float DynamicWaveDomainFade(float2 uv)
            {
                float2 edge = min(uv, 1.0 - uv);
                return smoothstep(0.0, 0.08, min(edge.x, edge.y));
            }

            float SampleDynamicWaveHeight(float2 worldXZ)
            {
                float result = 0.0;
                UNITY_BRANCH
                if (_OceanDynamicWaveParams.x > 0.5 && _OceanDynamicWaveParams.y > 0.001
                    && _DynamicWaveHeightStrength > 0.001)
                {
                    float2 uv = (worldXZ - _OceanDynamicWaveBounds.xy) * _OceanDynamicWaveBounds.zw;
                    float fade = DynamicWaveDomainFade(uv);
                    if (fade > 0.0)
                        result = SAMPLE_TEXTURE2D_LOD(_OceanDynamicWaveTex, sampler_LinearClamp, uv, 0).r
                            * (_OceanDynamicWaveParams.y * _DynamicWaveHeightStrength * fade);
                }
                return result;
            }

            // 顶点着色器：将径向网格平移至相机下方，按局部顶点间距选取 Mip 采样四层位移并推动海面顶点。
            Varyings Vert(Attributes input)
            {
                Varyings output;
                // 静止海面世界位置（跟随相机水平中心移动）
                float3 rest = _GridCenter.xyz + input.positionOS;
                output.restPosition = rest.xz;

                // 计算当前局部网格步长跨越了多少个频谱纹素（2 * _BandTexelOffset == 1 / resolution），
                // 用 log2 自动选择位移 Mip 等级，滤除低于网格采样率的短波以消除远景闪烁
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

                // 远离相机靠近海面网格外圈时平滑衰减几何位移（绑定网格半径而非相机远裁面），使远海平线笔直自然
                float gridRadius = _GridCenter.w > 1.0 ? _GridCenter.w : kFallbackGridRadius;
                float2 fadeRange = kDisplacementFadeRange * gridRadius;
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
                float dynamicWaveY = SampleDynamicWaveHeight(basePositionWS.xz) * displacementFade;
                output.positionWS = basePositionWS + float3(0.0, dynamicWaveY, 0.0);
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.viewDepth = -TransformWorldToView(output.positionWS).z;

                float fftHeight012 = (d0.y * _BandWeight.x + d1.y * _BandWeight.y + d2.y * _BandWeight.z) *
                    displacementScale;
                float waveHeight = fftHeight012 + coastalOffset.y + dynamicWaveY;
                float mean0 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement0, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 0), mip.x + 2.5).y;
                float mean1 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement1, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 1), mip.y + 2.5).y;
                float mean2 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement2, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 2), mip.z + 2.5).y;
                float meanHeight = dot(float3(mean0, mean1, mean2), _BandWeight.xyz) * displacementScale;
                float crestProminence = max(0.0, fftHeight012 - meanHeight) + max(0.0, coastalOffset.y)
                    + max(0.0, dynamicWaveY);
                float troughConcavity = max(0.0, meanHeight - fftHeight012);

                // Compare the steepest sampled wave horizon with the sun's elevation.
                float waveSunShadow = 1.0;
                UNITY_BRANCH
                if (_WaveSelfShadowStrength > 0.001 && _MainLightPosition.y > 0.015 && _MainLightPosition.y < 0.92
                    && displacementScale > 0.05 && vertexDist < 380.0)
                {
                    float3 sunDir = normalize(_MainLightPosition.xyz);
                    float sunXZLen = max(length(sunDir.xz), 1e-4);
                    float2 sunXZ = sunDir.xz / sunXZLen;
                    float tanSun = sunDir.y / sunXZLen;

                    float2 nearXZ = rest.xz + sunXZ * 6.0;
                    float near0 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement0, sampler_OceanDisplacement0,
                        BandUV(nearXZ, 0), mip.x + 1.0).y;
                    float near1 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement1, sampler_OceanDisplacement0,
                        BandUV(nearXZ, 1), mip.y + 1.0).y;
                    float h1 = dot(float2(near0, near1), _BandWeight.xy) * displacementScale;

                    float2 farXZ = rest.xz + sunXZ * 20.0;
                    float far0 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement0, sampler_OceanDisplacement0,
                        BandUV(farXZ, 0), mip.x + 2.0).y;
                    float far1 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement1, sampler_OceanDisplacement0,
                        BandUV(farXZ, 1), mip.y + 2.0).y;
                    float h2 = dot(float2(far0, far1), _BandWeight.xy) * displacementScale;

                    float hSelf = (d0.y * _BandWeight.x + d1.y * _BandWeight.y) * displacementScale;
                    float occTan = max((h1 - hSelf) / 6.0, (h2 - hSelf) / 20.0);
                    float soft = max(0.04, _WaveSelfShadowSoftness);
                    float rawShadow = 1.0 - smoothstep(tanSun - soft, tanSun + soft, occTan);
                    float shadowDistFade = 1.0 - smoothstep(220.0, 380.0, vertexDist);
                    waveSunShadow = lerp(1.0, rawShadow, saturate(_WaveSelfShadowStrength) * shadowDistFade);
                }

                output.waveMetrics = float4(waveHeight, crestProminence, waveSunShadow, troughConcavity);
                return output;
            }

            // 考虑表面粗糙度软化的环境反射菲涅尔项（Bruneton Eq.26）。
            float WaterFresnel(float cosine, float exponent, float grazingScale)
            {
                return kWaterF0 + pow(1.0 - saturate(cosine), exponent) * grazingScale;
            }

            // 片元阶段从四层海洋贴图采出的局部表面状态。
            struct OceanSample
            {
                float2 slope; // 合成并经距离衰减后的世界空间 X/Z 表面坡度
                float slopeVariance; // 滤波与坡度衰减转移到微表面的未解析方差
                float foam;   // 合成并经距离衰减后的波浪白沫强度（0 ~ 1）
            };

            float HashCapillaryCell(float2 cell)
            {
                float3 hash = frac(cell.xyx * float3(0.1031, 0.1030, 0.0973));
                hash += dot(hash, hash.yzx + 33.33);
                return frac((hash.x + hash.y) * hash.z);
            }

            float4 CapillaryCellCorners(float2 cell)
            {
                return float4(HashCapillaryCell(cell), HashCapillaryCell(cell + float2(1.0, 0.0)),
                    HashCapillaryCell(cell + float2(0.0, 1.0)), HashCapillaryCell(cell + 1.0));
            }

            float CapillaryValueNoise(float2 uv)
            {
                float2 f = frac(uv);
                float2 blend = f * f * (3.0 - 2.0 * f);
                float4 corner = CapillaryCellCorners(floor(uv));
                return lerp(lerp(corner.x, corner.y, blend.x), lerp(corner.z, corner.w, blend.x), blend.y);
            }

            float2 CapillaryNoiseGradient(float2 uv)
            {
                float2 f = frac(uv);
                float2 blend = f * f * f * (f * (6.0 * f - 15.0) + 10.0);
                float2 derivative = 30.0 * f * f * (1.0 - f) * (1.0 - f);
                float4 corner = CapillaryCellCorners(floor(uv));
                return derivative * float2(lerp(corner.y - corner.x, corner.w - corner.z, blend.y),
                    lerp(corner.z - corner.x, corner.w - corner.y, blend.x));
            }

            struct CapillaryDetail
            {
                float2 slope;
                float variance;
                float catsPaw;
                float dampedFade;
            };

            float3 SampleCapillaryFrames(float2 uv, float2 uvDx, float2 uvDy, float cyclePhase)
            {
                float sliceCount = _OceanCapillaryArrayParams.w;
                float frame = cyclePhase * sliceCount;
                float first = floor(frame);
                float second = first + 1.0 < sliceCount ? first + 1.0 : 0.0;
                // Explicit gradients preserve anisotropic filtering inside the distance branches.
                float3 a = SAMPLE_TEXTURE2D_ARRAY_GRAD(_OceanCapillaryArray, sampler_OceanCapillaryArray,
                    uv, first, uvDx, uvDy).rgb;
                float3 b = SAMPLE_TEXTURE2D_ARRAY_GRAD(_OceanCapillaryArray, sampler_OceanCapillaryArray,
                    uv, second, uvDx, uvDy).rgb;
                return lerp(a, b, frac(frame));
            }

            float2 ResolveOceanWindDirectionXZ()
            {
                float2 wind = _OceanWindDirection.xy;
                if (dot(wind, wind) <= 1e-4)
                    wind = _FoamWindDirection.xy;
                float windLengthSquared = dot(wind, wind);
                return windLengthSquared > 1e-4 ? wind * rsqrt(max(windLengthSquared, 1e-4)) : float2(1.0, 0.0);
            }

            void EvaluateCapillaryDetail(float2 worldXZ, float distanceWS, float waveHeight,
                float finalFoam, float existingSlopeVariance, out CapillaryDetail detail)
            {
                detail.slope = 0.0;
                detail.variance = 0.0;
                detail.catsPaw = 0.0;
                detail.dampedFade = 0.0;
                float2 worldDx = ddx(worldXZ);
                float2 worldDy = ddy(worldXZ);
                float fadeDistance = max(1.0, min(_CapillaryDistance, _DetailDistance));
                float capFade = exp(-distanceWS / fadeDistance);
                UNITY_BRANCH
                if (capFade < 0.01 || _CapillaryNormalStrength <= 0.0001)
                    return;

                float2 wind = ResolveOceanWindDirectionXZ();
                float2x2 worldToWind = float2x2(wind.x, wind.y, -wind.y, wind.x);
                const float2x2 rotation = float2x2(0.798636, -0.601815, 0.601815, 0.798636);
                float2 windPosition = mul(worldToWind, worldXZ);
                float2 windDx = mul(worldToWind, worldDx);
                float2 windDy = mul(worldToWind, worldDy);
                float simTime = OceanSimulationTime();
                float windRate = _OceanWindDirection.z > 0.5
                    ? clamp(sqrt(_OceanWindDirection.z / 10.0), 0.7, 1.45) : 1.0;

                float2 catsPawUV = windPosition * float2(1.0, 2.8) / max(5.0, _CapillaryCatsPawScale);
                catsPawUV.x -= simTime * 0.085 * windRate;
                float gustPattern = 0.7 * CapillaryValueNoise(catsPawUV)
                    + 0.3 * CapillaryValueNoise(catsPawUV * 1.61 + float2(13.7, 7.1));
                float gustContrast =
                    saturate(_CapillaryCatsPawStrength * (1.0 + 0.5 * saturate(_OceanWindDirection.w)));
                detail.catsPaw = lerp(1.0, smoothstep(0.2, 0.8, gustPattern), gustContrast);
                float troughDamp = 1.0 - _CapillaryTroughDamp * smoothstep(0.0, max(0.5, _TroughAODepth * 0.5), -waveHeight);
                float foamDamp = 1.0 - _CapillaryFoamDamp * saturate(finalFoam);
                float leanDamp = rcp(1.0 + existingSlopeVariance * 2.5);
                detail.dampedFade = capFade * troughDamp * foamDamp * leanDamp;
                float totalScale = _CapillaryNormalStrength * detail.catsPaw * detail.dampedFade;
                float2 slope;
                float variance;

                UNITY_BRANCH
                if (_OceanCapillaryArrayParams.x > 0.5)
                {
                    float tilingMult = _CapillaryTiling / 3.2;
                    float scaleA = tilingMult * _OceanCapillaryArrayParams.y;
                    float cyclePhase = frac(
                        simTime * (_CapillarySpeed / 0.45) * windRate * _OceanCapillaryArrayParams.z);
                    float3 layerA = SampleCapillaryFrames(windPosition * scaleA + (0.5 / 128.0),
                        windDx * scaleA, windDy * scaleA, cyclePhase);
                    slope = layerA.rg;
                    variance = max(0.0, layerA.b - dot(layerA.rg, layerA.rg));

                    float layerBFade = 1.0 - smoothstep(0.15, 0.65, distanceWS / fadeDistance);
                    UNITY_BRANCH
                    if (layerBFade > 0.05)
                    {
                        float scaleB = scaleA * 2.37;
                        float3 layerB = SampleCapillaryFrames(mul(rotation, windPosition) * scaleB + (0.5 / 128.0),
                            mul(rotation, windDx) * scaleB, mul(rotation, windDy) * scaleB, frac(cyclePhase + 0.5));
                        // The remap makes the contribution zero at the sampling cutoff.
                        float weightB = 0.55 * ((layerBFade - 0.05) / 0.95);
                        slope += mul(layerB.rg, rotation) * weightB;
                        variance += weightB * weightB * max(0.0, layerB.b - dot(layerB.rg, layerB.rg));
                    }
                    const float kCapillaryArrayGain = 3.2;
                    slope *= kCapillaryArrayGain;
                    variance *= kCapillaryArrayGain * kCapillaryArrayGain;
                }
                else
                {
                    float drift = simTime * _CapillarySpeed * windRate;
                    float scaleA = _CapillaryTiling;
                    float scaleB = scaleA * 2.15;
                    float2 uvA = (windPosition - float2(drift, 0.0)) * scaleA;
                    float2 uvB = mul(rotation, windPosition - float2(drift * 0.6, 0.0)) * scaleB + float2(17.3, 29.1);
                    float footprint = max(length(worldDx), length(worldDy));
                    float filterA = 1.0 - smoothstep(0.25, 1.0, footprint * scaleA);
                    float filterB = 1.0 - smoothstep(0.25, 1.0, footprint * scaleB);
                    const float weightA = 0.45;
                    const float weightB = 0.25;
                    slope = CapillaryNoiseGradient(uvA) * (filterA * weightA)
                        + mul(CapillaryNoiseGradient(uvB), rotation) * (filterB * weightB);
                    // Approximate the mean squared gradient of unit quintic value noise.
                    variance = 0.37 * (weightA * weightA * (1.0 - filterA * filterA)
                        + weightB * weightB * (1.0 - filterB * filterB));
                }

                detail.slope = mul(slope, worldToWind) * totalScale;
                detail.variance = variance * totalScale * totalScale;
            }

            // 采样四层 _OceanSlope0..3，一次获得各层坡度（RG）、二阶矩（B）与波浪泡沫（A），
            // 并施加远景低频空间调制与距离衰减，减少远处重复平铺感。
            OceanSample SampleOceanSurface(float2 xz, float distanceWS)
            {
                float4 raw0 = SAMPLE_TEXTURE2D(_OceanSlope0, sampler_OceanSlope0, BandUV(xz, 0));
                float4 raw1 = SAMPLE_TEXTURE2D(_OceanSlope1, sampler_OceanSlope0, BandUV(xz, 1));
                float4 raw2 = SAMPLE_TEXTURE2D(_OceanSlope2, sampler_OceanSlope0, BandUV(xz, 2));
                float4 raw3 = SAMPLE_TEXTURE2D(_OceanSlope3, sampler_OceanSlope0, BandUV(xz, 3));

                float2 largeSlope = raw0.rg * _BandWeight.x + raw1.rg * _BandWeight.y;
                float2 fineSlope = raw2.rg * _BandWeight.z + raw3.rg * _BandWeight.w;
                // 两组非正交余弦波在远处轻度调制大波坡度占比，弱化大面积海面的周期平铺感
                float variation = 0.5 + 0.5 * cos(dot(xz, kNormalModFreqA)) * cos(dot(xz, kNormalModFreqB));
                float fadeIn = 1.0 - exp(-distanceWS / kNormalVariationDistance);
                float detailFade = exp(-distanceWS / max(1.0, _DetailDistance));
                float largeBlend = 1.0 - variation * _NormalVariation * fadeIn;

                OceanSample surface;
                surface.slope = (largeSlope * largeBlend + fineSlope) * (_NormalStrength * detailFade);

                // 二阶矩减去衰减后的平均坡度平方，保留 Mip 滤波和大波去平铺损失的能量。
                float largeScale2 = (detailFade * largeBlend) * (detailFade * largeBlend);
                float fineScale2 = detailFade * detailFade;
                float4 weight2 = _BandWeight * _BandWeight;
                float v0 = weight2.x * max(0.0, raw0.b - largeScale2 * dot(raw0.rg, raw0.rg));
                float v1 = weight2.y * max(0.0, raw1.b - largeScale2 * dot(raw1.rg, raw1.rg));
                float v2 = weight2.z * max(0.0, raw2.b - fineScale2 * dot(raw2.rg, raw2.rg));
                float v3 = weight2.w * max(0.0, raw3.b - fineScale2 * dot(raw3.rg, raw3.rg));
                surface.slopeVariance = (v0 + v1 + v2 + v3) * (_NormalStrength * _NormalStrength);

                float waveFoam = raw0.a * _BandWeight.x + raw1.a * _BandWeight.y
                    + raw2.a * _BandWeight.z + raw3.a * _BandWeight.w;
                // 保留未受 _FoamOpacity 预压扁的波峰破碎信号，避免低不透明度预设下在阈值判定前把白帽数学归零；
                // _FoamOpacity 改为仅控制白沫层的显现权重（见 EvaluateFoamLayers）。
                surface.foam = saturate(waveFoam) * exp(-distanceWS / max(1.0, _FoamDistance));
                return surface;
            }

            float4 SampleDynamicWaveField(float2 worldXZ, out float domainFade)
            {
                float4 result = 0.0;
                domainFade = 0.0;
                UNITY_BRANCH
                if (_OceanDynamicWaveParams.x > 0.5)
                {
                    float2 uv = (worldXZ - _OceanDynamicWaveBounds.xy) * _OceanDynamicWaveBounds.zw;
                    domainFade = DynamicWaveDomainFade(uv);
                    if (domainFade > 0.0)
                        result = SAMPLE_TEXTURE2D_LOD(_OceanDynamicWaveTex, sampler_LinearClamp, uv, 0);
                }
                return result;
            }

            // 接触带由未扰动的场景深度定位，结合迎浪朝向与世界空间低频噪声打断连续性，避免礁石四周出现均匀贴纸白边。
            float EvaluateRawContactFoam(float sceneDepth, float depthGap, float contactDepth,
                float rawWaveFoam, float2 macroSlope, float2 worldXZ, float2 coastalInwardNormalXZ)
            {
                float validSceneContact = smoothstep(0.0, 0.035, depthGap)
                    * (1.0 - step(0.999 * _ProjectionParams.z, sceneDepth));
                float2 windDir = ResolveOceanWindDirectionXZ();
                float simTime = OceanSimulationTime();
                float hasShoreNormal = step(0.25, dot(coastalInwardNormalXZ, coastalInwardNormalXZ));
                float windward = lerp(0.55, saturate(dot(windDir, coastalInwardNormalXZ) * 0.60 + 0.45), hasShoreNormal);
                float macroBreakup = CoastalValueNoise(worldXZ * 0.22 - windDir * (simTime * 0.12));
                float fineBreakup = CoastalValueNoise(worldXZ * 0.65 + float2(11.3, 5.7) + macroSlope * 0.8);
                float breakup = smoothstep(0.18, 0.84, macroBreakup * 0.62 + fineBreakup * 0.38);

                float localWidth = max(0.05, _ContactWidth) * lerp(0.28, 1.10, breakup * (0.42 + 0.58 * windward));
                float depthFalloff = pow(1.0 - saturate(contactDepth / localWidth), 1.95);
                float crestWeight = saturate(rawWaveFoam * 1.35 + length(macroSlope) * 1.15);
                float contactEnergy = saturate(0.18 + 0.50 * windward * breakup + 0.45 * crestWeight);
                return validSceneContact * depthFalloff * _ContactFoam * contactEnergy;
            }

            struct OceanFoamLayers
            {
                float churnMask;
                float wakeWhisp;
                float laceMask;
                float capMask;
                float heightField;
                float finalFoam;
            };

            #if defined(_OCEAN_FOAM_DETAIL)
            float4 SampleFoamDetailPattern(float2 restXZ, float2 restDx, float2 restDy, float2 macroSlope,
                float2 macroSlopeDx, float2 macroSlopeDy)
            {
                float2 windDir = ResolveOceanWindDirectionXZ();
                float2 drift = windDir * (OceanSimulationTime() * _FoamFlowSpeed);
                float stretch = max(1.0, _FoamWindDirection.z);
                float stretchWeight = (1.0 - rcp(stretch)) * saturate(_FoamWindDirection.w);
                float2 warpedUV = restXZ * _FoamDetailTiling + macroSlope * _FoamSlopeWarp;
                float2 warpedDx = restDx * _FoamDetailTiling + macroSlopeDx * _FoamSlopeWarp;
                float2 warpedDy = restDy * _FoamDetailTiling + macroSlopeDy * _FoamSlopeWarp;
                float2 streakUV = warpedUV - windDir * (dot(warpedUV, windDir) * stretchWeight);
                float2 streakDx = warpedDx - windDir * (dot(warpedDx, windDir) * stretchWeight);
                float2 streakDy = warpedDy - windDir * (dot(warpedDy, windDir) * stretchWeight);
                float2 uvA = streakUV - drift;
                float2x2 rotation = float2x2(0.798636, -0.601815, 0.601815, 0.798636);
                float2 isoUV = restXZ * _FoamDetailTiling + macroSlope * (_FoamSlopeWarp * 0.65);
                float2 isoDx = restDx * _FoamDetailTiling + macroSlopeDx * (_FoamSlopeWarp * 0.65);
                float2 isoDy = restDy * _FoamDetailTiling + macroSlopeDy * (_FoamSlopeWarp * 0.65);
                float2 uvB = mul(rotation, isoUV * 2.37 - drift * 0.55) + float2(13.7, 29.3);
                float2 uvBDx = mul(rotation, isoDx * 2.37);
                float2 uvBDy = mul(rotation, isoDy * 2.37);
                float4 sampleA = SAMPLE_TEXTURE2D_GRAD(_FoamDetailTex, sampler_FoamDetailTex, uvA, streakDx, streakDy).rgba;
                float4 sampleB = SAMPLE_TEXTURE2D_GRAD(_FoamDetailTex, sampler_FoamDetailTex, uvB, uvBDx, uvBDy).rgba;
                float thickCore = saturate(max(sampleA.r, sampleB.r * 0.85) * 0.72 + sampleA.r * sampleB.r * 0.55);
                float laceWeb = saturate(max(sampleA.g * 0.92, sampleB.g * 0.88));
                float microBubble = saturate(sampleA.b * 0.55 + sampleB.b * 0.65);
                float heightTex = saturate(max(sampleA.a, sampleB.a * 0.82));
                return float4(thickCore, laceWeb, microBubble, heightTex);
            }
            #endif

            OceanFoamLayers EvaluateFoamLayers(float rawWaveFoam, float rawContactFoam, float wakeBubbleMask, float2 restXZ,
                float2 restDx, float2 restDy, float2 macroSlope, float2 macroSlopeDx, float2 macroSlopeDy, float distanceWS)
            {
                OceanFoamLayers layers = (OceanFoamLayers)0;
                float waveOpacityGain = saturate(_FoamOpacity * 1.45);
                float waveDisplayScale = saturate(_FoamOpacity);
                float displayWaveFoam = saturate(rawWaveFoam * max(waveDisplayScale, 0.35 * smoothstep(0.0, 0.15, _FoamOpacity)));
                float rawTotalFoam = saturate(max(displayWaveFoam, rawContactFoam)
                    + min(displayWaveFoam, rawContactFoam) * 0.35);
                float capThreshold = clamp(_FoamCapThreshold, 0.1, 0.92);
            #if defined(_OCEAN_FOAM_DETAIL)
                bool hasFoam = rawTotalFoam > 0.015 || wakeBubbleMask > 0.0 || rawWaveFoam > capThreshold - 0.12;
            #else
                bool hasFoam = rawTotalFoam > 0.0 || wakeBubbleMask > 0.0;
            #endif
                UNITY_BRANCH
                if (hasFoam)
                {
                    // 白帽阈值基于未压扁的 rawWaveFoam 触发，再用 _FoamOpacity 温和调节显现度，彻底消除低不透明度下白帽归零。
                    float waveCap = smoothstep(capThreshold - 0.12, min(0.98, capThreshold + 0.32), rawWaveFoam)
                        * lerp(waveOpacityGain, 1.0, saturate(rawContactFoam * 1.5 + wakeBubbleMask));
                    float innerContactCollar = smoothstep(0.24, 0.74, rawContactFoam);

                    float wakeCloud = wakeBubbleMask;
                    float churnEnvelope = smoothstep(0.08, 0.78, rawTotalFoam);
                #if defined(_OCEAN_FOAM_DETAIL)
                    float4 detail = SampleFoamDetailPattern(restXZ, restDx, restDy, macroSlope, macroSlopeDx, macroSlopeDy);
                    float thickCore = detail.r;
                    float laceWeb = detail.g;
                    float microBubble = detail.b;
                    float heightTex = detail.a;
                    float detailErosionFade = _FoamDetailStrength * exp(-distanceWS / 200.0);

                    wakeCloud *= lerp(0.34, 1.0, smoothstep(0.15, 0.85, microBubble * 0.60 + laceWeb * 0.40));
                    float churnCloud = smoothstep(0.18, 0.85, microBubble * 0.70 + thickCore * 0.30);
                    layers.churnMask = saturate(churnEnvelope * lerp(1.0, churnCloud, detailErosionFade * 0.85)
                        * _FoamChurnStrength);

                    float laceDensity = saturate(rawTotalFoam * 1.15);
                    float lacePattern = lerp(microBubble * 0.85, laceWeb, smoothstep(0.10, 0.50, laceDensity));
                    float laceThreshold = lerp(0.88, 0.14, pow(laceDensity, 0.85));
                    float laceSoft = max(0.02, _FoamEdgeSoftness * 0.55);
                    float laceErosion = smoothstep(laceThreshold - laceSoft, laceThreshold + laceSoft, lacePattern)
                        * smoothstep(0.02, 0.14, laceDensity);
                    layers.laceMask = saturate(lerp(smoothstep(0.12, 0.70, laceDensity) * 0.75, laceErosion, detailErosionFade)
                        * _FoamLaceStrength);

                    float rawCap = saturate(max(waveCap, innerContactCollar));
                    float coreThreshold = lerp(0.84, 0.16, rawCap);
                    float capErosion = smoothstep(coreThreshold - laceSoft, coreThreshold + laceSoft, thickCore)
                        * smoothstep(0.04, 0.25, rawCap);
                    float tightWaterline = smoothstep(0.52, 0.88, rawContactFoam)
                        * smoothstep(0.24, 0.70, thickCore * 0.55 + laceWeb * 0.45);
                    layers.capMask = saturate(max(lerp(rawCap * 0.88, capErosion, detailErosionFade), tightWaterline));

                    float foamHeightPresence = saturate(0.45 * smoothstep(0.05, 0.65, layers.laceMask)
                        + 0.85 * smoothstep(0.05, 0.55, layers.capMask));
                    layers.heightField = saturate(heightTex * foamHeightPresence + 0.35 * layers.capMask);
                #else
                    layers.churnMask = saturate(churnEnvelope * _FoamChurnStrength);
                    layers.laceMask = saturate(rawTotalFoam * _FoamLaceStrength);
                    layers.capMask = max(waveCap * 0.88, innerContactCollar);
                    layers.heightField = layers.capMask;
                #endif
                    layers.churnMask = max(layers.churnMask, saturate(wakeCloud * _FoamChurnStrength));
                    layers.wakeWhisp = 0.13 * wakeCloud;
                    layers.finalFoam = saturate(max(max(layers.capMask, layers.laceMask * 0.78), layers.churnMask * 0.45));
                }
                return layers;
            }

            float EvaluateTroughAO(float waveHeight, float troughConcavity, float3 macroNormal, float foam)
            {
                float ao = 1.0;
                UNITY_BRANCH
                if (_TroughAOStrength > 0.0)
                {
                    float aoScale = (_BandTiling.x > 0.0 && _OceanWaveHeightScale > 0.05)
                        ? max(0.35, min(_TroughAODepth, ResolveOceanWaveHeightScale() * 1.15))
                        : max(0.5, _TroughAODepth);
                    float troughDepth = max(0.0, -waveHeight) * 0.65 + max(0.0, troughConcavity) * 0.90;
                    float troughNorm = saturate(troughDepth / aoScale);
                    float steepness = lerp(0.65, 1.20, saturate((1.0 - macroNormal.y) * 2.2));
                    float troughFactor = troughNorm * steepness * (1.0 - foam * 0.5);
                    ao = clamp(1.0 - _TroughAOStrength * troughFactor, 0.38, 1.0);
                }
                return ao;
            }

            // Split direct body light, thin-crest transmission and ambient body light.
            void EvaluateScatter(Varyings input, float3 macroNormal, float3 view, Light sun, float foam,
                half3 macroAmbientSH, float heightScale, float sunUp, float directSunVis, OceanAtmosphere atmosphere,
                out float3 deepBodyDirect, out float3 crestSSS, out float3 ambientBody, out float waveThinness)
            {
                float rawThinness = saturate((max(0.0, input.waveMetrics.x) * 0.45
                    + max(0.0, input.waveMetrics.y) * 0.95) / max(0.35, heightScale));
                float macroSteepness = saturate((1.0 - macroNormal.y) * 2.4);
                waveThinness = pow(rawThinness, 0.85) * lerp(0.55, 1.35, macroSteepness);
                float macroSunDot = dot(macroNormal, sun.direction);
                float nlMacro = saturate(macroSunDot);
                float macroNV = max(saturate(dot(macroNormal, view)), 0.001);
                float entryCos = saturate(abs(macroSunDot) * 0.65 + 0.35 * saturate(sun.direction.y) + 0.25);
                float omL = 1.0 - entryCos;
                float omL2 = omL * omL;
                float incidentTransmission = 1.0 - (kWaterF0 + (1.0 - kWaterF0) * (omL2 * omL2 * omL));

                float3 scatterDir = normalize(sun.direction + macroNormal * 0.35);
                float backLight = saturate(dot(-view, scatterDir));
                float crestFacing = saturate(0.70 - 0.55 * macroSunDot);
                float backCrest = pow(backLight, max(1.5, _CrestScatterPower)) * crestFacing;
                float wrapSun = saturate((macroSunDot + 0.40) / 1.40);
                float sideCrest = wrapSun * (1.0 - macroNV * 0.55) * 0.24;
                float thinColorWeight = exp(-_CrestAbsorptionShift * saturate(1.0 - waveThinness));
                float3 crestTint = lerp(_ScatterColor.rgb, _CrestColor.rgb, thinColorWeight);
                float crestFoamDamp = 1.0 - saturate(foam) * 0.85;
                crestSSS = crestTint * (waveThinness * (backCrest * 1.85 + sideCrest) * _CrestScatter
                    * incidentTransmission * sunUp * lerp(0.28, 1.0, directSunVis) * crestFoamDamp) * sun.color;

                float viewBody = lerp(0.28, 1.0, macroNV * sqrt(macroNV));
                float wrapLight = saturate((macroSunDot + 0.35) / 1.35);
                float bodyFactor = _ViewScatter * viewBody + _LightScatter * lerp(nlMacro, wrapLight, 0.55);
                deepBodyDirect = _ScatterColor.rgb * bodyFactor * sun.color * sunUp
                    * lerp(_ScatterShadowFloor, 1.0, directSunVis);
                ambientBody = (_ScatterColor.rgb + _CrestColor.rgb * (waveThinness * 0.14 * _CrestScatter))
                    * macroAmbientSH * (_AmbientScatter * atmosphere.ambientScale);
            }

            half4 SamplePlanarReflection(float3 normal, float3 view, float2 screenUV, float envRoughness)
            {
                half4 result = half4(0, 0, 0, 0);
            #if defined(_OCEAN_PLANAR_REFLECTION)
                half active = saturate((half)_OceanPlanarReflectionParams.x);
                UNITY_BRANCH
                if (active > 0.001h)
                {
                    // The flat-water ray is the reference for the reflected camera's screen projection.
                    float3 reflected = reflect(-view, normal);
                    float3 flatReflected = reflect(-view, float3(0.0, 1.0, 0.0));
                    float3 deltaReflected = reflected - flatReflected;
                    float3 mirroredDelta = float3(deltaReflected.x, -deltaReflected.y, deltaReflected.z);
                    float2 planarOffset = float2(
                        dot(mirroredDelta, UNITY_MATRIX_V[0].xyz),
                        dot(mirroredDelta, UNITY_MATRIX_V[1].xyz));
                    float2 uvDelta = clamp(planarOffset * _PlanarReflectionDistortion, -0.15, 0.15);
                    float2 rawPlanarUV = screenUV + uvDelta;
                    float edgeMargin = max(0.01, _PlanarReflectionEdgeFade);
                    float2 edgeDist = min(rawPlanarUV, 1.0 - rawPlanarUV);
                    float edgeFade = smoothstep(0.0, edgeMargin, min(edgeDist.x, edgeDist.y));
                    float roughFade = 1.0 - smoothstep(0.08, max(0.15, _PlanarReflectionRoughnessFade), envRoughness);
                    float2 planarUV = clamp(rawPlanarUV, 0.001, 0.999);
                    half3 planarColor = SAMPLE_TEXTURE2D(_OceanPlanarReflectionTex, sampler_LinearClamp, planarUV).rgb;
                    half blend = active * saturate((half)_PlanarReflectionBlend) * (half)(edgeFade * roughFade);
                    result = half4(planarColor, blend);
                }
            #endif
                return result;
            }

            float EvaluateOceanBackfaceBounce(float3 rawReflected)
            {
                return smoothstep(0.02, -0.22, rawReflected.y) * saturate(_SSRBackfaceBounce);
            }

            half3 EvaluateOceanDeepBounce(half3 macroAmbientSH, OceanAtmosphere atmosphere,
                Light sun, float sunUp, float directSunVis)
            {
                return (half3)(_ScatterColor.rgb
                    * (macroAmbientSH * (_AmbientScatter * atmosphere.ambientScale)
                        + sun.color * (_ViewScatter * 0.18 + _LightScatter * 0.12) * sunUp
                        * lerp(_ScatterShadowFloor, 1.0, directSunVis)));
            }

            half3 EvaluateOceanReflection(float3 normal, float3 planarNormal, float3 ssrNormal,
                float3 view, float3 positionWS, float distanceWS,
                float2 screenUV, float troughSkyAO, half3 deepBounceColor,
                out float ssrConfidence,
                float envRoughness, float envRoughnessRoot, OceanAtmosphere atmosphere, Light sun)
            {
                float3 rawReflected = reflect(-view, normal);
                float backfaceBounce = EvaluateOceanBackfaceBounce(rawReflected);
                float3 reflected = rawReflected;
                reflected.y = max(0.001, rawReflected.y);
                reflected = normalize(reflected);
                half3 sky;
                UNITY_BRANCH
                if (_OceanSkyEnvParams.y > 0.5 && GetOceanVolumetricCloudWeight() > 0.0001h)
                {
                    sky = SampleOceanSkyEnvMap(reflected, envRoughnessRoot);
                }
                else
                {
                    half cloudTrans;
                    half cloudDetail = saturate(1.0h - (half)envRoughnessRoot * 0.65h);
                    sky = SampleLegacyAtmosphereSkyWithSun(reflected, atmosphere,
                        sun.direction, sun.color, (half)_SunAtmosphereGlow);
                    half physWeight = GetOceanPhysicalAtmosphereWeight();
                    UNITY_BRANCH
                    if (physWeight > 0.0001h)
                    {
                        half3 physicalSky = SampleOceanSkyEnvMap(reflected, envRoughnessRoot);
                        if (_OceanCloudParams0.x > 0.0001)
                            physicalSky = EvaluateSkyClouds(positionWS, reflected, physicalSky, atmosphere,
                                sun.direction, sun.color, cloudDetail, ResolveOceanClouds(), cloudTrans);
                        if (_OceanCloudParams0.x > 0.0001 && physWeight < 1.0h)
                            sky = EvaluateSkyClouds(positionWS, reflected, sky, atmosphere,
                                sun.direction, sun.color, cloudDetail, ResolveOceanClouds(), cloudTrans);
                        sky = lerp(sky, physicalSky, physWeight);
                    }
                    else if (_OceanCloudParams0.x > 0.0001)
                    {
                        sky = EvaluateSkyClouds(positionWS, reflected, sky, atmosphere,
                            sun.direction, sun.color, cloudDetail, ResolveOceanClouds(), cloudTrans);
                    }
                }
                half probeEnvMask = (_OceanSkyEnvParams.x > 0.5) ? saturate((half)_OceanLocalProbeWeight) : 1.0h;
                half probeGate = smoothstep(0.0h, 0.20h, atmosphere.ambientScale);
                probeGate *= probeEnvMask;
                half3 reflection = sky;
                UNITY_BRANCH
                if (probeEnvMask > 0.0h)
                {
                    half3 probe = GlossyEnvironmentReflection(reflected, positionWS, envRoughnessRoot, 1.0h, screenUV) *
                        probeGate;
                    reflection = lerp(sky, probe, saturate((half)_SkyProbeBlend) * probeEnvMask);
                }
                float grazingWeight = (1.0 - saturate(reflected.y)) * (1.0 - saturate(reflected.y));
                float skyOcclusion = lerp(1.0, troughSkyAO, grazingWeight);
                skyOcclusion *= 1.0 - backfaceBounce * 0.75;
                reflection = lerp(deepBounceColor, reflection, (half)skyOcclusion);
                OceanSSRResult ssr = EvaluateOceanSSR(positionWS, view, ssrNormal, envRoughness, distanceWS);
                ssrConfidence = ssr.confidence;
                half ssrProtection = lerp(1.0h, (half)troughSkyAO, (half)(grazingWeight * 0.25));
                reflection = lerp(reflection, ssr.color * ssrProtection, (half)ssr.confidence);
            #if defined(_OCEAN_PLANAR_REFLECTION)
                half4 planar = SamplePlanarReflection(planarNormal, view, screenUV, envRoughness);
                half planarProtection = lerp(1.0h, (half)troughSkyAO, (half)(grazingWeight * 0.25));
                reflection = lerp(reflection, planar.rgb * planarProtection, planar.a);
            #endif
                return reflection * _ReflectionStrength;
            }

            half SampleCloudTransmittance(float3 positionWS, float3 sunDirection)
            {
            #if defined(_OCEAN_CLOUD_SHADOW)
                return SampleOceanCloudShadowTransmittance(positionWS, sunDirection);
            #else
                return 1.0h;
            #endif
            }

            float EvaluateRoughnessSquared(float foam, float slopeVariance)
            {
                // 标量 LEAN 粗糙度供环境反射直接使用，并作为太阳高光宽瓣的基底。
                float baseRoughness = clamp(_Roughness + foam * _FoamRoughness, 0.04, 1.0);
                return clamp(baseRoughness * baseRoughness
                    + slopeVariance * _VarianceRoughnessStrength, 0.0016, 1.0);
            }


            #if defined(_OCEAN_REFRACTION)
            bool TrySampleUnderwaterPoint(float2 probeUV, float waterViewDepth, float waterPosY, float farCutoff,
                out float deviceDepth, out float eyeGap, out float3 floorPosWS, out bool hitDryObject)
            {
                deviceDepth = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_CameraDepthTexture,
                    UnityStereoTransformScreenSpaceTex(probeUV), 0).r;
                float clipDepth = deviceDepth;
            #if !UNITY_REVERSED_Z
                clipDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, clipDepth);
            #endif
                floorPosWS = ComputeWorldSpacePosition(probeUV, clipDepth, UNITY_MATRIX_I_VP);
                float eyeDepth = LinearEyeDepth(deviceDepth, _ZBufferParams);
                eyeGap = eyeDepth - waterViewDepth;
                bool inFrontOrFar = (eyeGap <= 0.002) || (eyeDepth >= farCutoff);
                hitDryObject = !inFrontOrFar && (floorPosWS.y > waterPosY + 0.06);
                return !inFrontOrFar && !hitDryObject;
            }

            float SampleRefractionSky(float2 uv, float farCutoff)
            {
                float deviceDepth = SAMPLE_TEXTURE2D_X_LOD(_CameraDepthTexture, sampler_CameraDepthTexture,
                    UnityStereoTransformScreenSpaceTex(saturate(uv)), 0).r;
                return LinearEyeDepth(deviceDepth, _ZBufferParams) >= farCutoff ? 1.0 : 0.0;
            }

            half3 EvaluateSunTransmittance(float verticalDepth, float sunDirY, float3 extinction)
            {
                float sinSunSq = saturate(1.0 - saturate(sunDirY) * saturate(sunDirY));
                float cosSunRefracted = sqrt(max(0.437, 1.0 - sinSunSq * (1.0 / (1.333 * 1.333))));
                float sunPathDepth = verticalDepth / cosSunRefracted;
                return lerp(half3(1.0h, 1.0h, 1.0h), (half3)exp(-sunPathDepth * extinction),
                    (half)saturate(_RefractionSunAbsorption));
            }

            float EvaluateCausticsFloorShadow(float3 floorPosWS, Light sun, half cloudVisibility)
            {
                return MainLightRealtimeShadow(TransformWorldToShadowCoord(floorPosWS))
                    * sun.distanceAttenuation * cloudVisibility;
            }

            float2 ProjectCausticsUV(float3 floorPosWS, float3 refractedSun, float verticalDepth, float2 macroSlope)
            {
                float2 projXZ = floorPosWS.xz - refractedSun.xz * (verticalDepth / max(0.25, -refractedSun.y))
                    + macroSlope * (0.22 * saturate(verticalDepth * 0.5));
                return projXZ * (_CausticsScale * _OceanCausticsParams.y * 1.15);
            }

            half3 EvaluateUnderwaterCaustics(float3 floorPosWS, float2 floorDx, float2 floorDy, float uvFilter,
                float3 floorNormalApprox, float safeDepth, float validMask, float3 waterPosWS, float2 macroSlope,
                float distanceWS, float foam, Light sun, half cloudVisibility, out float causticsMask)
            {
                half3 causticsRGB = half3(0.0, 0.0, 0.0);
                float weight = 0.0;
                UNITY_BRANCH
                if (validMask > 0.5 && safeDepth > 0.002 && _CausticsStrength > 0.0001
                    && _OceanCausticsParams.x > 0.5)
                {
                    float verticalDepth = max(0.0, waterPosWS.y - floorPosWS.y);
                    float3 sunDir = normalize(sun.direction);
                    float3 refractedSun = refract(-sunDir, float3(0.0, 1.0, 0.0), 1.0 / 1.333);
                    float floorShadow = EvaluateCausticsFloorShadow(floorPosWS, sun, cloudVisibility);
                    float floorSunFacing = saturate(dot(floorNormalApprox, -refractedSun));
                    float facingWeight = smoothstep(0.04, 0.35, floorSunFacing);
                    float shallowEntry = smoothstep(0.02, 0.22, verticalDepth);
                    float belowSurfaceMask = smoothstep(0.04, -0.08, floorPosWS.y - waterPosWS.y)
                        * smoothstep(0.0, 0.03, verticalDepth);
                    float depthAtten = exp(-verticalDepth / max(0.35, _CausticsDepthFade));
                    float distFade = exp(-distanceWS / max(5.0, _CausticsDistance));
                    float foamBlock = 1.0 - saturate(foam * 1.35);
                    float sunUp = smoothstep(0.02, 0.18, sunDir.y);
                    // 焦散依赖准直直射日光：厚云阴天下太阳漫散射，焦散必须平滑熄灭（V-08）。
                    float directSunCoherence = smoothstep(0.35, 0.85, cloudVisibility);
                    weight = floorShadow * sunUp * directSunCoherence * shallowEntry * belowSurfaceMask
                        * depthAtten * distFade * foamBlock * facingWeight;

                    UNITY_BRANCH
                    if (weight > 0.0)
                    {
                        float2 drift = ResolveOceanWindDirectionXZ() * (OceanSimulationTime() * _CausticsSpeed * 0.08);
                        float2 uv = ProjectCausticsUV(floorPosWS, refractedSun, verticalDepth, macroSlope);
                        // 统一焦散主层漂移方向为 +wind，与海浪传播及泡沫平流一致（C-63）。
                        float2 primaryUV = uv - drift;
                        float2 splitDir = normalize(refractedSun.xz + float2(1e-4, 0.0));
                        float2 split = splitDir * (_CausticsChromaticSplit * saturate(verticalDepth / 0.85)
                            * rcp(1.0 + uvFilter * 4.0));
                        float blurScale = exp2(saturate((verticalDepth - 0.35) / max(0.5, _CausticsDepthFade)) * 2.4);
                        float gradScale = _CausticsScale * _OceanCausticsParams.y * 1.15 * blurScale;
                        float2 gradDx = floorDx * gradScale;
                        float2 gradDy = floorDy * gradScale;

                        float r = SAMPLE_TEXTURE2D_GRAD(_OceanCausticsTex, sampler_OceanSlope0, primaryUV - split, gradDx, gradDy).r;
                        float g = SAMPLE_TEXTURE2D_GRAD(_OceanCausticsTex, sampler_OceanSlope0, primaryUV, gradDx, gradDy).r;
                        float b = SAMPLE_TEXTURE2D_GRAD(_OceanCausticsTex, sampler_OceanSlope0, primaryUV + split, gradDx, gradDy).r;

                        // Rotate both the secondary UV and its footprint by 37 degrees.
                        const float2x2 secondaryTransform = 0.43 * float2x2(0.798636, -0.601815, 0.601815, 0.798636);
                        float2 secondaryUV = mul(secondaryTransform, uv) - drift * 0.63 + float2(19.2, 7.4);
                        float sec = SAMPLE_TEXTURE2D_GRAD(_OceanCausticsTex, sampler_OceanSlope0, secondaryUV,
                            mul(secondaryTransform, gradDx), mul(secondaryTransform, gradDy)).r;
                        causticsRGB = (half3)(float3(r, g, b) * lerp(0.65, 1.35, saturate(sec * 0.85)));
                    }
                }
                causticsMask = weight;
                return causticsRGB;
            }
            #endif

            // 综合计算单像素的受光水体颜色与白沫合成：
            // 组合 (1 - F) * 水下颜色 + F * 环境反射 + 双瓣 GGX 太阳高光，最后叠受光泡沫。
            float3 EvaluateLitWater(Varyings input, float2 screenUV, float3 normal, float3 normalDx, float3 normalDy,
                float3 planarNormal, float3 macroNormal, float3 ssrNormal, OceanFoamLayers foamLayers, float3 foamNormal,
                float3 view, float foam, float rainSplashCrown, float distanceWS,
            #if defined(_OCEAN_REFRACTION)
                float3 refractedColor, half3 transmittance, half3 causticsRGB,
                half3 sunTransmittance, float verticalDepth, float shallowMask, float shallowScatterMask,
                float hullOcclusion, float causticsWeight,
            #endif
                float slopeVariance, Light sun, half cloudVisibility, float directVisibility, OceanAtmosphere atmosphere)
            {
                float nv = max(saturate(dot(normal, view)), 0.001);
                float nl = saturate(dot(normal, sun.direction));
                float envRoughnessSq = EvaluateRoughnessSquared(foam, slopeVariance);
                float envRoughness = sqrt(envRoughnessSq);
                float envRoughnessRoot = sqrt(envRoughness);
                float fresnelExponent = 5.0 * exp(-kFresnelRoughnessFade * envRoughness);
                float grazingScale = (1.0 - kWaterF0) /
                    (1.0 + kFresnelRoughnessScale * envRoughness * envRoughnessRoot);
                float fresnel = WaterFresnel(nv, fresnelExponent, grazingScale);

                float waveSunShadow = saturate(input.waveMetrics.z);
                float directSunVis = directVisibility * waveSunShadow;
                float sunUp = smoothstep(-0.02, 0.14, sun.direction.y);
                float heightScale = ResolveOceanWaveHeightScale();
                half3 macroAmbientSH = SampleSH(half3(macroNormal));
                float3 deepBodyDirect, crestSSS, ambientBody;
                float waveThinness;
                EvaluateScatter(input, macroNormal, view, sun, foam, macroAmbientSH, heightScale, sunUp, directSunVis,
                    atmosphere, deepBodyDirect, crestSSS, ambientBody, waveThinness);
                float troughSkyAO = EvaluateTroughAO(input.waveMetrics.x, input.waveMetrics.w, macroNormal, foam);
                float3 deepBody = deepBodyDirect + ambientBody * troughSkyAO;

                // 仅直接太阳高光叠加最终世界法线的投影空间 AA。
                OceanProjectedAAKernel aaKernel = EvaluateOceanProjectedAA(normal, normalDx, normalDy,
                    ResolveOceanWindDirectionXZ(), _SpecularAAVariance, _SpecularAAThreshold);
                float sparkleBase = clamp(_SparkleRoughness + foam * _FoamRoughness * 0.5, 0.015, 0.5);
                float sparkleLeanSq = clamp(sparkleBase * sparkleBase
                    + slopeVariance * _VarianceRoughnessStrength * 0.65, 0.000225, 1.0);
                OceanSpecularResult specResult = EvaluateOceanDirectSpecular(normal, view, sun.direction,
                    nv, nl, envRoughnessSq, sparkleLeanSq, aaKernel, _SpecularAnisotropy, _SunDiskAngularRadius,
                    _SparkleStrength, distanceWS, _SpecularMultiScatter, _SunSpecular, kWaterF0,
                    kSunGrazingFade, _SpecularMaxPeak);

                float3 directSpecular = sun.color * specResult.total * directVisibility;
                directSpecular *= lerp(0.25, 1.0, waveSunShadow);
            #if defined(_DEBUG_MODE_SCATTERSPLIT)
                float3 scatterDebug = deepBody + crestSSS;
                UNITY_BRANCH
                if (_DebugSubMode >= 1.5 && _DebugSubMode < 2.5)
                    scatterDebug = float3(saturate(waveThinness), saturate(Luminance(crestSSS) * 2.5),
                        saturate(input.waveMetrics.y / max(0.35, heightScale)));
                else if (_DebugSubMode >= 2.5 && _DebugSubMode < 3.5)
                    scatterDebug = waveSunShadow.xxx;
                return scatterDebug;
            #elif defined(_DEBUG_MODE_SPECULAR)
                UNITY_BRANCH
                if (_DebugSubMode >= 0.5 && _DebugSubMode < 1.5)
                    directSpecular = cloudVisibility.xxx;
                else if (_DebugSubMode >= 1.5 && _DebugSubMode < 2.5)
                    directSpecular = float3(specResult.broad, specResult.sparkle, specResult.multiScatter)
                        * (Luminance(sun.color) * directVisibility * lerp(0.25, 1.0, waveSunShadow));
                return directSpecular;
            #else
                half3 deepBounceColor = EvaluateOceanDeepBounce(macroAmbientSH, atmosphere, sun, sunUp, directSunVis);
                float ssrConfidence;
                float3 environment = EvaluateOceanReflection(normal, planarNormal, ssrNormal, view, input.positionWS,
                    distanceWS, screenUV, troughSkyAO, deepBounceColor, ssrConfidence,
                    envRoughness, envRoughnessRoot, atmosphere, sun);

            #if defined(_OCEAN_REFRACTION)
                float3 shallowLighting = sun.color * sunUp * lerp(_ScatterShadowFloor, 1.0, directSunVis)
                    * (_ViewScatter * 0.65 + _LightScatter * 0.35)
                    + macroAmbientSH * (_AmbientScatter * atmosphere.ambientScale * troughSkyAO);
                float3 shallowBody = _ShallowScatterColor.rgb * shallowLighting;
                float scatterDepth = verticalDepth > 0.001 ? verticalDepth : 4.2;
                float shallowToDeep = 1.0 - exp(-scatterDepth / max(0.5, _ShallowScatterDepth));
                // 浅滩散射仅作用于真实海岸浅水区（shallowScatterMask），并由连续 SDF 过渡平滑海湾口陡坎（V-03 / V-04）。
                deepBody = lerp(deepBody, lerp(shallowBody, deepBody, shallowToDeep), shallowScatterMask);
                deepBody *= hullOcclusion;

                float3 sunLitRefracted = refractedColor * sunTransmittance;
                // 以均值 1.0 为中心做能量守恒焦散增益，消除旧版 -0.85 导致的浅水底整体发亮（C-63 / V-08）。
                float3 fluxGain = clamp(1.0 + (causticsRGB - 1.0) * (_CausticsStrength * 0.95), 0.68, 2.35);
                float3 litRefracted = sunLitRefracted * lerp(1.0, fluxGain, causticsWeight);
                litRefracted *= hullOcclusion;
                float3 underwater = litRefracted * transmittance + deepBody * (1.0 - transmittance) + crestSSS;
            #else
                float3 underwater = deepBody + crestSSS;
            #endif
                float sunLum = Luminance(sun.color);
                float3 foamSunTint = lerp(sun.color, sunLum.xxx, _FoamSunDesaturation);
                float3 foamAmbient = macroAmbientSH * (_FoamAmbientTint * atmosphere.ambientScale)
                    * lerp(0.65, 1.0, troughSkyAO);
                float foamSunVisibility = sunUp * directSunVis;

                // 水下气泡在菲涅尔反射之下，保留未侵蚀的宽广轮廓。
                float churnNl = saturate(dot(macroNormal, sun.direction));
                float3 churnDirect = foamSunTint * (sunUp * lerp(_FoamShadowFloor * 0.65, 1.0,
                    directSunVis * lerp(_FoamShadowFloor, 1.0, churnNl)));
                float3 aeratedUnderwater = lerp(underwater, _SubsurfaceFoamColor.rgb * (churnDirect + foamAmbient),
                    foamLayers.churnMask);
                float surfaceFoamMask = max(foamLayers.capMask, foamLayers.laceMask);
                float ssrViewCos = max(saturate(dot(ssrNormal, view)), 0.001);
                float ssrSchlick = kWaterF0 + (1.0 - kWaterF0) * pow(1.0 - ssrViewCos, 5.0);
                float ssrFresnelTarget = ssrSchlick * lerp(1.0, 0.55, envRoughness);
                fresnel = lerp(fresnel, max(fresnel, ssrFresnelTarget),
                    ssrConfidence * saturate(_SSRFresnelBoost));
            #if defined(_OCEAN_REFRACTION)
                float shoreFresnelFade = smoothstep(0.0, 0.05, verticalDepth);
                fresnel *= lerp(1.0, shoreFresnelFade, shallowMask);
            #endif
                float3 water = (1.0 - fresnel) * aeratedUnderwater + fresnel * environment
                    + directSpecular * (1.0 - surfaceFoamMask * 0.85);

                // 蕾丝薄边透射暖光，厚白帽由高度场调制自身遮蔽。
                float rainSplashMask = saturate(rainSplashCrown) * (1.0 - surfaceFoamMask);
                UNITY_BRANCH
                if (surfaceFoamMask > 0.0 || foamLayers.wakeWhisp > 0.0 || rainSplashMask > 0.0)
                {
                    float foamNdotL = dot(foamNormal, sun.direction);
                    float foamNl = saturate(foamNdotL);
                    float foamWrap = saturate((foamNdotL + 0.35) / 1.35);
                    float foamDiffuse = lerp(foamNl, foamWrap, 0.35);
                    float3 capDirect = foamSunTint * (sunUp * lerp(_FoamShadowFloor * 0.75, 1.0,
                        directSunVis * lerp(_FoamShadowFloor, 1.0, foamDiffuse)));
                    float3 surfaceFoamLight = _FoamColor.rgb * (capDirect + foamAmbient);
                    float capEdge = 4.0 * foamLayers.capMask * (1.0 - foamLayers.capMask);
                    float thinEdgeMask = saturate(foamLayers.laceMask + capEdge) * (1.0 - foamLayers.capMask);
                    float forwardScatter = pow(saturate(dot(-view, sun.direction)), 4.0);
                    float3 edgeBacklight = thinEdgeMask * forwardScatter * _FoamBacklightWarmth * foamSunVisibility
                        * sun.color * float3(1.06, 0.99, 0.88);
                    float3 halfVec = SafeNormalize(view + sun.direction);
                    float3 wetSheen = pow(saturate(dot(foamNormal, halfVec)), 28.0) * foamNl
                        * foamSunVisibility * _FoamWetSpecular * 0.45 * sun.color;

                    float capRelief = lerp(0.72, 1.10, saturate(foamLayers.heightField));
                    float laceRelief = lerp(0.86, 1.04, saturate(foamLayers.heightField));
                    water = lerp(water, surfaceFoamLight, foamLayers.wakeWhisp);
                    water = lerp(water, surfaceFoamLight * laceRelief + wetSheen * 0.6, foamLayers.laceMask);
                    water = lerp(water, surfaceFoamLight * capRelief + wetSheen, foamLayers.capMask);
                    float3 litSplash = _FoamColor.rgb * (capDirect * 0.75 + foamAmbient * 1.15);
                    water += edgeBacklight + litSplash * rainSplashMask;
                }
                return water;
            #endif
            }

            // 片元着色器主入口：采样表面 -> 叠加接触泡沫 -> 重建法线 -> 合成光照 -> 应用地平线远雾。
            half4 Frag(Varyings input) : SV_Target
            {
                // Derivatives must be computed before per-pixel rain branches.
                float2 restDx = ddx(input.restPosition);
                float2 restDy = ddy(input.restPosition);
                // 当前水面片元到相机的世界距离（用于细节衰减、泡沫衰减与远雾）
                float distanceWS = distance(input.positionWS, _WorldSpaceCameraPos);
                // 归一化屏幕 UV（用于读取深度图和反射探针屏幕空间数据）
                float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
                OceanSample surface = SampleOceanSurface(input.restPosition, distanceWS);
                float shoreFactor = EvaluateShoreDampFactor(input.restPosition);
                float shoreFoamScale = lerp(_OceanShoreDampParams.z > 0.5 ? saturate(_OceanShoreDampParams.y) : 1.0,
                    1.0, shoreFactor);
                float breakerFoam = 0.0;
                float coastalWaterDepth = 0.0;
                float coastalDepthMask = 0.0;
                float coastalSdf = 1e4;
                float2 coastalInwardNormalXZ = 0.0;
            #if defined(_DEBUG_MODE_BANDLOD)
                float3 coastalDebug = 0.0;
            #endif
                UNITY_BRANCH
                if (_OceanCoastalFieldParams.x > 0.5)
                {
                    OceanCoastalSample field = SampleOceanCoastalField(input.restPosition);
                    OceanCoastalWave coastalWave = EvaluateCoastalBreakerAndSwash(input.restPosition,
                        OceanSimulationTime(), field);
                    surface.slope += coastalWave.highFreqSlope;
                    shoreFoamScale = lerp(shoreFoamScale, coastalWave.fftAttenuation, field.domainMask);
                    breakerFoam = coastalWave.breakerFoam;
                    coastalWaterDepth = max(0.0, field.waterDepth);
                    coastalDepthMask = field.domainMask;
                    coastalSdf = field.sdf;
                    coastalInwardNormalXZ = field.inwardNormalXZ * field.domainMask;
                #if defined(_DEBUG_MODE_BANDLOD)
                    float maxDepth = max(0.01, _OceanCoastalFieldParams.y);
                    float sdfRange = max(0.1, _OceanCoastalWaveParams.x * 2.5);
                    float height = max(0.05, _OceanCoastalWaveParams.z);
                    coastalDebug = float3(
                        saturate(field.waterDepth / maxDepth) * field.domainMask,
                        saturate(field.sdf / sdfRange) * field.domainMask,
                        saturate(abs(coastalWave.displacementWS.y - coastalWave.swashHeight) / height
                            + coastalWave.swashHeight / height + breakerFoam));
                #endif
                }
                float dynFade;
                float4 dynWave = SampleDynamicWaveField(input.positionWS.xz, dynFade);
                float2 dynSlope = dynWave.gb * (_OceanDynamicWaveParams.z * _DynamicWaveSlopeStrength * dynFade);
                dynSlope *= rcp(1.0 + length(dynSlope) * 0.18);
                surface.slope += dynSlope;
                float wakeFoam = dynWave.a * (_OceanDynamicWaveParams.w * _DynamicWaveFoamStrength * dynFade);
                float wakeBubbleMask = smoothstep(0.08, 0.58, wakeFoam);
                float dynCrestSignal = smoothstep(0.03, 0.14, dynWave.r) * smoothstep(0.08, 0.36, length(dynSlope));
                float wakeSurfaceFoam = max(wakeFoam * dynCrestSignal * 0.85, smoothstep(0.32, 0.82, wakeFoam) * 0.72);
                float openOceanWaveFoam = surface.foam * shoreFoamScale * smoothstep(0.0, 0.05, _FoamOpacity);
                float rawWaveFoam = saturate(openOceanWaveFoam + breakerFoam + wakeSurfaceFoam);
                float2 macroSlope = surface.slope;
                float3 macroNormal = normalize(float3(-macroSlope.x, 1.0, -macroSlope.y));

                // 接触泡沫、浅水折射与深度视图共用未扰动的不透明深度。
                float rawSceneDeviceDepth = SampleSceneDepth(screenUV);
                float sceneDepth = LinearEyeDepth(rawSceneDeviceDepth, _ZBufferParams);
                float depthGap = sceneDepth - input.viewDepth;
                float rawClipDepth = rawSceneDeviceDepth;
            #if !UNITY_REVERSED_Z
                rawClipDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawClipDepth);
            #endif
                float3 rawFloorPosWS = ComputeWorldSpacePosition(screenUV, rawClipDepth, UNITY_MATRIX_I_VP);
                float sceneVerticalDepth = max(0.0, input.positionWS.y - rawFloorPosWS.y);
                float contactDepth = coastalDepthMask > 0.01
                    ? min(sceneVerticalDepth, max(0.0, coastalWaterDepth + input.waveMetrics.x))
                    : sceneVerticalDepth;
                // 识别漂浮船体/浮标吃水区（烘焙海床显著深于当前场景深度），抑制船底假“白色三角板”接触沫并补吃水暗化（V-04）。
                float floatingGap = coastalDepthMask > 0.01 ? max(0.0, coastalWaterDepth - sceneVerticalDepth) : 0.0;
                float floatingHullMask = smoothstep(0.35, 1.0, floatingGap)
                    * smoothstep(1.2, 0.05, sceneVerticalDepth)
                    * step(0.002, depthGap);
                float2 macroSlopeDx = ddx(macroSlope);
                float2 macroSlopeDy = ddy(macroSlope);
                float rawContactFoam = EvaluateRawContactFoam(sceneDepth, depthGap, contactDepth,
                    rawWaveFoam, macroSlope, input.restPosition, coastalInwardNormalXZ);
                rawContactFoam *= lerp(1.0, 0.22, floatingHullMask);
                OceanFoamLayers foamLayers = EvaluateFoamLayers(rawWaveFoam, rawContactFoam, wakeBubbleMask,
                    input.restPosition, restDx, restDy, macroSlope, macroSlopeDx, macroSlopeDy, distanceWS);
                float finalFoam = foamLayers.finalFoam;

                // Mikkelsen surface gradient; evaluate before per-pixel rain and debug branches.
                float3 dPosDx = ddx(input.positionWS);
                float3 dPosDy = ddy(input.positionWS);
                float dHeightDx = ddx(foamLayers.heightField);
                float dHeightDy = ddy(foamLayers.heightField);
                float3 r1 = cross(dPosDy, macroNormal);
                float3 r2 = cross(macroNormal, dPosDx);
                float det = dot(dPosDx, r1);
                // 相对像素足迹面积阈值（替代 1e-4 绝对阈值），防止 4K 近景 3D 泡沫浮雕法线坍塌（C-21）。
                float footprintArea = length(dPosDx) * length(dPosDy);
                float detEps = max(1e-10, footprintArea * 1e-3);
                float detMask = smoothstep(0.0, detEps, abs(det));
                float3 rawFoamGrad = detMask * sign(det) * (dHeightDx * r1 + dHeightDy * r2) / max(abs(det), detEps);
                float3 foamGrad = rawFoamGrad * 0.28;
                float gradLen = length(foamGrad);
                foamGrad *= rcp(1.0 + gradLen * 0.65);
                float reliefMask = smoothstep(0.05, 0.45, max(foamLayers.capMask, foamLayers.laceMask * 0.85));
                float reliefWeight = _FoamReliefStrength * exp(-distanceWS / 75.0) * reliefMask;
                float3 foamNormal = SafeNormalize(macroNormal - foamGrad * reliefWeight);

                CapillaryDetail capillary;
                EvaluateCapillaryDetail(input.restPosition, distanceWS,
                    input.waveMetrics.x, finalFoam, surface.slopeVariance, capillary);
                float wakeRippleDamp = 1.0 - 0.30 * wakeBubbleMask * (1.0 - dynCrestSignal);
                capillary.slope *= wakeRippleDamp;
                capillary.variance *= wakeRippleDamp * wakeRippleDamp;
                OceanRainRipples rain = (OceanRainRipples)0;
                UNITY_BRANCH
                if (_RainRippleStrength > 0.0001)
                {
                    rain = EvaluateOceanRainRipples(input.restPosition, restDx, restDy,
                        OceanSimulationTime(), distanceWS, _RainRippleStrength, _RainRippleScale,
                        _RainRippleSpeed, _RainRippleDistance, _RainSplashStrength);
                    float rainFoamDamp = saturate(1.0 - finalFoam * 1.15);
                    float rainSteepDamp = rcp(1.0 + dot(macroSlope, macroSlope) * 1.6);
                    float rainDamp = rainFoamDamp * rainSteepDamp;
                    rain.slope *= rainDamp;
                    rain.splashCrown *= rainDamp;
                    rain.variance *= rainDamp * rainDamp;
                }
                surface.slope = macroSlope + capillary.slope + rain.slope;
                surface.slopeVariance += capillary.variance + rain.variance;
                // 由坡度 (∂H/∂x, ∂H/∂z) 重建单位世界法线 (-sx, 1, -sz)
                float3 normal = normalize(float3(-surface.slope.x, 1.0, -surface.slope.y));
                float3 normalDx = ddx(normal);
                float3 normalDy = ddy(normal);
                float2 planarSlope = macroSlope + capillary.slope * _PlanarCapillaryScale + rain.slope * _RainPlanarScale;
                float3 planarNormal = normalize(float3(-planarSlope.x, 1.0, -planarSlope.y));
                float2 ssrSlope = macroSlope * _SSRMacroNormalScale + capillary.slope * _SSRCapillaryScale
                    + rain.slope * _SSRRainScale;
                float3 ssrNormal = normalize(float3(-ssrSlope.x, 1.0, -ssrSlope.y));
            #if defined(_OCEAN_REFRACTION) || defined(_DEBUG_MODE_REFRACTIONDEPTH)
                bool rawValidDepth = (depthGap > 0.0002) && (sceneDepth < 0.999 * _ProjectionParams.z);
            #endif
                float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
            #if defined(_OCEAN_REFRACTION)
                float2 safeUV = screenUV;
                float safeDeviceDepth = rawSceneDeviceDepth;
                float3 floorPosWS = rawFloorPosWS;
                float validMask = 0.0;
                float refractWeight = 0.0;
                float dryRejectHit = 0.0;
                float skyBorderMask = 0.0;
                float3 refractedColor = 0.0;

                UNITY_BRANCH
                if (rawValidDepth)
                {
                    float rawWaterDepth = depthGap;
                    float2 refractSlope = macroSlope + capillary.slope * _RefractionCapillaryScale;
                    float3 refractNormal = normalize(float3(-refractSlope.x, 1.0, -refractSlope.y));
                    float3 incoming = -view;
                    float3 refractedDir = refract(incoming, refractNormal, 1.0 / 1.333);
                    float3 flatRefracted = refract(incoming, float3(0.0, 1.0, 0.0), 1.0 / 1.333);
                    float3 deltaRefract = (refractedDir - flatRefracted) + 0.25 * (flatRefracted - incoming);
                    float2 viewOffset = float2(
                        dot(deltaRefract, UNITY_MATRIX_V[0].xyz),
                        dot(deltaRefract, UNITY_MATRIX_V[1].xyz));
                #if !UNITY_UV_STARTS_AT_TOP
                    viewOffset.y = -viewOffset.y;
                #endif
                    viewOffset.y *= _ScreenParams.x / max(1.0, _ScreenParams.y);
                    float2 edgeDist = min(screenUV, 1.0 - screenUV);
                    float screenEdgeFade = smoothstep(0.0, 0.06, min(edgeDist.x, edgeDist.y));
                    float perspectiveScale = clamp(32.0 / max(1.0, input.viewDepth), 0.45, 4.5);
                    float2 refractOffset = clamp(
                        viewOffset * (_RefractionStrength * perspectiveScale * saturate(rawWaterDepth / 1.5) * screenEdgeFade),
                        -0.08, 0.08);

                    float farCutoff = 0.999 * _ProjectionParams.z;
                    float2 refractedUV = saturate(screenUV + refractOffset);
                    float eyeGap;
                    bool fullHitDry;
                    if (TrySampleUnderwaterPoint(refractedUV, input.viewDepth, input.positionWS.y, farCutoff,
                        safeDeviceDepth, eyeGap, floorPosWS, fullHitDry))
                    {
                        safeUV = refractedUV;
                        refractWeight = 1.0;
                        validMask = 1.0;
                    }
                    else
                    {
                        float2 halfUV = saturate(screenUV + refractOffset * 0.5);
                        bool halfHitDry;
                        if (TrySampleUnderwaterPoint(halfUV, input.viewDepth, input.positionWS.y, farCutoff,
                            safeDeviceDepth, eyeGap, floorPosWS, halfHitDry))
                        {
                            safeUV = halfUV;
                            refractWeight = 0.5;
                            validMask = 1.0;
                            dryRejectHit = fullHitDry ? 0.5 : 0.0;
                        }
                        else
                        {
                            safeDeviceDepth = rawSceneDeviceDepth;
                            floorPosWS = rawFloorPosWS;
                            bool rawHitDry = rawFloorPosWS.y > input.positionWS.y + 0.08;
                            validMask = rawHitDry ? 0.0 : 1.0;
                            refractWeight = 0.0;
                            dryRejectHit = (fullHitDry || halfHitDry || rawHitDry) ? 1.0 : 0.0;
                        }
                    }

                    UNITY_BRANCH
                    if (validMask > 0.5)
                    {
                        float2 pixelSize = rcp(_ScreenParams.xy);
                        float2 nearStep = pixelSize * 1.5;
                        float skyNear = 0.25 * (
                            SampleRefractionSky(safeUV - float2(nearStep.x, 0.0), farCutoff)
                            + SampleRefractionSky(safeUV + float2(nearStep.x, 0.0), farCutoff)
                            + SampleRefractionSky(safeUV - float2(0.0, nearStep.y), farCutoff)
                            + SampleRefractionSky(safeUV + float2(0.0, nearStep.y), farCutoff));
                        float2 farStep = pixelSize * 3.5;
                        float2 farDiagonal = float2(farStep.x, -farStep.y);
                        float skyFar = 0.25 * (
                            SampleRefractionSky(safeUV - farStep, farCutoff)
                            + SampleRefractionSky(safeUV + farStep, farCutoff)
                            + SampleRefractionSky(safeUV - farDiagonal, farCutoff)
                            + SampleRefractionSky(safeUV + farDiagonal, farCutoff));
                        skyBorderMask = smoothstep(0.55, 0.0, skyNear) * lerp(1.0, 0.35, skyFar);
                        refractedColor = SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_CameraOpaqueTexture,
                            UnityStereoTransformScreenSpaceTex(safeUV), 0).rgb;
                    }
                }

                if (validMask < 0.5 && sceneDepth < 0.999 * _ProjectionParams.z
                    && depthGap > -0.05 && depthGap < 0.08 && rawFloorPosWS.y <= input.positionWS.y + 0.12)
                {
                    refractedColor = SAMPLE_TEXTURE2D_X_LOD(_CameraOpaqueTexture, sampler_CameraOpaqueTexture,
                        UnityStereoTransformScreenSpaceTex(screenUV), 0).rgb;
                    validMask = 1.0;
                    skyBorderMask = 1.0;
                    floorPosWS = rawFloorPosWS;
                }

                // Differentiate the selected floor in uniform control flow before caustics and debug branches.
                float3 floorDxWS = ddx(floorPosWS);
                float3 floorDyWS = ddy(floorPosWS);
                float jump = max(length(floorDxWS), length(floorDyWS));
                float normalValid = 1.0 - smoothstep(0.6, 2.2, jump);
                float3 rawFloorNormal = SafeNormalize(cross(floorDyWS, floorDxWS) + float3(0.0, 1e-4, 0.0));
                rawFloorNormal = rawFloorNormal.y < 0.0 ? -rawFloorNormal : rawFloorNormal;
                float3 floorNormalApprox = SafeNormalize(lerp(float3(0.0, 1.0, 0.0), rawFloorNormal, normalValid));
                float2 floorDx = floorDxWS.xz;
                float2 floorDy = floorDyWS.xz;
                float2 floorFootprint = (abs(floorDx) + abs(floorDy)) * _CausticsScale;
                float uvFilter = max(floorFootprint.x, floorFootprint.y);

                float euclideanDepth = validMask > 0.5 ? distance(input.positionWS, floorPosWS) : 0.0;
                float verticalDepth = validMask > 0.5 ? max(0.0, input.positionWS.y - floorPosWS.y) : 0.0;
                float safeDepth = euclideanDepth;
                float3 extinction = (_RefractionAbsorption.rgb * 4.0) / max(0.2, _RefractionDepthScale);
                float maxClarityDepth = max(0.2, _RefractionDepthScale) * 2.6;
                float depthEnvelope = 1.0 - smoothstep(maxClarityDepth * 0.55, maxClarityDepth, euclideanDepth);
                // 依据平滑烘焙的海岸场深度与距岸 SDF，在 SandSlope 网格外缘之前提前软化浅水散射与透射，
                // 既消除浅湾深蓝硬边多边形（V-03），又阻止开阔深海浮标切入亮青浅水散射（V-04）。
                float terrainClarityDepth = max(0.6, _RefractionDepthScale * 1.45);
                float terrainDepthFade = 1.0 - smoothstep(terrainClarityDepth * 0.42, terrainClarityDepth, coastalWaterDepth);
                float shoreRangeFade = 1.0 - smoothstep(13.0, 24.0, max(0.0, coastalSdf));
                float coastalShallowFactor = lerp(1.0, terrainDepthFade * shoreRangeFade, coastalDepthMask);
                float coveProximity = (1.0 - smoothstep(1.5, 14.0, max(0.0, coastalSdf))) * coastalDepthMask;
                float shallowMask = validMask * skyBorderMask * depthEnvelope;
                float shallowScatterMask = max(shallowMask * coastalShallowFactor, coveProximity * 0.55);
                float openSeaTurbidity = lerp(2.35, 1.0, coastalShallowFactor);
                float floorEdgeFade = lerp(1.0, smoothstep(0.0, 0.25, coastalShallowFactor),
                    saturate(coastalDepthMask * (1.0 - floatingHullMask)));
                half3 transmittance = (half3)exp(-euclideanDepth * extinction * openSeaTurbidity)
                    * (half)(shallowMask * floorEdgeFade);
                float hullOcclusion = lerp(1.0, 0.46, floatingHullMask);
            #endif
            #if defined(_DEBUG_MODE_WORLDNORMAL)
                UNITY_BRANCH
                if (_DebugSubMode >= 0.5 && _DebugSubMode < 1.5)
                    return half4(saturate(capillary.slope * 3.0 + 0.5), 1.0, 1.0);
                UNITY_BRANCH
                if (_DebugSubMode >= 1.5 && _DebugSubMode < 2.5)
                    return half4(saturate(capillary.catsPaw), saturate(capillary.dampedFade), saturate(capillary.variance * 12.0), 1.0);
                UNITY_BRANCH
                if (_DebugSubMode >= 2.5 && _DebugSubMode < 3.5)
                    return half4(saturate(rain.slope * 3.0 + 0.5), saturate(rain.splashCrown + rain.variance * 25.0), 1.0);
                return half4(normal * 0.5 + 0.5, 1.0);
            #elif defined(_DEBUG_MODE_SLOPEVARIANCE)
                UNITY_BRANCH
                if (_DebugSubMode >= 0.5 && _DebugSubMode < 1.5)
                {
                    OceanProjectedAAKernel aaKernel = EvaluateOceanProjectedAA(normal, normalDx, normalDy,
                        ResolveOceanWindDirectionXZ(), _SpecularAAVariance, _SpecularAAThreshold);
                    return half4(saturate(surface.slopeVariance * _VarianceRoughnessStrength * 4.0),
                        saturate(aaKernel.projectedVariance * 8.0), saturate(aaKernel.projectedAniso * 8.0), 1.0);
                }
                return half4(saturate(surface.slopeVariance * 4.0).xxx, 1.0);
            #elif defined(_DEBUG_MODE_FOAMMASK)
                UNITY_BRANCH
                if (_DebugSubMode >= 0.5 && _DebugSubMode < 1.5)
                    return half4(foamLayers.churnMask, foamLayers.laceMask, foamLayers.capMask, 1.0);
                if (_DebugSubMode >= 1.5 && _DebugSubMode < 2.5)
                    return half4(foamNormal * 0.5 + 0.5, 1.0);
                return half4(rawWaveFoam, rawContactFoam, foamLayers.finalFoam, 1.0);
            #elif defined(_DEBUG_MODE_REFRACTIONDEPTH)
                UNITY_BRANCH
                if (_DebugSubMode >= 0.5 && _DebugSubMode < 1.5)
                {
                #if defined(_OCEAN_REFRACTION)
                    Light sun = GetMainLight();
                    half cloudVisibility = SampleCloudTransmittance(input.positionWS, sun.direction);
                    float causticsWeight;
                    half3 causticsRGB = EvaluateUnderwaterCaustics(floorPosWS, floorDx, floorDy, uvFilter,
                        floorNormalApprox, safeDepth, validMask, input.positionWS, macroSlope, distanceWS, finalFoam,
                        sun, cloudVisibility, causticsWeight);
                    return half4(causticsRGB * (causticsWeight * saturate(_CausticsStrength)), 1.0);
                #else
                    return half4(0.0, 0.03, 0.10, 1.0);
                #endif
                }
                UNITY_BRANCH
                if (_DebugSubMode >= 1.5 && _DebugSubMode < 2.5)
                {
                #if defined(_OCEAN_REFRACTION)
                    return half4(transmittance * EvaluateSunTransmittance(verticalDepth,
                        normalize(_MainLightPosition.xyz).y, extinction), 1.0);
                #else
                    return half4(0.0, 0.03, 0.10, 1.0);
                #endif
                }
                UNITY_BRANCH
                if (_DebugSubMode >= 2.5 && _DebugSubMode < 3.5)
                {
                #if defined(_OCEAN_REFRACTION)
                    return half4(refractWeight, dryRejectHit, skyBorderMask, 1.0);
                #else
                    return half4(0.0, 0.03, 0.10, 1.0);
                #endif
                }
                UNITY_BRANCH
                if (_DebugSubMode >= 3.5 && _DebugSubMode < 4.5)
                {
                #if defined(_OCEAN_REFRACTION)
                    if (validMask <= 0.5 || _OceanCausticsParams.x <= 0.5)
                        return half4(0.0, 0.0, 0.0, 1.0);

                    Light sun = GetMainLight();
                    float3 sunDir = normalize(sun.direction);
                    float3 refractedSun = refract(-sunDir, float3(0.0, 1.0, 0.0), 1.0 / 1.333);
                    float2 uv = ProjectCausticsUV(floorPosWS, refractedSun, verticalDepth, macroSlope)
                        + ResolveOceanWindDirectionXZ() * (OceanSimulationTime() * _CausticsSpeed * 0.08);
                    float rawFlux = SAMPLE_TEXTURE2D_LOD(_OceanCausticsTex, sampler_OceanSlope0, uv, 0).r;
                    half cloudVisibility = SampleCloudTransmittance(input.positionWS, sun.direction);
                    float floorShadow = EvaluateCausticsFloorShadow(floorPosWS, sun, cloudVisibility);
                    float floorSunFacing = saturate(dot(floorNormalApprox, -refractedSun));
                    return half4(saturate(rawFlux * 0.5), floorShadow, floorSunFacing, 1.0);
                #else
                    return half4(0.0, 0.03, 0.10, 1.0);
                #endif
                }
            #if defined(_OCEAN_REFRACTION)
                float normalizedDepth = euclideanDepth / max(0.2, _RefractionDepthScale);
                return validMask > 0.5 ? half4(saturate(normalizedDepth).xxx, 1.0) : half4(0.0, 0.05, 0.12, 1.0);
            #else
                float normalizedDepth = depthGap / max(0.2, _RefractionDepthScale);
                return rawValidDepth ? half4(saturate(normalizedDepth).xxx, 1.0) : half4(0.0, 0.05, 0.12, 1.0);
            #endif
            #elif defined(_DEBUG_MODE_BANDLOD)
                UNITY_BRANCH
                if (_DebugSubMode >= 5.5 && _DebugSubMode < 6.5)
                {
                    if (_OceanDynamicWaveParams.x <= 0.5)
                        return half4(0.0, 0.0, 0.0, 1.0);

                    float2 uv = (input.positionWS.xz - _OceanDynamicWaveBounds.xy) * _OceanDynamicWaveBounds.zw;
                    float2 edge = min(uv, 1.0 - uv);
                    float edgeDist = min(edge.x, edge.y);
                    float boundary = smoothstep(0.0, 0.004, edgeDist)
                        * (1.0 - smoothstep(0.004, 0.01, edgeDist));
                    float fadeBand = 1.0 - smoothstep(0.002, 0.008, abs(edgeDist - 0.08));
                    float3 waves = float3(dynWave.r * 4.0, max(0.0, -dynWave.r * 4.0) + length(dynWave.gb),
                        dynWave.a) * dynFade;
                    return half4(saturate(waves + float3(0.0, 1.0, 1.0) * max(boundary, 0.45 * fadeBand)), 1.0);
                }

                UNITY_BRANCH
                if (_DebugSubMode >= 3.5 && _DebugSubMode < 4.5)
                {
                    OceanAtmosphere fogAtmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, _FogDistance);
                    if (GetOceanPhysicalAtmosphereWeight() > 0.0001h)
                    {
                        Light fogSun = GetMainLight();
                        half totalTrans, froxelTrans, saltTrans;
                        half3 inscatter;
                        EvaluateOceanAerialFogTerms(input.positionWS, distanceWS, -view, fogAtmosphere,
                            fogSun.direction, fogSun.color, (half)_SunAtmosphereGlow,
                            totalTrans, inscatter, froxelTrans, saltTrans);
                        return half4(totalTrans, froxelTrans, saltTrans, 1.0h);
                    }
                    float fogDistance = max(distanceWS / max(1.0, fogAtmosphere.fogDistance), 1e-6);
                    half legacyTrans = (half)exp(-pow(fogDistance, 1.45));
                    return half4(legacyTrans, 1.0h, legacyTrans, 1.0h);
                }

                UNITY_BRANCH
                if (_DebugSubMode >= 4.5 && _DebugSubMode < 5.5)
                    return half4(coastalDebug, 1.0);

                UNITY_BRANCH
                if (_DebugSubMode >= 0.5 && _DebugSubMode < 1.5)
                {
            #if defined(_OCEAN_PLANAR_REFLECTION)
                    float envRoughness = sqrt(EvaluateRoughnessSquared(finalFoam, surface.slopeVariance));
                    half4 planar = SamplePlanarReflection(planarNormal, view, screenUV, envRoughness);
                    return half4(planar.rgb * planar.a, 1.0);
            #else
                    return half4(0.0, 0.03, 0.10, 1.0);
            #endif
                }

                UNITY_BRANCH
                if (_DebugSubMode >= 1.5 && _DebugSubMode < 2.5)
                {
                    float envRoughness = sqrt(EvaluateRoughnessSquared(finalFoam, surface.slopeVariance));
                    OceanSSRResult ssr = EvaluateOceanSSR(input.positionWS, view, ssrNormal, envRoughness, distanceWS);
                    float backfaceBounce = EvaluateOceanBackfaceBounce(reflect(-view, normal));
                    return half4(ssr.confidence, saturate(ssr.colorMip / max(1.0, _OceanSSRParams.z)), backfaceBounce, 1.0);
                }

                UNITY_BRANCH
                if (_DebugSubMode >= 2.5 && _DebugSubMode < 3.5)
                {
                    float envRoughness = sqrt(EvaluateRoughnessSquared(finalFoam, surface.slopeVariance));
                    OceanAtmosphere atmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, _FogDistance);
                    Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                    float directSunVis = sun.shadowAttenuation * sun.distanceAttenuation
                        * SampleCloudTransmittance(input.positionWS, sun.direction) * saturate(input.waveMetrics.z);
                    float sunUp = smoothstep(-0.02, 0.14, sun.direction.y);
                    half3 deepBounceColor = EvaluateOceanDeepBounce(SampleSH(half3(macroNormal)),
                        atmosphere, sun, sunUp, directSunVis);
                    float troughSkyAO = EvaluateTroughAO(input.waveMetrics.x, input.waveMetrics.w, macroNormal, finalFoam);
                    float unusedSsrConfidence;
                    half3 environment = EvaluateOceanReflection(normal, planarNormal, ssrNormal, view, input.positionWS,
                        distanceWS, screenUV, troughSkyAO, deepBounceColor, unusedSsrConfidence,
                        envRoughness, sqrt(envRoughness), atmosphere, sun);
                    return half4(environment, 1.0);
                }

                float detailFade = exp(-distanceWS / max(1.0, _DetailDistance));
                float gridRadius = _GridCenter.w > 1.0 ? _GridCenter.w : kFallbackGridRadius;
                float2 fadeRange = kDisplacementFadeRange * gridRadius;
                float displacementFade = 1.0 - smoothstep(fadeRange.x, fadeRange.y,
                    length(input.restPosition - _GridCenter.xz));
                float foamFade = exp(-distanceWS / max(1.0, _FoamDistance));
                return half4(detailFade, displacementFade, foamFade, 1.0);
            #else
                half4 result;
            #if defined(_DEBUG_MODE_SCATTERSPLIT)
                UNITY_BRANCH
                if (_DebugSubMode >= 0.5 && _DebugSubMode < 1.5)
                {
                    float troughAO = EvaluateTroughAO(input.waveMetrics.x, input.waveMetrics.w, macroNormal, finalFoam);
                    result = half4(troughAO.xxx, 1.0);
                }
                else
                {
            #endif
                Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                half cloudVisibility = SampleCloudTransmittance(input.positionWS, sun.direction);
                float directVisibility = sun.shadowAttenuation * sun.distanceAttenuation * cloudVisibility;
            #if defined(_OCEAN_REFRACTION)
                float causticsWeight;
                half3 causticsRGB = EvaluateUnderwaterCaustics(floorPosWS, floorDx, floorDy, uvFilter,
                    floorNormalApprox, safeDepth, validMask, input.positionWS, macroSlope, distanceWS, finalFoam,
                    sun, cloudVisibility, causticsWeight);
                causticsWeight *= skyBorderMask * floorEdgeFade;
            #endif
                OceanAtmosphere atmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, _FogDistance);
            #if defined(_OCEAN_REFRACTION)
                half3 sunTransmittance = half3(1.0h, 1.0h, 1.0h);
                UNITY_BRANCH
                if (validMask > 0.5)
                {
                    float floorDistanceWS = distance(floorPosWS, GetCameraPositionWS());
                    float3 floorRay = -GetWorldSpaceNormalizeViewDir(floorPosWS);
                    refractedColor = UnapplyAtmosphereFogWithSun((half3)refractedColor, floorDistanceWS,
                        floorRay, atmosphere, sun.direction, sun.color, (half)_SunAtmosphereGlow);
                    sunTransmittance = EvaluateSunTransmittance(verticalDepth, sun.direction.y, extinction);
                }
            #endif
                float3 water = EvaluateLitWater(input, screenUV, normal, normalDx, normalDy, planarNormal, macroNormal,
                    ssrNormal, foamLayers, foamNormal, view, foamLayers.finalFoam, rain.splashCrown, distanceWS,
            #if defined(_OCEAN_REFRACTION)
                    refractedColor, transmittance, causticsRGB, sunTransmittance, verticalDepth, shallowMask,
                    shallowScatterMask, hullOcclusion, causticsWeight,
            #endif
                    surface.slopeVariance, sun, cloudVisibility, directVisibility, atmosphere);
            #if defined(_DEBUG_MODE_SCATTERSPLIT) || defined(_DEBUG_MODE_SPECULAR)
                result = half4(water, 1.0);
            #else
                result = half4(EvaluateAtmosphereFogWithSun(water, distanceWS, -view, atmosphere,
                    sun.direction, sun.color, (half)_SunAtmosphereGlow), 1.0);
            #endif
            #if defined(_DEBUG_MODE_SCATTERSPLIT)
                }
            #endif
                return result;
            #endif
            }
            ENDHLSL
        }
    }

    CustomEditor "Water.Editor.FFTOceanShaderGUI"
}
