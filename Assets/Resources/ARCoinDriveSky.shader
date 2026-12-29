// Skybox of the circuits: a horizon-to-zenith gradient with haze, the sun and its glow, and
// drifting clouds from a tileable noise texture projected onto a flat cloud layer.
Shader "AR Coin Drive/Sky"
{
    Properties
    {
        _Zenith ("Zenith", Color) = (0.25, 0.45, 0.80, 1)
        _Horizon ("Horizon", Color) = (0.72, 0.80, 0.88, 1)
        _Below ("Below horizon", Color) = (0.55, 0.58, 0.60, 1)
        _SunColor ("Sun", Color) = (1, 0.95, 0.85, 1)
        _SunDir ("Direction to the sun", Vector) = (0.3, 0.6, 0.5, 0)
        _CloudTex ("Clouds", 2D) = "black" {}
        _CloudColor ("Cloud colour", Color) = (1, 1, 1, 1)
        _CloudShade ("Cloud underside", Color) = (0.7, 0.74, 0.8, 1)
        _Cover ("Cloud cover", Range(0, 1)) = 0.5
    }

    SubShader
    {
        Tags { "Queue" = "Background" "RenderType" = "Background" "PreviewType" = "Skybox" }
        Cull Off
        ZWrite Off

        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #include "UnityCG.cginc"

            half4 _Zenith;
            half4 _Horizon;
            half4 _Below;
            half4 _SunColor;
            float4 _SunDir;
            sampler2D _CloudTex;
            half4 _CloudColor;
            half4 _CloudShade;
            half _Cover;

            struct v2f
            {
                float4 pos : SV_POSITION;
                float3 dir : TEXCOORD0;
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.dir = v.vertex.xyz;
                return o;
            }

            half4 frag(v2f i) : SV_Target
            {
                float3 d = normalize(i.dir);
                half up = d.y;
                half3 color = up >= 0 ? lerp(_Horizon.rgb, _Zenith.rgb, pow(saturate(up), 0.5)) : lerp(_Horizon.rgb, _Below.rgb, saturate(-up * 5.0));

                half3 sun = normalize(_SunDir.xyz);
                half s = saturate(dot(d, sun));
                color += _SunColor.rgb * (pow(s, 6.0) * 0.18 + pow(s, 60.0) * 0.35);

                if (up > 0.0)
                {
                    float2 uv = d.xz / (up + 0.12) * 0.22 + _Time.x * float2(0.020, 0.008);
                    half n = tex2D(_CloudTex, uv).r * 0.65 + tex2D(_CloudTex, uv * 2.7 + 0.31).r * 0.35;
                    half cloud = smoothstep(_Cover, _Cover + 0.28, n) * saturate(up * 5.0);
                    half3 cloudColor = lerp(_CloudShade.rgb, _CloudColor.rgb, saturate((n - _Cover) * 2.5)) + _SunColor.rgb * pow(s, 8.0) * 0.4;
                    color = lerp(color, cloudColor, cloud * 0.9);
                }

                // The sun disc stays on top of thin cloud.
                color += _SunColor.rgb * smoothstep(0.9993, 0.9997, s) * 2.0;
                return half4(color, 1);
            }
            ENDCG
        }
    }

    Fallback Off
}
