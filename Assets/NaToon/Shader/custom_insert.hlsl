//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.0 Core Custom Forward, Outline & ShadowCaster Hooks
// Unified Clean-Room Suite:
//   1. High-Quality Soft Shadow (16-tap Bilateral Directional / 8+16 Spot PCSS / 12-tap Point + Sigmoid Clarity + Warm Edge SSS)
//      & 10-Step Distance-Adaptive Micro Contact Shadows (SSCS)
//   2. Real-Time Global Illumination & Multi-Light Interaction (VRC Light Volumes v3 128-Light Specular + NaGI + Baked SH9)
//   3. Multi-Light v4 (Punctual Depth Rim + 4-Vertex-Light Per-Pixel Upgrade + Falloff Focus + Solid/Translucent Modes)
//   4. Fusion Style Shadow Ramp + 3-Stage Vertical Height Gradient + Skin 1-NoV Soft Grazing Blush
//   5. Light-Responsive Colored Dynamic Outline + Punctual Multi-Light Outline Illumination (ForwardBase 4VL + ForwardAdd)
//   6. Stockings / Sheer Silk View-Denier & Fabric Sheen + Dual-Color Metal MatCap + Hair Kajiya-Kay + Custom GGX Specular
//   7. Screen-Space Equal-Width Depth Rim Light + World-Space Pitch-Clamped Stencil Hair Cast Shadow
//   8. Optional Per-Character GT Tonemapping (BEFORE_BLEND_EMISSION — preserves HDR Emission Bloom!)
//------------------------------------------------------------------------------------------------------------------------------

//------------------------------------------------------------------------------------------------------------------------------
// Hook -1: D3D11 64-Texture-Parameter Budget Guard (zero core feature loss, even with all 3 custom textures + CutoutOutline + Shadows + full LTCGI!)
//   1. Replace 4x4 _DitherTex with zero-texture Jimenez SIGGRAPH 2014 IGN quantized to [0, _DitherMaxValue] (-1 slot)
//   2. Trim offline-only _AudioLinkLocalMap while keeping 100% of real VRChat AudioLink (_AudioTexture + _AudioLinkMask) intact (-1 slot)
//   3. Use single primary probe unity_SpecCube0 (+ full Box Projection + _ReflectionCubeTex) instead of unity_SpecCube1 (-1 slot)
//   4. Use native lilCalcDissolve fallback on 2nd/3rd decal layers (keeping Main _DissolveNoiseMask + 2nd/3rd _DissolveMask intact, -2 slots)
//------------------------------------------------------------------------------------------------------------------------------
#if defined(LIL_FEATURE_AUDIOLINK_LOCAL)
    #undef LIL_FEATURE_AUDIOLINK_LOCAL
#endif
#if defined(LIL_FEATURE_Main2ndDissolveNoiseMask)
    #undef LIL_FEATURE_Main2ndDissolveNoiseMask
#endif
#if defined(LIL_FEATURE_Main3rdDissolveNoiseMask)
    #undef LIL_FEATURE_Main3rdDissolveNoiseMask
#endif
#if defined(LIL_BRP) && defined(LIL_GET_ENVIRONMENT_REFLECTION)
    float3 naGetEnvReflectionSingleProbe(float3 viewDirection, float3 normalDirection, float perceptualRoughness, float3 positionWS)
    {
        Unity_GlossyEnvironmentData glossIn = lilSetupGlossyEnvironmentData(viewDirection, normalDirection, perceptualRoughness);
        #if defined(UNITY_SPECCUBE_BOX_PROJECTION)
            glossIn.reflUVW = BoxProjectedCubemapDirection(glossIn.reflUVW, positionWS, unity_SpecCube0_ProbePosition, unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
        #endif
        return Unity_GlossyEnvironment(UNITY_PASS_TEXCUBE(unity_SpecCube0), unity_SpecCube0_HDR, glossIn);
    }
    #undef LIL_GET_ENVIRONMENT_REFLECTION
    #define LIL_GET_ENVIRONMENT_REFLECTION(viewDirection,normalDirection,perceptualRoughness,positionWS) \
        ((IsEmpty(unity_SpecCube0) || unity_SpecCube0_HDR.x == 0 || _ReflectionCubeOverride) ? \
        lilCustomReflection(_ReflectionCubeTex, _ReflectionCubeTex_HDR, viewDirection, normalDirection, perceptualRoughness) * _ReflectionCubeColor.rgb * lerp(1.0, fd.lightColor, _ReflectionCubeEnableLighting) : \
        naGetEnvReflectionSingleProbe(viewDirection,normalDirection,perceptualRoughness,positionWS))
#endif
#if !defined(OVERRIDE_DITHER)
    #if !defined(SHADER_API_GLES)
        // Quantize IGN [0, 1) strictly to [0, _DitherMaxValue] so x2 (3), x4 (15), x8 (63), and x16 (255)
        // match stock lilToon Bayer thresholds exactly (alpha=1 -> 100% pass, alpha=0.5 -> 50% pass, alpha=0 -> 0% pass)!
        #define NA_EVAL_IGN_DITHER(alphaVal) \
            { \
                float naDitherMax = max(_DitherMaxValue, 0.0); \
                float naDitherNoise = frac(52.9829189 * frac(dot(input.positionCS.xy, float2(0.06711056, 0.00583715)))); \
                float naDitherLevel = min(floor(naDitherNoise * (naDitherMax + 1.0)), naDitherMax); \
                alphaVal = alphaVal >= ((naDitherLevel + 1.0) / (naDitherMax + 2.0)); \
            }

        #if defined(LIL_FEATURE_DISTANCE_FADE) && defined(LIL_PASS_SHADOWCASTER_INCLUDED)
            #define OVERRIDE_DITHER \
                if (_UseDither == 1) \
                { \
                    if (LIL_MATRIX_P._m33 == 0.0) lilDistanceFadeAlphaOnly(fd); \
                    NA_EVAL_IGN_DITHER(fd.col.a) \
                }
        #elif defined(LIL_FEATURE_DISTANCE_FADE)
            #define OVERRIDE_DITHER \
                if (_UseDither == 1) \
                { \
                    lilDistanceFadeAlphaOnly(fd); \
                    NA_EVAL_IGN_DITHER(fd.col.a) \
                }
        #else
            #define OVERRIDE_DITHER \
                if (_UseDither == 1) \
                { \
                    NA_EVAL_IGN_DITHER(fd.col.a) \
                }
        #endif
    #else
        #define OVERRIDE_DITHER
    #endif
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Hook 0: BRP ShadowCaster / _CameraDepthTexture NaN Guard
//------------------------------------------------------------------------------------------------------------------------------
#if defined(LIL_PASS_SHADOWCASTER) && defined(LIL_BRP) && !(defined(SHADOWS_CUBE) && !defined(SHADOWS_CUBE_IN_DEPTH_TEX))
    float4 naSafeClipSpaceShadowCasterPos(float4 positionOS, float3 normalOS, float bias)
    {
        #if defined(SHADOWS_DEPTH)
            if (LIL_MATRIX_P._m33 == 0.0) bias = 0.0;
        #endif
        float4 positionWS = mul(unity_ObjectToWorld, float4(positionOS.xyz, 1.0));
        float3 rawL = UnityWorldSpaceLightDir(positionWS.xyz);
        float lenSqL = dot(rawL, rawL);
        if (lenSqL > 1e-8)
        {
            float3 L = rawL * rsqrt(lenSqL);
            if (bias != 0.0)
            {
                positionWS.xyz -= L * bias;
            }
            if (unity_LightShadowBias.z != 0.0)
            {
                float3 normalWS = UnityObjectToWorldNormal(normalOS);
                float shadowCos = dot(normalWS, L);
                float shadowSine = sqrt(saturate(1.0 - shadowCos * shadowCos));
                float normalBias = unity_LightShadowBias.z * shadowSine;
                positionWS.xyz -= normalWS * normalBias;
            }
        }
        return mul(UNITY_MATRIX_VP, positionWS);
    }
    #undef LIL_TRANSFER_SHADOW_CASTER
    #define LIL_TRANSFER_SHADOW_CASTER(v,o) \
        o.positionCS = naSafeClipSpaceShadowCasterPos(v.positionOS, v.normalOS, _lilShadowCasterBias); \
        o.positionCS = UnityApplyLinearShadowBias(o.positionCS)
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Shared ForwardAdd Distance vs Shadow Attenuation Separation (applies to BOTH Main Body AND Outline passes!)
// Guarantees Translucent Distance-Through mode (_NaAddLightMode = 1) bypasses cast shadows on body AND outline identically.
//------------------------------------------------------------------------------------------------------------------------------
#if (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD)) && defined(LIL_PASS_FORWARDADD)
    #define BEFORE_UNPACK_V2F \
        float naAddDistAtten = 1.0; \
        float naAddShadowAtten = 1.0;

    #if defined(LIL_BRP)
        #undef LIL_LIGHT_ATTENUATION
        #if defined(SPOT) && defined(SHADOWS_DEPTH)
            #if defined(LIL_OUTLINE)
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    LIL_TRANSFER_SHADOW(fd,fd.uv1,brpShadowCoords) \
                    naAddDistAtten = (brpShadowCoords._LightCoord.z > 0) * UnitySpotCookie(brpShadowCoords._LightCoord) * UnitySpotAttenuate(brpShadowCoords._LightCoord.xyz); \
                    naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : UNITY_SHADOW_ATTENUATION(brpShadowCoords, i.positionWS); \
                    atten = naAddDistAtten * naAddShadowAtten
            #else
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    LIL_TRANSFER_SHADOW(fd,fd.uv1,brpShadowCoords) \
                    naAddDistAtten = (brpShadowCoords._LightCoord.z > 0) * UnitySpotCookie(brpShadowCoords._LightCoord) * UnitySpotAttenuate(brpShadowCoords._LightCoord.xyz); \
                    if (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) { naAddShadowAtten = 1.0; } \
                    else { float naOrigSpotShad = UNITY_SHADOW_ATTENUATION(brpShadowCoords, i.positionWS); naAddShadowAtten = (_NaSoftShadowMode > 0.5) ? naSampleSpotSoftShadow(brpShadowCoords._ShadowCoord, i.positionCS, i.positionWS, fd.uv1, naOrigSpotShad) : naOrigSpotShad; } \
                    atten = naAddDistAtten * naAddShadowAtten
            #endif
        #elif defined(POINT) && defined(SHADOWS_CUBE)
            #if defined(LIL_OUTLINE)
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    brpShadowCoords._ShadowCoord.xyz = i.positionWS.xyz - _LightPositionRange.xyz; \
                    naAddDistAtten = tex2D(_LightTexture0, dot(brpShadowCoords._LightCoord, brpShadowCoords._LightCoord).rr).r; \
                    naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : UNITY_SHADOW_ATTENUATION(brpShadowCoords, i.positionWS); \
                    atten = naAddDistAtten * naAddShadowAtten
            #else
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    brpShadowCoords._ShadowCoord.xyz = i.positionWS.xyz - _LightPositionRange.xyz; \
                    naAddDistAtten = tex2D(_LightTexture0, dot(brpShadowCoords._LightCoord, brpShadowCoords._LightCoord).rr).r; \
                    if (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) { naAddShadowAtten = 1.0; } \
                    else { float naOrigPtShad = UNITY_SHADOW_ATTENUATION(brpShadowCoords, i.positionWS); naAddShadowAtten = (_NaSoftShadowMode > 0.5) ? naSamplePointSoftShadow(brpShadowCoords._ShadowCoord.xyz, i.positionCS, i.positionWS, fd.uv1, naOrigPtShad) : naOrigPtShad; } \
                    atten = naAddDistAtten * naAddShadowAtten
            #endif
        #elif defined(POINT_COOKIE) && defined(SHADOWS_CUBE)
            #if defined(LIL_OUTLINE)
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    brpShadowCoords._ShadowCoord.xyz = i.positionWS.xyz - _LightPositionRange.xyz; \
                    naAddDistAtten = tex2D(_LightTextureB0, dot(brpShadowCoords._LightCoord, brpShadowCoords._LightCoord).rr).r * texCUBE(_LightTexture0, brpShadowCoords._LightCoord).w; \
                    naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : UNITY_SHADOW_ATTENUATION(brpShadowCoords, i.positionWS); \
                    atten = naAddDistAtten * naAddShadowAtten
            #else
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    brpShadowCoords._ShadowCoord.xyz = i.positionWS.xyz - _LightPositionRange.xyz; \
                    naAddDistAtten = tex2D(_LightTextureB0, dot(brpShadowCoords._LightCoord, brpShadowCoords._LightCoord).rr).r * texCUBE(_LightTexture0, brpShadowCoords._LightCoord).w; \
                    if (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) { naAddShadowAtten = 1.0; } \
                    else { float naOrigPtCShad = UNITY_SHADOW_ATTENUATION(brpShadowCoords, i.positionWS); naAddShadowAtten = (_NaSoftShadowMode > 0.5) ? naSamplePointSoftShadow(brpShadowCoords._ShadowCoord.xyz, i.positionCS, i.positionWS, fd.uv1, naOrigPtCShad) : naOrigPtCShad; } \
                    atten = naAddDistAtten * naAddShadowAtten
            #endif
        #elif defined(DIRECTIONAL)
            #define LIL_LIGHT_ATTENUATION(atten,i) \
                BRPShadowCoords brpShadowCoords; \
                brpShadowCoords.pos = i.positionCS; \
                LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                LIL_TRANSFER_SHADOW(fd,fd.uv1,brpShadowCoords) \
                UNITY_LIGHT_ATTENUATION(attenuationOrig, brpShadowCoords, i.positionWS); \
                naAddDistAtten = 1.0; \
                naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : attenuationOrig; \
                atten = naAddShadowAtten
        #else
            #define LIL_LIGHT_ATTENUATION(atten,i) \
                BRPShadowCoords brpShadowCoords; \
                brpShadowCoords.pos = i.positionCS; \
                LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                LIL_TRANSFER_SHADOW(fd,fd.uv1,brpShadowCoords) \
                UNITY_LIGHT_ATTENUATION(attenuationOrig, brpShadowCoords, i.positionWS); \
                naAddDistAtten = attenuationOrig; \
                naAddShadowAtten = 1.0; \
                atten = attenuationOrig
        #endif
    #endif
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Hook O: Light-Responsive Colored Dynamic Outline + Punctual Multi-Light Illumination (LIL_OUTLINE pass only)
//------------------------------------------------------------------------------------------------------------------------------
#if defined(LIL_BRP) && defined(VERTEXLIGHT_ON)
    #define NA_VERT_HAS_VLIGHTS 1.0
#else
    #define NA_VERT_HAS_VLIGHTS 0.0
#endif

#if defined(LIL_OUTLINE) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD))
    #define LIL_CUSTOM_V2F_MEMBER(id0,id1,id2,id3,id4,id5,id6,id7) \
        float naHasVertexLights : TEXCOORD##id0;
    #define LIL_CUSTOM_VERT_COPY \
        LIL_V2F_OUT_BASE.naHasVertexLights = NA_VERT_HAS_VLIGHTS;
    #if !defined(LIL_PASS_FORWARDADD) && defined(LIL_BRP)
        #undef LIL_ADDITIONAL_LIGHT_STRENGTH
        #define LIL_ADDITIONAL_LIGHT_STRENGTH ((_NaUseMultiLight > 0.5 && _NaAddLightVertexPerPixel > 0.5 && _NaUseColoredOutline > 0.5) ? 0.0 : _VertexLightStrength)
    #endif
    #if !defined(LIL_PASS_FORWARDADD)
        #define OVERRIDE_OUTLINE_COLOR \
            naInjectVRCLVBaseLighting(fd); \
            LIL_GET_OUTLINE_TEX \
            LIL_APPLY_OUTLINE_TONECORRECTION \
            LIL_APPLY_OUTLINE_COLOR \
            naApplyColoredOutline(fd); \
            if (_NaUseMultiLight > 0.5 && _NaAddLightVertexPerPixel > 0.5 && _NaUseColoredOutline > 0.5) { fd.addLightColor = float3(0.0, 0.0, 0.0); }
        #define BEFORE_FOG \
            naApplyOutlineVertexLightsForwardBase(fd, input.naHasVertexLights);
    #else
        #define OVERRIDE_OUTLINE_COLOR \
            LIL_GET_OUTLINE_TEX \
            LIL_APPLY_OUTLINE_TONECORRECTION \
            LIL_APPLY_OUTLINE_COLOR \
            naApplyColoredOutline(fd);
        #define BEFORE_FOG \
            naApplyOutlineMultiLightForwardAdd(fd, naAddDistAtten, naAddShadowAtten);
    #endif
#endif

#if (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD)) && !defined(LIL_OUTLINE)

//------------------------------------------------------------------------------------------------------------------------------
// Hook V: Dedicated UV7 Octahedral Tangent-Space Spherical Normal Decoder (Vertex Shader -> World Space)
//------------------------------------------------------------------------------------------------------------------------------
float4 naDecodeHairBakedNormalWS(float2 uv7, float3 normalWS, float3 tangentWS, float3 bitangentWS)
{
    float hasBaked = (uv7.x > 0.5 && uv7.y > 0.5 && uv7.x < 3.5 && uv7.y < 3.5) ? 1.0 : 0.0;
    if (hasBaked < 0.5)
    {
        return float4(0.0, 1.0, 0.0, 0.0);
    }

    float2 oct = clamp(uv7 - 2.0, -1.0, 1.0);
    float3 nTS = float3(oct.x, oct.y, 1.0 - abs(oct.x) - abs(oct.y));
    if (nTS.z < 0.0)
    {
        float2 signNotZero = float2(nTS.x >= 0.0 ? 1.0 : -1.0, nTS.y >= 0.0 ? 1.0 : -1.0);
        nTS.xy = (1.0 - abs(nTS.yx)) * signNotZero;
    }
    nTS = naSafeNormalize(nTS, float3(0.0, 0.0, 1.0));

    float3 sN = naSafeNormalize(normalWS, float3(0.0, 1.0, 0.0));
    float3 sT = naSafeNormalize(tangentWS, float3(1.0, 0.0, 0.0));
    float3 sB = naSafeNormalize(bitangentWS, float3(0.0, 0.0, 1.0));
    float3 worldBaked = naSafeNormalize(nTS.x * sT + nTS.y * sB + nTS.z * sN, sN);
    return float4(worldBaked, 1.0);
}

#define LIL_CUSTOM_V2F_MEMBER(id0,id1,id2,id3,id4,id5,id6,id7) \
    float4 naHairBakedData : TEXCOORD##id0; \
    float  naHasVertexLights : TEXCOORD##id1;

#define LIL_CUSTOM_VERT_COPY \
    LIL_V2F_OUT_BASE.naHairBakedData = naDecodeHairBakedNormalWS(input.uv7, vertexNormalInput.normalWS, vertexNormalInput.tangentWS, vertexNormalInput.bitangentWS); \
    LIL_V2F_OUT_BASE.naHasVertexLights = NA_VERT_HAS_VLIGHTS;

//------------------------------------------------------------------------------------------------------------------------------
// Hook 1: ForwardBase Directional Soft Shadow (16-tap Bilateral Vogel)
// Note: ForwardAdd decoupled distance/shadow attenuation is defined above for BOTH Body and Outline passes.
//------------------------------------------------------------------------------------------------------------------------------
#if defined(LIL_BRP)
    #if defined(LIL_USE_SHADOW) && !defined(LIL_PASS_FORWARDADD) && defined(SHADOWS_SCREEN) && !defined(UNITY_NO_SCREENSPACE_SHADOWS)
        #undef LIL_LIGHT_ATTENUATION
        #define LIL_LIGHT_ATTENUATION(atten,i) \
            BRPShadowCoords brpShadowCoords; \
            brpShadowCoords.pos = i.positionCS; \
            brpShadowCoords._ShadowCoord = i._ShadowCoord; \
            UNITY_LIGHT_ATTENUATION(attenuationOrig, brpShadowCoords, i.positionWS); \
            atten = naSampleDirectionalSoftShadow(i._ShadowCoord, i.positionCS, i.positionWS, attenuationOrig)
    #endif
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Hook 2: ForwardBase Stockings Albedo + 4-Vertex-Light Isolation -> Fusion Ramp -> Cast Shadow v4 -> SSCS -> GI -> 4VL Per-Pixel
//------------------------------------------------------------------------------------------------------------------------------
#if defined(LIL_FEATURE_MAIN2ND)
    #define NA_GET_DECAL2ND color2nd
#else
    #define NA_GET_DECAL2ND float4(0.0, 0.0, 0.0, 0.0)
#endif
#if defined(LIL_FEATURE_MAIN3RD)
    #define NA_GET_DECAL3RD color3rd
#else
    #define NA_GET_DECAL3RD float4(0.0, 0.0, 0.0, 0.0)
#endif

#if !defined(LIL_PASS_FORWARDADD)
    #if defined(LIL_BRP)
        // Silence stock lilToon's flat directionless vertex-light addition inside LIL_CALC_MAINLIGHT (VS) & LIL_GET_ADDITIONALLIGHT
        // whenever NaToon's per-pixel 4-Vertex-Light directional engine is enabled (eliminates white-fog double-addition!).
        #undef LIL_ADDITIONAL_LIGHT_STRENGTH
        #define LIL_ADDITIONAL_LIGHT_STRENGTH ((_NaUseMultiLight > 0.5 && _NaAddLightVertexPerPixel > 0.5) ? 0.0 : _VertexLightStrength)
    #endif

    #if defined(LIL_USE_SHADOW)
        #define BEFORE_SHADOW \
            NaVRCLVCache naLvCache; \
            naInjectVRCLVBaseLightingCached(fd, naLvCache); \
            float naSoftCastAtten = fd.attenuation; \
            fd.attenuation = 1.0; \
            naApplyStockingsAlbedo(fd); \
            if (_NaUseMultiLight > 0.5 && _NaAddLightVertexPerPixel > 0.5) { fd.addLightColor = float3(0.0, 0.0, 0.0); }
        #define BEFORE_RIMSHADE \
            float naUnlitDecalMask = naGetUnlitDecalMask(NA_GET_DECAL2ND, NA_GET_DECAL3RD); \
            float naUnlitKeep = saturate(1.0 - naUnlitDecalMask) * (1.0 - saturate(_AsUnlit)); \
            NaGIData naGI = naGatherRealtimeGI(fd, naLvCache); \
            float naSSCSFactor = naComputeSSCS(fd, fd.origL, naGI.active, naGI.dominantDirWS, naGI.directionality, input.naHasVertexLights); \
            naApplyFusionShadowRamp(fd, naGI.active, naGI.L0, naGI.dominantColor, naGI.worldMatched * naGI.bakedOnlyRatio, NA_GET_DECAL2ND, NA_GET_DECAL3RD); \
            float3 naCleanUnlitDecalCol = fd.col.rgb; \
            naApplySoftShadowPostShadow(fd, naSoftCastAtten, fd.origL, naUnlitKeep); \
            naApplySSCSPostShadow(fd, naSSCSFactor, naUnlitKeep); \
            naApplyRealtimeGIPostShadow(fd, naGI, naUnlitKeep); \
            naApplyHeightGradient(fd, naUnlitKeep); \
            naApplyXToonBacklightAtmo(fd, naUnlitKeep); \
            if (naUnlitDecalMask > 0.001) { fd.col.rgb = lerp(fd.col.rgb, naCleanUnlitDecalCol, naUnlitDecalMask); } \
            naApplyVertexLightsPerPixel(fd, input.naHasVertexLights, NA_GET_DECAL2ND, NA_GET_DECAL3RD);
        #define BEFORE_BACKLIGHT \
            fd.attenuation = naSoftCastAtten;
    #else
        #define BEFORE_SHADOW \
            NaVRCLVCache naLvCache; \
            naInjectVRCLVBaseLightingCached(fd, naLvCache); \
            naApplyStockingsAlbedo(fd); \
            if (_NaUseMultiLight > 0.5 && _NaAddLightVertexPerPixel > 0.5) { fd.addLightColor = float3(0.0, 0.0, 0.0); }
        #define BEFORE_RIMSHADE \
            float naUnlitDecalMask = naGetUnlitDecalMask(NA_GET_DECAL2ND, NA_GET_DECAL3RD); \
            float naUnlitKeep = saturate(1.0 - naUnlitDecalMask) * (1.0 - saturate(_AsUnlit)); \
            NaGIData naGI = naGatherRealtimeGI(fd, naLvCache); \
            float naSSCSFactor = naComputeSSCS(fd, fd.origL, naGI.active, naGI.dominantDirWS, naGI.directionality, input.naHasVertexLights); \
            naApplyFusionShadowRamp(fd, naGI.active, naGI.L0, naGI.dominantColor, naGI.worldMatched * naGI.bakedOnlyRatio, NA_GET_DECAL2ND, NA_GET_DECAL3RD); \
            float3 naCleanUnlitDecalCol = fd.col.rgb; \
            naApplySSCSPostShadow(fd, naSSCSFactor, naUnlitKeep); \
            naApplyRealtimeGIPostShadow(fd, naGI, naUnlitKeep); \
            naApplyHeightGradient(fd, naUnlitKeep); \
            naApplyXToonBacklightAtmo(fd, naUnlitKeep); \
            if (naUnlitDecalMask > 0.001) { fd.col.rgb = lerp(fd.col.rgb, naCleanUnlitDecalCol, naUnlitDecalMask); } \
            naApplyVertexLightsPerPixel(fd, input.naHasVertexLights, NA_GET_DECAL2ND, NA_GET_DECAL3RD);
    #endif
#else
    #define BEFORE_SHADOW \
        naApplyStockingsAlbedo(fd);
    #define BEFORE_RIMSHADE \
        float naAddUnlitKeep = saturate(1.0 - naGetUnlitDecalMask(NA_GET_DECAL2ND, NA_GET_DECAL3RD)) * (1.0 - saturate(_AsUnlit)); \
        naApplyMultiLightForwardAdd(fd, naAddDistAtten, naAddShadowAtten, NA_GET_DECAL2ND, NA_GET_DECAL3RD);
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Hook 3: Stylized Surface Specular Layer (Hair Kajiya-Kay + Dual-Color Metal MatCap + Stockings + Charlie Sheen Velvet + GGX + Skin Blush)
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD)
    #define BEFORE_REFLECTION \
        naApplyHairKajiyaKay(fd, input.naHairBakedData, naGI.active, naGI.dominantDirWS, naGI.dominantColor, naGI.directionality, input.naHasVertexLights, naUnlitKeep); \
        naApplyMetalMatCap(fd, naGI.active, naGI.dominantColor, naUnlitKeep); \
        naApplyStockingsSpecular(fd, naUnlitKeep); \
        naApplyCharlieSheen(fd, naGI.active, naGI.dominantDirWS, naGI.dominantColor, naGI.directionality, input.naHasVertexLights, naUnlitKeep); \
        naApplyCustomGGXSpecular(fd, naGI.active, naGI.dominantDirWS, naGI.dominantColor, naGI.directionality, naUnlitKeep); \
        naApplyIBLReflection(fd, naGI.active, naGI.L0, naGI.L1r, naGI.L1g, naGI.L1b, naUnlitKeep); \
        naApplyLTCGI(fd, naUnlitKeep); \
        naApplySkinRimSSS(fd, naUnlitKeep);
#else
    #define BEFORE_REFLECTION \
        naApplyHairKajiyaKay(fd, input.naHairBakedData, 0.0, float3(0.0, 1.0, 0.0), float3(0.0, 0.0, 0.0), 0.0, 0.0, naAddUnlitKeep); \
        naApplyMetalMatCap(fd, 0.0, float3(0.0, 0.0, 0.0), naAddUnlitKeep); \
        naApplyStockingsSpecular(fd, naAddUnlitKeep); \
        naApplyCharlieSheen(fd, 0.0, float3(0.0, 1.0, 0.0), float3(0.0, 0.0, 0.0), 0.0, 0.0, naAddUnlitKeep); \
        naApplyCustomGGXSpecular(fd, 0.0, float3(0.0, 1.0, 0.0), float3(0.0, 0.0, 0.0), 0.0, naAddUnlitKeep);
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Hook 4: Screen-Space Equal-Width Depth Rim Light & Hook 5: Per-Character GT Tonemap (BEFORE_BLEND_EMISSION preserves Bloom!)
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD)
    #define BEFORE_RIMLIGHT \
        naApplySSRim(fd, naGI.active, naGI.L0, naGI.L1r, naGI.L1g, naGI.L1b, naGI.dominantDirWS, naGI.directionality, naUnlitKeep);
    #define BEFORE_BLEND_EMISSION \
        naApplyGTTonemap(fd);
#endif

#endif // (UNITY_PASS_FORWARDBASE || UNITY_PASS_FORWARDADD) && !LIL_OUTLINE
