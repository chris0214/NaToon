//------------------------------------------------------------------------------------------------------------------------------
// NaToon Anti-Blowout: off, highlight-only Bloom Guard (default), or Gran Turismo filmic tonemapping.
// The ForwardBase body hook runs before both emission layers so authored HDR emission can still drive bloom.
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_TONEMAP_INCLUDED
#define NATOON_TONEMAP_INCLUDED

bool naIsBloomGuardEnabled()
{
    return naIsFinite1(_NaUseGTTonemap) && _NaUseGTTonemap > 0.5;
}

float naGetBloomGuardCeiling()
{
    return naIsFinite1(_NaBloomGuardLimit) ? clamp(_NaBloomGuardLimit, 0.55, 2.0) : 0.88;
}

float naGetGTSatProtect()
{
    return naIsFinite1(_NaGTSatProtect) ? saturate(_NaGTSatProtect) : 0.62;
}

// The linear and rational segments meet at the knee with a slope of 1.
float naSoftShoulderScalar(float x, float ceiling, float kneeRatio)
{
    if (!naIsFinite1(x)) return 0.0;
    x = max(x, 0.0);
    float P = naIsFinite1(ceiling) ? max(ceiling, 0.05) : 0.88;
    float k = P * (naIsFinite1(kneeRatio) ? clamp(kneeRatio, 0.1, 0.95) : 0.68);
    float s = max(P - k, 1e-4);
    if (x <= k) return x;
    float d = x - k;
    // The scaled form avoids overflowing d + s for very large finite inputs.
    return k + s * ((d > s) ? rcp(1.0 + s / d) : (d / (d + s)));
}

float3 naApplySoftShoulderColor(float3 col, float ceiling, float kneeRatio, float satProtect)
{
    if (!naIsFinite3(col)) return 0.0;
    float P = naIsFinite1(ceiling) ? max(ceiling, 0.05) : 0.88;
    float knee = naIsFinite1(kneeRatio) ? clamp(kneeRatio, 0.1, 0.95) : 0.68;
    float peak = max(col.r, max(col.g, col.b));
    if (peak <= P * knee) return col;

    col = max(col, 0.0);
    float3 chCol = float3(
        naSoftShoulderScalar(col.r, P, knee),
        naSoftShoulderScalar(col.g, P, knee),
        naSoftShoulderScalar(col.b, P, knee));
    float mappedPeak = naSoftShoulderScalar(peak, P, knee);
    float3 peakCol = col * (mappedPeak / peak);
    return lerp(chCol, peakCol, naIsFinite1(satProtect) ? saturate(satProtect) : 0.62);
}

#if defined(LIL_BRP) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD))

// Shared by body and outline ForwardAdd. Use per-frame ambient when BRP clears the per-object SH.
void naGetForwardAddBudget(out float envBudget, out float effAddCeil)
{
    const float3 lumaWeights = float3(0.2126, 0.7152, 0.0722);
    float3 shL0 = float3(unity_SHAr.w, unity_SHAg.w, unity_SHAb.w);
    if (naIsFinite4(unity_SHBr) && naIsFinite4(unity_SHBg) && naIsFinite4(unity_SHBb))
    {
        shL0 += float3(unity_SHBr.z, unity_SHBg.z, unity_SHBb.z) * 0.33333333;
    }
    float3 shSafe = naIsFinite3(shL0) ? max(shL0, 0.0) : float3(0.0, 0.0, 0.0);

    float3 ambSky = naIsFinite3(unity_AmbientSky.rgb) ? max(unity_AmbientSky.rgb, 0.0) : float3(0.0, 0.0, 0.0);
    float3 ambEq = naIsFinite3(unity_AmbientEquator.rgb) ? max(unity_AmbientEquator.rgb, 0.0) : ambSky;
    float3 ambGnd = naIsFinite3(unity_AmbientGround.rgb) ? max(unity_AmbientGround.rgb, 0.0) : ambSky;
    // Flat ambient updates the sky color but can leave dim default equator and ground colors.
    float3 triAmb = ambSky * 0.35 + ambEq * 0.45 + ambGnd * 0.20;
    float3 frameAmb = max(triAmb, ambSky * 0.90);
    if (!any(frameAmb > 0.0))
    {
        // Flat lighting can also be supplied through Unity's legacy ambient variable.
        float3 flatAmb = UNITY_LIGHTMODEL_AMBIENT.rgb;
        if (naIsFinite3(flatAmb)) frameAmb = max(flatAmb, 0.0);
    }
    #if defined(UNITY_COLORSPACE_GAMMA)
        frameAmb = GammaToLinearSpace(frameAmb);
    #endif
    float envLum = dot(max(shSafe, frameAmb), lumaWeights);
    float brightEnv = naIsFinite1(envLum) ? smoothstep(0.08, 0.45, envLum) : 1.0;
    float addLimit = naIsFinite1(_NaAddLightLimit) ? max(_NaAddLightLimit, 0.2) : 0.95;
    envBudget = lerp(1.0, 0.34, brightEnv);
    effAddCeil = min(addLimit, naGetBloomGuardCeiling() * lerp(1.0, 0.48, brightEnv));
}

// Uchimura curve with b = 0. Evaluate the shoulder only where its exponent is non-positive.
float naGTTonemapScalar(float x, float P, float a, float m, float l, float c)
{
    float S0 = m + ((P - m) * l) / a;
    float S1 = m + (P - m) * l;
    if (x >= S0)
    {
        float span = P - S1;
        return P - span * exp(-a * (min(x - S0, span * 80.0) / span));
    }
    float L = m + a * (x - m);
    if (x >= m) return L;
    float T = m * pow(x / m, c);
    return lerp(T, L, smoothstep(0.0, m, x));
}

float3 naEvaluateGTColor(float3 col, float P, float a, float m, float l, float c, float strength)
{
    col = max(col, 0.0);
    float peak = max(col.r, max(col.g, col.b));
    if (peak <= 1e-5) return col;

    // Keep a nonzero shoulder even when a low ceiling and high linear start are selected together.
    m = min(m, P - 0.05);
    float3 gtChannel = float3(
        naGTTonemapScalar(col.r, P, a, m, l, c),
        naGTTonemapScalar(col.g, P, a, m, l, c),
        naGTTonemapScalar(col.b, P, a, m, l, c));
    float mappedPeak = naGTTonemapScalar(peak, P, a, m, l, c);
    float3 gtChroma = col * (mappedPeak / peak);
    float3 gtFinal = lerp(gtChannel, gtChroma, naGetGTSatProtect());
    return max(col * (1.0 - strength) + gtFinal * strength, 0.0);
}

float3 naEvaluateGTForwardAddWithCeil(float3 col, float maxCeil)
{
    if (!naIsFinite1(_NaUseGTTonemap) || _NaUseGTTonemap < 0.5) return col;
    if (!naIsFinite3(col)) return 0.0;
    maxCeil = naIsFinite1(maxCeil) ? maxCeil : naGetBloomGuardCeiling();
    if (_NaUseGTTonemap < 1.5)
    {
        return naApplySoftShoulderColor(col, maxCeil, 0.65, naGetGTSatProtect());
    }

    float strength = naIsFinite1(_NaGTStrength) ? saturate(_NaGTStrength * 0.85) : 0.0;
    if (strength <= 0.001) return col;
    float a = naIsFinite1(_NaGTContrast) ? clamp(_NaGTContrast, 0.80, 1.30) : 1.0;
    float m = naIsFinite1(_NaGTLinearStart) ? clamp(_NaGTLinearStart, 0.15, 0.68) : 0.32;
    return naEvaluateGTColor(col, max(maxCeil, 0.55), a, m, 0.42, 1.0, strength);
}

float3 naEvaluateGTForwardAdd(float3 col)
{
    return naEvaluateGTForwardAddWithCeil(col, naGetBloomGuardCeiling());
}

#if defined(UNITY_PASS_FORWARDADD) && !defined(LIL_OUTLINE)
void naApplyForwardAddBloomGuard(inout lilFragData fd)
{
    if (!naIsBloomGuardEnabled()) return;

    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (!naIsFinite1(alphaMask) || alphaMask <= 1e-4) return;
    float3 col = fd.col.rgb / alphaMask;
    if (!naIsFinite3(col))
    {
        fd.col.rgb = 0.0;
        return;
    }

    col = max(col, 0.0);
    if (max(col.r, max(col.g, col.b)) <= 1e-5) return;

    float envBudget, effAddCeil;
    naGetForwardAddBudget(envBudget, effAddCeil);
    float3 outCol = naEvaluateGTForwardAddWithCeil(col * envBudget, effAddCeil);
    if (naIsFinite3(outCol)) fd.col.rgb = max(outCol, 0.0) * alphaMask;
    else fd.col.rgb = 0.0;
}
#else
void naApplyForwardAddBloomGuard(inout lilFragData fd) {}
#endif

#if defined(UNITY_PASS_FORWARDBASE)
void naApplyBloomGuard(inout lilFragData fd)
{
    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (!naIsFinite1(alphaMask) || alphaMask <= 1e-4) return;
    float3 col = fd.col.rgb / alphaMask;
    if (!naIsFinite3(col)) return;

    float ceiling = naGetBloomGuardCeiling();
    // Skip the write below the knee for exact identity, including on transparent pixels.
    if (max(col.r, max(col.g, col.b)) <= ceiling * 0.68) return;
    fd.col.rgb = naApplySoftShoulderColor(col, ceiling, 0.68, naGetGTSatProtect()) * alphaMask;
}
#endif

#if defined(UNITY_PASS_FORWARDBASE) && !defined(LIL_OUTLINE)
void naApplyGTTonemap(inout lilFragData fd)
{
    if (!naIsFinite1(_NaUseGTTonemap) || _NaUseGTTonemap < 0.5) return;
    if (_NaUseGTTonemap < 1.5)
    {
        naApplyBloomGuard(fd);
        return;
    }

    float strength = naIsFinite1(_NaGTStrength) ? saturate(_NaGTStrength) : 0.0;
    if (strength <= 0.001) return;
    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (!naIsFinite1(alphaMask) || alphaMask <= 1e-4) return;
    float3 col = fd.col.rgb / alphaMask;
    if (!naIsFinite3(col)) return;

    float a = naIsFinite1(_NaGTContrast) ? clamp(_NaGTContrast, 0.65, 1.55) : 1.0;
    float m = naIsFinite1(_NaGTLinearStart) ? clamp(_NaGTLinearStart, 0.12, 0.68) : 0.32;
    float3 outCol = naEvaluateGTColor(col, naGetBloomGuardCeiling(), a, m, 0.40, 1.33, strength);
    if (naIsFinite3(outCol)) fd.col.rgb = outCol * alphaMask;
}
#else
void naApplyGTTonemap(inout lilFragData fd) {}
#endif

#if defined(UNITY_PASS_FORWARDBASE) && defined(LIL_OUTLINE)
void naApplyOutlineBloomGuard(inout lilFragData fd)
{
    if (naIsBloomGuardEnabled()) naApplyBloomGuard(fd);
}
#else
void naApplyOutlineBloomGuard(inout lilFragData fd) {}
#endif

#else
float3 naEvaluateGTForwardAddWithCeil(float3 col, float maxCeil) { return col; }
float3 naEvaluateGTForwardAdd(float3 col) { return col; }
void naApplyForwardAddBloomGuard(inout lilFragData fd) {}
void naApplyGTTonemap(inout lilFragData fd) {}
void naApplyOutlineBloomGuard(inout lilFragData fd) {}
#endif

#endif // NATOON_TONEMAP_INCLUDED
