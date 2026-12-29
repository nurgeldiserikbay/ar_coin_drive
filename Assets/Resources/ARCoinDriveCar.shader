// One-material car shader: every part's colour, smoothness, metalness, glow and ambient occlusion
// are baked into the mesh (vertex colour + UV1), so a whole car body is a single draw call. Vertex
// alpha marks paintable panels, which take _PaintColor and a clear coat (one material per paint
// job). GPU instancing lets the four wheels share one draw call.
//
// What makes it read as a real car rather than a toy: a lacquer layer over the paint that reflects
// strongly at grazing angles, reflections with structure (the venue itself through a reflection
// probe on the circuits, a crisp horizon in AR, softboxes in the garage) and baked occlusion in
// the arches, sills and panel gaps.
Shader "AR Coin Drive/Car"
{
    Properties
    {
        _PaintColor ("Paint", Color) = (0.8, 0.05, 0.05, 1)
        _PaintGloss ("Base Coat Smoothness", Range(0, 1)) = 0.55
        _PaintMetal ("Base Coat Metallic", Range(0, 1)) = 0.15
        _PaintCoat ("Clear Coat", Range(0, 1)) = 1
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }

        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "ForwardBase" }

            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "Lighting.cginc"
            #include "AutoLight.cginc"

            #define PROBE_LOD_STEPS 6

            // The circuit around the car, rendered once into a cubemap when the venue loads
            // (ARDemoController.RenderVenueReflections); blurrier mips for rougher surfaces.
            samplerCUBE _EnvCube;

            fixed4 _PaintColor;
            half _PaintGloss;
            half _PaintMetal;
            half _PaintCoat;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                fixed4 color : COLOR;
                float4 surface : TEXCOORD1; // x smoothness, y metallic, z emission, w occlusion
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                half3 normal : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                half3 ambient : TEXCOORD2;
                half4 color : TEXCOORD3;   // rgb albedo, a ambient occlusion (1 = open)
                half4 surface : TEXCOORD4; // smoothness, metallic, glow, clear coat
                SHADOW_COORDS(5)
                UNITY_FOG_COORDS(6)
            };

            v2f vert(appdata v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                v2f o;
                o.pos = UnityObjectToClipPos(v.vertex);
                o.normal = UnityObjectToWorldNormal(v.normal);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.ambient = max(half3(0, 0, 0), ShadeSH9(half4(o.normal, 1)));
                // Paint mask in alpha: painted panels take the material colour and finish; their vertex
                // colour keeps only the light-to-dark shading of the panel (white = the full paint colour).
                half paint = v.color.a;
                o.color = half4(lerp(v.color.rgb, _PaintColor.rgb * v.color.rgb, paint), 1.0 - v.surface.w);
                o.surface = half4(lerp(v.surface.x, _PaintGloss, paint), lerp(v.surface.y, _PaintMetal, paint),
                    v.surface.z, paint * _PaintCoat);
                TRANSFER_SHADOW(o);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            // Surroundings seen in reflections, set by the game (CircuitArt, GaragePreview).
            half3 _EnvSky;
            half3 _EnvHorizon;
            half3 _EnvGround;
            half _EnvProbe;  // 1 once the circuit's reflection cubemap has been rendered
            half _EnvStudio; // softbox lights: the garage turntable 1, a faint ceiling panel in AR

            // Sky over a crisp horizon over the ground, plus studio softboxes. sharp = 1 for a mirror,
            // 0 for a rough surface that blurs everything.
            half3 Surroundings(half3 d, half sharp)
            {
                half up = d.y;
                half3 sky = lerp(_EnvHorizon, _EnvSky, saturate(up * 1.8));
                half3 ground = lerp(_EnvGround * 1.2, _EnvGround * 0.7, saturate(-up * 2.5));
                // The horizon line running along a panel is what makes it read as lacquer.
                half3 env = lerp(ground, sky, saturate(up * lerp(3.0, 45.0, sharp) + 0.5));

                // A wide panel overhead and two tall strips at the sides, fixed in the world so they
                // sweep over the body as the turntable turns. Far brighter than the room: a lacquer
                // reflects only 4 % of them head-on.
                half soft = lerp(0.22, 0.03, sharp);
                half overhead = smoothstep(0.80 - soft, 0.80 + soft, up);
                half2 flat = d.xz * rsqrt(max(dot(d.xz, d.xz), 0.0001));
                half band = smoothstep(-0.10 - soft, 0.02, up) * (1.0 - smoothstep(0.50, 0.60 + soft, up));
                half strips = smoothstep(0.95 - soft, 0.985, dot(flat, half2(0.866, 0.5)))
                    + smoothstep(0.95 - soft, 0.985, dot(flat, half2(-0.766, 0.643)));
                env += (overhead * 7.0 + strips * band * 5.0) * _EnvStudio;
                return env;
            }

            half3 Reflection(half3 d, half gloss, half level)
            {
                half3 procedural = Surroundings(d, gloss * gloss) * level;
                half rough = 1.0 - gloss;
                half3 venue = texCUBElod(_EnvCube, float4(d, rough * (1.7 - 0.7 * rough) * PROBE_LOD_STEPS)).rgb;
                half3 env = lerp(procedural, venue, _EnvProbe);
                // A screen-bright sky is far dimmer than a real one: lift what lies above the horizon
                // so glass and lacquer show the sky the way real ones do.
                return env * (1.0 + 0.9 * saturate(d.y * 2.0));
            }

            // The sun's highlight, GGX in the mobile form Unity uses (float: tiny roughness
            // underflows in half precision).
            float SunHighlight(float ndh, float ldh, float gloss)
            {
                float rough = max(1.0 - gloss, 0.05);
                float a = rough * rough;
                float a2 = a * a;
                float d = ndh * ndh * (a2 - 1.0) + 1.00001;
                return min(a2 / (max(0.1, ldh * ldh) * (a + 0.5) * d * d * 4.0), 64.0);
            }

            fixed4 frag(v2f i) : SV_Target
            {
                half3 n = normalize(i.normal);
                half3 v = normalize(UnityWorldSpaceViewDir(i.worldPos));
                half3 l = normalize(_WorldSpaceLightPos0.xyz);
                half3 h = normalize(l + v);
                half ndl = saturate(dot(n, l));
                half ndv = saturate(dot(n, v));
                float ndh = saturate(dot(n, h));
                float ldh = saturate(dot(l, h));
                half3 r = reflect(-v, n);

                half gloss = i.surface.x;
                half metal = i.surface.y;
                half coat = i.surface.w;
                half ao = i.color.a;
                half3 albedo = i.color.rgb;

                // Baked occlusion takes most of the ambient and reflections out of the arches, sills and
                // gaps, and a little of the sun that small crevices would shade.
                half3 sun = _LightColor0.rgb * SHADOW_ATTENUATION(i) * ndl * (0.55 + 0.45 * ao);
                half specOcclusion = saturate(ao * 1.25 - 0.2);
                // Procedural reflections dim with the room light instead of glowing in a dark room.
                half level = dot(i.ambient, half3(0.3, 0.59, 0.11)) * 1.6 + 0.05;
                half fresnel = pow(1.0 - ndv, 5.0);

                // Base layer: the colour coat under the lacquer, or plain plastic, rubber, metal, glass.
                half3 diffuseColor = albedo * (1.0 - metal);
                half3 f0 = lerp(half3(0.04, 0.04, 0.04), albedo, metal);
                half3 baseReflect = f0 + (max(half3(gloss, gloss, gloss), f0) - f0) * fresnel;
                half3 color = diffuseColor * (sun + i.ambient * ao);
                color += sun * SunHighlight(ndh, ldh, gloss) * f0;
                color += Reflection(r, gloss, level) * baseReflect * specOcclusion * lerp(0.3, 1.0, gloss);

                // Clear coat: a thin glossy lacquer on the paint, a mirror at grazing angles.
                half coatReflect = (0.04 + 0.96 * fresnel) * coat;
                color *= 1.0 - coatReflect;
                color += sun * SunHighlight(ndh, ldh, 0.94) * 0.05 * coat;
                color += Reflection(r, 0.94, level) * coatReflect * specOcclusion;

                // Lamps glow regardless of lighting.
                color = lerp(color, albedo * 1.6, saturate(i.surface.z));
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
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                V2F_SHADOW_CASTER;
            };

            v2f vert(appdata v)
            {
                UNITY_SETUP_INSTANCE_ID(v);
                v2f o;
                TRANSFER_SHADOW_CASTER_NORMALOFFSET(o)
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                SHADOW_CASTER_FRAGMENT(i)
            }
            ENDCG
        }
    }

    Fallback Off
}
