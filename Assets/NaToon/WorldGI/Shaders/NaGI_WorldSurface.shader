Shader "NaToon/World/NaGI World Surface (Capsule AO + Bounce)"
{
    Properties
    {
        _Color ("Base Color", Color) = (0.88, 0.90, 0.94, 1)
        _MainTex ("Albedo (RGB)", 2D) = "white" {}
        [HDR] _EmissionColor ("Emission (HDR)", Color) = (0, 0, 0, 1)
        _AOColor ("Capsule AO Shadow Tint", Color) = (0.36, 0.40, 0.52, 1)
        _AOReceive ("Receive Avatar Capsule AO", Range(0, 1.5)) = 1.0
        _BounceReceive ("Receive Avatar Color Bounce", Range(0, 1.5)) = 1.0
        _ShadowStrength ("Directional Shadow Strength", Range(0, 1)) = 0.65
    }

    SubShader
    {
        Tags { "RenderType" = "Opaque" "Queue" = "Geometry" }
        LOD 200

        // ForwardBase: Main Directional Light + Ambient + Emission + Analytic Avatar Capsule AO & Reverse Bounce
        Pass
        {
            Name "FORWARD"
            Tags { "LightMode" = "ForwardBase" }

            HLSLPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma multi_compile_fwdbase
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            #include "Lighting.cginc"
            #include "NaGI_WorldInclude.hlsl"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _Color;
            float4 _EmissionColor;
            float4 _AOColor;
            float _AOReceive;
            float _BounceReceive;
            float _ShadowStrength;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float3 worldNormal : TEXCOORD2;
                UNITY_SHADOW_COORDS(3)
                #if defined(LIGHTMAP_ON)
                    float2 uvLM : TEXCOORD4;
                #else
                    float3 vertexLight : TEXCOORD4;
                #endif
                UNITY_FOG_COORDS(5)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vert(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                #if defined(LIGHTMAP_ON)
                    o.uvLM = v.uv1.xy * unity_LightmapST.xy + unity_LightmapST.zw;
                #else
                    o.vertexLight = float3(0.0, 0.0, 0.0);
                    #if defined(VERTEXLIGHT_ON)
                        o.vertexLight = Shade4PointLights(
                            unity_4LightPosX0, unity_4LightPosY0, unity_4LightPosZ0,
                            unity_LightColor[0].rgb, unity_LightColor[1].rgb, unity_LightColor[2].rgb, unity_LightColor[3].rgb,
                            unity_4LightAtten0, o.worldPos, o.worldNormal);
                    #endif
                #endif
                UNITY_TRANSFER_SHADOW(o, v.uv1);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            float4 frag(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);

                float lenSqN = dot(i.worldNormal, i.worldNormal);
                float3 N = (lenSqN > 1e-8) ? (i.worldNormal * rsqrt(lenSqN)) : float3(0.0, 1.0, 0.0);
                float3 rawL = UnityWorldSpaceLightDir(i.worldPos);
                float lenSqL = dot(rawL, rawL);
                float3 L = (lenSqL > 1e-8) ? (rawL * rsqrt(lenSqL)) : float3(0.0, 1.0, 0.0);
                float4 albedo = tex2D(_MainTex, i.uv) * _Color;

                UNITY_LIGHT_ATTENUATION(atten, i, i.worldPos);
                #if defined(HANDLE_SHADOWS_BLENDING_IN_GI)
                    float bakedAtten = UnitySampleBakedOcclusion(i.uvLM, i.worldPos);
                    float zDist = dot(_WorldSpaceCameraPos.xyz - i.worldPos, UNITY_MATRIX_V[2].xyz);
                    float fadeDist = UnityComputeShadowFadeDistance(i.worldPos, zDist);
                    atten = UnityMixRealtimeAndBakedShadows(atten, bakedAtten, UnityComputeShadowFade(fadeDist));
                #endif
                float shadow = lerp(1.0, atten, _ShadowStrength);
                float ndotl = (lenSqL > 1e-8) ? (saturate(dot(N, L)) * shadow) : 0.0;

                #if defined(LIGHTMAP_ON)
                    float3 bakedLm = DecodeLightmap(UNITY_SAMPLE_TEX2D(unity_Lightmap, i.uvLM));
                    #if defined(LIGHTMAP_SHADOW_MIXING) && !defined(SHADOWS_SHADOWMASK)
                        // Subtractive mode: bakedLm already contains main directional sun; only subtract realtime occlusion downward!
                        #if defined(SHADOWS_SCREEN)
                            float3 estDirect = (lenSqL > 1e-8) ? max(_LightColor0.rgb * saturate(dot(N, L)), 0.0) : float3(0.0, 0.0, 0.0);
                            float3 subShadow = min(bakedLm, max(bakedLm - estDirect, unity_ShadowColor.rgb));
                            bakedLm = lerp(subShadow, bakedLm, shadow);
                        #endif
                        float3 totalIrradiance = bakedLm;
                    #else
                        float3 totalIrradiance = bakedLm + _LightColor0.rgb * ndotl;
                    #endif
                #else
                    float3 ambient = ShadeSH9(float4(N, 1.0)) + max(i.vertexLight, 0.0);
                    float3 totalIrradiance = ambient + _LightColor0.rgb * ndotl;
                #endif
                float3 lit = albedo.rgb * totalIrradiance;

                // Phase 3: Analytic Avatar -> World Capsule AO + Reverse Costume Bounce!
                float capAO;
                float3 capBounce;
                naEvaluateAvatarWorldFeedback(i.worldPos, N, capAO, capBounce);

                float aoMix = saturate((1.0 - capAO) * _AOReceive);
                lit = lerp(lit, lit * _AOColor.rgb, aoMix);
                // Gate wall bounce by actual local illumination so walls never self-glow in pitch-black 0-light rooms!
                float bounceGate = saturate(dot(max(totalIrradiance, 0.0), float3(0.2126, 0.7152, 0.0722)) * 2.5);
                lit += albedo.rgb * capBounce * (_BounceReceive * bounceGate);
                lit += _EmissionColor.rgb;

                UNITY_APPLY_FOG(i.fogCoord, lit);
                return float4(lit, 1.0);
            }
            ENDHLSL
        }

        // ForwardAdd: Dynamic Point / Spot Lights (e.g., Flashlight hitting a Red Wall so live probe captures the bounce!)
        Pass
        {
            Name "FORWARD_ADD"
            Tags { "LightMode" = "ForwardAdd" }
            Blend One One
            ZWrite Off

            HLSLPROGRAM
            #pragma vertex vertAdd
            #pragma fragment fragAdd
            #pragma multi_compile_fwdadd_fullshadows
            #pragma multi_compile_fog
            #pragma multi_compile_instancing
            #include "UnityCG.cginc"
            #include "AutoLight.cginc"
            #include "Lighting.cginc"
            #include "NaGI_WorldInclude.hlsl"

            sampler2D _MainTex;
            float4 _MainTex_ST;
            float4 _Color;
            float4 _AOColor;
            float _AOReceive;

            struct appdata
            {
                float4 vertex : POSITION;
                float3 normal : NORMAL;
                float2 uv : TEXCOORD0;
                float2 uv1 : TEXCOORD1;
                UNITY_VERTEX_INPUT_INSTANCE_ID
            };

            struct v2f
            {
                float4 pos : SV_POSITION;
                float2 uv : TEXCOORD0;
                float3 worldPos : TEXCOORD1;
                float3 worldNormal : TEXCOORD2;
                UNITY_LIGHTING_COORDS(3, 4)
                UNITY_FOG_COORDS(5)
                UNITY_VERTEX_OUTPUT_STEREO
            };

            v2f vertAdd(appdata v)
            {
                v2f o;
                UNITY_SETUP_INSTANCE_ID(v);
                UNITY_INITIALIZE_OUTPUT(v2f, o);
                UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(o);
                o.pos = UnityObjectToClipPos(v.vertex);
                o.uv = TRANSFORM_TEX(v.uv, _MainTex);
                o.worldPos = mul(unity_ObjectToWorld, v.vertex).xyz;
                o.worldNormal = UnityObjectToWorldNormal(v.normal);
                UNITY_TRANSFER_LIGHTING(o, v.uv1);
                UNITY_TRANSFER_FOG(o, o.pos);
                return o;
            }

            float4 fragAdd(v2f i) : SV_Target
            {
                UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(i);
                float lenSqN = dot(i.worldNormal, i.worldNormal);
                float3 N = (lenSqN > 1e-8) ? (i.worldNormal * rsqrt(lenSqN)) : float3(0.0, 1.0, 0.0);
                float3 rawL = UnityWorldSpaceLightDir(i.worldPos);
                float lenSqL = dot(rawL, rawL);
                float3 L = (lenSqL > 1e-8) ? (rawL * rsqrt(lenSqL)) : float3(0.0, 1.0, 0.0);
                float4 albedo = tex2D(_MainTex, i.uv) * _Color;
                UNITY_LIGHT_ATTENUATION(atten, i, i.worldPos);
                float ndotl = (lenSqL > 1e-8) ? (saturate(dot(N, L)) * atten) : 0.0;
                float3 addLit = albedo.rgb * _LightColor0.rgb * ndotl;

                // Apply analytic Avatar -> World foot/body contact AO to dynamic local lights too (no double bounce!)
                float capAO;
                float3 capBounce;
                naEvaluateAvatarWorldFeedback(i.worldPos, N, capAO, capBounce);
                float aoMix = saturate((1.0 - capAO) * _AOReceive);
                addLit = lerp(addLit, addLit * _AOColor.rgb, aoMix);

                UNITY_APPLY_FOG_COLOR(i.fogCoord, addLit, fixed4(0.0, 0.0, 0.0, 0.0));
                return float4(addLit, 1.0);
            }
            ENDHLSL
        }

        UsePass "Standard/SHADOWCASTER"
    }
}
