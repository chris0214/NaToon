//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.0.1 Dual-Color Metal MatCap & Stylized Cel Top-Layer Specular (na_metal_matcap.hlsl)
//   - Works out-of-the-box with ZERO external texture (procedural anime studio metal dome) OR optional custom MatCap texture
//   - Zero pitch-black self-glow: derives actual surface illumination from accumulated lighting (Main + Ambient + GI + 4 Vertex Lights!)
//   - 100% premultiplied-alpha safe on Transparent / OnePass / TwoPass materials (zero solid-metal leaks on Alpha=0 pixels!)
//   - Optional masking via stock lilToon MetallicGlossMap so clothes & metallic buckles/chains share one material cleanly
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_METAL_MATCAP_INCLUDED
#define NATOON_METAL_MATCAP_INCLUDED

#if defined(LIL_BRP) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD)) && !defined(LIL_OUTLINE)

float naEvaluateProceduralMetalDome(float3 normalVS, float scaleX)
{
    float2 n = float2(normalVS.x * scaleX, normalVS.y);
    float upperSoftbox = smoothstep(0.08, 0.62, n.y) * smoothstep(1.05, 0.15, abs(n.x));
    float hGlint = (n.y - 0.12) * 4.2;
    float horizonGlint = exp(-(hGlint * hGlint)) * 0.85;
    float sideRim = smoothstep(0.35, 0.92, abs(n.x)) * smoothstep(-0.35, 0.35, n.y) * 0.45;
    float lowerBounce = smoothstep(-0.15, -0.78, n.y) * 0.24;
    return saturate(max(max(upperSoftbox * 0.95, horizonGlint), sideRim) + lowerBounce);
}

void naApplyMetalMatCap(inout lilFragData fd, float giActive, float3 giDomColor, float unlitKeep)
{
    if (_NaUseMetalMatCap < 0.5 || _NaMetalStrength <= 0.001 || unlitKeep <= 0.001) return;

    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (alphaMask <= 1e-4) return;

    float metalMask = saturate(_NaMetalStrength) * unlitKeep;
    #if defined(LIL_FEATURE_REFLECTION) && defined(LIL_FEATURE_MetallicGlossMap)
        if (_NaMetalUseMask > 0.001)
        {
            // When user leaves stock lilToon Reflection OFF (_Metallic == 0), still read _MetallicGlossMap.r directly
            // since _NaMetalUseMask is an explicit opt-in mask for shared cloth+buckle materials.
            float metalScale = (_Metallic > 0.001) ? saturate(_Metallic) : 1.0;
            float mapM = LIL_SAMPLE_2D_ST(_MetallicGlossMap, sampler_MainTex, fd.uvMain).r * metalScale;
            metalMask *= lerp(1.0, saturate(mapM), saturate(_NaMetalUseMask));
        }
    #endif
    if (metalMask <= 0.001) return;

    float mono = saturate(_MonochromeLighting);
    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    float3 L = naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));
    float3 H = naSafeNormalize(L + V, N);
    float NoH = saturate(dot(N, H));
    float NoL = saturate(dot(N, L));

    float3 lightCol = naIsFinite3(fd.lightColor) ? min(max(fd.lightColor, 0.0), _LightMaxLimit) : float3(0.0, 0.0, 0.0);

    #if !defined(UNITY_PASS_FORWARDADD)
        // Un-premultiply fd.col.rgb so Transparent materials compute exact lighting & never leak onto Alpha=0 pixels!
        float3 unpremulCol = max(fd.col.rgb / alphaMask, 0.0);

        float3 normalVS = naSafeNormalize(mul((float3x3)LIL_MATRIX_V, N), float3(0.0, 0.0, 1.0));
        float scaleX = clamp(_NaMetalScale, 0.25, 2.5);

        float matcapVal = 0.0;
        if (_NaMetalUseTex > 0.5)
        {
            float2 mcUV = saturate(normalVS.xy * float2(scaleX, 1.0) * 0.5 + 0.5);
            matcapVal = saturate(LIL_SAMPLE_2D_LOD(_NaMetalMatCapTex, lil_sampler_linear_clamp, mcUV, 0).r);
        }
        else
        {
            matcapVal = naEvaluateProceduralMetalDome(normalVS, scaleX);
        }

        float3 darkCol   = naIsFinite3(_NaMetalDarkColor.rgb)   ? max(_NaMetalDarkColor.rgb, 0.0)   : float3(0.24, 0.27, 0.36);
        float3 lightTint = naIsFinite3(_NaMetalLightColor.rgb)  ? max(_NaMetalLightColor.rgb, 0.0)  : float3(1.18, 1.15, 1.08);
        float3 shadMul   = naIsFinite3(_NaMetalShadowColor.rgb) ? max(_NaMetalShadowColor.rgb, 0.0) : float3(0.55, 0.58, 0.74);

        float3 envMetal = lerp(darkCol, lightTint, matcapVal);
        if (giActive > 0.001 && mono < 0.999)
        {
            float giLum = dot(giDomColor, float3(0.299, 0.587, 0.114));
            if (giLum > 0.04)
            {
                float3 giNorm = clamp(giDomColor / max(giLum, 0.04), 0.55, 1.55);
                envMetal *= lerp(float3(1.0, 1.0, 1.0), giNorm, saturate(giActive * 0.35) * (1.0 - mono));
            }
        }
        envMetal = lerp(envMetal, lilGray(envMetal).xxx, mono);

        // Recover actual accumulated illumination (Main Light + Ambient + Baked Probes + Realtime GI + 4 Vertex Lights!)
        // Guarantees 0.0 output in pitch-black darkness (zero night-glow!) AND preserves 100% of colored 4-Vertex-Lights!
        float maxAlb = max(max(fd.albedo.r, fd.albedo.g), fd.albedo.b);
        float3 safeAlbedo = max(fd.albedo, float3(0.08, 0.08, 0.08));
        float3 accumIrr = (maxAlb > 0.02) ? min(unpremulCol / safeAlbedo, float3(4.0, 4.0, 4.0)) : lightCol;
        float litMask = saturate(fd.shadowmix);
        // Combine direct light & accumulated bounce/vertex lights cleanly without any artificial dark-room floor!
        float3 metalIllum = max(accumIrr, lightCol * lerp(0.18, 1.0, litMask));

        float3 shadowHarm = lerp(lerp(shadMul, float3(1.0, 1.0, 1.0), 0.35), float3(1.0, 1.0, 1.0), litMask);
        shadowHarm = lerp(shadowHarm, lilGray(shadowHarm).xxx, mono);
        float3 metalBody = fd.albedo * envMetal * shadowHarm * metalIllum;

        // Two-tier metallic specular: smooth base sheen + crisp anime top-layer cut (driven by real light, 0 in pitch-black!)
        float specBase = pow(max(NoH, 1e-4), max(_NaMetalSpecPow, 2.0));
        float topCut = smoothstep(_NaMetalTopRange - 0.04, _NaMetalTopRange + 0.04, specBase);
        float3 topColor = naIsFinite3(_NaMetalTopColor.rgb) ? max(_NaMetalTopColor.rgb, 0.0) : float3(1.15, 1.12, 1.05);
        topColor = lerp(topColor, lilGray(topColor).xxx, mono);
        float3 effLightTint = lerp(lightTint, lilGray(lightTint).xxx, mono);
        float3 metalSpec = lerp(fd.albedo * effLightTint * specBase * 0.65, topColor * 1.15, topCut) * lightCol * (max(_NaMetalSpecMul, 0.0) * lerp(0.18, 1.0, litMask) * smoothstep(-0.05, 0.18, dot(N, L)));

        float3 blendedMetal = lerp(unpremulCol, metalBody, metalMask) + metalSpec * metalMask;
        if (naIsFinite3(blendedMetal))
        {
            fd.col.rgb = max(blendedMetal, 0.0) * alphaMask;
        }
    #else
        // ForwardAdd: crisp colored metallic glint + top-layer cel highlight driven purely by this Point/Spot light!
        if (_NaMetalSpecMul > 0.001 && NoL > 0.001)
        {
            float specBase = pow(max(NoH, 1e-4), max(_NaMetalSpecPow, 2.0));
            float topCut = smoothstep(_NaMetalTopRange - 0.05, _NaMetalTopRange + 0.05, specBase);
            float3 topColor = naIsFinite3(_NaMetalTopColor.rgb) ? max(_NaMetalTopColor.rgb, 0.0) : float3(1.15, 1.12, 1.05);
            float3 lightTint = naIsFinite3(_NaMetalLightColor.rgb) ? max(_NaMetalLightColor.rgb, 0.0) : float3(1.18, 1.15, 1.08);
            topColor = lerp(topColor, lilGray(topColor).xxx, mono);
            lightTint = lerp(lightTint, lilGray(lightTint).xxx, mono);
            float3 rawAddSpec = lerp(fd.albedo * lightTint * specBase * 0.72, topColor, topCut) * lightCol * (max(_NaMetalSpecMul, 0.0) * max(_NaAddLightSpecScale, 0.0) * smoothstep(0.0, 0.16, NoL) * metalMask * 0.85);
            float3 addSpec = naEvaluateGTForwardAdd(max(rawAddSpec, 0.0)) * alphaMask;
            if (naIsFinite3(addSpec))
            {
                fd.col.rgb += max(addSpec, 0.0);
            }
        }
    #endif
}

#else
void naApplyMetalMatCap(inout lilFragData fd, float giActive, float3 giDomColor, float unlitKeep) {}
#endif

#endif // NATOON_METAL_MATCAP_INCLUDED
