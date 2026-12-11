//------------------------------------------------------------------------------------------------------------------------------
// NaToon Stockings, Sheer Silk & Charlie Sheen Velvet Module (na_stockings.hlsl)
//   - Zero-texture view-angle denier sheer skin-through blend (pow(NdotV, power) between Outside thick rim & Inside sheer skin)
//   - Soft fabric forward-scattering sheen (removes hard plastic Fresnel specular; tints sheen with silk & shadow tones)
//   - Works consistently across ForwardBase (Main Light + GI + Vertex Lights) AND ForwardAdd (Real-Time Point/Spot Lights)
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_STOCKINGS_INCLUDED
#define NATOON_STOCKINGS_INCLUDED

#if defined(LIL_BRP) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD)) && !defined(LIL_OUTLINE)

void naApplyStockingsAlbedo(inout lilFragData fd)
{
    if (_NaUseStockings < 0.5 || _NaStockingsBlend <= 0.001) return;

    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    float nv = saturate(abs(dot(N, V)));

    // Smooth denier curve: center facing camera reveals sheer skin tint; grazing edges thicken toward outside nylon/silk tint
    float denierMask = pow(max(nv, 1e-4), max(_NaStockingsPower, 0.10));
    float3 outsideCol = naIsFinite3(_NaStockingsOutsideColor.rgb) ? max(_NaStockingsOutsideColor.rgb, 0.0) : float3(0.10, 0.09, 0.13);
    float3 insideCol  = naIsFinite3(_NaStockingsInsideColor.rgb)  ? max(_NaStockingsInsideColor.rgb, 0.0)  : float3(0.96, 0.80, 0.74);

    // Subtle double-layer thickness contour right at very extreme grazing angles
    float edgeDeepen = lerp(0.84, 1.0, smoothstep(0.0, 0.28, nv));
    float3 silkTint = lerp(outsideCol * edgeDeepen, insideCol, denierMask);

    float3 targetAlbedo = max(fd.albedo * silkTint, 0.0);
    float blend = saturate(_NaStockingsBlend);
    if (naIsFinite3(targetAlbedo))
    {
        fd.albedo = lerp(fd.albedo, targetAlbedo, blend);
        fd.col.rgb = fd.albedo;
    }
}

void naApplyStockingsSpecular(inout lilFragData fd, float unlitKeep)
{
    float nonUnlit = (1.0 - saturate(_AsUnlit)) * unlitKeep;
    if (_NaUseStockings < 0.5 || _NaStockingsSpecStr <= 0.001 || nonUnlit <= 0.001) return;

    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    float3 L = naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));
    float3 lightCol = naIsFinite3(fd.lightColor) ? min(max(fd.lightColor, 0.0), _LightMaxLimit) : float3(0.0, 0.0, 0.0);
    if (dot(lightCol, float3(1.0, 1.0, 1.0)) <= 1e-5) return;

    float3 H = naSafeNormalize(L + V, N);
    float NoH = saturate(dot(N, H));
    float NoV = saturate(abs(dot(N, V)));
    float ndl = dot(N, L);

    // Fabric dielectric forward-scatter sheen (no hard plastic Fresnel!):
    // Peak-normalized broad GGX sheen + subtle velvet microfiber grazing rim
    float rough = clamp(_NaStockingsRoughness, 0.14, 0.92);
    float a = rough * rough;
    float a2 = max(a * a, 1e-4);
    float denom = (NoH * a2 - NoH) * NoH + 1.0;
    float ggxRatio = a2 / max(denom, 1e-7);
    float normGGX = saturate(ggxRatio * ggxRatio);
    float silkLobe = pow(max(normGGX, 1e-5), 0.78) * smoothstep(-0.08, 0.35, ndl);

    // Soft nylon microfiber wrap around leg silhouette facing the light
    float microfiber = pow(saturate(1.0 - NoV), 2.2) * smoothstep(-0.25, 0.45, ndl) * 0.38;

    float3 outsideCol = naIsFinite3(_NaStockingsOutsideColor.rgb) ? max(_NaStockingsOutsideColor.rgb, 0.0) : float3(0.10, 0.09, 0.13);
    float3 insideCol  = naIsFinite3(_NaStockingsInsideColor.rgb)  ? max(_NaStockingsInsideColor.rgb, 0.0)  : float3(0.96, 0.80, 0.74);
    // Tint fabric sheen with sheer silk color + shadow color harmony so silk looks silky rather than chalky plastic
    float3 sheenTint = lerp(outsideCol + 0.18, insideCol, 0.55);
    sheenTint = lerp(sheenTint, lilGray(sheenTint).xxx, saturate(_MonochromeLighting));
    float shadowGate = lerp(0.28, 1.0, saturate(fd.shadowmix));
    #if defined(UNITY_PASS_FORWARDADD)
        float lightScale = max(_NaAddLightSpecScale, 0.0) * 0.72;
    #else
        float lightScale = 0.62;
    #endif

    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    float3 rawSheen = sheenTint * lightCol * ((silkLobe + microfiber) * shadowGate * max(_NaStockingsSpecStr, 0.0) * lightScale * nonUnlit);
    float3 sheenOut = max(rawSheen, 0.0) * alphaMask;
    if (naIsFinite3(rawSheen) && naIsFinite3(sheenOut))
    {
        fd.col.rgb += sheenOut;
    }
}

//------------------------------------------------------------------------------------------------------------------------------
// SIGGRAPH 2017 Estevez & Kulla "Production Friendly Microfacet Sheen BRDF" (Charlie Sheen Fabric & Fur Velvet)
// Inverted-Gaussian microfacet grazing scatter: gives hoodies, knit sweaters, skirts & fluffy animal ears a soft,
// tactile peach-fuzz velvet halo (peaks at grazing half-angle sin(theta_h) -> 1, strictly 0 in pitch-black darkness!).
//------------------------------------------------------------------------------------------------------------------------------
float naEvaluateCharlieSheenLobe(float3 N, float3 V, float3 L, float rough)
{
    float r = clamp(rough, 0.20, 0.95);
    float invR = rcp(r * r);
    float3 H = naSafeNormalize(L + V, N);
    float NoH = saturate(dot(N, H));
    float NoV = saturate(abs(dot(N, V)));
    float ndl = dot(N, L);
    float NoL = saturate(ndl);

    float sin2h = max(1.0 - NoH * NoH, 0.0078125);
    float charlieDist = pow(sin2h, invR * 0.5);
    float vis = rcp(4.0 * (NoL + NoV - NoL * NoV + 0.22));
    float grazingFiber = lerp(0.26, 1.0, pow(1.0 - NoV, lerp(1.35, 2.75, 1.0 - r)));
    float wrapLit = smoothstep(-0.22, 0.42, ndl);
    return saturate(charlieDist * vis * grazingFiber * 2.15) * wrapLit;
}

void naApplyCharlieSheen(inout lilFragData fd, float giActive, float3 giDomDirWS, float3 giDomColor, float giDirectionality, float hasVertexLights, float unlitKeep)
{
    float sheenStr = max(_NaSheenStrength, 0.0) * unlitKeep;
    if (_NaUseFabricSheen < 0.5 || sheenStr <= 0.001) return;

    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (!naIsFinite1(alphaMask) || alphaMask <= 1e-4) return;

    float mono = saturate(_MonochromeLighting);
    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    float3 L = naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));
    float rough = clamp(_NaSheenRoughness, 0.20, 0.95);

    float3 sheenTint = naIsFinite3(_NaSheenColor.rgb) ? max(_NaSheenColor.rgb, 0.0) : float3(0.96, 0.97, 1.02);
    sheenTint = lerp(sheenTint, lilGray(sheenTint).xxx, mono);
    // Softly harmonize velvet highlight with underlying fabric albedo so colored sweaters & ears glow authentically
    float3 fabricTint = sheenTint * lerp(float3(1.0, 1.0, 1.0), saturate(fd.albedo * 1.15 + 0.35), 0.52);

    float3 rawVelvet = float3(0.0, 0.0, 0.0);

    #if defined(UNITY_PASS_FORWARDADD)
        float3 lightCol = naIsFinite3(fd.lightColor) ? min(max(fd.lightColor, 0.0), _LightMaxLimit) : float3(0.0, 0.0, 0.0);
        if (dot(lightCol, float3(1.0, 1.0, 1.0)) > 1e-5)
        {
            float lobe = naEvaluateCharlieSheenLobe(N, V, L, rough);
            rawVelvet = fabricTint * lightCol * (lobe * sheenStr * max(_NaAddLightSpecScale, 0.0) * 0.62);
        }
    #else
        float3 mainLight = naIsFinite3(fd.lightColor) ? min(max(fd.lightColor, 0.0), _LightMaxLimit) : float3(0.0, 0.0, 0.0);
        float shadowGate = lerp(0.28, 1.0, saturate(fd.shadowmix));
        if (dot(mainLight, float3(1.0, 1.0, 1.0)) > 1e-5)
        {
            float mainLobe = naEvaluateCharlieSheenLobe(N, V, L, rough);
            rawVelvet += fabricTint * mainLight * (mainLobe * shadowGate * sheenStr * 0.68);
        }
        // Couple dominant directional GI into velvet edge sheen so colored room walls graze hoodies/ears naturally
        if (giActive > 0.001 && giDirectionality > 0.10)
        {
            float3 giCol = lerp(max(giDomColor, 0.0), lilGray(max(giDomColor, 0.0)).xxx, mono);
            float giLobe = naEvaluateCharlieSheenLobe(N, V, naSafeNormalize(giDomDirWS, L), rough);
            rawVelvet += fabricTint * giCol * (giLobe * giActive * giDirectionality * sheenStr * 0.42);
        }
        // Fold VRChat's 4 Non-Important Vertex Point Lights into Charlie Sheen velvet in dark rooms!
        float vlGain = max(_VertexLightStrength, 0.0);
        if (hasVertexLights > 0.5 && _NaUseMultiLight > 0.5 && _NaAddLightVertexPerPixel > 0.5 && vlGain > 1e-4)
        {
            float3 vDirs[4];
            float vAtt[4];
            float3 vCols[4];
            naUnpackVertexLights4(fd.positionWS, vDirs, vAtt, vCols);
            float3 vlVelvet = float3(0.0, 0.0, 0.0);
            [unroll]
            for (int k = 0; k < 4; k++)
            {
                float3 vc = naIsFinite3(vCols[k]) ? max(vCols[k], 0.0) : float3(0.0, 0.0, 0.0);
                vc = lerp(vc, lilGray(vc).xxx, mono);
                float va = naShapeMultiLightFalloff(vAtt[k], _NaAddLightFalloff);
                if (va <= 1e-4 || dot(vc, float3(1.0, 1.0, 1.0)) <= 1e-5) continue;
                float vlLobe = naEvaluateCharlieSheenLobe(N, V, vDirs[k], rough);
                vlVelvet += fabricTint * vc * (vlLobe * va * vlGain * max(_NaAddLightStrength, 0.0) * sheenStr * 0.54);
            }
            rawVelvet += min(vlVelvet, float3(1.4, 1.4, 1.4));
        }
    #endif

    if (!naIsFinite3(rawVelvet)) return;
    float3 safeVelvet = max(rawVelvet, 0.0);
    #if !defined(UNITY_PASS_FORWARDADD)
        if (naIsBloomGuardEnabled())
        {
            float3 unpremulCol = fd.col.rgb / alphaMask;
            if (!naIsFinite3(unpremulCol)) return;
            float3 headroom = max(naGetBloomGuardCeiling() * 1.04 - unpremulCol, 0.0);
            safeVelvet *= headroom / (headroom + safeVelvet + 1e-4);
        }
    #endif
    float3 outCol = fd.col.rgb + safeVelvet * alphaMask;
    if (naIsFinite3(outCol)) fd.col.rgb = outCol;
}

#else
void naApplyStockingsAlbedo(inout lilFragData fd) {}
void naApplyStockingsSpecular(inout lilFragData fd, float unlitKeep) {}
void naApplyCharlieSheen(inout lilFragData fd, float giActive, float3 giDomDirWS, float3 giDomColor, float giDirectionality, float hasVertexLights, float unlitKeep) {}
#endif

#endif // NATOON_STOCKINGS_INCLUDED
