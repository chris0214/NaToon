//------------------------------------------------------------------------------------------------------------------------------
// NaToon v1.1 Screen-Space Equal-Width Depth Rim Light
// - Pure View-Space Normal offset direction (360-degree camera-orbit stable, never flips across light direction)
// - Unity-native ComputeScreenPos depth sampling (zero flicker in SceneView, GameView, RenderTexture, Mirrors, VR)
// - Close-up width cap + grazing-angle protection (prevents nose/chin white patches when zooming in or orbiting)
// - Graceful Fresnel fallback when _CameraDepthTexture is absent
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_SS_RIM_INCLUDED
#define NATOON_SS_RIM_INCLUDED

#if !defined(LIL_PASS_FORWARDADD) && !defined(LIL_OUTLINE)

void naApplySSRim(inout lilFragData fd, float giActive, float3 giL0, float3 giL1r, float3 giL1g, float3 giL1b, float3 giDomDir, float giDirStrength, float unlitKeep)
{
    if (_NaUseSSRim < 0.5 || _NaSSRimColor.a <= 0.001)
    {
        return;
    }

    // Use camera-facing normal so Cull Off hood/skirt interiors offset outward across silhouettes instead of inward!
    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 L = naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));

    // Couple live directional GI into Rim Light (attenuated to 0.0000 in -1.0 Pitch-Dark mode so baked probes never leak!)
    float darkCrush = saturate(-_NaDarkShadowLift);
    float giCouple = (_NaUseRealtimeGI > 0.5 && giActive > 0.001) ? (_NaGIRimCoupling * giActive * saturate(1.0 - darkCrush)) : 0.0;
    float3 localEdgeGI = 0.0;
    float localEdgeLum = 0.0;
    if (giCouple > 0.001)
    {
        localEdgeGI = max(giL0 + float3(dot(giL1r, N), dot(giL1g, N), dot(giL1b, N)), 0.0);
        localEdgeLum = dot(localEdgeGI, float3(0.299, 0.587, 0.114));
        L = naSafeNormalize(lerp(L, giDomDir, giCouple * giDirStrength * 0.65), giDomDir);
    }

    float ndotl = dot(N, L);
    float rimFactor = 0.0;

    if (naHasDepthTex())
    {
        float fragEyeDepth = naWorldToEyeDepth(fd.positionWS);
        float2 centerUV = naWorldToScreenUV(fd.positionWS);
        float centerEyeDepth = naSampleEyeDepthUV(centerUV);

        // Verify this fragment is represented in _CameraDepthTexture (guards pure transparent surfaces)
        if (abs(centerEyeDepth - fragEyeDepth) < max(0.12, fragEyeDepth * 0.08))
        {
            // View-Space Normal XY always points cleanly outward across silhouettes (matches ComputeScreenPos UV axes!)
            float3 normalVS = mul((float3x3)LIL_MATRIX_V, N);
            float2 dirUV = normalVS.xy;
            float dirLen = length(dirUV);

            // Reject flat front-facing pixels whose normal points directly at camera (prevents chin/forehead patches)
            float normalSilhouetteGate = smoothstep(0.14, 0.45, dirLen);
            if (normalSilhouetteGate > 0.001)
            {
                dirUV /= max(dirLen, 1e-4);

                // Controlled resolution & distance scaling with tight close-up cap (never balloons to chunky white bars)
                float resScale = LIL_SCREENPARAMS.y / 1080.0;
                float distScale = clamp(1.15 / max(fragEyeDepth, 0.65), 0.50, 1.30);
                float pixelOffset = _NaSSRimWidth * resScale * distScale;
                float2 uvOffset = naScaleStereoUVOffset(dirUV * (pixelOffset / max(LIL_SCREENPARAMS.xy, float2(1.0, 1.0))));

                float sampleEyeDepth = naSampleEyeDepthUV(centerUV + uvOffset);
                float depthDiff = sampleEyeDepth - centerEyeDepth;

                // Distance-scaled threshold keeps close-up micro creases (nose/eyelids) clean while catching true edges
                float adaptiveThresh = _NaSSRimThreshold * clamp(fragEyeDepth * 0.85, 0.55, 2.0);
                float adaptiveSoft   = max(_NaSSRimSoftness, 0.002) * clamp(fragEyeDepth * 0.85, 0.55, 2.0);
                rimFactor = smoothstep(adaptiveThresh, adaptiveThresh + adaptiveSoft, depthDiff);

                // Grazing Fresnel + smooth directional light gating (L modulates brightness only, never jumps direction!)
                float fresnelGate = lerp(1.0, smoothstep(0.16, 0.62, 1.0 - fd.nvabs), _NaSSRimFresnelMask);
                float dirGate = lerp(1.0, smoothstep(-0.20, 0.40, ndotl), _NaSSRimLightDirWeight);
                // When strong real-time GI illuminates THIS silhouette side (even opposite the main sun!), let the colored bounce rim shine!
                if (giCouple > 0.001)
                {
                    float giRimBoost = smoothstep(0.08, 0.45, localEdgeLum) * giCouple;
                    dirGate = max(dirGate, giRimBoost);
                }
                rimFactor *= normalSilhouetteGate * fresnelGate * dirGate;
            }
        }
        else if (_NaSSRimFallbackFresnel > 0.5)
        {
            float fresnel = pow(saturate(1.0 - fd.nvabs), 4.0);
            float dirGate = lerp(1.0, smoothstep(-0.15, 0.40, ndotl), _NaSSRimLightDirWeight);
            rimFactor = smoothstep(0.34, 0.48, fresnel * dirGate);
        }
    }
    else if (_NaSSRimFallbackFresnel > 0.5)
    {
        float fresnel = pow(saturate(1.0 - fd.nvabs), 4.0);
        float dirGate = lerp(1.0, smoothstep(-0.15, 0.40, ndotl), _NaSSRimLightDirWeight);
        rimFactor = smoothstep(0.34, 0.48, fresnel * dirGate);
    }

    // Suppress downward-facing shoe sole creases so sneakers pressing onto the floor don't get a glowing bottom hover-outline
    float soleGroundGate = smoothstep(-0.65, -0.15, N.y);
    rimFactor *= soleGroundGate * lerp(1.0, fd.shadowmix, _NaSSRimShadowMask * (1.0 - giCouple * 0.65));
    #if LIL_RENDER == 2
        rimFactor *= fd.col.a;
    #endif

    float3 safeLightCol = naIsFinite3(fd.lightColor) ? max(fd.lightColor, 0.0) : float3(0.0, 0.0, 0.0);
    float3 lightMul = lerp(float3(1.0, 1.0, 1.0), safeLightCol, _NaSSRimEnableLighting);
    // In pitch-black 0-light rooms or negative dark-crush modes, strictly extinguish scene-lit rim to 0.0000
    // (preserves unlit glowing rim when _NaSSRimEnableLighting == 0!)
    float rimLightPresence = max(dot(safeLightCol, float3(0.2126, 0.7152, 0.0722)), dot(max(fd.col.rgb, 0.0), float3(0.2126, 0.7152, 0.0722)));
    float rimDarkCutWeight = saturate(max(_NaSSRimEnableLighting * 2.5, darkCrush * step(0.01, _NaSSRimEnableLighting)));
    float darkRimGate = lerp(1.0, smoothstep(0.004, 0.10, rimLightPresence), rimDarkCutWeight);
    lightMul *= darkRimGate;
    float3 rimRGB = _NaSSRimColor.rgb * lightMul;
    if (giCouple > 0.001 && localEdgeLum > 0.02)
    {
        // Weight GI rim染色 by actual bounce saturation (edgeChroma) with strict energy conservation (NO artificial 0.65 floor!)
        float maxC = max(localEdgeGI.r, max(localEdgeGI.g, localEdgeGI.b));
        float minC = min(localEdgeGI.r, min(localEdgeGI.g, localEdgeGI.b));
        float edgeChroma = saturate((maxC - minC) / max(maxC, 0.05));
        float3 vividBounce = (localEdgeGI / max(maxC, 0.05)) * min(maxC * 1.30, 1.55);
        vividBounce = lerp(vividBounce, lilGray(vividBounce).xxx, saturate(_MonochromeLighting));
        float tintAmt = giCouple * smoothstep(0.04, 0.30, maxC) * lerp(0.25, 1.0, edgeChroma);
        rimRGB = lerp(rimRGB, vividBounce * darkRimGate, tintAmt);
    }
    float litRimKeep = lerp(1.0, unlitKeep, saturate(_NaSSRimEnableLighting * 1.35));
    float alpha = saturate(rimFactor * _NaSSRimColor.a * litRimKeep);

    float3 rimTarget = max(fd.col.rgb * 0.50 + rimRGB * 0.80, fd.col.rgb + rimRGB * 0.48);
    if (!naIsFinite3(rimTarget) || !naIsFinite1(alpha)) return;
    if (naIsBloomGuardEnabled())
    {
        float alphaMask = naGetTransparentAlphaMask(fd.col.a);
        if (!naIsFinite1(alphaMask) || alphaMask <= 1e-4) return;
        float3 rimAdd = max(rimTarget - fd.col.rgb, 0.0) * alpha;
        float3 unpremulCol = fd.col.rgb / alphaMask;
        float3 unpremulRimAdd = rimAdd / alphaMask;
        if (!naIsFinite3(unpremulCol) || !naIsFinite3(unpremulRimAdd)) return;

        float3 headroom = max(naGetBloomGuardCeiling() * 1.06 - unpremulCol, 0.0);
        float3 safeRimAdd = unpremulRimAdd * (headroom / (headroom + unpremulRimAdd + 1e-4));
        float3 outCol = (unpremulCol + safeRimAdd) * alphaMask;
        if (naIsFinite3(outCol)) fd.col.rgb = max(outCol, 0.0);
    }
    else
    {
        float3 outCol = lerp(fd.col.rgb, rimTarget, alpha);
        if (naIsFinite3(outCol)) fd.col.rgb = outCol;
    }
}

#endif

#endif // NATOON_SS_RIM_INCLUDED
