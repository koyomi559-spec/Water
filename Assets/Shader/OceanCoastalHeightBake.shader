Shader "Hidden/Water/Ocean Coastal Height Bake"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }

        Pass
        {
            ZTest LEqual
            ZWrite On
            Cull Off

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            float4x4 _OceanCoastalBakeViewProjection;

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float heightWS : TEXCOORD0;
            };

            Varyings Vert(float3 positionOS : POSITION)
            {
                float3 positionWS = TransformObjectToWorld(positionOS);
                Varyings output;
                output.positionCS = mul(_OceanCoastalBakeViewProjection, float4(positionWS, 1.0));
                output.heightWS = positionWS.y;
                return output;
            }

            float Frag(Varyings input) : SV_Target
            {
                return input.heightWS;
            }
            ENDHLSL
        }
    }
}
