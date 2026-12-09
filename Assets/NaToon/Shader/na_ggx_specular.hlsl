//------------------------------------------------------------------------------------------------------------------------------
// NaToon v2.5 Stylized Custom GGX Specular with Edge Dispersion / Oil-Film (na_ggx_specular.hlsl)
// Clean-room stylized PBR+NPR specular lobe:
//   - Custom GGX NDF with artist HighlightScale & FalloffPower sharpness control
//   - Peak-normalized [0..1] highlight response (consistent dispersion color across all roughness values, zero blow-out!)
//   - Spectral / oil-film chromatic edge dispersion around the bright white specular core
//   - Optional lilToon SmoothnessTex modulation + Albedo/Metallic tint blending
//   - Strict shadow-side clamping so shaded cloth/skin stays crisp and oil-free
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_GGX_SPECULAR_INCLUDED
#define NATOON_GGX_SPECULAR_INCLUDED

#if defined(LIL_BRP) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD)) && !defined(LIL_OUTLINE)

float3 naSpectralOilPalette(float phase)
{
    // Smooth cosine iridescent palette (warm gold -> coral -> magenta -> cyan -> pearl)
    return 0.5 + 0.5 * cos(6.2831853 * (phase + float3(0.0, 0.33, 0.67)));
}

void naApplyCustomGGXSpecular(inout lilFragData fd, float giActive, float3 giDomDirWS, float3 giDomColor, float giDirectionality, float unlitKeep)
{
    if (_NaUseGGXSpec < 0.5 || _NaGGXStrength <= 0.001 || unlitKeep <= 0.001) return;

    float mono = saturate(_MonochromeLighting);
    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    float3 L = naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));
    float3 lightCol = naIsFinite3(fd.lightColor) ? min(max(fd.lightColor, 0.0), _LightMaxLimit) : float3(1.0, 1.0, 1.0);

    // Gently incorporate live GI dominant direction/tint so metal buckles & leather shoes catch colored neon/wall reflections!
    #if defined(UNITY_PASS_FORWARDBASE)
        if (giActive > 0.001 && giDirectionality > 0.12)
        {
            float giWeight = saturate(giActive * giDirectionality * 0.28);
            L = naSafeNormalize(lerp(L, naSafeNormalize(giDomDirWS, L), giWeight), L);
            float3 giCol = lerp(giDomColor, lilGray(giDomColor).xxx, mono);
            lightCol = max(lightCol, giCol * (giActive * 0.45));
        }
    #endif

    // Optional modulation from stock lilToon _SmoothnessTex if assigned & requested
    float effRoughness = clamp(_NaGGXRoughness, 0.04, 0.96);
    #if defined(LIL_FEATURE_REFLECTION) && defined(LIL_FEATURE_SmoothnessTex)
        if (_NaGGXUseSmoothMap > 0.001)
        {
            float mapSmooth = LIL_SAMPLE_2D_ST(_SmoothnessTex, sampler_MainTex, fd.uvMain).r;
            float mapRough = clamp(1.0 - mapSmooth * _Smoothness, 0.04, 0.96);
            effRoughness = lerp(effRoughness, mapRough, saturate(_NaGGXUseSmoothMap));
        }
    #endif

    float3 H = naSafeNormalize(L + V, N);
    float NoH = saturate(dot(N, H));
    float NoV = saturate(abs(dot(N, V)));
    float NoL = saturate(dot(N, L));

    // Custom Stylized GGX NDF with HighlightScale
    // Algebraically exact peak-normalized GGX NDF: D(NoH)/D(1) = (alpha2 / denom)^2.
    // Avoids premature denominator-squared clamp on mirror/low-roughness metals (roughness 0.04..0.17)!
    float alpha = max(0.0025, effRoughness * effRoughness * max(_NaGGXScale, 0.05));
    float alpha2 = alpha * alpha;
    float denom = (NoH * alpha2 - NoH) * NoH + 1.0;
    float ggxRatio = alpha2 / max(denom, 1e-7);
    float normGGX = saturate(ggxRatio * ggxRatio);

    // Stylized FalloffPower (higher -> crisp cel-cut specular; lower -> silky PBR sheen)
    float specShape = pow(max(normGGX, 1e-5), max(_NaGGXFalloff, 0.2));

    // Smooth grazing Fresnel boost for leather / vinyl / metal edges
    float fresnel = lerp(0.65, 1.25, pow(1.0 - NoV, 4.0));

    // Strict shadow-side clamp (keeps shadows clean and prevents greasy specular blobs inside dark cloth!)
    #if defined(UNITY_PASS_FORWARDADD)
        float shadowGate = smoothstep(0.0, 0.15, NoL);
    #else
        float litPresence = saturate(fd.shadowmix) * smoothstep(-0.08, 0.18, dot(N, L));
        float shadowGate = lerp(saturate(_NaGGXShadowClamp), 1.0, litPresence);
    #endif

    // Chromatic Edge Dispersion / Oil-Film Iridescence:
    // Core stays crisp _NaGGXCoreColor; skirt/halo around the core shifts smoothly across the dispersion palette.
    float edgeHalo = saturate(normGGX * (1.0 - normGGX) * 4.0);
    float phase = (1.0 - normGGX) * 0.72 + (1.0 - NoV) * 0.42 + _NaGGXHueShift;
    float3 oilColor = naSpectralOilPalette(phase);
    float3 coreCol = lerp(_NaGGXCoreColor.rgb, lilGray(_NaGGXCoreColor.rgb).xxx, mono);
    float3 dispTint = lerp(coreCol, coreCol * lerp(float3(1.0, 1.0, 1.0), oilColor * 1.45, edgeHalo), saturate(_NaGGXDispersion) * (1.0 - mono));

    // Blend metallic/albedo tinting
    float3 metalTint = lerp(float3(1.0, 1.0, 1.0), max(fd.albedo, 0.08) * 1.25, saturate(_NaGGXAlbedoTint));

    // Independent Local-Light Specular Gain in ForwardAdd so point/spot lamps carve crisp highlights on armor, straps, shoes & cloth!
    #if defined(UNITY_PASS_FORWARDADD)
        float addSpecBoost = max(_NaAddLightSpecScale, 0.0);
    #else
        float addSpecBoost = 1.0;
    #endif

    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    float3 rawSpec = dispTint * metalTint * lightCol * (specShape * fresnel * shadowGate * _NaGGXStrength * addSpecBoost * 0.92 * unlitKeep);
    #if defined(UNITY_PASS_FORWARDADD)
        rawSpec = naEvaluateGTForwardAdd(max(rawSpec, 0.0));
    #endif
    float3 specFinal = rawSpec * alphaMask;

    if (naIsFinite3(specFinal))
    {
        fd.col.rgb += max(specFinal, 0.0);
    }
}

#else
void naApplyCustomGGXSpecular(inout lilFragData fd, float giActive, float3 giDomDirWS, float3 giDomColor, float giDirectionality, float unlitKeep) {}
#endif

#endif // NATOON_GGX_SPECULAR_INCLUDED
