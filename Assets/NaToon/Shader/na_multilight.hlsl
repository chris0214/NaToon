//------------------------------------------------------------------------------------------------------------------------------
// NaToon Real-Time Multi-Light Engine (na_multilight.hlsl)
// Punctual multi-light shading with 100% VRChat BRP compatibility:
//   1. Per-Light Screen-Space Equal-Width Punctual Depth Rim (shifts screen UV along lightDirVS.xy + auto Fresnel fallback!)
//   2. Physical Stage-Focus Distance Attenuation Shaping (_NaAddLightFalloff)
//   3. Dual Shading Modes: Solid Cast-Shadow (with Sigmoid clarity & warm cast-shadow SSS edge!) vs Translucent Distance-Through
//   4. Zero-DrawCall Per-Pixel 4-Vertex-Light Upgrade in ForwardBase (replaces stock lilToon's flat fog-like vertex addition!)
//   5. Linear-Toe Chroma-Preserving Soft-Knee HDR Limiter (rich saturated red/cyan/gold lamps with zero washed-out whiteout)
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_MULTILIGHT_INCLUDED
#define NATOON_MULTILIGHT_INCLUDED

#if defined(LIL_BRP) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD)) && !defined(LIL_OUTLINE)

//------------------------------------------------------------------------------------------------------------------------------
// Shared Multi-Light Helpers (Used by both ForwardAdd Pixel Lights & ForwardBase 4-Vertex Lights!)
// Note: naShapeMultiLightFalloff() is shared from na_depth_utils.hlsl (also used by na_colored_outline.hlsl).
//------------------------------------------------------------------------------------------------------------------------------
float3 naApplyMultiLightSoftKnee(float3 scaledLight, float lim)
{
    if (!naIsFinite3(scaledLight)) return 0.0;
    float peak = max(max(scaledLight.r, scaledLight.g), scaledLight.b);
    if (peak <= 1e-5) return float3(0.0, 0.0, 0.0);
    float safeLim = naIsFinite1(lim) ? max(lim, 0.05) : 0.95;
    float compressedPeak = naSoftShoulderScalar(peak, safeLim, 0.62);
    return scaledLight * (compressedPeak / peak);
}

// Per-Light Screen-Space Equal-Width Punctual Depth Rim
// Offsets depth sampling strictly along THIS light's view-space XY direction so side/back colored lamps carve razor-sharp anime contours!
float naComputePunctualRimFactor(float3 positionWS, float3 N, float3 L, float3 V, float ndl, float faceProt, float thruAmt, bool translucentMode)
{
    float nv = saturate(abs(dot(N, V)));
    float fresnel = pow(saturate(1.0 - nv), 2.75);
    float fresnelDirMask = smoothstep(-0.38, 0.36, ndl);
    if (translucentMode && thruAmt > 0.001)
    {
        // Keep clean sculpted directional falloff; only add gentle edge wrap when back-lit translucency is raised
        fresnelDirMask = lerp(fresnelDirMask, max(fresnelDirMask, 0.32), thruAmt * 0.45);
    }
    float fresnelRim = fresnel * fresnelDirMask;

    float depthMix = saturate(_NaAddLightRimDepthMix);
    float rimWidthPx = max(_NaAddLightRimWidth, 0.0);
    float depthRim = fresnelRim;

    if (depthMix > 0.001 && rimWidthPx > 0.01 && naHasDepthTex())
    {
        float3 lightDirVS = mul((float3x3)LIL_MATRIX_V, L);
        float xyLenSq = dot(lightDirVS.xy, lightDirVS.xy);
        if (xyLenSq > 1e-4)
        {
            float fragEyeDepth = naWorldToEyeDepth(positionWS);
            float2 centerUV = naWorldToScreenUV(positionWS);
            float centerEyeDepth = naSampleEyeDepthUV(centerUV);

            if (abs(centerEyeDepth - fragEyeDepth) < max(0.14, fragEyeDepth * 0.09))
            {
                float2 dirUV = lightDirVS.xy * rsqrt(xyLenSq);
                float resScale = LIL_SCREENPARAMS.y / 1080.0;
                float distScale = clamp(1.25 / max(fragEyeDepth, 0.60), 0.48, 1.38);
                float pixelOffset = rimWidthPx * resScale * distScale;
                float2 uvOffset = naScaleStereoUVOffset(dirUV * (pixelOffset / max(LIL_SCREENPARAMS.xy, float2(1.0, 1.0))));

                float sampleEyeDepth = naSampleEyeDepthUV(centerUV + uvOffset);
                float depthDiff = sampleEyeDepth - centerEyeDepth;

                float adaptiveThresh = 0.042 * clamp(fragEyeDepth * 0.85, 0.55, 2.0);
                float adaptiveSoft   = 0.065 * clamp(fragEyeDepth * 0.85, 0.55, 2.0);
                float rimArea = smoothstep(adaptiveThresh, adaptiveThresh + adaptiveSoft, depthDiff);

                // Gate to contours facing this punctual lamp
                float3 normalVS = naSafeNormalize(mul((float3x3)LIL_MATRIX_V, N), float3(0.0, 0.0, 1.0));
                float3 lightVS_N = naSafeNormalize(lightDirVS, float3(0.0, 0.0, 1.0));
                float facingGate = saturate(dot(normalVS, lightVS_N) * 1.15 + 0.12);
                if (translucentMode && thruAmt > 0.001)
                {
                    facingGate = lerp(facingGate, max(facingGate, 0.38), thruAmt * 0.42);
                }
                // Suppress downward-facing shoe soles on floor
                float soleGate = smoothstep(-0.68, -0.18, N.y);
                depthRim = rimArea * facingGate * soleGate * 1.35;
            }
        }
    }

    float faceScale = lerp(1.0, 0.54, faceProt);
    return lerp(fresnelRim, max(depthRim, fresnelRim * 0.25), depthMix) * faceScale;
}

void naEvaluateSingleLocalLight(
    float3 albedo,
    float3 positionWS,
    float3 N,
    float3 L,
    float3 V,
    float3 effLightCol,
    float rawShadow,
    float effShadow,
    float shapedShadow,
    float effShadStr,
    bool translucentMode,
    float thruAmt,
    float soft,
    float faceProt,
    out float3 outDiffusePlusSSS,
    out float3 outRim,
    out float outDiffFactor)
{
    float ndl = dot(N, L);
    // BOTH Solid Mode (0) and Shadowless Translucent Mode (1) preserve crisp 3D normal-sculpted anime shading!
    // In Mode 1, local cast-shadow maps are cleanly bypassed (effShadow = 1.0) so faces & limbs stay pristine
    // while Left/Right colored lamps keep full 3D dimensional separation (ZERO flat fog washout!).
    // Smooth face normal protection widens wrap & relaxes toon harshness so low-poly midline creases stay silky during 360-deg orbits.
    // Negative _NaDarkShadowLift smoothly tightens minimum wrap so realtime lights cut razor-black backsides in high-contrast dark modes!
    float darkCrush = saturate(-_NaDarkShadowLift);
    float crushWrapScale = 1.0 - darkCrush * 0.88;
    float baseWrap = lerp(0.10, 0.44, soft) * crushWrapScale;
    float wrap = lerp(baseWrap, max(baseWrap, 0.58 * crushWrapScale), faceProt * 0.72);
    float basePow = lerp(1.65, 0.90, saturate(soft + faceProt * 0.30));
    float wrapNdL = saturate((ndl + wrap) / (1.0 + wrap));
    float smoothDiff = pow(max(wrapNdL, 1e-6), basePow) * saturate(wrapNdL * 1e4);

    float halfLambert = ndl * 0.5 + 0.5;
    float toonBorder = lerp(0.46, 0.51, darkCrush);
    float stepBlur = lerp(0.03, 0.28, saturate(soft + faceProt * 0.25)) * lerp(1.0, 0.65, darkCrush);
    float toonDiff = smoothstep(toonBorder - stepBlur, toonBorder + stepBlur, halfLambert);

    float toonMix = saturate((0.55 - soft) / 0.55) * (1.0 - faceProt * 0.72);
    float diffFactor = lerp(smoothDiff, toonDiff, toonMix);
    outDiffFactor = diffFactor;

    // Analytical Penner (2011) Pre-Integrated Per-Channel RGB Wrap-Diffuse Skin SSS:
    //   - Uses wavelength-ordered per-channel wrap widths (R > G > B from _NaAddLightSSSColor)
    //   - Strictly monotonic in NdotL (ZERO narrow Gaussian bell bands -> ZERO vertical stripes on cylindrical anime faces!)
    //   - Strictly spectral-conserving: multiplied component-wise by real incident light (white/warm lamps scatter silky warm peach;
    //     pure cyan/blue stage lamps NEVER emit fake neon-red stripes!).
    float3 diffRGB = float3(diffFactor, diffFactor, diffFactor);
    float sssAmt = saturate(_NaAddLightSSS);
    if (sssAmt > 0.001)
    {
        float3 sssProfile = naIsFinite3(_NaAddLightSSSColor.rgb) ? max(_NaAddLightSSSColor.rgb, 0.0) : float3(1.0, 0.34, 0.22);
        sssProfile = lerp(sssProfile, lilGray(sssProfile).xxx, saturate(_MonochromeLighting));
        float profPeak = max(max(sssProfile.r, sssProfile.g), max(sssProfile.b, 1e-4));
        sssProfile = saturate(sssProfile / profPeak);

        float sssWrapScale = 1.0 - darkCrush * 0.75;
        float3 wrapRGB = wrap + sssProfile * (sssAmt * 0.46 * sssWrapScale);
        float3 wrapNdLRGB = saturate((ndl + wrapRGB) / (1.0 + wrapRGB));
        float3 powRGB = lerp(float3(basePow, basePow, basePow), max(basePow * 0.80, 0.72).xxx, sssProfile * sssAmt);
        float3 smoothRGB = pow(max(wrapNdLRGB, 1e-6), powRGB) * saturate(wrapNdLRGB * 1e4);

        float3 toonShift = sssProfile * (sssAmt * 0.095 * sssWrapScale);
        float3 toonRGB = smoothstep(toonBorder - stepBlur, toonBorder + stepBlur, halfLambert + toonShift);

        diffRGB = lerp(smoothRGB, toonRGB, toonMix);

        if (translucentMode && thruAmt > 0.001)
        {
            float backTrans = smoothstep(0.25, -0.75, ndl) * thruAmt * sssAmt * 0.32;
            diffRGB = saturate(diffRGB + sssProfile * backTrans);
        }
    }

    float3 shadowedLight = effLightCol * effShadow;
    float3 diffuseOut = albedo * shadowedLight * diffRGB;

    // GDC 2011 Barré-Brisebois & Bouchard Back-Lit Subsurface Translucency (Shadowless Translucent Mode _NaAddLightThru):
    //   _NaAddLightThru == 0.0 -> 100% pure Shadowless 3D Sculpted Multi-Light (zero cast shadows, full 3D volume!)
    //   _NaAddLightThru  > 0.0 -> adds view-dependent back-lit subsurface glow along thin contours (ears, bangs, sleeves, hems)
    //                             without flattening front-facing 3D shading!
    float3 transOut = float3(0.0, 0.0, 0.0);
    if (translucentMode && thruAmt > 0.001)
    {
        float3 transH = naSafeNormalize(L + N * 0.42, L);
        float backScatter = pow(saturate(dot(V, -transH)), 3.0);
        float nvAbs = saturate(abs(dot(N, V)));
        float thinContour = lerp(0.24, 1.0, pow(1.0 - nvAbs, 1.60));
        float backSideMask = smoothstep(0.40, -0.35, ndl);
        // Optional gentle ambient wrap only when user explicitly pushes thruAmt past 0.65
        float softWrap = saturate((thruAmt - 0.65) / 0.35) * 0.24 * saturate(ndl * 0.40 + 0.60);
        float transWeight = (backScatter * thinContour * 0.92 + backSideMask * thinContour * 0.22 + softWrap) * thruAmt;
        float3 transTint = saturate(albedo * 1.15 + 0.06);
        transOut = transTint * shadowedLight * (transWeight * 0.72);
    }

    // Local-Light Cast-Shadow Terminator Warm SSS Edge (in Solid Mode when this local lamp casts a real shadow!):
    // Strictly spectral-conserving (multiplies by real effLightCol so white/warm lamps show warm coral penumbra while cyan lamps stay pure cyan!).
    float3 castEdgeOut = float3(0.0, 0.0, 0.0);
    // A baked occlusion channel is not a realtime penumbra. The mixed factor alone
    // cannot identify which part came from the shadow map, so skip ambiguous lights.
    #if defined(UNITY_PASS_FORWARDADD) && (defined(SHADOWS_DEPTH) || defined(SHADOWS_CUBE) || defined(SHADOWS_SCREEN))
    if (dot(unity_OcclusionMaskSelector, unity_OcclusionMaskSelector) < 0.001 &&
        !translucentMode && effShadStr > 0.01 && _NaCastShadowEdgeSSS > 0.001 && rawShadow < 0.995)
    {
        float rawPen = saturate(rawShadow * (1.0 - rawShadow) * 4.0);
        float shpPen = saturate(shapedShadow * (1.0 - shapedShadow) * 4.0);
        float penRibbon = max(shpPen, rawPen * 0.78) * smoothstep(-0.08, 0.28, ndl);
        float3 edgeTint = naIsFinite3(_NaCastShadowEdgeColor.rgb) ? max(_NaCastShadowEdgeColor.rgb, 0.0) : float3(1.0, 0.42, 0.28);
        edgeTint = lerp(edgeTint, lilGray(edgeTint).xxx, saturate(_MonochromeLighting));
        float faceEdgeDamp = 1.0 - naGetCastShadowFaceSoft() * 0.72;
        castEdgeOut = albedo * edgeTint * effLightCol * (penRibbon * _NaCastShadowEdgeSSS * effShadStr * faceEdgeDamp * 0.56);
    }

    #endif
    outDiffusePlusSSS = diffuseOut + transOut + castEdgeOut;

    // Per-Light Punctual Equal-Width Depth Rim (or Fresnel blend)
    outRim = float3(0.0, 0.0, 0.0);
    float rimAmt = max(_NaAddLightRim, 0.0);
    if (rimAmt > 0.001)
    {
        float rimMask = naComputePunctualRimFactor(positionWS, N, L, V, ndl, faceProt, thruAmt, translucentMode);
        float3 rimTint = saturate(albedo + 0.32);
        outRim = rimTint * shadowedLight * (rimMask * rimAmt * 0.64);
    }
}

//------------------------------------------------------------------------------------------------------------------------------
// Path 1: ForwardAdd Pixel Lights (Unlimited Important Point / Spot / Directional Lights)
//------------------------------------------------------------------------------------------------------------------------------
#if defined(UNITY_PASS_FORWARDADD)
void naApplyMultiLightForwardAdd(inout lilFragData fd, float addDistAtten, float addShadowAtten, float4 naDecal2nd, float4 naDecal3rd)
{
    if (_NaUseMultiLight < 0.5) return;

    float unlitKeep = saturate(1.0 - naGetUnlitDecalMask(naDecal2nd, naDecal3rd));

    bool translucentMode = (_NaAddLightMode > 0.5);

    float rawDist = naIsFinite1(addDistAtten) ? max(addDistAtten, 0.0) : 0.0;
    float shapedDist = naShapeMultiLightFalloff(rawDist, _NaAddLightFalloff);

    float rawShad = translucentMode ? 1.0 : (naIsFinite1(addShadowAtten) ? saturate(addShadowAtten) : 1.0);
    float castFaceProt = naGetCastShadowFaceSoft();
    float effAddSharp = _NaCastShadowSharpness * (1.0 - castFaceProt * 0.65);
    float shapedShad = translucentMode ? 1.0 : naReshapeCastShadow(rawShad, effAddSharp);
    float shadExcl = naGetShadowExclusionWeight(fd.uvMain);
    float effShadStr = translucentMode ? 0.0 : (saturate(_NaAddLightShadowStr) * shadExcl);
    float effShadow = lerp(1.0, shapedShad, effShadStr);

    float3 rawLight = naIsFinite3(_LightColor0.rgb) ? max(_LightColor0.rgb, 0.0) * shapedDist : float3(0.0, 0.0, 0.0);
    rawLight = lerp(rawLight, lilGray(rawLight), saturate(_MonochromeLighting));
    rawLight = lerp(rawLight, 0.0, saturate(_AsUnlit));

    float3 scaledLight = rawLight * max(_NaAddLightStrength, 0.0);
    float3 effLightCol = naApplyMultiLightSoftKnee(scaledLight, _NaAddLightLimit);
    float peak = max(max(effLightCol.r, effLightCol.g), effLightCol.b);
    if (peak <= 1e-5 || unlitKeep <= 1e-4)
    {
        fd.col.rgb = float3(0.0, 0.0, 0.0);
        fd.lightColor = float3(0.0, 0.0, 0.0);
        return;
    }

    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 L = naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    float soft = saturate(_NaAddLightSoftness);
    float faceProt = saturate(_NaAddLightFaceSoft);
    float thruAmt = translucentMode ? saturate(_NaAddLightThru) : 0.0;

    float3 diffPlusSSS, rimOut;
    float diffFactor;
    naEvaluateSingleLocalLight(
        fd.albedo, fd.positionWS, N, L, V,
        effLightCol, rawShad, effShadow, shapedShad, effShadStr,
        translucentMode, thruAmt, soft, faceProt,
        diffPlusSSS, rimOut, diffFactor);

    float3 rawOut = (diffPlusSSS + rimOut) * unlitKeep;
    float3 outCol = max(rawOut, 0.0);
    float3 downstreamLight = effLightCol * effShadow * unlitKeep;
    if (naIsFinite3(rawOut) && naIsFinite3(outCol) && naIsFinite3(downstreamLight))
    {
        fd.col.rgb = outCol;
        // Propagate soft-knee & shadow-masked light color so downstream GGX / Metal / Stockings / stock lilReflection specular obeys local shadows once!
        fd.lightColor = max(downstreamLight, 0.0);
        fd.shadowmix = saturate(diffFactor * effShadow);
        fd.attenuation = 1.0;
    }
    else
    {
        fd.col.rgb = float3(0.0, 0.0, 0.0);
        fd.lightColor = float3(0.0, 0.0, 0.0);
        fd.attenuation = 1.0;
    }
}
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Path 2: ForwardBase Zero-DrawCall Per-Pixel 4-Vertex-Light Upgrade (VRChat Non-Important Point Lights!)
// Replaces stock lilToon's directionless flat fog sum (unity_4LightPosX0..Z0) with true per-pixel directional shading,
// depth-offset contour rim, local GGX specular & soft-knee saturation guard!
//------------------------------------------------------------------------------------------------------------------------------
#if defined(UNITY_PASS_FORWARDBASE)
void naApplyVertexLightsPerPixel(inout lilFragData fd, float hasVertexLights, float4 naDecal2nd, float4 naDecal3rd)
{
    if (hasVertexLights < 0.5 || _NaUseMultiLight < 0.5 || _NaAddLightVertexPerPixel < 0.5) return;

    float unlitKeep = saturate(1.0 - naGetUnlitDecalMask(naDecal2nd, naDecal3rd));
    if (unlitKeep <= 1e-4) return;

    float3 lightDirs[4];
    float attens[4];
    float3 colors[4];
    naUnpackVertexLights4(fd.positionWS, lightDirs, attens, colors);

    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    bool translucentMode = (_NaAddLightMode > 0.5);
    float thruAmt = translucentMode ? saturate(_NaAddLightThru) : 0.0;
    float soft = saturate(_NaAddLightSoftness);
    float faceProt = saturate(_NaAddLightFaceSoft);
    float vlGain = max(_VertexLightStrength, 0.0);
    if (vlGain <= 1e-4) return;
    float addStr = max(_NaAddLightStrength, 0.0) * vlGain;
    float mono = saturate(_MonochromeLighting);
    float unlit = saturate(_AsUnlit);

    float3 accumCol = float3(0.0, 0.0, 0.0);
    float3 accumSpec = float3(0.0, 0.0, 0.0);
    bool doSpec = (_NaUseGGXSpec > 0.5 && _NaGGXStrength > 0.001 && _NaAddLightSpecScale > 0.001);
    float effRough = 0.5;
    if (doSpec) effRough = naGGXRoughness(fd.uvMain);
    float3 coreCol = lerp(_NaGGXCoreColor.rgb, lilGray(_NaGGXCoreColor.rgb).xxx, mono);
    float ggxAlpha = max(0.0025, effRough * effRough * max(_NaGGXScale, 0.05));
    float ggxAlpha2 = ggxAlpha * ggxAlpha;
    float NoV = saturate(abs(dot(N, V)));
    float specFresnel = lerp(0.65, 1.25, pow(1.0 - NoV, 4.0));
    float3 metalTint = lerp(float3(1.0, 1.0, 1.0), max(fd.albedo, 0.08) * 1.25, saturate(_NaGGXAlbedoTint));

    [unroll]
    for (int idx = 0; idx < 4; idx++)
    {
        float3 lColRaw = naIsFinite3(colors[idx]) ? max(colors[idx], 0.0) : float3(0.0, 0.0, 0.0);
        float a = naShapeMultiLightFalloff(attens[idx], _NaAddLightFalloff);
        float3 lCol = lColRaw * a * addStr;
        lCol = lerp(lCol, lilGray(lCol), mono);
        lCol = lerp(lCol, 0.0, unlit);
        if (max(max(lCol.r, lCol.g), lCol.b) <= 1e-5) continue;

        float3 effCol = naApplyMultiLightSoftKnee(lCol, _NaAddLightLimit);
        float3 L = lightDirs[idx];

        float3 diffPlusSSS, rimOut;
        float diffFactor;
        naEvaluateSingleLocalLight(
            fd.albedo, fd.positionWS, N, L, V,
            effCol, 1.0, 1.0, 1.0, 0.0,
            translucentMode, thruAmt, soft, faceProt,
            diffPlusSSS, rimOut, diffFactor);

        accumCol += diffPlusSSS + rimOut;

        if (doSpec)
        {
            float NoL = saturate(dot(N, L));
            if (NoL > 0.001)
            {
                float3 H = naSafeNormalize(L + V, N);
                float NoH = saturate(dot(N, H));
                float denom = (NoH * ggxAlpha2 - NoH) * NoH + 1.0;
                float ggxRatio = ggxAlpha2 / max(denom, 1e-7);
                float normGGX = saturate(ggxRatio * ggxRatio);
                float specShape = pow(max(normGGX, 1e-5), max(_NaGGXFalloff, 0.2));
                accumSpec += coreCol * metalTint * effCol * (specShape * specFresnel * smoothstep(0.0, 0.16, NoL) * _NaGGXStrength * _NaAddLightSpecScale * 0.85);
            }
        }
    }

    // Soft-knee compress the combined 4-light sum so overlapping colored lamps stay saturated & balanced!
    float3 totalAdd = (accumCol + accumSpec) * unlitKeep;
    float sumPeak = max(max(totalAdd.r, totalAdd.g), totalAdd.b);
    if (sumPeak > 1e-5 && naIsFinite3(totalAdd))
    {
        float3 safeSum = naEvaluateGTForwardAdd(naApplyMultiLightSoftKnee(totalAdd, max(_NaAddLightLimit, 0.2) * 1.25));
        if (naIsBloomGuardEnabled())
        {
            safeSum = max(safeSum, 0.0);
            float vlCeil = max(naGetBloomGuardCeiling() * 1.08, 0.65);
            float3 headroom = max(vlCeil - fd.col.rgb, 0.0);
            safeSum *= headroom / (headroom + safeSum + 1e-4);
        }
        float3 outCol = fd.col.rgb + safeSum;
        if (naIsFinite3(outCol)) fd.col.rgb = max(outCol, 0.0);
    }
}
#endif

#else
void naApplyMultiLightForwardAdd(inout lilFragData fd, float addDistAtten, float addShadowAtten, float4 naDecal2nd, float4 naDecal3rd) {}
void naApplyVertexLightsPerPixel(inout lilFragData fd, float hasVertexLights, float4 naDecal2nd, float4 naDecal3rd) {}
#endif

#endif // NATOON_MULTILIGHT_INCLUDED
