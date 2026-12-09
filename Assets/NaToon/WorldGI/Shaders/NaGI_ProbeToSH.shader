Shader "Hidden/NaToon/NaGI_ProbeToSH"
{
    Properties
    {
        _ProbeCube ("Live Probe Cubemap", Cube) = "" {}
        _PrevSH ("Previous 4x1 SH Texture", 2D) = "black" {}
        _TemporalLerp ("Temporal Blend (1 = instant)", Range(0.01, 1.0)) = 0.25
        _Gain ("Probe Radiance Gain", Range(0.0, 4.0)) = 1.15
    }

    SubShader
    {
        Cull Off ZWrite Off ZTest Always

        Pass
        {
            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.5
            #include "UnityCG.cginc"
            #include "NaGI_ProbeSHCore.hlsl"

            sampler2D _PrevSH;
            float _TemporalLerp;

            struct appdata
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = v.uv;
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                float4 current = NaIntegrateProbeSHSlot(i.uv.x);
                // Bypass lerp completely when instant=1 (in HLSL, lerp(NaN, current, 1.0) = NaN + 1*(current-NaN) = NaN!)
                if (_TemporalLerp >= 0.999)
                {
                    return current;
                }

                float4 prev = tex2D(_PrevSH, i.uv);
                if (!NaProbeIsFinite4(prev))
                {
                    return current;
                }
                return lerp(prev, current, saturate(_TemporalLerp));
            }
            ENDHLSL
        }
    }
}
