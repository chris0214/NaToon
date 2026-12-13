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
//   8. Highlight Bloom Guard / Filmic GT Tonemapping (BEFORE_EMISSION_1ST preserves both HDR emission layers)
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
#if defined(LIGHTMAP_ON) && (defined(SHADOWS_SHADOWMASK) || defined(SHADOWS_SCREEN))
    // Static lightmapped world props bind unity_Lightmap (+1), unity_ShadowMask (+1), and optionally unity_DynamicLightmap (+1);
    // reclaim hair-only anisotropy mask slots exclusively on LIGHTMAP_ON variants so CutoutOutline stays <=64 on D3D11!
    #if defined(LIL_FEATURE_AnisotropyScaleMask)
        #undef LIL_FEATURE_AnisotropyScaleMask
    #endif
    #if defined(LIL_FEATURE_AnisotropyShiftNoiseMask)
        #undef LIL_FEATURE_AnisotropyShiftNoiseMask
    #endif
    #if defined(DYNAMICLIGHTMAP_ON) && defined(LIL_FEATURE_AnisotropyTangentMap)
        #undef LIL_FEATURE_AnisotropyTangentMap
    #endif
#endif
#if defined(LIL_BRP) && defined(LIL_GET_ENVIRONMENT_REFLECTION)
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

        #if defined(LIL_FEATURE_DISTANCE_FADE) && defined(LIL_PASS_SHADOWCASTER)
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
                    float4 naSpotCoord = mul(unity_WorldToShadow[0], float4(i.positionWS.xyz, 1.0)); \
                    naAddDistAtten = (brpShadowCoords._LightCoord.z > 0) * UnitySpotCookie(brpShadowCoords._LightCoord) * UnitySpotAttenuate(brpShadowCoords._LightCoord.xyz); \
                    naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : naMixForwardAddRealtimeAndBaked(UnitySampleShadowmap(naSpotCoord), i.positionWS, fd.uv1); \
                    atten = naAddDistAtten * naAddShadowAtten
            #else
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    float4 naSpotCoord = mul(unity_WorldToShadow[0], float4(i.positionWS.xyz, 1.0)); \
                    naAddDistAtten = (brpShadowCoords._LightCoord.z > 0) * UnitySpotCookie(brpShadowCoords._LightCoord) * UnitySpotAttenuate(brpShadowCoords._LightCoord.xyz); \
                    if (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) { naAddShadowAtten = 1.0; } \
                    else { float naOrigSpotShad = naMixForwardAddRealtimeAndBaked(UnitySampleShadowmap(naSpotCoord), i.positionWS, fd.uv1); naAddShadowAtten = (_NaSoftShadowMode > 0.5) ? naSampleSpotSoftShadow(naSpotCoord, i.positionCS, i.positionWS, fd.uv1, naOrigSpotShad) : naOrigSpotShad; } \
                    atten = naAddDistAtten * naAddShadowAtten
            #endif
        #elif defined(POINT) && defined(SHADOWS_CUBE)
            #if defined(LIL_OUTLINE)
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    float3 naPtVec = i.positionWS.xyz - _LightPositionRange.xyz; \
                    naAddDistAtten = tex2D(_LightTexture0, dot(brpShadowCoords._LightCoord, brpShadowCoords._LightCoord).rr).r; \
                    naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : naMixForwardAddRealtimeAndBaked(UnitySampleShadowmap(naPtVec), i.positionWS, fd.uv1); \
                    atten = naAddDistAtten * naAddShadowAtten
            #else
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    float3 naPtVec = i.positionWS.xyz - _LightPositionRange.xyz; \
                    naAddDistAtten = tex2D(_LightTexture0, dot(brpShadowCoords._LightCoord, brpShadowCoords._LightCoord).rr).r; \
                    if (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) { naAddShadowAtten = 1.0; } \
                    else { float naOrigPtShad = naMixForwardAddRealtimeAndBaked(UnitySampleShadowmap(naPtVec), i.positionWS, fd.uv1); naAddShadowAtten = (_NaSoftShadowMode > 0.5) ? naSamplePointSoftShadow(naPtVec, i.positionCS, i.positionWS, fd.uv1, naOrigPtShad) : naOrigPtShad; } \
                    atten = naAddDistAtten * naAddShadowAtten
            #endif
        #elif defined(POINT_COOKIE) && defined(SHADOWS_CUBE)
            #if defined(LIL_OUTLINE)
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    float3 naPtCVec = i.positionWS.xyz - _LightPositionRange.xyz; \
                    naAddDistAtten = tex2D(_LightTextureB0, dot(brpShadowCoords._LightCoord, brpShadowCoords._LightCoord).rr).r * texCUBE(_LightTexture0, brpShadowCoords._LightCoord).w; \
                    naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : naMixForwardAddRealtimeAndBaked(UnitySampleShadowmap(naPtCVec), i.positionWS, fd.uv1); \
                    atten = naAddDistAtten * naAddShadowAtten
            #else
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    float3 naPtCVec = i.positionWS.xyz - _LightPositionRange.xyz; \
                    naAddDistAtten = tex2D(_LightTextureB0, dot(brpShadowCoords._LightCoord, brpShadowCoords._LightCoord).rr).r * texCUBE(_LightTexture0, brpShadowCoords._LightCoord).w; \
                    if (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) { naAddShadowAtten = 1.0; } \
                    else { float naOrigPtCShad = naMixForwardAddRealtimeAndBaked(UnitySampleShadowmap(naPtCVec), i.positionWS, fd.uv1); naAddShadowAtten = (_NaSoftShadowMode > 0.5) ? naSamplePointSoftShadow(naPtCVec, i.positionCS, i.positionWS, fd.uv1, naOrigPtCShad) : naOrigPtCShad; } \
                    atten = naAddDistAtten * naAddShadowAtten
            #endif
        #elif defined(DIRECTIONAL) || defined(DIRECTIONAL_COOKIE)
            #if defined(DIRECTIONAL_COOKIE)
                #define NA_FA_DIR_COOKIE(i) \
                    BRPShadowCoords brpShadowCoords; \
                    brpShadowCoords.pos = i.positionCS; \
                    LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                    naAddDistAtten = tex2D(_LightTexture0, brpShadowCoords._LightCoord).w;
            #else
                #define NA_FA_DIR_COOKIE(i) \
                    naAddDistAtten = 1.0;
            #endif
            #if defined(SHADOWS_SCREEN) && !defined(UNITY_NO_SCREENSPACE_SHADOWS)
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    NA_FA_DIR_COOKIE(i) \
                    naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : naMixForwardAddRealtimeAndBaked(UNITY_SAMPLE_SCREEN_SHADOW(_ShadowMapTexture, float4(naClampStereoUV(naWorldToScreenUV(i.positionWS)), 0.0, 1.0)), i.positionWS, fd.uv1); \
                    atten = naAddDistAtten * naAddShadowAtten
            #elif defined(SHADOWS_SCREEN)
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    NA_FA_DIR_COOKIE(i) \
                    naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : naMixForwardAddRealtimeAndBaked(unitySampleShadow(mul(unity_WorldToShadow[0], unityShadowCoord4(i.positionWS, 1.0))), i.positionWS, fd.uv1); \
                    atten = naAddDistAtten * naAddShadowAtten
            #else
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    NA_FA_DIR_COOKIE(i) \
                    naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : naSampleForwardAddBakedOcclusion(fd.uv1, i.positionWS); \
                    atten = naAddDistAtten * naAddShadowAtten
            #endif
        #else
            #if defined(POINT)
                #define NA_FA_DIST_ATTEN(coords) tex2D(_LightTexture0, dot(coords._LightCoord, coords._LightCoord).rr).r
            #elif defined(SPOT)
                #define NA_FA_DIST_ATTEN(coords) ((coords._LightCoord.z > 0) * UnitySpotCookie(coords._LightCoord) * UnitySpotAttenuate(coords._LightCoord.xyz))
            #elif defined(POINT_COOKIE)
                #define NA_FA_DIST_ATTEN(coords) (tex2D(_LightTextureB0, dot(coords._LightCoord, coords._LightCoord).rr).r * texCUBE(_LightTexture0, coords._LightCoord).w)
            #else
                #define NA_FA_DIST_ATTEN(coords) 1.0
            #endif
            #define LIL_LIGHT_ATTENUATION(atten,i) \
                BRPShadowCoords brpShadowCoords; \
                brpShadowCoords.pos = i.positionCS; \
                LIL_CALC_LIGHT_COORDS(brpShadowCoords,i) \
                naAddDistAtten = NA_FA_DIST_ATTEN(brpShadowCoords); \
                naAddShadowAtten = (_NaUseMultiLight > 0.5 && _NaAddLightMode > 0.5) ? 1.0 : naSampleForwardAddBakedOcclusion(fd.uv1, i.positionWS); \
                atten = naAddDistAtten * naAddShadowAtten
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
        #if defined(LIL_BRP) && defined(LIL_USE_SHADOW) && defined(SHADOWS_SCREEN)
            #undef LIL_LIGHT_ATTENUATION
            #if defined(LIGHTMAP_ON)
                // Static lightmapped outlines resolve Shadowmask/Subtractive once inside NA_RESOLVE_OUTLINE_WORLD_SHADOW (no duplicate shadow fetches!)
                #define LIL_LIGHT_ATTENUATION(atten,i) atten = 1.0
            #else
                // Dynamic outlines sample screen-space OR mobile native-depth directly from worldPos (0 unused unity_ShadowMask slots, immune to half-precision _ShadowCoord!)
                #define LIL_LIGHT_ATTENUATION(atten,i) \
                    atten = naSampleOutlineDirectionalShadow(i.positionWS)
            #endif
        #endif
        #if defined(LIL_BRP) && defined(LIGHTMAP_ON) && defined(LIGHTMAP_SHADOW_MIXING) && !defined(SHADOWS_SHADOWMASK)
            #define NA_RESOLVE_OUTLINE_WORLD_SHADOW \
                { float naOlSubRt = 1.0; naResolveStaticSubtractiveLighting(fd, naGetLiveVolumeDiffuseColor(naOlLvCache, fd.N), naOlSubRt); fd.attenuation = 1.0; }
            #define NA_APPLY_OUTLINE_COLOR_SHADOW LIL_APPLY_OUTLINE_COLOR
        #elif defined(LIL_USE_SHADOW) || defined(LIL_LIGHTMODE_SHADOWMASK) || (defined(LIL_LIGHTMODE_SUBTRACTIVE) && !defined(LIGHTMAP_ON)) || defined(NA_HAS_DYN_BAKED_OCC)
            #define NA_RESOLVE_OUTLINE_WORLD_SHADOW fd.attenuation = naResolveForwardBaseWorldShadow(fd.uv1, fd.positionWS, fd.attenuation);
            #if defined(LIL_FEATURE_SHADOW) && defined(LIL_FEATURE_RECEIVE_SHADOW)
                #define NA_OL_CUSTOM_OWNS ((_NaUseColoredOutline > 0.5) && _UseShadow && (_NaCastShadowRecv > 0.001) && (_NaOutlineLightResponse > 0.001))
            #else
                #define NA_OL_CUSTOM_OWNS false
            #endif
            #define NA_APPLY_OUTLINE_COLOR_SHADOW \
                { \
                    float2 naOlNvs = lilTransformDirWStoVSCenter(fd.N).xy; \
                    float2 naOlLvs = lilTransformDirWStoVSCenter(fd.L).xy; \
                    float naOlNvsLen = dot(naOlNvs, naOlNvs); \
                    float naOlLvsLen = dot(naOlLvs, naOlLvs); \
                    naOlNvs = (naOlNvsLen > 1e-8) ? (naOlNvs * rsqrt(naOlNvsLen)) : float2(0.0, 1.0); \
                    naOlLvs = (naOlLvsLen > 1e-8) ? (naOlLvs * rsqrt(naOlLvsLen)) : float2(0.0, 1.0); \
                    float naOlNdotL = dot(naOlNvs, naOlLvs) * 0.5 + 0.5; \
                    float3 naOlLitColor = _OutlineLitApplyTex ? fd.col.rgb * _OutlineLitColor.rgb : _OutlineLitColor.rgb; \
                    float naOlLitFactor = saturate(naOlNdotL * _OutlineLitScale + _OutlineLitOffset) * _OutlineLitColor.a; \
                    if (_OutlineLitShadowReceive && _OutlineEnableLighting > 0.001 && !NA_OL_CUSTOM_OWNS) naOlLitFactor *= lerp(1.0, fd.attenuation, saturate(_OutlineEnableLighting)); \
                    fd.col.rgb = lerp(fd.col.rgb * _OutlineColor.rgb, naOlLitColor, naOlLitFactor); \
                    fd.col.a *= _OutlineColor.a; \
                }
        #else
            #define NA_RESOLVE_OUTLINE_WORLD_SHADOW
            #define NA_APPLY_OUTLINE_COLOR_SHADOW LIL_APPLY_OUTLINE_COLOR
        #endif
        #define OVERRIDE_OUTLINE_COLOR \
            NaVRCLVCache naOlLvCache; \
            naInjectVRCLVBaseLightingCached(fd, naOlLvCache); \
            NA_RESOLVE_OUTLINE_WORLD_SHADOW \
            LIL_GET_OUTLINE_TEX \
            LIL_APPLY_OUTLINE_TONECORRECTION \
            NA_APPLY_OUTLINE_COLOR_SHADOW \
            naApplyColoredOutline(fd, naOlLvCache); \
            if (_NaUseMultiLight > 0.5 && _NaAddLightVertexPerPixel > 0.5 && _NaUseColoredOutline > 0.5) { fd.addLightColor = float3(0.0, 0.0, 0.0); }
        #define BEFORE_DISTANCE_FADE \
            naApplyOutlineVertexLightsForwardBase(fd, input.naHasVertexLights); \
            naApplyOutlineBloomGuard(fd);
    #else
        #define OVERRIDE_OUTLINE_COLOR \
            LIL_GET_OUTLINE_TEX \
            LIL_APPLY_OUTLINE_TONECORRECTION \
            LIL_APPLY_OUTLINE_COLOR \
            naApplyColoredOutline(fd, (NaVRCLVCache)0);
        #define BEFORE_DISTANCE_FADE \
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
// Hook 1: ForwardBase Directional Soft Shadow (16-tap Bilateral Vogel + Mobile Native-Depth + Unmixed Edge State)
// Note: ForwardAdd decoupled distance/shadow attenuation is defined above for BOTH Body and Outline passes.
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD)
    #define BEFORE_UNPACK_V2F \
        float naDirRtAtten = 1.0; \
        float naDirBakedOcc = 1.0; \
        float naDirRtFade = 0.0; \
        float naSubRtAtten = 1.0;
#endif

#if defined(LIL_BRP)
    #if defined(LIL_USE_SHADOW) && !defined(LIL_PASS_FORWARDADD) && defined(SHADOWS_SCREEN)
        #undef LIL_LIGHT_ATTENUATION
        #if defined(LIGHTMAP_ON)
            // Static lightmapped receivers resolve Shadowmask/Subtractive once inside BEFORE_SHADOW (no duplicate shadow fetches!)
            #define LIL_LIGHT_ATTENUATION(atten,i) \
                atten = 1.0
        #else
            // On !LIGHTMAP_ON dynamic avatars (both desktop screen-space AND mobile UNITY_NO_SCREENSPACE_SHADOWS):
            // bypass UNITY_LIGHT_ATTENUATION's unused unity_ShadowMask bind (-1 slot) and capture unmixed (rt, baked, fade) cleanly!
            #define LIL_LIGHT_ATTENUATION(atten,i) \
                atten = naSampleDirectionalSoftShadow(i._ShadowCoord, i.positionCS, i.positionWS, naDirRtAtten, naDirBakedOcc, naDirRtFade)
        #endif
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

    #if defined(LIL_BRP) && defined(LIGHTMAP_ON) && defined(LIGHTMAP_SHADOW_MIXING) && !defined(SHADOWS_SHADOWMASK)
        // Static Subtractive: preserve true baked lightmap baseline, keep live VRC Light Volumes WITHOUT adding baked sun back,
        // clear naLvCache.worldMatched so post-shadow Soft-Toe GI cannot lift baked/realtime-subtracted shadows back above finalLm,
        // and subtract ONLY realtime-occluded direct sun when SHADOWS_SCREEN is active!
        #define BEFORE_SHADOW \
            NaVRCLVCache naLvCache; \
            naInjectVRCLVBaseLightingCached(fd, naLvCache); \
            naResolveStaticSubtractiveLighting(fd, naGetLiveVolumeDiffuseColor(naLvCache, fd.N), naSubRtAtten); \
            naLvCache.worldMatched = 0.0; \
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
            fd.shadowmix = min(fd.shadowmix, naSubRtAtten); \
            naApplySSCSPostShadow(fd, naSSCSFactor, naUnlitKeep); \
            naApplyRealtimeGIPostShadow(fd, naGI, naUnlitKeep, naSubRtAtten); \
            naApplyHeightGradient(fd, naUnlitKeep); \
            if (naUnlitDecalMask > 0.001) { fd.col.rgb = lerp(fd.col.rgb, naCleanUnlitDecalCol, naUnlitDecalMask); } \
            naApplyVertexLightsPerPixel(fd, input.naHasVertexLights, NA_GET_DECAL2ND, NA_GET_DECAL3RD);
        #define BEFORE_BACKLIGHT \
            fd.attenuation = naSubRtAtten;
    #elif defined(LIL_USE_SHADOW) || defined(LIL_LIGHTMODE_SHADOWMASK) || (defined(LIL_LIGHTMODE_SUBTRACTIVE) && !defined(LIGHTMAP_ON)) || defined(NA_HAS_DYN_BAKED_OCC)
        #if defined(LIL_BRP) && !defined(LIGHTMAP_ON) && !defined(LIL_USE_SHADOW) && !defined(LIL_LIGHTMODE_SHADOWMASK) && (defined(LIL_LIGHTMODE_SUBTRACTIVE) || defined(NA_HAS_DYN_BAKED_OCC)) && defined(LIL_FEATURE_SHADOW) && defined(LIL_FEATURE_RECEIVE_SHADOW)
            // Baked-only dynamic Subtractive & Distance Shadowmask LPPV/Instanced (e.g. Queue 3000 Transparent):
            // stock lilGetShading ignores fd.attenuation when neither LIL_USE_SHADOW nor LIL_LIGHTMODE_SHADOWMASK is defined ->
            // apply stock _ShadowReceive diffuse (honoring _ShadowColorTex too!) & fd.shadowmix cleanly ONLY when NaToon's custom cast-shadow pass is disabled!
            #if defined(LIL_FEATURE_ShadowColorTex)
                #define NA_STOCK_SUB_TEX(texVar) texVar = LIL_SAMPLE_2D(_ShadowColorTex, sampler_MainTex, fd.uvMain);
            #else
                #define NA_STOCK_SUB_TEX(texVar)
            #endif
            #define NA_APPLY_STOCK_DYN_BAKED_OCC \
                if (!naCustomCastOwns && _UseShadow && naSoftCastAtten < 0.999) \
                { \
                    float naSubMask = naGetShadowExclusionWeight(fd.uvMain); \
                    float naSubCalc = saturate(naSoftCastAtten + distance(fd.L, fd.origL)); \
                    float naSubGate = lerp(1.0, naSubCalc, saturate(_ShadowReceive)); \
                    float naSubMix = saturate((1.0 - naSubGate) * saturate(_ShadowStrength) * naSubMask * naUnlitKeep); \
                    float4 naSubTex = float4(0.0, 0.0, 0.0, 0.0); \
                    NA_STOCK_SUB_TEX(naSubTex) \
                    float3 naSubAlbedo = lerp(fd.albedo, naSubTex.rgb, naSubTex.a) * _ShadowColor.rgb; \
                    float3 naSubCol = min(naSubAlbedo * fd.lightColor, fd.col.rgb); \
                    fd.col.rgb = lerp(fd.col.rgb, naSubCol, naSubMix); \
                    fd.shadowmix = min(fd.shadowmix, lerp(1.0, naSubGate, naSubMask)); \
                }
        #else
            #define NA_APPLY_STOCK_DYN_BAKED_OCC
        #endif
        #define BEFORE_SHADOW \
            NaVRCLVCache naLvCache; \
            naInjectVRCLVBaseLightingCached(fd, naLvCache); \
            float naSoftCastAtten = naResolveForwardBaseWorldShadow(fd.uv1, fd.positionWS, fd.attenuation); \
            bool naCustomCastOwns = (_NaCastShadowRecv > 0.001); \
            fd.attenuation = naCustomCastOwns ? 1.0 : naSoftCastAtten; \
            naApplyStockingsAlbedo(fd); \
            if (_NaUseMultiLight > 0.5 && _NaAddLightVertexPerPixel > 0.5) { fd.addLightColor = float3(0.0, 0.0, 0.0); }
        #define BEFORE_RIMSHADE \
            float naUnlitDecalMask = naGetUnlitDecalMask(NA_GET_DECAL2ND, NA_GET_DECAL3RD); \
            float naUnlitKeep = saturate(1.0 - naUnlitDecalMask) * (1.0 - saturate(_AsUnlit)); \
            NA_APPLY_STOCK_DYN_BAKED_OCC \
            NaGIData naGI = naGatherRealtimeGI(fd, naLvCache); \
            float naSSCSFactor = naComputeSSCS(fd, fd.origL, naGI.active, naGI.dominantDirWS, naGI.directionality, input.naHasVertexLights); \
            naApplyFusionShadowRamp(fd, naGI.active, naGI.L0, naGI.dominantColor, naGI.worldMatched * naGI.bakedOnlyRatio, NA_GET_DECAL2ND, NA_GET_DECAL3RD); \
            float3 naCleanUnlitDecalCol = fd.col.rgb; \
            float4 naCastEnv = 0.0; \
            if (naSoftCastAtten < 0.999 && naUnlitKeep > 0.001 && naCustomCastOwns && _UseShadow) \
                naCastEnv = naGetCastShadowEnvironment(fd.positionWS, naLvCache); \
            naApplySoftShadowPostShadow(fd, naSoftCastAtten, naDirRtAtten, naDirBakedOcc, naDirRtFade, fd.origL, naUnlitKeep, naCastEnv.w, naCastEnv.rgb); \
            naApplySSCSPostShadow(fd, naSSCSFactor, naUnlitKeep); \
            naApplyRealtimeGIPostShadow(fd, naGI, naUnlitKeep, naSoftCastAtten); \
            naApplyHeightGradient(fd, naUnlitKeep); \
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
            naApplyRealtimeGIPostShadow(fd, naGI, naUnlitKeep, 1.0); \
            naApplyHeightGradient(fd, naUnlitKeep); \
            if (naUnlitDecalMask > 0.001) { fd.col.rgb = lerp(fd.col.rgb, naCleanUnlitDecalCol, naUnlitDecalMask); } \
            naApplyVertexLightsPerPixel(fd, input.naHasVertexLights, NA_GET_DECAL2ND, NA_GET_DECAL3RD);
    #endif

    // Baked-only dynamic Subtractive & Distance Shadowmask LPPV/Instanced: stock lilBacklight omits both -> preserve _BacklightReceiveShadow cleanly!
    #if defined(LIL_BRP) && !defined(LIL_USE_SHADOW) && !defined(LIL_LIGHTMODE_SHADOWMASK) && !defined(LIGHTMAP_ON) && (defined(LIL_LIGHTMODE_SUBTRACTIVE) || defined(NA_HAS_DYN_BAKED_OCC)) && defined(LIL_FEATURE_BACKLIGHT) && !defined(LIL_LITE) && !defined(LIL_GEM)
        #if defined(LIL_FEATURE_NORMAL_1ST) || defined(LIL_FEATURE_NORMAL_2ND)
            #define NA_BL_NORMAL(nVar) nVar = lerp(fd.origN, fd.N, _BacklightNormalStrength);
        #else
            #define NA_BL_NORMAL(nVar)
        #endif
        #if defined(LIL_FEATURE_BacklightColorTex)
            #define NA_BL_TEX(colVar) colVar *= LIL_SAMPLE_2D_ST(_BacklightColorTex, sampler_MainTex, fd.uvMain);
        #else
            #define NA_BL_TEX(colVar)
        #endif
        #define OVERRIDE_BACKLIGHT \
            if (_UseBacklight) \
            { \
                float3 naBlN = fd.N; \
                NA_BL_NORMAL(naBlN) \
                float4 naBlCol = _BacklightColor; \
                NA_BL_TEX(naBlCol) \
                float naBlFac = pow(saturate(-fd.hl * 0.5 + 0.5), _BacklightDirectivity); \
                float naBlLN = dot(normalize(-fd.headV * _BacklightViewStrength + fd.L), naBlN) * 0.5 + 0.5; \
                if (_BacklightReceiveShadow) naBlLN *= saturate(fd.attenuation + distance(fd.L, fd.origL)); \
                naBlLN = lilTooningScale(_AAStrength, naBlLN, _BacklightBorder, _BacklightBlur); \
                float naBl = (fd.facing < (_BacklightBackfaceMask - 1.0)) ? 0.0 : saturate(naBlFac * naBlLN); \
                naBlCol.rgb = lerp(naBlCol.rgb, naBlCol.rgb * fd.albedo, _BacklightMainStrength); \
                fd.col.rgb += naBl * naBlCol.a * naBlCol.rgb * fd.lightColor; \
            }
    #endif

    // Baked-only Shadowmask / dynamic Subtractive / Distance Shadowmask LPPV: stock lilReflection hardcodes specular attenuation=1.0 without SHADOWS_SCREEN ->
    // honor fd.shadowmix cleanly so baked Shadowmask roofs suppress stock sun specular highlights identically to realtime shadows!
    #if defined(LIL_BRP) && !defined(SHADOWS_SCREEN) && (defined(LIL_LIGHTMODE_SHADOWMASK) || (!defined(LIGHTMAP_ON) && (defined(LIL_LIGHTMODE_SUBTRACTIVE) || defined(NA_HAS_DYN_BAKED_OCC)))) && defined(LIL_FEATURE_REFLECTION) && !defined(LIL_LITE) && !defined(LIL_GEM)
        #if defined(LIL_FEATURE_SmoothnessTex)
            #define NA_REFL_SMOOTH_TEX fd.smoothness *= LIL_SAMPLE_2D_ST(_SmoothnessTex, sampler_MainTex, fd.uvMain).r;
        #else
            #define NA_REFL_SMOOTH_TEX
        #endif
        #if !defined(LIL_REFRACTION_BLUR2)
            #define NA_REFL_CALC_ROUGH \
                fd.smoothness = _Smoothness; \
                NA_REFL_SMOOTH_TEX \
                GSAAForSmoothness(fd.smoothness, fd.N, _GSAAStrength); \
                fd.perceptualRoughness = fd.perceptualRoughness - fd.smoothness * fd.perceptualRoughness; \
                fd.roughness = fd.perceptualRoughness * fd.perceptualRoughness;
        #else
            #define NA_REFL_CALC_ROUGH
        #endif
        #if defined(LIL_FEATURE_MetallicGlossMap)
            #define NA_REFL_METAL_TEX(mVar) mVar *= LIL_SAMPLE_2D_ST(_MetallicGlossMap, sampler_MainTex, fd.uvMain).r;
        #else
            #define NA_REFL_METAL_TEX(mVar)
        #endif
        #if defined(LIL_FEATURE_ReflectionColorTex)
            #define NA_REFL_COL_TEX(cVar) cVar *= LIL_SAMPLE_2D_ST(_ReflectionColorTex, sampler_MainTex, fd.uvMain);
        #else
            #define NA_REFL_COL_TEX(cVar)
        #endif
        #if LIL_RENDER == 2 && !defined(LIL_REFRACTION)
            #define NA_REFL_TRANS_ALPHA(cVar) if (_ReflectionApplyTransparency) cVar.a *= fd.col.a;
        #else
            #define NA_REFL_TRANS_ALPHA(cVar)
        #endif
        #if defined(LIL_FEATURE_NORMAL_1ST) || defined(LIL_FEATURE_NORMAL_2ND)
            #define NA_REFL_ENV_NORMAL(nVar) nVar = lerp(fd.origN, fd.reflectionN, _ReflectionNormalStrength);
        #else
            #define NA_REFL_ENV_NORMAL(nVar)
        #endif
        #if defined(LIL_COLORSPACE_GAMMA)
            #define NA_REFL_SURF_RED (1.0 - 0.28 * fd.roughness * fd.perceptualRoughness)
        #else
            #define NA_REFL_SURF_RED (1.0 / (fd.roughness * fd.roughness + 1.0))
        #endif
        #if defined(LIL_REFRACTION)
            #define NA_REFL_ENV_APPLY(rVar, envVar, redVar, specVar, grazVar) \
                fd.col.rgb = lerp(envVar, fd.col.rgb, fd.col.a + (1.0 - fd.col.a) * pow(fd.nvabs, abs(_RefractionStrength) * 0.5 + 0.25)); \
                rVar = fd.col.a * redVar * envVar * lilFresnelLerp(specVar, grazVar, fd.nv); \
                fd.col.a = 1.0;
        #else
            #define NA_REFL_ENV_APPLY(rVar, envVar, redVar, specVar, grazVar) \
                rVar = redVar * envVar * lilFresnelLerp(specVar, grazVar, fd.nv);
        #endif
        #define OVERRIDE_REFLECTION \
            if (_UseReflection) \
            { \
                float3 naReflCol = 0; \
                NA_REFL_CALC_ROUGH \
                float naMetallic = _Metallic; \
                NA_REFL_METAL_TEX(naMetallic) \
                fd.col.rgb = fd.col.rgb - naMetallic * fd.col.rgb; \
                float3 naSpec = lerp(_Reflectance, fd.albedo, naMetallic); \
                float4 naReflColor = _ReflectionColor; \
                NA_REFL_COL_TEX(naReflColor) \
                NA_REFL_TRANS_ALPHA(naReflColor) \
                if (_ApplySpecular) \
                { \
                    naReflCol = lilCalcSpecular(fd, fd.L, naSpec, fd.shadowmix LIL_SAMP_IN(sampler_MainTex)); \
                    fd.col.rgb = lilBlendColor(fd.col.rgb, naReflColor.rgb * fd.lightColor, naReflCol * naReflColor.a, _ReflectionBlendMode); \
                } \
                if (_ApplyReflection) \
                { \
                    float3 naEnvN = fd.reflectionN; \
                    NA_REFL_ENV_NORMAL(naEnvN) \
                    float3 naEnvCol = LIL_GET_ENVIRONMENT_REFLECTION(fd.V, naEnvN, fd.perceptualRoughness, fd.positionWS); \
                    float naOneMinusRefl = LIL_DIELECTRIC_SPECULAR.a - naMetallic * LIL_DIELECTRIC_SPECULAR.a; \
                    float naGrazing = saturate(fd.smoothness + (1.0 - naOneMinusRefl)); \
                    float naSurfRed = NA_REFL_SURF_RED; \
                    NA_REFL_ENV_APPLY(naReflCol, naEnvCol, naSurfRed, naSpec, naGrazing) \
                    fd.col.rgb = lilBlendColor(fd.col.rgb, naReflColor.rgb, naReflCol * naReflColor.a, _ReflectionBlendMode); \
                } \
            }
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
// Only the premultiplied part may be divided by alpha. Retain the positive
// contribution of the stock layers, including highlights on a black eye card.
bool naKeepStockHighlights()
{
    if (_NaProtectHighlights > 0.5) return true;
    #if LIL_RENDER == 2
        #if defined(LIL_FEATURE_REFLECTION)
            if (_UseReflection && !_ReflectionApplyTransparency) return true;
        #endif
        #if defined(LIL_FEATURE_MATCAP)
            if (_UseMatCap && !_MatCapApplyTransparency) return true;
        #endif
        #if defined(LIL_FEATURE_MATCAP_2ND)
            if (_UseMatCap2nd && !_MatCap2ndApplyTransparency) return true;
        #endif
        #if defined(LIL_FEATURE_RIMLIGHT)
            if (_UseRim && !_RimApplyTransparency) return true;
        #endif
        #if defined(LIL_FEATURE_GLITTER)
            if (_UseGlitter && !_GlitterApplyTransparency) return true;
        #endif
    #endif
    return false;
}

#if !defined(LIL_PASS_FORWARDADD)
    #define BEFORE_REFLECTION \
        naApplyHairKajiyaKay(fd, input.naHairBakedData, naGI.active, naGI.dominantDirWS, naGI.dominantColor, naGI.directionality, input.naHasVertexLights, naUnlitKeep); \
        naApplyMetalMatCap(fd, naGI.active, naGI.dominantColor, naUnlitKeep); \
        naApplyStockingsSpecular(fd, naUnlitKeep); \
        naApplyCharlieSheen(fd, naGI.active, naGI.dominantDirWS, naGI.dominantColor, naGI.directionality, input.naHasVertexLights, naUnlitKeep); \
        naApplyCustomGGXSpecular(fd, naGI.active, naGI.dominantDirWS, naGI.dominantColor, naGI.directionality, naUnlitKeep); \
        naApplyIBLReflection(fd, naGI.active, naGI.L0, naGI.L1r, naGI.L1g, naGI.L1b, naUnlitKeep); \
        naApplyLTCGI(fd, naUnlitKeep); \
        naApplySkinRimSSS(fd, naUnlitKeep); \
        float3 naLitBase = fd.col.rgb;
#else
    #define BEFORE_REFLECTION \
        naApplyHairKajiyaKay(fd, input.naHairBakedData, 0.0, float3(0.0, 1.0, 0.0), float3(0.0, 0.0, 0.0), 0.0, 0.0, naAddUnlitKeep); \
        naApplyMetalMatCap(fd, 0.0, float3(0.0, 0.0, 0.0), naAddUnlitKeep); \
        naApplyStockingsSpecular(fd, naAddUnlitKeep); \
        naApplyCharlieSheen(fd, 0.0, float3(0.0, 1.0, 0.0), float3(0.0, 0.0, 0.0), 0.0, 0.0, naAddUnlitKeep); \
        naApplyCustomGGXSpecular(fd, 0.0, float3(0.0, 1.0, 0.0), float3(0.0, 0.0, 0.0), 0.0, naAddUnlitKeep); \
        float3 naLitBase = fd.col.rgb;
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Hook 4: Screen-Space Equal-Width Depth Rim Light & Hook 5: ForwardBase and ForwardAdd anti-blowout
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD)
    #define BEFORE_RIMLIGHT \
        naApplySSRim(fd, naGI.active, naGI.L0, naGI.L1r, naGI.L1g, naGI.L1b, naGI.dominantDirWS, naGI.directionality, naUnlitKeep);
    #define BEFORE_EMISSION_1ST \
        float3 naOriginalColor = fd.col.rgb; \
        float3 naHighlight = naKeepStockHighlights() ? max(fd.col.rgb - naLitBase, 0.0) : 0.0; \
        fd.col.rgb -= naHighlight; \
        naApplyGTTonemap(fd); \
        fd.col.rgb = lerp(naOriginalColor, fd.col.rgb + naHighlight, _NaProtectHighlights > 0.5 ? naUnlitKeep : 1.0);
#else
    #define BEFORE_DISTANCE_FADE \
        float3 naHighlight = naKeepStockHighlights() ? max(fd.col.rgb - naLitBase, 0.0) : 0.0; \
        fd.col.rgb -= naHighlight; \
        naApplyForwardAddBloomGuard(fd); \
        fd.col.rgb += naHighlight;
#endif

#endif // (UNITY_PASS_FORWARDBASE || UNITY_PASS_FORWARDADD) && !LIL_OUTLINE
