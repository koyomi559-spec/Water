Shader "Hidden/Water/Ocean Cloud Composite"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        Pass
        {
            Name "CloudComposite"
            ZWrite Off
            ZTest Always
            Cull Off
            Blend One SrcAlpha
            ColorMask RGB

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
            #include "FFTOceanAtmosphere.hlsl"

            TEXTURE2D(_OceanCloudColor);
            TEXTURE2D(_OceanCloudDepthSteps);
            TEXTURE2D(_OceanCloudDebugWeatherMap);
            TEXTURE2D(_OceanCloudDebugCirrusMap);
            float _OceanCloudDebugCirrusOverride;
            float4 _OceanCloudBufferSize;
            float4x4 _OceanCloudInvViewProj;
            float3 _OceanCloudCameraPosition;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            Varyings Vert(uint vertexID : SV_VertexID)
            {
                Varyings output;
                output.positionCS = GetFullScreenTriangleVertexPosition(vertexID);
                output.uv = GetFullScreenTriangleTexCoord(vertexID);
                return output;
            }

            bool IsSkyDepth(float rawDepth)
            {
                return abs(rawDepth - UNITY_RAW_FAR_CLIP_VALUE) <= 1e-6;
            }

            float DeviceDepth(float rawDepth)
            {
            #if UNITY_REVERSED_Z
                return rawDepth;
            #else
                return lerp(UNITY_NEAR_CLIP_VALUE, 1.0, rawDepth);
            #endif
            }

            float3 ViewRay(float2 uv)
            {
                float4 positionH = mul(_OceanCloudInvViewProj, ComputeClipSpacePosition(uv, 0.5));
                return normalize(positionH.xyz - _OceanCloudCameraPosition * positionH.w);
            }

            half4 UpsampleCloud(float2 uv)
            {
                float2 pixel = uv * _OceanCloudBufferSize.xy - 0.5;
                int2 basePixel = int2(floor(pixel));
                float2 blend = frac(pixel);
                float4 sum = 0.0;
                float total = 0.0;
                [unroll]
                for (int y = 0; y < 2; ++y)
                {
                    [unroll]
                    for (int x = 0; x < 2; ++x)
                    {
                        int2 tap = clamp(basePixel + int2(x, y), int2(0, 0), int2(_OceanCloudBufferSize.xy) - 1);
                        float2 weight = lerp(1.0 - blend, blend, float2(x, y));
                        float tapWeight = weight.x * weight.y;
                        sum += LOAD_TEXTURE2D(_OceanCloudColor, tap) * tapWeight;
                        total += tapWeight;
                    }
                }
                return total > 1e-5 ? (half4)(sum / total) : half4(0.0h, 0.0h, 0.0h, 1.0h);
            }

            half3 DebugCloudShadow(float2 uv, float rawDepth, bool skyPixel)
            {
                if (_OceanCloudShadowParams.y < 0.5)
                    return 1.0h;

                float3 positionWS;
                if (skyPixel)
                {
                    float3 ray = ViewRay(uv);
                    float distance = _OceanCloudShadowParams.z * 1.25;
                    if (ray.y < -0.0001)
                        distance = min(distance, max(0.0, -_OceanCloudCameraPosition.y / ray.y));
                    positionWS = _OceanCloudCameraPosition + ray * distance;
                    positionWS.y = 0.0;
                }
                else
                {
                    positionWS = ComputeWorldSpacePosition(uv, DeviceDepth(rawDepth), _OceanCloudInvViewProj);
                }

                float3 projection = ProjectOceanCloudShadow(positionWS);
                float2 edges = min(projection.xy, 1.0 - projection.xy);
                float edge = min(edges.x, edges.y);
                half transmittance = SAMPLE_TEXTURE2D_LOD(_OceanCloudShadowMap, sampler_LinearClamp, projection.xy, 0).r;
                if (edge < 0.0 || projection.z < 0.0 || projection.z > 1.0)
                    transmittance = 1.0h;
                float outline = 1.0 - smoothstep(0.0, max(0.0015, fwidth(edge) * 1.5), abs(edge));
                return lerp(transmittance.xxx, half3(1.0h, 0.72h, 0.12h), (half)outline);
            }

            half DebugCirrus(float3 ray)
            {
                if (_OceanVolCloudCirrusParams.x <= 0.0 || _OceanVolCloudCirrusParams.y <= 0.0)
                    return 0.0h;

                const float planetRadius = 6360.0;
                float3 origin = _OceanCloudCameraPosition * 0.001;
                origin.y = max(0.001, origin.y) + planetRadius;
                float radius = length(origin);
                float projection = dot(origin, ray);
                float altitude = max(3.0, _OceanVolCloudCirrusParams.z * 0.001);
                float shell = planetRadius + altitude;
                float c = (radius - shell) * (radius + shell);
                float discriminant = projection * projection - c;
                float groundC = (radius - planetRadius) * (radius + planetRadius);
                if (discriminant < 0.0 || (projection < 0.0 && projection * projection >= groundC && radius < shell))
                    return 0.0h;

                float root = sqrt(discriminant);
                float farT = root - projection;
                float nearT = -root - projection;
                float t = nearT > 0.0 ? nearT : farT;
                if (t <= 0.0)
                    return 0.0h;
                float3 p = origin + ray * t;
                float2 uv = (p.xz * 1000.0 - _OceanVolCloudWindOffset.zw) * (_OceanVolCloudCirrusParams.w * 0.42);
                float coarse = SAMPLE_TEXTURE2D_LOD(_OceanCloudDebugWeatherMap, sampler_LinearRepeat, uv, 0).a;
                float2 fineUV = float2(uv.x * 0.94 - uv.y * 0.34, uv.x * 0.34 + uv.y * 0.94) * 2.35 + float2(0.17, 0.53);
                float fine = SAMPLE_TEXTURE2D_LOD(_OceanCloudDebugWeatherMap, sampler_LinearRepeat, fineUV, 0).a;
                float pattern = saturate(lerp(coarse, coarse * (0.65 + 0.70 * fine), 0.75));
                if (_OceanCloudDebugCirrusOverride > 0.5)
                    pattern = SAMPLE_TEXTURE2D_LOD(_OceanCloudDebugCirrusMap, sampler_LinearRepeat, uv, 0).r;
                float opacity = smoothstep(1.0 - saturate(_OceanVolCloudCirrusParams.x) * 1.25, 0.94, pattern)
                    * _OceanVolCloudCirrusParams.y * 0.45 * GetOceanVolumetricCloudWeight()
                    * min(3.5, rcp(max(0.14, abs(dot(normalize(p), ray)))));
                return (half)(1.0 - exp(-opacity));
            }

            half4 Frag(Varyings input) : SV_Target
            {
                float2 uv = input.uv;
                float rawDepth = SampleSceneDepth(uv);
                bool skyPixel = IsSkyDepth(rawDepth);
                UNITY_BRANCH
                if (_OceanCloudDebugMode > 0.5)
                {
                    if (_OceanCloudDebugMode < 1.5)
                        return half4(DebugCloudShadow(uv, rawDepth, skyPixel), 0.0h);
                    if (_OceanCloudDebugMode < 2.5)
                    {
                        half transmittance = UpsampleCloud(uv).a;
                        return half4(1.0h - transmittance, transmittance, DebugCirrus(ViewRay(uv)), 0.0h);
                    }
                    if (_OceanCloudDebugMode < 3.5)
                    {
                        half steps = saturate(SAMPLE_TEXTURE2D_LOD(_OceanCloudDepthSteps, sampler_PointClamp, uv, 0).g);
                        return half4(saturate(2.0h * steps), saturate(2.0h * (1.0h - steps)), 0.0h, 0.0h);
                    }
                    // Sample the octahedral texture directly to expose its seams and horizon.
                    half3 env = _OceanSkyEnvParams.x > 0.5
                        ? SAMPLE_TEXTURE2D_LOD(_OceanSkyEnvMap, sampler_LinearClamp, uv, 0).rgb : 0.0h;
                    return half4(env, 0.0h);
                }

                if (!skyPixel || OceanSeaMistDebugEnabled())
                    return half4(0.0h, 0.0h, 0.0h, 1.0h);
                half4 cloud = UpsampleCloud(uv);
                half mistTrans;
                half3 mistInscatter;
                EvaluateOceanSeaMistHorizon(ViewRay(uv), mistTrans, mistInscatter);
                // With Blend One SrcAlpha over un-misted sky (Dst):
                // Out = (cloud.rgb * mistTrans + mistInscatter) + (cloud.a * mistTrans) * Dst
                //     = (cloud.rgb + cloud.a * Dst) * mistTrans + mistInscatter.
                return half4(cloud.rgb * mistTrans + mistInscatter, cloud.a * mistTrans);
            }
            ENDHLSL
        }
    }
}
