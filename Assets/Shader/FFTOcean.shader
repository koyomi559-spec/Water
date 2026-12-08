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
        _FoamDetailTex ("Foam Detail (R=Web, G=Bubbles)", 2D) = "white" {}
        _FoamDetailTiling ("Foam Detail Tiling", Range(0.02, 1.0)) = 0.14
        _FoamDetailStrength ("Foam Detail Erosion", Range(0, 1)) = 0.72
        _FoamEdgeSoftness ("Foam Edge Softness", Range(0.02, 0.5)) = 0.18
        _FoamFlowSpeed ("Foam Drift Speed", Range(0, 0.2)) = 0.03
        _SubsurfaceFoamColor ("Subsurface Foam Tint", Color) = (0.24, 0.54, 0.56, 1)
        _FoamWindDirection ("Foam Streak Dir (XZ, Stretch, Mix)", Vector) = (-0.31, -0.95, 2.4, 0.55)
        _FoamCapThreshold ("Whitecap Core Threshold", Range(0.1, 0.95)) = 0.48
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

        _CausticsStrength ("Caustics Strength", Range(0, 3)) = 1.15
        _CausticsScale ("Caustics World Scale", Range(0.1, 4)) = 0.65
        _CausticsSpeed ("Caustics Flow Speed", Range(0, 2)) = 0.42
        _CausticsChromaticSplit ("Caustics RGB Dispersion", Range(0, 0.15)) = 0.032
        _CausticsDepthFade ("Caustics Depth Fade (m)", Range(0.5, 16)) = 4.8
        _CausticsDistance ("Caustics Fade Distance (m)", Float) = 65

        _DetailDistance ("Normal Detail Distance", Float) = 280              // 法线细节随距离指数衰减的特征距离（米）
        _FoamDistance ("Foam Distance", Float) = 250                         // 波浪白沫随距离指数衰减的特征距离（米）
        _FogDistance ("Horizon Fog Distance", Float) = 420                   // 远海地平线雾化特征距离（米）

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
            #if defined(_OCEAN_REFRACTION)
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
            #endif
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

            #if defined(_OCEAN_CLOUD_SHADOW)
            TEXTURE2D(_OceanCloudShadowMap);
            float4x4 _OceanCloudShadowMatrix;
            float4 _OceanCloudShadowParams;
            #endif

            float4 _OceanShoreDampZone;   // xy = center XZ, z = inner radius, w = outer radius
            float4 _OceanShoreDampParams; // x = min wave scale, y = foam scale, z = active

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
            CBUFFER_END

            // ==================== 语义化渲染常量（按来源与可调性分类） ====================

            // [1] 物理推导 / 论文拟合常量（理论内核，通常无需修改）
            static const float kWaterF0 = 0.02037;               // 空气-水界面垂直入射反射率 F0 = ((1-1.333)/(1+1.333))^2
            static const float kFresnelRoughnessFade = 2.69;     // Bruneton et al. (EG 2010) Eq.26：粗糙度对菲涅尔掠射指数的拟合衰减系数
            static const float kFresnelRoughnessScale = 22.7;    // Bruneton et al. (EG 2010) Eq.26：粗糙度对菲涅尔掠射幅度的拟合抑制系数

            // [2] 工程护栏与数值稳定常量（防 HDR 爆闪、远景网格抖动与掠射断层，仅在出现瑕疵时微调）
            static const float2 kDisplacementFadeRange = float2(0.25, 0.95); // 位移衰减起止比例（相对相机远裁剪面），保持远海平线平整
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
                return any(_BandTiling > 0.0) ? _OceanSimulationTime : _Time.y;
            }

            float ResolveOceanWaveHeightScale()
            {
                float fallbackScale = max(0.5, _TroughAODepth);
                return (any(_BandTiling > 0.0) && _OceanWaveHeightScale > 0.05)
                    ? max(0.35, _OceanWaveHeightScale)
                    : fallbackScale;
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

                // 远离相机靠近远裁剪面时平滑衰减几何位移，使海平线保持平整自然
                float2 fadeRange = kDisplacementFadeRange * _ProjectionParams.z;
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
                output.positionWS = rest + offset * displacementScale + coastalOffset;
                output.positionCS = TransformWorldToHClip(output.positionWS);
                output.viewDepth = -TransformWorldToView(output.positionWS).z;

                float fftHeight012 = (d0.y * _BandWeight.x + d1.y * _BandWeight.y + d2.y * _BandWeight.z) *
                    displacementScale;
                float waveHeight = fftHeight012 + coastalOffset.y;
                float mean0 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement0, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 0), mip.x + 2.5).y;
                float mean1 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement1, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 1), mip.y + 2.5).y;
                float mean2 = SAMPLE_TEXTURE2D_LOD(_OceanDisplacement2, sampler_OceanDisplacement0,
                    BandUV(rest.xz, 2), mip.z + 2.5).y;
                float meanHeight = dot(float3(mean0, mean1, mean2), _BandWeight.xyz) * displacementScale;
                float crestProminence = max(0.0, fftHeight012 - meanHeight) + max(0.0, coastalOffset.y);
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
                surface.foam = saturate(waveFoam * _FoamOpacity) * exp(-distanceWS / max(1.0, _FoamDistance));
                return surface;
            }

            #if defined(_OCEAN_FOAM_DETAIL)
            float SampleFoamDetailPattern(float2 restXZ)
            {
                float drift = _Time.y * _FoamFlowSpeed;
                // 沿主风向压缩 UV，形成拉伸的泡沫丝带；垂直风向保持细节
                float2 windDir = normalize(_FoamWindDirection.xy + float2(1e-5, 1e-5));
                float2 windPerp = float2(-windDir.y, windDir.x);
                float stretch = max(1.0, _FoamWindDirection.z);
                float2 streakXZ = lerp(restXZ, float2(dot(restXZ, windDir) / stretch, dot(restXZ, windPerp)),
                    saturate(_FoamWindDirection.w));
                float2 uvA = streakXZ * _FoamDetailTiling - float2(0.16, 0.03) * drift;
                float2 uvB = restXZ * (_FoamDetailTiling * 2.45) + float2(-0.05, 0.09) * drift;
                half2 sampleA = SAMPLE_TEXTURE2D(_FoamDetailTex, sampler_FoamDetailTex, uvA).rg;
                half2 sampleB = SAMPLE_TEXTURE2D(_FoamDetailTex, sampler_FoamDetailTex, uvB).rg;
                return saturate(sampleA.r * 0.65 + sampleB.r * 0.35 + (sampleB.g - 0.48) * 0.32);
            }
            #endif

            // 结合场景不透明深度与水面深度，在航标/岸边水线附近计算接触泡沫贡献。
            float EvaluateContactFoam(float sceneDepth, float depthGap,
            #if defined(_OCEAN_FOAM_DETAIL)
                float foamPattern, float softness,
            #endif
                OceanSample surface)
            {
                // 过滤负深度与天空盒远裁剪面像素，仅在有效浅水交界带内平滑生成接触掩码
                float contactBase = step(0.002, depthGap) * (1.0 - step(0.999 * _ProjectionParams.z, sceneDepth))
                    * (1.0 - smoothstep(0.0, max(0.05, _ContactWidth), depthGap));
            #if defined(_OCEAN_FOAM_DETAIL)
                float contactThreshold = saturate(1.0 - contactBase);
                float erodedContact = smoothstep(contactThreshold - softness, contactThreshold + softness, foamPattern)
                    * saturate(contactBase * 2.0);
                float innerRing = smoothstep(0.52, 0.96, contactBase);
                float shapedContact = lerp(contactBase,
                    saturate(max(erodedContact, innerRing * (0.45 + 0.55 * foamPattern))), _FoamDetailStrength);
            #else
                float shapedContact = contactBase;
            #endif
                // 用波浪白沫与坡度细节扰动接触泡沫边缘，避免形成呆板的等宽白边
                float foamDetail = saturate(surface.foam * 2.0 + length(surface.slope));
                return shapedContact * _ContactFoam * lerp(0.45, 1.0, foamDetail);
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
                    ao = clamp(1.0 - _TroughAOStrength * troughFactor, 0.15, 1.0);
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
                float omL = 1.0 - nlMacro;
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
                    * incidentTransmission * sunUp * directSunVis * crestFoamDamp) * sun.color;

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
                    float2 planarOffset = float2(
                        dot(deltaReflected, UNITY_MATRIX_V[0].xyz),
                        dot(deltaReflected, UNITY_MATRIX_V[1].xyz));
            #if !UNITY_UV_STARTS_AT_TOP
                    planarOffset.y = -planarOffset.y;
            #endif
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

            // 计算水面环境反射：将程序化天空渐变（含太阳大气散射）与 URP 反射探针（GlossyEnvironmentReflection）融合。
            half3 EvaluateOceanReflection(float3 normal, float3 planarNormal, float3 view, float3 positionWS,
                float2 screenUV, float troughSkyAO, half3 deepBounceColor,
                float envRoughness, float envRoughnessRoot, OceanAtmosphere atmosphere, Light sun)
            {
                float3 reflected = reflect(-view, normal);
                // 将反射向量抬升至地平线以上，避免陡峭波面反射出地平线以下的黑底
                reflected.y = max(0.001, reflected.y);
                reflected = normalize(reflected);
                half cloudTrans;
                half3 sky = SampleAtmosphereSkyWithSunAndClouds(positionWS, reflected, atmosphere,
                    sun.direction, sun.color, (half)_SunAtmosphereGlow,
                    saturate(1.0h - (half)envRoughnessRoot * 0.65h), cloudTrans);
                half probeGate = smoothstep(0.0h, 0.20h, atmosphere.ambientScale);
                half3 probe = GlossyEnvironmentReflection(reflected, positionWS, envRoughnessRoot, 1.0h, screenUV) * probeGate;
                half3 reflection = lerp(sky, probe, saturate((half)_SkyProbeBlend));
                float grazingWeight = (1.0 - saturate(reflected.y)) * (1.0 - saturate(reflected.y));
                float skyOcclusion = lerp(1.0, troughSkyAO, grazingWeight);
                reflection = lerp(deepBounceColor, reflection, (half)skyOcclusion);
            #if defined(_OCEAN_PLANAR_REFLECTION)
                half4 planar = SamplePlanarReflection(planarNormal, view, screenUV, envRoughness);
                half planarProtection = lerp(1.0h, (half)troughSkyAO, (half)(grazingWeight * 0.25));
                reflection = lerp(reflection, planar.rgb * planarProtection, planar.a);
            #endif
                return reflection * _ReflectionStrength;
            }

            half SampleCloudTransmittance(float3 positionWS, float3 sunDirection)
            {
                half cloudTransmittance = 1.0h;
            #if defined(_OCEAN_CLOUD_SHADOW)
                UNITY_BRANCH
                if (_OceanCloudShadowParams.y > 0.5)
                {
                    // 矩阵将世界坐标投影至平台 GPU 裁剪空间，投影范围外保持全透射。
                    float4 clip = mul(_OceanCloudShadowMatrix, float4(positionWS, 1.0));
                    if (clip.w > 0.0)
                    {
                        float3 ndc = clip.xyz / clip.w;
                        float2 uv = ndc.xy * 0.5 + 0.5;
                        if (all(uv >= 0.0) && all(uv <= 1.0)
                            && ndc.z >= min(UNITY_NEAR_CLIP_VALUE, UNITY_RAW_FAR_CLIP_VALUE)
                            && ndc.z <= max(UNITY_NEAR_CLIP_VALUE, UNITY_RAW_FAR_CLIP_VALUE))
                        {
            #if UNITY_UV_STARTS_AT_TOP
                            uv.y = 1.0 - uv.y;
            #endif
                            half transmittance =
                                SAMPLE_TEXTURE2D_LOD(_OceanCloudShadowMap, sampler_LinearClamp, uv, 0).r;
                            cloudTransmittance = lerp(1.0h, transmittance, saturate((half)_OceanCloudShadowParams.x));
                        }
                    }
                }
                else
                {
                    cloudTransmittance =
                        EvaluateProceduralCloudTransmittance(positionWS, sunDirection, ResolveOceanClouds());
                }
            #endif
                return cloudTransmittance;
            }

            float EvaluateRoughnessSquared(float foam, float slopeVariance)
            {
                // 标量 LEAN 粗糙度供环境反射直接使用，并作为太阳高光宽瓣的基底。
                float baseRoughness = clamp(_Roughness + foam * _FoamRoughness, 0.04, 1.0);
                return clamp(baseRoughness * baseRoughness
                    + slopeVariance * _VarianceRoughnessStrength, 0.0016, 1.0);
            }


            #if defined(_OCEAN_REFRACTION)
            float2 HashCausticsCell(float2 cell)
            {
                float3 hash = frac(cell.xyx * float3(0.1031, 0.1030, 0.0973));
                hash += dot(hash, hash.yzx + 33.33);
                return frac((hash.xx + hash.yz) * hash.zy);
            }

            float EvaluateCausticsRidge(float2 uv, float filterWidth)
            {
                float2 cell = floor(uv);
                float2 local = frac(uv);
                float nearest = 8.0;
                float secondNearest = 8.0;
                [unroll]
                for (int y = -1; y <= 1; ++y)
                {
                    [unroll]
                    for (int x = -1; x <= 1; ++x)
                    {
                        float2 offset = float2(x, y);
                        float2 seed = lerp(0.2, 0.8, HashCausticsCell(cell + offset));
                        float2 delta = offset + seed - local;
                        float distSq = dot(delta, delta);
                        secondNearest = min(secondNearest, max(nearest, distSq));
                        nearest = min(nearest, distSq);
                    }
                }

                // F2 - F1 is zero where neighboring cells meet.
                float edge = sqrt(secondNearest) - sqrt(nearest);
                float edgeWidth = clamp(filterWidth * 0.75, 0.0, 0.32);
                float ridge = 1.0 - smoothstep(0.015, 0.15 + edgeWidth, edge);
                return ridge * rcp(1.0 + filterWidth * filterWidth * 3.5);
            }

            half3 EvaluateUnderwaterCaustics(float3 floorPosWS, float uvFilter, float floorUpMask, float safeDepth,
                float validMask, float3 waterPosWS, float2 macroSlope, float distanceWS, float foam,
                Light sun, float directVisibility)
            {
                half3 caustics = half3(0.0, 0.0, 0.0);
                UNITY_BRANCH
                if (validMask > 0.5 && _CausticsStrength > 0.0001 && safeDepth > 0.002
                    && distanceWS < _CausticsDistance * 4.5)
                {
                    float verticalDepth = max(0.0, waterPosWS.y - floorPosWS.y);
                    float shallowEntry = smoothstep(0.02, 0.25, safeDepth);
                    float belowSurfaceMask = smoothstep(0.04, -0.12, floorPosWS.y - waterPosWS.y);
                    // A positive eye-depth gap can still hit the dry part of an object along the refracted ray.
                    belowSurfaceMask *= smoothstep(0.0, 0.04, verticalDepth);
                    float depthAtten = exp(-safeDepth / max(0.35, _CausticsDepthFade));
                    float distFade = exp(-distanceWS / max(5.0, _CausticsDistance));
                    float foamBlock = 1.0 - saturate(foam * 1.35);
                    float sunUp = smoothstep(0.02, 0.18, sun.direction.y);
                    float strength = directVisibility * sunUp * shallowEntry * belowSurfaceMask
                        * depthAtten * distFade * foamBlock * _CausticsStrength * lerp(0.25, 1.0, floorUpMask);

                    UNITY_BRANCH
                    if (strength > 0.0)
                    {
                        float2 projXZ = floorPosWS.xz
                            - sun.direction.xz * (verticalDepth / max(0.22, sun.direction.y))
                            + macroSlope * (0.28 * saturate(verticalDepth * 0.5));
                        float2 drift = float2(0.81, 0.59) * (_Time.y * _CausticsSpeed);
                        float2 uv = projXZ * _CausticsScale;
                        float2 primaryUV = uv + drift;
                        float2 sunXZ = sun.direction.xz;
                        float2 split = sunXZ * rsqrt(max(dot(sunXZ, sunXZ), 1e-4))
                            * _CausticsChromaticSplit;
                        split *= rcp(1.0 + uvFilter * 4.0);

                        // Rotate the secondary layer by 37 degrees and drift against the primary.
                        const float2 rotation = float2(0.798636, 0.601815);
                        float2 secondaryUV = float2(dot(uv, float2(rotation.x, -rotation.y)),
                            dot(uv, rotation.yx)) * 1.37 - drift * 0.63 + float2(19.2, 7.4);
                        float interference = EvaluateCausticsRidge(secondaryUV, uvFilter * 1.37);
                        float3 spectrum = float3(EvaluateCausticsRidge(primaryUV - split, uvFilter),
                            EvaluateCausticsRidge(primaryUV, uvFilter), EvaluateCausticsRidge(primaryUV + split, uvFilter));
                        spectrum = spectrum * lerp(0.55, 1.0, interference) + 0.23 * interference;
                        caustics = (half3)(spectrum * sun.color * strength);
                    }
                }

                return caustics;
            }
            #endif

            // 综合计算单像素的受光水体颜色与白沫合成：
            // 组合 (1 - F) * 水下颜色 + F * 环境反射 + 双瓣 GGX 太阳高光，最后叠受光泡沫。
            float3 EvaluateLitWater(Varyings input, float2 screenUV, float3 normal, float3 normalDx, float3 normalDy,
                float3 planarNormal, float3 macroNormal, float3 view, float foam,
                float contactFoam, float rainSplashCrown, float distanceWS,
            #if defined(_OCEAN_REFRACTION)
                float3 refractedColor, half3 transmittance, half3 causticsRGB,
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
                half3 deepBounceColor = (half3)(_ScatterColor.rgb
                    * (macroAmbientSH * (_AmbientScatter * atmosphere.ambientScale)
                        + sun.color * (_ViewScatter * 0.18 + _LightScatter * 0.12) * sunUp
                        * lerp(_ScatterShadowFloor, 1.0, directSunVis)));
                float3 environment = EvaluateOceanReflection(normal, planarNormal, view, input.positionWS, screenUV,
                    troughSkyAO, deepBounceColor, envRoughness, envRoughnessRoot, atmosphere, sun);

            #if defined(_OCEAN_REFRACTION)
                float3 litRefracted = refractedColor * (1.0 + causticsRGB * 1.45)
                    + causticsRGB * (0.03 * saturate(Luminance(refractedColor) * 5.0));
                float3 underwater = litRefracted * transmittance + deepBody * (1.0 - transmittance) + crestSSS;
            #else
                float3 underwater = deepBody + crestSSS;
            #endif
                float sunLum = Luminance(sun.color);
                float3 foamSunTint = lerp(sun.color, sunLum.xxx, _FoamSunDesaturation);
                float3 foamDirect = foamSunTint * lerp(_FoamShadowFloor, 1.0, nl * directVisibility);
                float3 foamAmbient = macroAmbientSH * (_FoamAmbientTint * atmosphere.ambientScale);
                // Layer 1：水下浸润的青绿气泡丝（位于菲涅尔反射之下）
                float subsurfaceFoamMask = smoothstep(0.04, 0.72, foam);
                float3 foamLight = foamDirect + foamAmbient;
                float3 aeratedUnderwater = lerp(underwater, _SubsurfaceFoamColor.rgb * foamLight,
                    subsurfaceFoamMask * 0.60);
                // Layer 2：表层厚白帽 + 航标接触浪花环（仅高泡沫核心区与接触区）
                float capThreshold = clamp(_FoamCapThreshold, 0.1, 0.92);
                float waveCap = smoothstep(capThreshold - 0.12, min(0.98, capThreshold + 0.36), foam) * 0.88;
                float contactCap = smoothstep(0.18, 0.68, contactFoam);
                float whitecapMask = saturate(max(waveCap, contactCap));
                float foamNl = saturate(dot(normalize(lerp(normal, float3(0.0, 1.0, 0.0), 0.3)), sun.direction));
                float3 capDirect = foamSunTint * lerp(_FoamShadowFloor, 1.0, foamNl * directVisibility);
                float foamRelief = lerp(0.84, 1.05, saturate(foam));
                float3 litFoam = _FoamColor.rgb * (capDirect + foamAmbient) * foamRelief;
                float3 water = (1.0 - fresnel) * aeratedUnderwater + fresnel * environment
                    + directSpecular * (1.0 - whitecapMask * 0.85);
                float3 litSplash = _FoamColor.rgb * (capDirect * 0.75 + foamAmbient * 1.15);
                float rainSplashMask = saturate(rainSplashCrown) * (1.0 - whitecapMask);
                return lerp(water, litFoam, whitecapMask) + litSplash * rainSplashMask;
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
                // Damp FFT wave foam before merging coastal breaker/swash foam so both get organic detail erosion.
                surface.foam = saturate(surface.foam * shoreFoamScale + breakerFoam);
            #if defined(_OCEAN_FOAM_DETAIL)
                // 静止世界坐标使网纹随波形稳定，两类泡沫共用一个双尺度图样。
                float foamPattern = SampleFoamDetailPattern(input.restPosition);
                float softness = max(0.02, _FoamEdgeSoftness);
                float waveThreshold = lerp(0.22, 1.0, saturate(1.0 - surface.foam));
                float erodedWave = smoothstep(waveThreshold - softness, waveThreshold + softness, foamPattern)
                    * saturate(surface.foam * 2.0);
                // 随距离平滑减弱细节纹理阈值腐蚀，避免中远景 Mipmap 均值化吞掉远浪白沫
                float foamErosionStrength = _FoamDetailStrength * exp(-distanceWS / 220.0);
                surface.foam = lerp(surface.foam, erodedWave, foamErosionStrength);
            #endif

                // 接触泡沫、浅水折射与深度视图共用未扰动的不透明深度。
                float rawSceneDeviceDepth = SampleSceneDepth(screenUV);
                float sceneDepth = LinearEyeDepth(rawSceneDeviceDepth, _ZBufferParams);
                float depthGap = sceneDepth - input.viewDepth;
                float contactContribution = EvaluateContactFoam(sceneDepth, depthGap,
            #if defined(_OCEAN_FOAM_DETAIL)
                    foamPattern, softness,
            #endif
                    surface);
                // Contact keeps its original breakup; wave/breaker foam was already damped and eroded above.
                float finalFoam = saturate(surface.foam + contactContribution);
                float2 macroSlope = surface.slope;
                float3 macroNormal = normalize(float3(-macroSlope.x, 1.0, -macroSlope.y));
                CapillaryDetail capillary;
                EvaluateCapillaryDetail(input.restPosition, distanceWS,
                    input.waveMetrics.x, finalFoam, surface.slopeVariance, capillary);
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
            #if defined(_OCEAN_REFRACTION) || defined(_DEBUG_MODE_REFRACTIONDEPTH)
                bool rawValidDepth = (depthGap > 0.002) && (sceneDepth < 0.999 * _ProjectionParams.z);
            #endif
            #if defined(_OCEAN_REFRACTION)
                float rawWaterDepth = rawValidDepth ? depthGap : 0.0;
                float2 refractSlope = macroSlope + capillary.slope * _RefractionCapillaryScale;
                float2 refractOffset = refractSlope * (_RefractionStrength * saturate(rawWaterDepth / 1.5));
                float2 refractedUV = saturate(screenUV + refractOffset);
                float refractedDeviceDepth = SampleSceneDepth(refractedUV);
                float refractedSceneDepth = LinearEyeDepth(refractedDeviceDepth, _ZBufferParams);
                float refractedGap = refractedSceneDepth - input.viewDepth;
                bool validRefract = (refractedGap > 0.002) && (refractedSceneDepth < 0.999 * _ProjectionParams.z);
                // 扰动命中水面前方或远裁剪面时，回退到未扰动的 UV 和水深。
                float2 safeUV = validRefract ? refractedUV : screenUV;
                float safeDeviceDepth = validRefract ? refractedDeviceDepth : rawSceneDeviceDepth;
                float safeDepth = validRefract ? refractedGap : rawWaterDepth;
                float validMask = (validRefract || rawValidDepth) ? 1.0 : 0.0;

                // Reconstruct and differentiate in uniform control flow before caustics and debug branches.
                float clipDepth = safeDeviceDepth;
            #if !UNITY_REVERSED_Z
                clipDepth = lerp(UNITY_NEAR_CLIP_VALUE, 1.0, clipDepth);
            #endif
                float3 floorPosWS = ComputeWorldSpacePosition(safeUV, clipDepth, UNITY_MATRIX_I_VP);
                float2 floorFootprint = fwidth(floorPosWS.xz) * _CausticsScale;
                float uvFilter = max(floorFootprint.x, floorFootprint.y);
                float3 floorNormalApprox = SafeNormalize(cross(ddy(floorPosWS), ddx(floorPosWS))
                    + float3(0.0, 1e-4, 0.0));
                float floorUpMask = smoothstep(0.15, 0.55, abs(floorNormalApprox.y));

                float2 depthStep = rcp(_ScreenParams.xy) * 1.5;
                float farCutoff = 0.999 * _ProjectionParams.z;
                float dL = LinearEyeDepth(SampleSceneDepth(saturate(safeUV - float2(depthStep.x, 0.0))), _ZBufferParams);
                float dR = LinearEyeDepth(SampleSceneDepth(saturate(safeUV + float2(depthStep.x, 0.0))), _ZBufferParams);
                float dD = LinearEyeDepth(SampleSceneDepth(saturate(safeUV - float2(0.0, depthStep.y))), _ZBufferParams);
                float dU = LinearEyeDepth(SampleSceneDepth(saturate(safeUV + float2(0.0, depthStep.y))), _ZBufferParams);
                float skyNeighbors = (dL < farCutoff ? 0.0 : 1.0) + (dR < farCutoff ? 0.0 : 1.0)
                    + (dD < farCutoff ? 0.0 : 1.0) + (dU < farCutoff ? 0.0 : 1.0);
                float skyBorderMask = saturate(1.0 - skyNeighbors);

                float normalizedDepth = safeDepth / max(0.2, _RefractionDepthScale);
                half3 transmittance = exp(-normalizedDepth * (_RefractionAbsorption.rgb * 4.0 + 0.5))
                    * (validMask * skyBorderMask);
                float3 refractedColor = SampleSceneColor(safeUV);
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
                return half4(surface.foam, contactContribution, finalFoam, 1.0);
            #elif defined(_DEBUG_MODE_REFRACTIONDEPTH)
                UNITY_BRANCH
                if (_DebugSubMode >= 0.5 && _DebugSubMode < 1.5)
                {
                #if defined(_OCEAN_REFRACTION)
                    Light sun = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
                    half cloudVisibility = SampleCloudTransmittance(input.positionWS, sun.direction);
                    float directVisibility = sun.shadowAttenuation * sun.distanceAttenuation * cloudVisibility;
                    half3 causticsRGB = EvaluateUnderwaterCaustics(floorPosWS, uvFilter, floorUpMask, safeDepth,
                        validMask, input.positionWS, macroSlope, distanceWS, finalFoam, sun, directVisibility);
                    return half4(causticsRGB, 1.0);
                #else
                    return half4(0.0, 0.03, 0.10, 1.0);
                #endif
                }
            #if defined(_OCEAN_REFRACTION)
                return validMask > 0.5 ? half4(saturate(normalizedDepth).xxx, 1.0) : half4(0.0, 0.05, 0.12, 1.0);
            #else
                float normalizedDepth = depthGap / max(0.2, _RefractionDepthScale);
                return rawValidDepth ? half4(saturate(normalizedDepth).xxx, 1.0) : half4(0.0, 0.05, 0.12, 1.0);
            #endif
            #elif defined(_DEBUG_MODE_BANDLOD)
                UNITY_BRANCH
                if (_DebugSubMode >= 4.5 && _DebugSubMode < 5.5)
                    return half4(coastalDebug, 1.0);

                UNITY_BRANCH
                if (_DebugSubMode >= 0.5 && _DebugSubMode < 1.5)
                {
            #if defined(_OCEAN_PLANAR_REFLECTION)
                    float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                    float envRoughness = sqrt(EvaluateRoughnessSquared(finalFoam, surface.slopeVariance));
                    half4 planar = SamplePlanarReflection(planarNormal, view, screenUV, envRoughness);
                    return half4(planar.rgb * planar.a, 1.0);
            #else
                    return half4(0.0, 0.03, 0.10, 1.0);
            #endif
                }

                float detailFade = exp(-distanceWS / max(1.0, _DetailDistance));
                float2 fadeRange = kDisplacementFadeRange * _ProjectionParams.z;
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
                half3 causticsRGB = EvaluateUnderwaterCaustics(floorPosWS, uvFilter, floorUpMask, safeDepth,
                    validMask, input.positionWS, macroSlope, distanceWS, finalFoam, sun, directVisibility)
                    * (half)skyBorderMask;
            #endif
                OceanAtmosphere atmosphere = ResolveOceanAtmosphere(_HorizonColor.rgb, _ZenithColor.rgb, _FogDistance);
                float3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
                float3 water = EvaluateLitWater(input, screenUV, normal, normalDx, normalDy, planarNormal, macroNormal, view, finalFoam,
                    contactContribution, rain.splashCrown, distanceWS,
            #if defined(_OCEAN_REFRACTION)
                    refractedColor, transmittance, causticsRGB,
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
