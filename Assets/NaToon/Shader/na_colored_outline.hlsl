//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.0.1 Light-Responsive Colored Dynamic Outline + Punctual Multi-Light Illumination (na_colored_outline.hlsl)
//   - Automatically derives saturated, darkened line-art color from underlying albedo (no harsh black-wire outlines!)
//   - Responds to real world-space main light direction (lit side warms & lifts; shadow side deepens for crisp silhouette)
//   - Punctual Multi-Light Outline Illumination (ForwardBase 4VL + ForwardAdd):
//       * Cleanly outputs 0 when Multi-Light Add is ON and _NaOutlineMultiLight == 0 (or _OutlineEnableLighting == 0) -> zero 360° additive wash!
//       * Synchronizes with Translucent Distance-Through mode (_NaAddLightMode = 1 -> zero cast shadows on outline!) & _NaAddLightFalloff!
//       * Premultiplied-alpha safe on Transparent outlines!
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_COLORED_OUTLINE_INCLUDED
#define NATOON_COLORED_OUTLINE_INCLUDED

#if defined(LIL_BRP) && defined(LIL_OUTLINE) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD))

float3 naPurifyOutlineColor(float3 col, float satBoost, float darken)
{
    float luma = dot(col, float3(0.2126, 0.7152, 0.0722));
    float3 sat = lerp(float3(luma, luma, luma), col, 1.0 + max(satBoost, 0.0) * 0.85);
    return max(sat, 0.0) * clamp(darken, 0.05, 1.0);
}

float3 naOutlineSoftACES(float3 x)
{
    x = max(x, 0.0);
    return (x * (2.51 * x + 0.03)) / max(x * (2.43 * x + 0.59) + 0.14, 1e-4);
}

void naApplyColoredOutline(inout lilFragData fd, NaVRCLVCache lvCache)
{
    if (_NaUseColoredOutline < 0.5) return;

    float2 mainUV = fd.uv0 * _MainTex_ST.xy + _MainTex_ST.zw;
    float3 baseAlbedo = LIL_SAMPLE_2D(_MainTex, sampler_MainTex, mainUV).rgb * _Color.rgb;
    // Harmonize outline color when Stockings / Sheer Silk is active on bare-skin textures (prevents bright pink outlines around black stockings!)
    if (_NaUseStockings > 0.5 && _NaStockingsBlend > 0.001)
    {
        float3 outsideCol = naIsFinite3(_NaStockingsOutsideColor.rgb) ? max(_NaStockingsOutsideColor.rgb, 0.0) : float3(0.10, 0.09, 0.13);
        float3 insideCol  = naIsFinite3(_NaStockingsInsideColor.rgb)  ? max(_NaStockingsInsideColor.rgb, 0.0)  : float3(0.96, 0.80, 0.74);
        float3 edgeSilkTint = lerp(outsideCol, insideCol, 0.22);
        baseAlbedo = lerp(baseAlbedo, max(baseAlbedo * edgeSilkTint, 0.0), saturate(_NaStockingsBlend));
    }
    float mono = saturate(_MonochromeLighting);
    float nonUnlit = 1.0 - saturate(_AsUnlit);
    float3 autoLineCol = naPurifyOutlineColor(baseAlbedo, _NaOutlineSatBoost * (1.0 - mono), _NaOutlineDarken);

    float albedoTint = saturate(_NaOutlineAlbedoTint);
    float3 lineCol = lerp(fd.col.rgb, autoLineCol, albedoTint);

    float3 N = naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0));
    #if defined(LIL_PASS_FORWARDADD)
        float3 rawL = UnityWorldSpaceLightDir(fd.positionWS);
    #else
        // Follow true dominant ForwardBase light direction (Directional + SH9 + VRCLV!) rather than raw _WorldSpaceLightPos0
        float3 rawL = (dot(fd.L, fd.L) > 1e-6) ? fd.L : _WorldSpaceLightPos0.xyz;
    #endif
    float3 L = naSafeNormalize(rawL, float3(0.0, 1.0, 0.0));
    float olHalfLambert = dot(N, L) * 0.5 + 0.5;
    float litWeight = smoothstep(0.25, 0.78, olHalfLambert);

    // Unified lighting & response gate: respects BOTH _NaOutlineLightResponse AND stock _OutlineEnableLighting (unlit outlines stay untouched!)
    float olLightResp = saturate(_NaOutlineLightResponse) * saturate(_OutlineEnableLighting) * nonUnlit;

    // ForwardBase world cast shadow & Shadowmask reception on Colored Outline
    // (fd.attenuation was already resolved once via naResolveForwardBaseWorldShadow in OVERRIDE_OUTLINE_COLOR!)
    // Excludes static Subtractive (already subtracted cleanly into fd.lightColor via naResolveStaticSubtractiveLighting!)
    // and prevents double-darkening the (1 - albedoTint) stock contribution when stock _OutlineLitShadowReceive already shadowed it!
    float olWorldShadowAmt = 0.0;
    #if !defined(LIL_PASS_FORWARDADD) && !(defined(LIGHTMAP_ON) && defined(LIGHTMAP_SHADOW_MIXING) && !defined(SHADOWS_SHADOWMASK)) && (defined(LIL_USE_SHADOW) || defined(LIL_LIGHTMODE_SHADOWMASK) || (defined(LIL_LIGHTMODE_SUBTRACTIVE) && !defined(LIGHTMAP_ON)) || defined(NA_HAS_DYN_BAKED_OCC))
        #if defined(LIL_FEATURE_SHADOW) && defined(LIL_FEATURE_RECEIVE_SHADOW)
            if (_UseShadow && _NaCastShadowRecv > 0.001 && olLightResp > 0.001)
            {
                float maxShadowRecv = max(_ShadowReceive, _Shadow2ndReceive);
                #if defined(LIL_FEATURE_SHADOW_3RD)
                    maxShadowRecv = max(maxShadowRecv, _Shadow3rdReceive);
                #endif
                float stockRecvGate = saturate(maxShadowRecv * 2.0);
                float3 dirSunCol = naIsFinite3(_LightColor0.rgb) ? max(_LightColor0.rgb, 0.0) : float3(0.0, 0.0, 0.0);
                dirSunCol = lerp(dirSunCol, lilGray(dirSunCol).xxx, mono);
                float dirSunPeak = max(dirSunCol.r, max(dirSunCol.g, dirSunCol.b));
                if (stockRecvGate > 0.001 && dirSunPeak > 1e-4)
                {
                    float3 safeTotalLight = naIsFinite3(fd.lightColor) ? max(fd.lightColor, 0.0) : float3(0.05, 0.05, 0.05);
                    float totalLightPeak = max(max(safeTotalLight.r, max(safeTotalLight.g, safeTotalLight.b)), 1e-4);
                    float directSunShare = saturate(dirSunPeak / totalLightPeak);
                    float olShadowGate = saturate(max(_NaCastShadowRecv, 0.0) * stockRecvGate * directSunShare * olLightResp);
                    if (olShadowGate > 0.001)
                    {
                        float olWorldAtten = naIsFinite1(fd.attenuation) ? saturate(fd.attenuation) : 1.0;
                        litWeight *= lerp(1.0, olWorldAtten, olShadowGate);
                        olWorldShadowAmt = saturate(1.0 - olWorldAtten) * olShadowGate;
                    }
                }
            }
        #endif
    #endif

    float3 lightRespTint = lerp(_NaOutlineShadowColor.rgb, _NaOutlineLitColor.rgb, litWeight);
    lightRespTint = lerp(lightRespTint, lilGray(lightRespTint).xxx, mono);
    lineCol *= lerp(float3(1.0, 1.0, 1.0), lightRespTint, olLightResp);

    if (olWorldShadowAmt > 0.001)
    {
        float4 castEnv = naGetCastShadowEnvironment(fd.positionWS, lvCache);
        float3 castTint = naResolveCastShadowBaseTint(mono, castEnv.w, castEnv.rgb);
        float darkCrush = saturate(-_NaDarkShadowLift);
        castTint *= (1.0 - darkCrush * 0.85);
        lineCol = naBlendCastShadowFaceWarmth(lineCol, lineCol * castTint, olWorldShadowAmt * 0.65, mono);
    }

    if (_NaOutlineDistFade > 0.001)
    {
        float camDist = length(_WorldSpaceCameraPos.xyz - fd.positionWS);
        float distFactor = saturate((camDist - 2.2) / 9.5) * saturate(_NaOutlineDistFade) * 0.58;
        lineCol = lerp(lineCol, max(baseAlbedo * 0.78, lineCol), distFactor);
    }

    if (naIsFinite3(lineCol))
    {
        fd.col.rgb = max(lineCol, 0.0);
    }
}

// ForwardBase 4-Vertex-Light Outline Illumination (runs in BEFORE_FOG after lighting & LIL_PREMULTIPLY!
// Works cleanly even in pitch-black rooms lit ONLY by 4 ForceVertex lights, and matches ForwardAdd Add-blend 1:1!)
#if !defined(LIL_PASS_FORWARDADD) && defined(LIL_BRP)
void naApplyOutlineVertexLightsForwardBase(inout lilFragData fd, float hasVertexLights)
{
    float olML = max(_NaOutlineMultiLight, 0.0);
    float olEnableLight = saturate(_OutlineEnableLighting);
    float vlGain = max(_VertexLightStrength, 0.0);
    if (_NaUseColoredOutline < 0.5 || hasVertexLights < 0.5 || _NaUseMultiLight < 0.5 || _NaAddLightVertexPerPixel < 0.5 || olML <= 0.001 || vlGain <= 1e-4 || olEnableLight <= 0.001)
    {
        return;
    }

    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (alphaMask <= 1e-4)
    {
        return;
    }

    float3 N = naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0));
    float3 normalVS = naSafeNormalize(mul((float3x3)LIL_MATRIX_V, N), float3(0.0, 0.0, 1.0));
    float thresh = saturate(0.55 - _NaOutlineMultiLightOffset * 0.60);

    float3 vDirs[4];
    float vAtt[4];
    float3 vCol[4];
    naUnpackVertexLights4(fd.positionWS, vDirs, vAtt, vCol);

    float3 vGlow = float3(0.0, 0.0, 0.0);
    [unroll]
    for (int k = 0; k < 4; k++)
    {
        float3 lc = naIsFinite3(vCol[k]) ? max(vCol[k], 0.0) : float3(0.0, 0.0, 0.0);
        float att = naShapeMultiLightFalloff(vAtt[k], _NaAddLightFalloff);
        if (att <= 1e-4 || dot(lc, float3(1.0, 1.0, 1.0)) <= 1e-5) continue;
        float3 lvVS = naSafeNormalize(mul((float3x3)LIL_MATRIX_V, vDirs[k]), float3(0.0, 0.0, 1.0));
        float dirAlign = lerp(dot(N, vDirs[k]), dot(normalVS.xy, lvVS.xy), 0.65);
        float mask = smoothstep(thresh - 0.18, thresh + 0.18, dirAlign);
        vGlow += lc * (att * mask * olML * max(_NaAddLightStrength, 0.0) * vlGain * 0.72);
    }

    if (dot(vGlow, float3(1.0, 1.0, 1.0)) <= 1e-5)
    {
        return;
    }

    vGlow = lerp(vGlow, lilGray(vGlow), saturate(_MonochromeLighting));
    vGlow = lerp(vGlow, 0.0, saturate(_AsUnlit)) * olEnableLight;

    float3 outlineBaseTint = saturate(fd.albedo + 0.42);
    float3 safeGlow = naOutlineSoftACES(vGlow * outlineBaseTint) * alphaMask;
    if (naIsFinite3(safeGlow))
    {
        fd.col.rgb = max(fd.col.rgb + safeGlow, 0.0);
    }
}
#else
void naApplyOutlineVertexLightsForwardBase(inout lilFragData fd, float hasVertexLights) {}
#endif

// ForwardAdd Outline Punctual Light Illumination (hooks into native FORWARD_ADD_OUTLINE right before fog — zero extra DrawCalls!)
#if defined(LIL_PASS_FORWARDADD)
void naApplyOutlineMultiLightForwardAdd(inout lilFragData fd, float addDistAtten, float addShadowAtten)
{
    // When NaToon Multi-Light is OFF, preserve 100% stock lilToon ForwardAdd outline (Max blend) untouched.
    if (_NaUseMultiLight < 0.5)
    {
        return;
    }

    // When NaToon Multi-Light is ON (_OutlineBlendOpFA = Add), zero out ForwardAdd outline only when
    // outline lighting is disabled (_OutlineEnableLighting == 0) or _NaOutlineMultiLight == 0;
    // keep directional local-light illumination working even when _NaUseColoredOutline == 0 (default outline)!
    float olEnableLight = saturate(_OutlineEnableLighting);
    if (_NaOutlineMultiLight <= 0.001 || olEnableLight <= 0.001)
    {
        fd.col.rgb = float3(0.0, 0.0, 0.0);
        return;
    }

    bool translucentMode = (_NaAddLightMode > 0.5);
    float rawDist = naIsFinite1(addDistAtten) ? max(addDistAtten, 0.0) : 0.0;
    float shapedDist = naShapeMultiLightFalloff(rawDist, _NaAddLightFalloff);
    float rawShad = translucentMode ? 1.0 : (naIsFinite1(addShadowAtten) ? saturate(addShadowAtten) : 1.0);
    float effShadow = translucentMode ? 1.0 : lerp(1.0, rawShad, saturate(_NaAddLightShadowStr));

    float3 N = naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0));
    float3 L = naSafeNormalize(UnityWorldSpaceLightDir(fd.positionWS), float3(0.0, 1.0, 0.0));
    float3 normalVS = naSafeNormalize(mul((float3x3)LIL_MATRIX_V, N), float3(0.0, 0.0, 1.0));
    float3 lightVS  = naSafeNormalize(mul((float3x3)LIL_MATRIX_V, L), float3(0.0, 0.0, 1.0));

    float dirAlign = lerp(dot(N, L), dot(normalVS.xy, lightVS.xy), 0.65);
    float thresh = saturate(0.55 - _NaOutlineMultiLightOffset * 0.60);
    float litSideMask = smoothstep(thresh - 0.18, thresh + 0.18, dirAlign);

    float3 lightIn = naIsFinite3(_LightColor0.rgb) ? max(_LightColor0.rgb, 0.0) * (shapedDist * effShadow * olEnableLight) : float3(0.0, 0.0, 0.0);
    lightIn = lerp(lightIn, lilGray(lightIn), saturate(_MonochromeLighting));
    lightIn = lerp(lightIn, 0.0, saturate(_AsUnlit));

    float3 outlineBaseTint = (_NaUseColoredOutline >= 0.5) ? saturate(fd.albedo + 0.42) : saturate(fd.albedo + 0.18);
    float3 rawGlow = lightIn * outlineBaseTint * (litSideMask * max(_NaOutlineMultiLight, 0.0) * max(_NaAddLightStrength, 0.0) * 0.85);
    float3 safeGlow;
    if (naIsBloomGuardEnabled())
    {
        float envBudget, effAddCeil;
        naGetForwardAddBudget(envBudget, effAddCeil);
        safeGlow = naApplySoftShoulderColor(naOutlineSoftACES(rawGlow * envBudget), effAddCeil, 0.65, naGetGTSatProtect());
    }
    else
    {
        safeGlow = naOutlineSoftACES(rawGlow);
    }
    safeGlow *= naGetTransparentAlphaMask(fd.col.a);

    if (naIsFinite3(safeGlow))
    {
        fd.col.rgb = max(safeGlow, 0.0);
    }
    else
    {
        fd.col.rgb = float3(0.0, 0.0, 0.0);
    }
}
#else
void naApplyOutlineMultiLightForwardAdd(inout lilFragData fd, float addDistAtten, float addShadowAtten) {}
#endif

#else
void naApplyColoredOutline(inout lilFragData fd, NaVRCLVCache lvCache) {}
void naApplyOutlineVertexLightsForwardBase(inout lilFragData fd, float hasVertexLights) {}
void naApplyOutlineMultiLightForwardAdd(inout lilFragData fd, float addDistAtten, float addShadowAtten) {}
#endif // LIL_BRP && LIL_OUTLINE && Forward

#endif // NATOON_COLORED_OUTLINE_INCLUDED
