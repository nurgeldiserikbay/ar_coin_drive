// Outdoor surfaces of the circuits: asphalt, grass, gravel, concrete, barriers, buildings and
// (with _CUTOUT) foliage and fences. Photo texture times colour and vertex colour (mowing
// stripes, the darker racing line, ambient occlusion), a large-scale noise that breaks up the
// tiling, sun and sky light with real-time shadows, a sky reflection and distance fog.
Shader "AR Coin Drive/World"
{
    Properties
    {
        _Color ("Color", Color) = (1, 1, 1, 1)
        _MainTex ("Texture", 2D) = "white" {}
        _Glossiness ("Smoothness", Range(0, 1)) = 0.2
        _Metallic ("Metallic", Range(0, 1)) = 0
        _Desaturate ("Texture as grey detail", Range(0, 1)) = 0
        _DetailGain ("Detail gain", Float) = 1
        _Macro ("Large-scale variation", Range(0, 1)) = 0.35
        _Emission ("Emission", Color) = (0, 0, 0, 0)
        _Cutoff ("Alpha cutoff", Range(0, 1)) = 0.5
        _Wrap ("Light wrap (foliage)", Range(0, 1)) = 0
        [Enum(UnityEngine.Rendering.CullMode)] _Cull ("Cull", Float) = 2
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }
        Cull [_Cull]

        CGINCLUDE
        #include "UnityCG.cginc"
        fixed4 _Color;
        sampler2D _MainTex;
        float4 _MainTex_ST;
        half _Cutoff;
        ENDCG

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "ForwardBase" }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 3.0
            #pragma multi_compile_fwdbase
            #pragma multi_compile_fog
            #pragma multi_compile_local __ _CUTOUT
            #include "Lighting.cginc"
            #include "AutoLight.cginc"

            half _Glossiness;
            half _Metallic;
            half _Desaturate;
            half _DetailGain;
            half _Macro;
            fixed4 _Emission;
            half _Wrap;
            sampler2D _MacroTex;
            half3 _EnvSky;
            half3 _EnvHorizon;
            half3 _EnvGround;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                fixed4 color : COLOR;
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                half3 normal : TEXCOORD1;
                float3 worldPos : TEXCOORD2;
                fixed4 color : TEXCOORD3;
                SHADOW_COORDS(4)
                UNITY_FOG_COORDS(5)
            };

            v2f vert(appdata v)
            {
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.color = v.color;
                TRANSFER_SHADOW(o);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            half3 Sky(half3 d)
            {
                return d.y > 0 ? lerp(_EnvHorizon, _EnvSky, saturate(d.y * 1.6)) : lerp(_EnvHorizon, _EnvGround, saturate(-d.y * 3.0));
            }

            fixed4 frag(v2f i, fixed facing : VFACE) : SV_Target
            {
                fixed4 texel = tex2D(_MainTex, i.uv);
            #if _CUTOUT
                clip(texel.a - _Cutoff);
            #endif
                half3 n = normalize(i.normal) * (facing > 0 ? 1 : -1);
                half3 v = normalize(UnityWorldSpaceViewDir(i.worldPos));
                half3 l = normalize(_WorldSpaceLightPos0.xyz);
                half shadow = SHADOW_ATTENUATION(i);

                half grey = dot(texel.rgb, half3(0.3, 0.59, 0.11));
                half3 albedo = lerp(texel.rgb, grey.xxx, _Desaturate) * _DetailGain * _Color.rgb * i.color.rgb;
                // Two octaves of smooth world-space noise (mean 0.5) against visible tiling.
                half macro = tex2D(_MacroTex, i.worldPos.xz * 0.045).r * 0.6 + tex2D(_MacroTex, i.worldPos.xz * 0.19 + 0.37).r * 0.4;
                albedo *= lerp(1.0, macro * 2.0, _Macro);

                half ndl = dot(n, l);
                half diffuse = saturate(lerp(ndl, ndl * 0.5 + 0.5, _Wrap));
                half3 ambient = max(half3(0, 0, 0), ShadeSH9(half4(n, 1)));
                // Vertex alpha: ambient occlusion (crevices, the foot of walls, inside the stands).
                half occlusion = i.color.a;
                half3 lightColor = _LightColor0.rgb * shadow;
                half3 color = albedo * (1.0 - _Metallic) * (lightColor * diffuse + ambient * occlusion);

                half3 h = normalize(l + v);
                half specPower = exp2(10.0 * _Glossiness + 1.0);
                half3 f0 = lerp(half3(0.04, 0.04, 0.04), albedo, _Metallic);
                half fresnel = pow(1.0 - saturate(dot(n, v)), 5.0);
                half3 reflectance = f0 + (max(_Glossiness.xxx, f0) - f0) * fresnel;
                color += lightColor * saturate(ndl) * pow(saturate(dot(n, h)), specPower) * (specPower + 8.0) * 0.0397887 * reflectance;
                color += Sky(reflect(-v, n)) * reflectance * occlusion * lerp(0.2, 1.0, _Glossiness * _Glossiness);
                color += _Emission.rgb;

                UNITY_APPLY_FOG(i.fogCoord, color);
                return fixed4(color, 1);
            }
            ENDCG
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_shadowcaster
            #pragma multi_compile_local __ _CUTOUT

            struct v2f
            {
                V2F_SHADOW_CASTER;
                float2 uv : TEXCOORD1;
            };

            v2f vert(appdata_base v)
            {
                v2f o;
                o.uv = TRANSFORM_TEX(v.texcoord, _MainTex);
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
            #if _CUTOUT
                clip(tex2D(_MainTex, i.uv).a - _Cutoff);
            #endif
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }

    Fallback Off
}
