Shader "FloodTwin/FlowOverlay"
{
    Properties
    {
        _Overlay ("Flow and sector data", 2D) = "black" {}
        _GridSize ("Grid width and depth in metres", Vector) = (1, 1, 0, 0)
        _Sector ("Selected sector", Float) = 0
        _Hotspots ("Hotspot filter enabled", Float) = 0
        _Ponded ("Scenario ponded depth", 2D) = "black" {}
        _ShowPonded ("Show scenario ponds", Float) = 0
    }

    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" "RenderType" = "Opaque" }

        Pass
        {
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"

            TEXTURE2D(_Overlay);
            SAMPLER(sampler_Overlay);
            TEXTURE2D(_Ponded);
            SAMPLER(sampler_Ponded);

            CBUFFER_START(UnityPerMaterial)
                float4 _GridSize;
                float _Sector;
                float _Hotspots;
                float _ShowPonded;
            CBUFFER_END

            struct Attributes
            {
                float3 positionOS : POSITION;
            };

            struct Varyings
            {
                float4 positionCS : SV_POSITION;
                float2 gridUV : TEXCOORD0;
            };

            Varyings Vert(Attributes input)
            {
                Varyings output;
                output.positionCS = TransformObjectToHClip(input.positionOS);
                output.gridUV = float2(input.positionOS.x, -input.positionOS.z) / _GridSize.xy;
                return output;
            }

            half4 Frag(Varyings input) : SV_Target
            {
                half4 data = SAMPLE_TEXTURE2D(_Overlay, sampler_Overlay, input.gridUV);
                clip(data.a - 0.25);

                half3 low = half3(0.06, 0.18, 0.38);
                half3 mid = half3(0.02, 0.62, 0.69);
                half3 high = half3(1.0, 0.76, 0.14);
                half3 color = lerp(low, mid, saturate(data.r * 2.0));
                color = lerp(color, high, saturate(data.r * 2.0 - 1.0));

                half selected = _Sector < 0.5 ? 1.0 : (_Sector < 1.5 ? data.g : data.b);
                if (_Hotspots > 0.5)
                    selected *= step(0.75, data.a);
                half3 result = lerp(half3(0.10, 0.12, 0.14), color, selected);

                // Scenario ponds: red channel is depth (0 to 3 m or more). Not tied to the hotspot filter.
                half pondDepth = SAMPLE_TEXTURE2D(_Ponded, sampler_Ponded, input.gridUV).r;
                if (_ShowPonded > 0.5 && pondDepth > 0.001)
                {
                    half3 shallow = half3(1.0, 0.60, 0.75);
                    half3 deep = half3(0.75, 0.0, 0.30);
                    half sectorMask = _Sector < 0.5 ? 1.0 : (_Sector < 1.5 ? data.g : data.b);
                    result = lerp(result, lerp(shallow, deep, pondDepth), sectorMask);
                }

                return half4(result, 1.0);
            }
            ENDHLSL
        }
    }
}
