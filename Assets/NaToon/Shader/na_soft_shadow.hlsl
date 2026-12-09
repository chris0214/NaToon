//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.0 High-Quality Dual-Tier Soft Shadow & Anime Cast-Shadow Engine (na_soft_shadow.hlsl)
//   - High Mode: 16-tap Depth-Aware Bilateral Rotated Vogel PCF (Directional), 8+16-tap Lite PCSS (Spot), 12-tap Vogel Disk (Point)
//   - Slope-Scale Grazing-Angle Anti-Acne Guard (eliminates dark shadowmap stripes across cloth folds & curved cheeks)
//   - Sigmoid Anime Shadow Clarity Reshaping (_NaCastShadowSharpness: denoises blocky shadowmaps FIRST, then sculpts crisp cel curves!)
//   - Cast-Shadow Terminator Warm SSS Red/Coral Band (_NaCastShadowEdgeSSS + _NaCastShadowEdgeColor) + Anti-Mud Saturation Purify
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_SOFT_SHADOW_INCLUDED
#define NATOON_SOFT_SHADOW_INCLUDED

static const float NA_PI = 3.14159265359;
static const float NA_GOLDEN_ANGLE = 2.39996322973;

// Public Jorge Jimenez (2014) Interleaved Gradient Noise
float naInterleavedGradientNoise(float2 pixelPos)
{
    return frac(52.9829189 * frac(dot(pixelPos, float2(0.06711056, 0.00583715))));
}

float2 naVogelDiskSample(int sampleIndex, int sampleCount, float phi)
{
    float r = sqrt(((float)sampleIndex + 0.5) / (float)sampleCount);
    float theta = (float)sampleIndex * NA_GOLDEN_ANGLE + phi;
    float s, c;
    sincos(theta, s, c);
    return float2(c, s) * r;
}

// Smooth Sigmoid shadow-clarity reshaping (shared by ForwardBase main shadows & ForwardAdd local shadows!):
// sharpness = 0 -> untouched silky soft penumbra; sharpness = 1 -> crisp, anti-aliased cel shadow boundary!
float naReshapeCastShadow(float rawAtten, float sharpness)
{
    float s = saturate(rawAtten);
    float k = saturate(sharpness);
    if (k <= 0.001) return s;

    // Smooth Sigmoid curve centered at 0.50 (re-normalized exactly to [0..1] so pure 0 stays 0 and pure 1 stays 1!)
    float slope = lerp(1.0, 11.0, k * k);
    float halfSpan = rcp(1.0 + exp(-0.5 * slope)) - 0.5;
    float sig = (rcp(1.0 + exp(-(s - 0.5) * slope)) - 0.5) / max(halfSpan, 1e-4) * 0.5 + 0.5;
    return lerp(s, saturate(sig), k);
}

#if defined(LIL_BRP)

//------------------------------------------------------------------------------------------------------------------------------
// Path A: Directional Light Screen-Space Shadow Mask (ForwardBase, SHADOWS_SCREEN)
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD) && defined(SHADOWS_SCREEN) && !defined(UNITY_NO_SCREENSPACE_SHADOWS)
float naSampleDirectionalSoftShadow(float4 shadowCoord, float4 positionCS, float3 positionWS, float centerAtten)
{
    #if defined(LIGHTMAP_ON)
        return centerAtten;
    #else
    if (_NaSoftShadowMode < 0.5 || _NaSoftShadowRadius <= 0.001 || _NaCastShadowRecv <= 0.001)
    {
        return centerAtten;
    }
    #if defined(LIL_FEATURE_SHADOW) && defined(LIL_FEATURE_RECEIVE_SHADOW) && !defined(LIL_LITE) && !defined(LIL_GEM)
        float naMaxShadowRecv = max(_ShadowReceive, _Shadow2ndReceive);
        #if defined(LIL_FEATURE_SHADOW_3RD)
            naMaxShadowRecv = max(naMaxShadowRecv, _Shadow3rdReceive);
        #endif
        if (!_UseShadow || naMaxShadowRecv <= 0.001) return centerAtten;
    #endif

    // Always derive screen UV via ComputeScreenPos(positionWS) rather than shadowCoord.xy / shadowCoord.w:
    // under SHADOWS_SHADOWMASK (AutoLight.cginc:132), shadowCoord.xy holds lightmapUV (0,0) instead of screenPos!
    float2 centerUV = naWorldToScreenUV(positionWS);
    float2 baseUV = centerUV;
    float2 invScreen = rcp(max(LIL_SCREENPARAMS.xy, float2(1.0, 1.0)));

    float fragEyeDepth = naWorldToEyeDepth(positionWS);
    bool hasDepth = naHasDepthTex();
    float centerEyeDepth = hasDepth ? naSampleEyeDepthUV(centerUV) : fragEyeDepth;

    // Resolution & distance adaptive pixel radius so softness feels consistent at close-up and mid-range.
    float resScale = LIL_SCREENPARAMS.y / 1080.0;
    float distScale = (_NaSoftShadowMode > 1.5) ? clamp(1.35 / max(fragEyeDepth, 0.50), 0.65, 1.85) : 1.0;
    float penumbraScale = (_NaSoftShadowMode > 1.5) ? (1.0 + _NaSoftShadowPenumbra * 1.15) : 1.0;
    float pixelRadius = _NaSoftShadowRadius * 1.65 * resScale * distScale * penumbraScale;

    // High Mode upgraded to 16-tap Depth-Aware Bilateral Vogel Disk for ultra-clean denoising before Sigmoid reshaping!
    int sampleCount = (_NaSoftShadowMode > 1.5) ? 16 : 6;
    float phi = naInterleavedGradientNoise(positionCS.xy) * (2.0 * NA_PI);

    // Distance-adapted bilateral sensitivity stops shadows leaking across silhouettes while staying silky on curved skin
    float bilateralScale = clamp(28.0 / max(fragEyeDepth * 0.65, 0.45), 14.0, 48.0);
    float rawCenter = UNITY_SAMPLE_SCREEN_SHADOW(_ShadowMapTexture, float4(naClampStereoUV(baseUV), 0.0, 1.0));
    float accumShadow = rawCenter * 0.35;
    float accumWeight = 0.35;

    [loop]
    for (int i = 0; i < sampleCount; i++)
    {
        float2 disk = naVogelDiskSample(i, sampleCount, phi);
        float2 offsetUV = naScaleStereoUVOffset(disk * pixelRadius * invScreen);
        float2 sampleUV = naClampStereoUV(baseUV + offsetUV);
        float s = UNITY_SAMPLE_SCREEN_SHADOW(_ShadowMapTexture, float4(sampleUV, 0.0, 1.0));

        float w = 1.0;
        if (hasDepth)
        {
            float sampleEyeDepth = naSampleEyeDepthUV(centerUV + offsetUV);
            float depthDelta = abs(sampleEyeDepth - centerEyeDepth);
            w = exp(-depthDelta * bilateralScale);
        }

        accumShadow += s * w;
        accumWeight += w;
    }

    float pcfRealtime = accumShadow / max(accumWeight, 1e-4);
    float zDist = dot(_WorldSpaceCameraPos.xyz - positionWS, UNITY_MATRIX_V[2].xyz);
    float fadeDist = UnityComputeShadowFadeDistance(positionWS, zDist);
    float rtToBakedFade = UnityComputeShadowFade(fadeDist);
    float bakedOcc = UnitySampleBakedOcclusion(float2(0.0, 0.0), positionWS);
    return UnityMixRealtimeAndBakedShadows(pcfRealtime, bakedOcc, rtToBakedFade);
    #endif
}
#endif

// Shared ForwardAdd local shadow fade & baked shadowmask mixer (used by both Spot and Point soft shadows)
#if defined(LIL_PASS_FORWARDADD) && ((defined(SPOT) && defined(SHADOWS_DEPTH)) || defined(SHADOWS_CUBE))
float naMixLocalShadowWithFadeAndBaked(float rawShadow, float3 positionWS, float2 uv1)
{
    float rtShadow = lerp(_LightShadowData.r, 1.0, rawShadow);
    float zDist = dot(_WorldSpaceCameraPos.xyz - positionWS, UNITY_MATRIX_V[2].xyz);
    float fadeDist = UnityComputeShadowFadeDistance(positionWS, zDist);
    float rtToBakedFade = UnityComputeShadowFade(fadeDist);
    float2 lmUV = uv1 * unity_LightmapST.xy + unity_LightmapST.zw;
    float bakedOcc = UnitySampleBakedOcclusion(lmUV, positionWS);
    return UnityMixRealtimeAndBakedShadows(rtShadow, bakedOcc, rtToBakedFade);
}
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Path B: Spot Light Raw Depth Shadow Map (ForwardAdd, SPOT + SHADOWS_DEPTH)
//------------------------------------------------------------------------------------------------------------------------------
#if defined(LIL_PASS_FORWARDADD) && defined(SPOT) && defined(SHADOWS_DEPTH)
#if !defined(SHADOWMAPSAMPLER_AND_TEXELSIZE_DEFINED)
    float4 _ShadowMapTexture_TexelSize;
#endif

#if (defined(SHADER_API_D3D11) && defined(SHADOWS_NATIVE)) || !defined(SHADOWS_NATIVE)
    #define NA_SPOT_PCSS_SUPPORTED 1
    float naSampleSpotRawDepth(float2 uv)
    {
        #if defined(SHADER_API_D3D11) && defined(SHADOWS_NATIVE)
            return _ShadowMapTexture.SampleLevel(lil_sampler_linear_clamp, uv, 0).r;
        #else
            return UNITY_SAMPLE_DEPTH(tex2D(_ShadowMapTexture, uv));
        #endif
    }
#else
    #define NA_SPOT_PCSS_SUPPORTED 0
#endif

float naSampleSpotCompare(float2 uv, float compareZ)
{
    #if defined(SHADOWS_NATIVE)
        return UNITY_SAMPLE_SHADOW(_ShadowMapTexture, float3(uv, compareZ));
    #else
        float d = UNITY_SAMPLE_DEPTH(tex2D(_ShadowMapTexture, uv));
        #if defined(UNITY_REVERSED_Z)
            return step(d, compareZ);
        #else
            return step(compareZ, d);
        #endif
    #endif
}

float naSampleSpotSoftShadow(float4 shadowCoord, float4 positionCS, float3 positionWS, float2 uv1, float origShadow)
{
    if (_NaSoftShadowMode < 0.5 || _NaSoftShadowRadius <= 0.001 || _NaAddLightShadowStr <= 0.001)
    {
        return origShadow;
    }

    float invW = rcp(max(shadowCoord.w, 1e-5));
    float3 proj = shadowCoord.xyz * invW;
    if (proj.x < 0.0 || proj.x > 1.0 || proj.y < 0.0 || proj.y > 1.0)
    {
        return origShadow;
    }

    float2 texelSize = (dot(_ShadowMapTexture_TexelSize.xy, _ShadowMapTexture_TexelSize.xy) > 1e-12)
        ? _ShadowMapTexture_TexelSize.xy
        : float2(1.0 / 2048.0, 1.0 / 2048.0);
    float phi = naInterleavedGradientNoise(positionCS.xy) * (2.0 * NA_PI);
    float receiverZ = proj.z;
    float filterUVRadius = _NaSoftShadowRadius * texelSize.x;

    // High Mode: Upgraded 8-tap Vogel Blocker Search + 16-tap Variable-Radius Vogel PCSS!
    #if NA_SPOT_PCSS_SUPPORTED
    if (_NaSoftShadowMode > 1.5)
    {
        // Perspective NDC depth compression scales quadratically with distance (|dz_ndc/dz| proportional to receiverZ^2 in Reversed-Z).
        // Scaling blocker bias prevents fixed bias from swallowing real occluders at mid/far spot distances!
        #if defined(UNITY_REVERSED_Z)
            float perspBiasScale = clamp(receiverZ * receiverZ * 12.0, 0.0005, 1.0);
        #else
            float invZ = 1.0 - receiverZ;
            float perspBiasScale = clamp(invZ * invZ * 12.0, 0.0005, 1.0);
        #endif
        float scaledBias = _NaSoftShadowBias * perspBiasScale;

        float searchRadius = max(filterUVRadius * (1.2 + _NaSoftShadowPenumbra * 1.5), texelSize.x * 2.0);
        float blockerSum = 0.0;
        float blockerCount = 0.0;

        [unroll]
        for (int b = 0; b < 8; b++)
        {
            float2 bOff = naVogelDiskSample(b, 8, phi) * searchRadius;
            float d = naSampleSpotRawDepth(saturate(proj.xy + bOff));
            #if defined(UNITY_REVERSED_Z)
                bool isBlocker = (d > receiverZ + scaledBias);
            #else
                bool isBlocker = (d < receiverZ - scaledBias);
            #endif
            if (isBlocker)
            {
                blockerSum += d;
                blockerCount += 1.0;
            }
        }

        if (blockerCount < 0.5)
        {
            // Fallback to Unity's verified origShadow (preserves shadow fade, baked occlusion, and grazing occluders!)
            return origShadow;
        }

        float avgBlocker = blockerSum / blockerCount;
        #if defined(UNITY_REVERSED_Z)
            float depthRatio = saturate((avgBlocker - receiverZ) / max(1.0 - avgBlocker, 0.02));
        #else
            float depthRatio = saturate((receiverZ - avgBlocker) / max(avgBlocker, 0.02));
        #endif
        float penumbraScale = lerp(0.18, 1.0 + _NaSoftShadowPenumbra * 2.0, saturate(depthRatio * 6.0));
        filterUVRadius *= penumbraScale;
    }
    #endif

    int pcfCount = (_NaSoftShadowMode > 1.5) ? 16 : 6;
    float pcfPhi = phi + 1.17;
    float shadowSum = 0.0;

    [loop]
    for (int i = 0; i < pcfCount; i++)
    {
        float2 off = naVogelDiskSample(i, pcfCount, pcfPhi) * filterUVRadius;
        shadowSum += naSampleSpotCompare(saturate(proj.xy + off), receiverZ);
    }

    float rawShadow = shadowSum / (float)pcfCount;
    return naMixLocalShadowWithFadeAndBaked(rawShadow, positionWS, uv1);
}
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Path C: Point Light Cubemap Soft Shadow (ForwardAdd, POINT / POINT_COOKIE + SHADOWS_CUBE)
// Upgraded IGN-rotated orthonormal Vogel disk (6-tap Eco / 12-tap High)
//------------------------------------------------------------------------------------------------------------------------------
#if defined(LIL_PASS_FORWARDADD) && defined(SHADOWS_CUBE)
float naSamplePointSoftShadow(float3 vec, float4 positionCS, float3 positionWS, float2 uv1, float origShadow)
{
    if (_NaSoftShadowMode < 0.5 || _NaSoftShadowRadius <= 0.001 || _NaAddLightShadowStr <= 0.001)
    {
        return origShadow;
    }

    float vecLen = length(vec);
    if (vecLen <= 1e-4)
    {
        return origShadow;
    }
    float3 dir = vec / vecLen;

    float3 refUp = (abs(dir.y) < 0.92) ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
    float3 tangU = normalize(cross(refUp, dir));
    float3 tangV = cross(dir, tangU);

    float penumbraScale = (_NaSoftShadowMode > 1.5) ? (1.0 + _NaSoftShadowPenumbra * 0.85) : 1.0;
    float diskRadius = max(vecLen * 0.0065, 0.0035) * _NaSoftShadowRadius * penumbraScale;

    #if defined(SHADOWS_CUBE_IN_DEPTH_TEX)
        float3 absVec = abs(vec);
        float dominantAxis = max(max(absVec.x, absVec.y), absVec.z);
        dominantAxis = max(0.00001, dominantAxis - _LightProjectionParams.z);
        dominantAxis *= _LightProjectionParams.w;
        float mydist = -_LightProjectionParams.x + _LightProjectionParams.y / dominantAxis;
        #if defined(UNITY_REVERSED_Z)
            mydist = 1.0 - mydist;
        #endif
    #else
        float mydist = vecLen * _LightPositionRange.w * _LightProjectionParams.w;
    #endif

    int sampleCount = (_NaSoftShadowMode > 1.5) ? 12 : 6;
    float phi = naInterleavedGradientNoise(positionCS.xy) * (2.0 * NA_PI);
    float shadowSum = 0.0;

    [loop]
    for (int i = 0; i < sampleCount; i++)
    {
        float2 disk = naVogelDiskSample(i, sampleCount, phi) * diskRadius;
        float3 sampleVec = vec + tangU * disk.x + tangV * disk.y;
        #if defined(SHADOWS_CUBE_IN_DEPTH_TEX)
            shadowSum += UNITY_SAMPLE_TEXCUBE_SHADOW(_ShadowMapTexture, float4(sampleVec, mydist));
        #else
            float d = SampleCubeDistance(sampleVec);
            shadowSum += (d < mydist) ? 0.0 : 1.0;
        #endif
    }

    float rawShadow = shadowSum / (float)sampleCount;
    return naMixLocalShadowWithFadeAndBaked(rawShadow, positionWS, uv1);
}
#endif

#endif // LIL_BRP

//------------------------------------------------------------------------------------------------------------------------------
// Decoupled Cast/Self-Shadow Layering for ForwardBase:
//   - Slope-scale grazing-angle anti-acne protection (eliminates raw shadowmap stair-stripes on grazing sleeves/cheeks)
//   - Sigmoid anime shadow edge clarity reshaping (_NaCastShadowSharpness)
//   - Cast-shadow terminator warm coral/orange SSS edge (_NaCastShadowEdgeSSS + _NaCastShadowEdgeColor)
//   - Shadow saturation purification (_NaCastShadowSatPurify) so cast shadows stay luminous and never muddy grey!
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD) && !defined(LIL_OUTLINE)
void naApplySoftShadowPostShadow(inout lilFragData fd, float softCastAtten, float3 origL, float unlitKeep)
{
    if (softCastAtten >= 0.999 || unlitKeep <= 0.001)
    {
        return;
    }

    #if defined(LIL_FEATURE_SHADOW) && defined(LIL_FEATURE_RECEIVE_SHADOW)
        float shadMaskW = naGetShadowExclusionWeight(fd.uvMain);
        float maxShadowRecv = max(_ShadowReceive, _Shadow2ndReceive);
        #if defined(LIL_FEATURE_SHADOW_3RD)
            maxShadowRecv = max(maxShadowRecv, _Shadow3rdReceive);
        #endif
        float stockRecvGate = saturate(maxShadowRecv * 2.0);
        if (shadMaskW <= 0.001 || stockRecvGate <= 0.001)
        {
            return;
        }

        float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
        float lenSqL = dot(origL, origL);
        float3 sunL = (lenSqL > 1e-6) ? (origL * rsqrt(lenSqL)) : naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));

        // Weight directional cast shadow by actual direct-sun energy share & dominant L alignment:
        // prevents a 0.01 dummy Directional Light in baked-probe / VRCLV night worlds from carving ghost black shadows!
        float3 dirSunCol = naIsFinite3(_LightColor0.rgb) ? max(_LightColor0.rgb, 0.0) : float3(0.0, 0.0, 0.0);
        float mono = saturate(_MonochromeLighting);
        dirSunCol = lerp(dirSunCol, lilGray(dirSunCol).xxx, mono);
        float dirSunPeak = max(dirSunCol.r, max(dirSunCol.g, dirSunCol.b));
        if (dirSunPeak <= 1e-4)
        {
            return;
        }

        float3 safeTotalLight = naIsFinite3(fd.lightColor) ? max(fd.lightColor, 0.0) : float3(0.05, 0.05, 0.05);
        float totalLightPeak = max(max(safeTotalLight.r, max(safeTotalLight.g, safeTotalLight.b)), 1e-4);
        float directSunShare = saturate(dirSunPeak / totalLightPeak);
        float dirAlignGate = saturate(1.25 - distance(naSafeNormalize(fd.L, sunL), sunL) * 0.72);
        float sunPresence = directSunShare * lerp(0.35, 1.0, dirAlignGate);

        float faceDamp = 1.0 - saturate(_NaCastShadowFaceSoft) * 0.90;
        float effRecv = max(_NaCastShadowRecv, 0.0) * faceDamp * shadMaskW * stockRecvGate * sunPresence * unlitKeep;
        if (effRecv <= 0.001)
        {
            return;
        }

        // Slope-scale grazing anti-acne protection: on surfaces already turning away from the sun (NdotL <= 0),
        // Fusion Ramp already shades them cleanly, so soften shadowmap acne right at the grazing terminator!
        float grazingGuard = smoothstep(-0.14, 0.14, dot(N, sunL));

        float rawAtten = saturate(softCastAtten);
        float shapedAtten = naReshapeCastShadow(rawAtten, _NaCastShadowSharpness);
        float effAtten = lerp(1.0, shapedAtten, grazingGuard);

        float castAmt = saturate(1.0 - effAtten);
        float litMask = lerp(0.45, 1.0, saturate(fd.shadowmix));
        float mixAmt = saturate(castAmt * saturate(effRecv) * litMask);

        // Purify shadow albedo chroma slightly inside cast shadow so white cloth & skin stay vivid & clean (zero muddy grey!)
        float3 curCol = fd.col.rgb;
        float satPurify = max(_NaCastShadowSatPurify, 0.0) * (1.0 - mono);
        if (satPurify > 0.001)
        {
            float luma = dot(curCol, float3(0.2126, 0.7152, 0.0722));
            float3 pureCol = max(lerp(float3(luma, luma, luma), curCol, 1.0 + satPurify * 0.55), 0.0);
            curCol = lerp(curCol, pureCol, mixAmt * 0.85);
        }

        // Deepen shadow contrast smoothly with effRecv
        float3 baseTint = naIsFinite3(_NaCastShadowTint.rgb) ? clamp(_NaCastShadowTint.rgb, 0.05, 1.0) : float3(0.44, 0.45, 0.66);
        baseTint = lerp(baseTint, lilGray(baseTint).xxx, mono);
        float depthPow = lerp(0.95, 1.65, saturate(effRecv * 0.72));
        float darkCrush = saturate(-_NaDarkShadowLift);
        float3 castTint = pow(baseTint, depthPow) * (1.0 - darkCrush * 0.90);
        float3 shadowedCol = lerp(curCol, curCol * castTint, mixAmt);

        // Cast-Shadow Terminator Warm Subsurface Scattering Red/Coral Edge:
        // Strictly scaled by actual directional sun radiance (dirSunCol) & daylight energy gate -> ZERO dim-room red glow!
        float edgeStr = max(_NaCastShadowEdgeSSS, 0.0);
        float edgeSunGate = smoothstep(0.08, 0.55, dirSunPeak) * sunPresence;
        if (edgeStr > 0.001 && edgeSunGate > 0.001)
        {
            float rawPenumbra = saturate(rawAtten * (1.0 - rawAtten) * 4.0);
            float shpPenumbra = saturate(shapedAtten * (1.0 - shapedAtten) * 4.0);
            // Bias slightly toward the shadow-entry side (rawAtten ~ 0.35..0.62) for genuine light-bleed-into-shadow feel
            float entryBias = smoothstep(0.06, 0.48, rawAtten) * smoothstep(0.96, 0.48, rawAtten) * 1.15;
            float sssRibbon = saturate(max(shpPenumbra, max(rawPenumbra * 0.80, entryBias * 0.72))) * grazingGuard * litMask;
            float faceEdgeDamp = 1.0 - saturate(_NaCastShadowFaceSoft) * 0.52;
            float3 edgeCol = naIsFinite3(_NaCastShadowEdgeColor.rgb) ? max(_NaCastShadowEdgeColor.rgb, 0.0) : float3(1.0, 0.42, 0.28);
            edgeCol = lerp(edgeCol, lilGray(edgeCol).xxx, mono);
            float ribbonWeight = saturate(sssRibbon * edgeStr * saturate(effRecv) * faceEdgeDamp * edgeSunGate * 0.72);

            float3 sunSssLight = min(dirSunCol, _LightMaxLimit);
            shadowedCol = lerp(shadowedCol, shadowedCol * (edgeCol * 1.20), ribbonWeight * 0.55)
                        + fd.albedo * edgeCol * sunSssLight * (ribbonWeight * 0.16);
        }

        if (naIsFinite3(shadowedCol))
        {
            fd.col.rgb = max(shadowedCol, 0.0);
            fd.shadowmix = min(fd.shadowmix, lerp(1.0, effAtten, saturate(effRecv)));
        }
    #endif
}
#endif

#endif // NATOON_SOFT_SHADOW_INCLUDED
