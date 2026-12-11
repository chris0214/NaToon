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

float naGetCastShadowFaceSoft()
{
    return naIsFinite1(_NaCastShadowFaceSoft) ? saturate(_NaCastShadowFaceSoft) : 0.0;
}

#if defined(LIL_BRP)

// Dynamic non-lightmapped objects in Distance Shadowmask (e.g., Queue 3000 Transparent hair/clothes/outlines with LPPV,
// or GPU-instanced objects) receive neither SHADOWS_SHADOWMASK nor LIGHTMAP_SHADOW_MIXING nor SHADOWS_SCREEN (UnityShadowLibrary.cginc:271-276).
// Enable safe baked-occlusion resolution whenever LPPV or instanced SHC.w is supported (zero-cost early-out when unity_OcclusionMaskSelector == 0!).
#if !defined(LIGHTMAP_ON) && (UNITY_LIGHT_PROBE_PROXY_VOLUME || (defined(UNITY_INSTANCING_ENABLED) && defined(UNITY_USE_SHCOEFFS_ARRAYS)))
    #define NA_HAS_DYN_BAKED_OCC 1
#endif

// Safe Forward-rendering dynamic-object baked occlusion sampler (0 extra unity_ShadowMask slots on !LIGHTMAP_ON!):
//   - Guards against unity_OcclusionMaskSelector == (0,0,0,0) (e.g., realtime-only directional light in a Shadowmask scene -> returns 1.0, never false black!)
//   - Samples LPPV 3D probe occlusion when unity_ProbeVolumeParams.x == 1.0
//   - Preserves unity_SHC.w for GPU instancing
//   - Returns 1.0 for standard non-LPPV Light Probes in Forward where Unity C++ already attenuates _LightColor0 on CPU
//     (avoids Deferred-only unity_ProbesOcclusion which can be zeroed (0,0,0,0) in Forward and cause false-shadowing!)
float naSampleDynamicBakedOcclusion(float3 positionWS)
{
    float maskSum = dot(unity_OcclusionMaskSelector, float4(1.0, 1.0, 1.0, 1.0));
    if (maskSum <= 1e-4)
    {
        return 1.0;
    }

    #if UNITY_LIGHT_PROBE_PROXY_VOLUME
        if (unity_ProbeVolumeParams.x == 1.0)
        {
            return saturate(dot(LPPV_SampleProbeOcclusion(positionWS), unity_OcclusionMaskSelector));
        }
    #endif

    #if defined(UNITY_INSTANCING_ENABLED) && defined(UNITY_USE_SHCOEFFS_ARRAYS)
        return saturate(unity_SHC.w);
    #else
        return 1.0;
    #endif
}

//------------------------------------------------------------------------------------------------------------------------------
// Stereo-Safe Zero-Gradient Screen-Space Shadow Sampler (eliminates D3D11 gradient-in-loop warning X3570!)
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD) && defined(SHADOWS_SCREEN) && !defined(UNITY_NO_SCREENSPACE_SHADOWS)
float naSampleScreenShadowLod(float2 uv)
{
    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
        return UNITY_SAMPLE_TEX2DARRAY_LOD(_ShadowMapTexture, float3(uv, (float)unity_StereoEyeIndex), 0.0).r;
    #else
        return tex2Dlod(_ShadowMapTexture, float4(uv, 0.0, 0.0)).r;
    #endif
}
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Path A: Directional Light Shadow Sampler (ForwardBase, SHADOWS_SCREEN, !LIGHTMAP_ON — desktop screen-space AND mobile native-depth!)
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD) && defined(SHADOWS_SCREEN) && !defined(LIGHTMAP_ON)
// Lightweight 1-tap directional shadow + dynamic baked occlusion mixer (used by Outline pass so dynamic outlines never bind unity_ShadowMask
// and never read corrupted half-precision _ShadowCoord on UNITY_NO_SCREENSPACE_SHADOWS!)
float naSampleOutlineDirectionalShadow(float3 positionWS)
{
    float zDist = dot(_WorldSpaceCameraPos.xyz - positionWS, UNITY_MATRIX_V[2].xyz);
    float fadeDist = UnityComputeShadowFadeDistance(positionWS, zDist);
    float rtToBakedFade = UnityComputeShadowFade(fadeDist);
    float bakedOcc = naSampleDynamicBakedOcclusion(positionWS);
    if (rtToBakedFade >= 0.999)
    {
        return bakedOcc;
    }
    #if !defined(UNITY_NO_SCREENSPACE_SHADOWS)
        float rawCenter = naSampleScreenShadowLod(naClampStereoUV(naWorldToScreenUV(positionWS)));
    #else
        float rawCenter = unitySampleShadow(mul(unity_WorldToShadow[0], unityShadowCoord4(positionWS, 1.0)));
    #endif
    return UnityMixRealtimeAndBakedShadows(rawCenter, bakedOcc, rtToBakedFade);
}

float naSampleDirectionalSoftShadow(float4 shadowCoord, float4 positionCS, float3 positionWS, out float outRtAtten, out float outBakedOcc, out float outRtFade)
{
    float zDist = dot(_WorldSpaceCameraPos.xyz - positionWS, UNITY_MATRIX_V[2].xyz);
    float fadeDist = UnityComputeShadowFadeDistance(positionWS, zDist);
    float rtToBakedFade = UnityComputeShadowFade(fadeDist);
    float bakedOcc = naSampleDynamicBakedOcclusion(positionWS);
    outBakedOcc = bakedOcc;
    outRtFade = rtToBakedFade;

    // Beyond realtime shadow distance, realtime contributes 0 in both Shadowmask and Distance Shadowmask -> skip all shadow fetches!
    if (rtToBakedFade >= 0.999)
    {
        outRtAtten = 1.0;
        return bakedOcc;
    }

    #if defined(UNITY_NO_SCREENSPACE_SHADOWS)
        // Mobile / Quest / OpenGLES native-depth path: compute shadow coord directly from positionWS (immune to half-precision atlas UV _ShadowCoord!)
        float rtNative = unitySampleShadow(mul(unity_WorldToShadow[0], unityShadowCoord4(positionWS, 1.0)));
        outRtAtten = saturate(rtNative);
        return UnityMixRealtimeAndBakedShadows(rtNative, bakedOcc, rtToBakedFade);
    #else
        // Always derive screen UV via ComputeScreenPos(positionWS) rather than shadowCoord.xy / shadowCoord.w:
        // under SHADOWS_SHADOWMASK (AutoLight.cginc:132), shadowCoord.xy holds lightmapUV (0,0) instead of screenPos!
        float2 centerUV = naWorldToScreenUV(positionWS);
        float2 baseUV = centerUV;
        float rawCenter = naSampleScreenShadowLod(naClampStereoUV(baseUV));

        bool skipSoftPcf = (_NaSoftShadowMode < 0.5 || _NaSoftShadowRadius <= 0.001 || _NaCastShadowRecv <= 0.001);
        #if defined(LIL_FEATURE_SHADOW) && defined(LIL_FEATURE_RECEIVE_SHADOW) && !defined(LIL_LITE) && !defined(LIL_GEM)
            float naMaxShadowRecv = max(_ShadowReceive, _Shadow2ndReceive);
            #if defined(LIL_FEATURE_SHADOW_3RD)
                naMaxShadowRecv = max(naMaxShadowRecv, _Shadow3rdReceive);
            #endif
            if (!_UseShadow || naMaxShadowRecv <= 0.001) skipSoftPcf = true;
        #endif
        if (skipSoftPcf)
        {
            outRtAtten = saturate(rawCenter);
            return UnityMixRealtimeAndBakedShadows(rawCenter, bakedOcc, rtToBakedFade);
        }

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
        float accumShadow = rawCenter * 0.35;
        float accumWeight = 0.35;

        [loop]
        for (int i = 0; i < sampleCount; i++)
        {
            float2 disk = naVogelDiskSample(i, sampleCount, phi);
            float2 offsetUV = naScaleStereoUVOffset(disk * pixelRadius * invScreen);
            float2 sampleUV = naClampStereoUV(baseUV + offsetUV);
            float s = naSampleScreenShadowLod(sampleUV);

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
        outRtAtten = saturate(pcfRealtime);
        return UnityMixRealtimeAndBakedShadows(pcfRealtime, bakedOcc, rtToBakedFade);
    #endif
}
#endif

// Shared ForwardAdd baked occlusion & realtime/baked shadow mixer (used by ALL softness modes 0/1/2, Outline, Spot, Point, Directional!)
// NOTE: Per UnityShadowLibrary.cginc:261-264, Unity NEVER defines LIGHTMAP_ON in ForwardAdd — it sets SHADOWS_SHADOWMASK on static lightmapped
// receivers and LIGHTMAP_SHADOW_MIXING (without SHADOWS_SHADOWMASK) on dynamic receivers!
#if defined(LIL_PASS_FORWARDADD)
float naSampleForwardAddBakedOcclusion(float2 uv1, float3 positionWS)
{
    float maskSum = dot(unity_OcclusionMaskSelector, float4(1.0, 1.0, 1.0, 1.0));
    if (maskSum <= 1e-4)
    {
        return 1.0;
    }
    #if defined(SHADOWS_SHADOWMASK)
        float2 lmUV = uv1 * unity_LightmapST.xy + unity_LightmapST.zw;
        return saturate(UnitySampleBakedOcclusion(lmUV, positionWS));
    #else
        return naSampleDynamicBakedOcclusion(positionWS);
    #endif
}

float naMixForwardAddRealtimeAndBaked(float rtShadowWithStrength, float3 positionWS, float2 uv1)
{
    float zDist = dot(_WorldSpaceCameraPos.xyz - positionWS, UNITY_MATRIX_V[2].xyz);
    float fadeDist = UnityComputeShadowFadeDistance(positionWS, zDist);
    float rtToBakedFade = UnityComputeShadowFade(fadeDist);
    float bakedOcc = naSampleForwardAddBakedOcclusion(uv1, positionWS);
    return saturate(UnityMixRealtimeAndBakedShadows(rtShadowWithStrength, bakedOcc, rtToBakedFade));
}

float naMixLocalShadowWithFadeAndBaked(float rawShadow, float3 positionWS, float2 uv1)
{
    float rtShadow = lerp(_LightShadowData.r, 1.0, rawShadow);
    return naMixForwardAddRealtimeAndBaked(rtShadow, positionWS, uv1);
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
        float d = UNITY_SAMPLE_DEPTH(tex2Dlod(_ShadowMapTexture, float4(uv, 0.0, 0.0)));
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

    float zDistEarly = dot(_WorldSpaceCameraPos.xyz - positionWS, UNITY_MATRIX_V[2].xyz);
    float fadeDistEarly = UnityComputeShadowFadeDistance(positionWS, zDistEarly);
    if (UnityComputeShadowFade(fadeDistEarly) >= 0.999)
    {
        return naSampleForwardAddBakedOcclusion(uv1, positionWS);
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

    float zDistEarly = dot(_WorldSpaceCameraPos.xyz - positionWS, UNITY_MATRIX_V[2].xyz);
    float fadeDistEarly = UnityComputeShadowFadeDistance(positionWS, zDistEarly);
    if (UnityComputeShadowFade(fadeDistEarly) >= 0.999)
    {
        return naSampleForwardAddBakedOcclusion(uv1, positionWS);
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
// Static Subtractive Lightmap Resolver (LIGHTMAP_ON + LIGHTMAP_SHADOW_MIXING without SHADOWS_SHADOWMASK):
// Preserves the true baked lightmap (dim baked shadows & indirect bounce) as baseline instead of stock lilToon's
// max(sun, lightmapColor), combines any live VRC Light Volume diffuse cleanly WITHOUT adding the baked sun back,
// and subtracts ONLY the realtime-occluded direct sun contribution via Unity's official formula when SHADOWS_SCREEN is active!
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD) && defined(LIL_BRP) && defined(LIGHTMAP_ON) && defined(LIGHTMAP_SHADOW_MIXING) && !defined(SHADOWS_SHADOWMASK)
void naResolveStaticSubtractiveLighting(inout lilFragData fd, float3 liveVolumeCol, out float outRtAtten)
{
    outRtAtten = 1.0;
    float3 bakedLm = lilGetLightMapColor(fd.uv1, fd.uv2);
    float3 finalLm = bakedLm;
    #if defined(SHADOWS_SCREEN)
        float zDist = dot(_WorldSpaceCameraPos.xyz - fd.positionWS, UNITY_MATRIX_V[2].xyz);
        float fadeDist = UnityComputeShadowFadeDistance(fd.positionWS, zDist);
        float rtToBakedFade = UnityComputeShadowFade(fadeDist);
        #if !defined(UNITY_NO_SCREENSPACE_SHADOWS)
            float rtShadow = naSampleScreenShadowLod(naClampStereoUV(naWorldToScreenUV(fd.positionWS)));
        #else
            float rtShadow = unitySampleShadow(mul(unity_WorldToShadow[0], unityShadowCoord4(fd.positionWS, 1.0)));
        #endif
        outRtAtten = saturate(rtShadow + rtToBakedFade);
        float3 Nsub = naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0));
        float3 Lsub = naSafeNormalize(_WorldSpaceLightPos0.xyz, float3(0.0, 1.0, 0.0));
        float ndotlSub = saturate(dot(Nsub, Lsub));
        float3 dirLightCol = naIsFinite3(_LightColor0.rgb) ? max(_LightColor0.rgb, 0.0) : float3(0.0, 0.0, 0.0);
        float3 estDirect = ndotlSub * (1.0 - outRtAtten) * dirLightCol;
        float3 subtracted = max(bakedLm - estDirect, unity_ShadowColor.rgb);
        float3 rtSubLm = lerp(subtracted, bakedLm, _LightShadowData.x);
        finalLm = min(bakedLm, rtSubLm);
    #endif
    if (naIsFinite3(liveVolumeCol))
    {
        finalLm = max(finalLm, max(liveVolumeCol, 0.0));
    }
    LIL_CORRECT_LIGHTCOLOR_PS(finalLm);
    fd.lightColor = finalLm;
}
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Unified ForwardBase World Shadow Resolver (used ONCE per fragment by BOTH Body and Colored Outline passes!):
//   - Realtime Directional Shadows (SHADOWS_SCREEN, both screen-space AND mobile UNITY_NO_SCREENSPACE_SHADOWS)
//   - Static Lightmapped Shadowmask / Distance Shadowmask (LIGHTMAP_ON + SHADOWS_SHADOWMASK with proper unity_LightmapST & all 4 RGBA channels)
//   - Static Lightmapped Baked Indirect (LIGHTMAP_ON + SHADOWS_SCREEN without SHADOWS_SHADOWMASK/LIGHTMAP_SHADOW_MIXING)
//   - Dynamic Avatar LPPV / Instanced Probe Occlusion in Mixed Shadowmask & Subtractive worlds even without SHADOWS_SCREEN
//   - Uses insert-time LIL_FEATURE_OUTLINE_RECEIVE_SHADOW (never late-defined LIL_V2F_SHADOW!) to avoid include-order traps
//------------------------------------------------------------------------------------------------------------------------------
#if !defined(LIL_PASS_FORWARDADD)
float naResolveForwardBaseWorldShadow(float2 uv1, float3 positionWS, float baseAtten)
{
    float atten = naIsFinite1(baseAtten) ? saturate(baseAtten) : 1.0;

    #if defined(LIL_BRP)
        #if defined(SHADOWS_SHADOWMASK)
            #if defined(LIGHTMAP_ON)
                float maskSum = dot(unity_OcclusionMaskSelector, float4(1.0, 1.0, 1.0, 1.0));
                float2 lmUV = uv1 * unity_LightmapST.xy + unity_LightmapST.zw;
                float bakedOcc = (maskSum > 1e-4) ? saturate(UnitySampleBakedOcclusion(lmUV, positionWS)) : 1.0;
                #if defined(SHADOWS_SCREEN)
                    float zDist = dot(_WorldSpaceCameraPos.xyz - positionWS, UNITY_MATRIX_V[2].xyz);
                    float fadeDist = UnityComputeShadowFadeDistance(positionWS, zDist);
                    float rtToBakedFade = UnityComputeShadowFade(fadeDist);
                    #if !defined(UNITY_NO_SCREENSPACE_SHADOWS)
                        float rtShadow = naSampleScreenShadowLod(naClampStereoUV(naWorldToScreenUV(positionWS)));
                    #else
                        float rtShadow = unitySampleShadow(mul(unity_WorldToShadow[0], unityShadowCoord4(positionWS, 1.0)));
                    #endif
                    atten = saturate(UnityMixRealtimeAndBakedShadows(rtShadow, bakedOcc, rtToBakedFade));
                #else
                    atten = bakedOcc;
                #endif
            #elif !defined(SHADOWS_SCREEN)
                atten = min(atten, naSampleDynamicBakedOcclusion(positionWS));
            #elif defined(LIL_OUTLINE) && !defined(LIL_FEATURE_OUTLINE_RECEIVE_SHADOW)
                atten = naSampleOutlineDirectionalShadow(positionWS);
            #endif
        #elif defined(LIGHTMAP_ON) && defined(SHADOWS_SCREEN) && !defined(LIGHTMAP_SHADOW_MIXING)
            // Static Baked Indirect with realtime directional shadows (neither Shadowmask nor Subtractive):
            // sample realtime directional shadow directly with proper shadow-distance fade!
            float zDist = dot(_WorldSpaceCameraPos.xyz - positionWS, UNITY_MATRIX_V[2].xyz);
            float fadeDist = UnityComputeShadowFadeDistance(positionWS, zDist);
            float rtToBakedFade = UnityComputeShadowFade(fadeDist);
            #if !defined(UNITY_NO_SCREENSPACE_SHADOWS)
                float rtShadow = naSampleScreenShadowLod(naClampStereoUV(naWorldToScreenUV(positionWS)));
            #else
                float rtShadow = unitySampleShadow(mul(unity_WorldToShadow[0], unityShadowCoord4(positionWS, 1.0)));
            #endif
            atten = saturate(UnityMixRealtimeAndBakedShadows(rtShadow, 1.0, rtToBakedFade));
        #elif (defined(LIGHTMAP_SHADOW_MIXING) || defined(NA_HAS_DYN_BAKED_OCC)) && !defined(LIGHTMAP_ON) && !defined(SHADOWS_SCREEN)
            atten = min(atten, naSampleDynamicBakedOcclusion(positionWS));
        #elif defined(LIL_OUTLINE) && !defined(LIL_FEATURE_OUTLINE_RECEIVE_SHADOW) && defined(SHADOWS_SCREEN) && !defined(LIGHTMAP_ON)
            atten = naSampleOutlineDirectionalShadow(positionWS);
        #endif
    #endif

    return atten;
}
#endif

// Share the cast-shadow palette across the body and outline without sampling another probe.
static const float3 NA_CAST_SHADOW_LUMA = float3(0.2126, 0.7152, 0.0722);

float3 naResolveCastShadowBaseTint(float mono, float giActive, float3 envCol)
{
    float3 baseTint = naIsFinite3(_NaCastShadowTint.rgb) ? clamp(_NaCastShadowTint.rgb, 0.05, 1.0) : float3(0.58, 0.59, 0.68);
    baseTint = lerp(baseTint, lilGray(baseTint).xxx, mono);

    float worldMatch = saturate(_NaWorldLightMatch);
    if (giActive > 0.001 && worldMatch > 0.0 && mono < 0.999 && naIsFinite3(envCol))
    {
        float envLuma = dot(envCol, NA_CAST_SHADOW_LUMA);
        if (envLuma > 0.01)
        {
            float envWeight = 0.48 * worldMatch * smoothstep(0.01, 0.08, envLuma) * (1.0 - mono);
            #if defined(UNITY_COLORSPACE_GAMMA)
                // GI arrives in linear space; match the tint's working space after testing probe energy.
                envCol = LinearToGammaSpace(max(envCol, 0.0));
                envLuma = dot(envCol, NA_CAST_SHADOW_LUMA);
            #endif
            float3 envChroma = clamp(envCol / max(envLuma, 1e-4), 0.65, 1.38);
            float baseLuma = max(dot(baseTint, NA_CAST_SHADOW_LUMA), 1e-4);
            baseTint = lerp(baseTint, baseLuma * envChroma, envWeight);
        }
    }
    return baseTint;
}

#if defined(LIL_BRP)
#if defined(UNITY_COLORSPACE_GAMMA)
float naCastShadowGammaToLinear(float c)
{
    // Match Unity's exact conversion, with explicit nonnegative pow bases for the D3D11 compiler.
    if (c <= 0.04045) return c / 12.92;
    if (c < 1.0) return pow(abs((c + 0.055) / 1.055), 2.4);
    return pow(abs(c), 2.2);
}

float naCastShadowLinearToGamma(float c)
{
    if (c <= 0.0) return 0.0;
    if (c <= 0.0031308) return 12.92 * c;
    if (c < 1.0) return 1.055 * pow(abs(c), 0.4166667) - 0.055;
    return pow(abs(c), 0.45454545);
}
#endif

float3 naApplyCastShadowFaceWarmth(float3 col, float mono, float shadowWeight)
{
    float weight = saturate(shadowWeight);
    float faceWarm = naIsFinite1(_NaCastShadowFaceWarmth) ? saturate(_NaCastShadowFaceWarmth) * (1.0 - mono) : 0.0;
    if (faceWarm <= 0.001 || weight <= 0.0 || !naIsFinite3(col) || any(col < 0.0))
        return col;

    float3 linearCol = col;
    #if defined(UNITY_COLORSPACE_GAMMA)
        linearCol = float3(naCastShadowGammaToLinear(col.r), naCastShadowGammaToLinear(col.g), naCastShadowGammaToLinear(col.b));
        if (!naIsFinite3(linearCol))
            return col;
    #endif
    float luma = dot(linearCol, NA_CAST_SHADOW_LUMA);
    if (luma <= 1e-4)
        return col;

    float3 shifted = linearCol * float3(1.08, 0.94, 0.87);
    float shiftedLuma = dot(shifted, NA_CAST_SHADOW_LUMA);
    if (shiftedLuma <= 1e-4 || !naIsFinite1(shiftedLuma))
        return col;
    float3 delta = shifted * (luma / shiftedLuma) - linearCol;

    // Shorten the whole color shift at the gamut boundary; clipping separate channels would change luminance.
    float hiCap = max(max(linearCol.r, max(linearCol.g, linearCol.b)), 1.0);
    float maxT = 1.0;
    if (delta.r < -1e-5) maxT = min(maxT, linearCol.r / -delta.r);
    else if (delta.r > 1e-5) maxT = min(maxT, (hiCap - linearCol.r) / delta.r);
    if (delta.g < -1e-5) maxT = min(maxT, linearCol.g / -delta.g);
    else if (delta.g > 1e-5) maxT = min(maxT, (hiCap - linearCol.g) / delta.g);
    if (delta.b < -1e-5) maxT = min(maxT, linearCol.b / -delta.b);
    else if (delta.b > 1e-5) maxT = min(maxT, (hiCap - linearCol.b) / delta.b);
    float t = faceWarm * 0.85 * weight * saturate(maxT);
    if (t <= 0.0)
        return col;

    float3 warmed = max(linearCol + delta * t, 0.0);
    #if defined(UNITY_COLORSPACE_GAMMA)
        return float3(naCastShadowLinearToGamma(warmed.r), naCastShadowLinearToGamma(warmed.g), naCastShadowLinearToGamma(warmed.b));
    #else
        return warmed;
    #endif
}

float3 naBlendCastShadowFaceWarmth(float3 litCol, float3 shadowTarget, float mixAmt, float mono)
{
    #if defined(UNITY_COLORSPACE_GAMMA)
        // Blend the original colors first: a gamma-space lerp of equal-luminance targets can change linear luminance.
        return naApplyCastShadowFaceWarmth(lerp(litCol, shadowTarget, mixAmt), mono, mixAmt);
    #else
        return lerp(litCol, naApplyCastShadowFaceWarmth(shadowTarget, mono, 1.0), mixAmt);
    #endif
}
#endif

//------------------------------------------------------------------------------------------------------------------------------
// Decoupled Cast/Self-Shadow Layering for ForwardBase:
//   - Slope-scale grazing-angle anti-acne protection (eliminates raw shadowmap stair-stripes on grazing sleeves/cheeks)
//   - Sigmoid anime shadow edge clarity reshaping (_NaCastShadowSharpness — unmixed realtime shadow or static shadowmask ONLY!)
//   - Cast-shadow terminator warm coral/orange SSS edge (_NaCastShadowEdgeSSS — derived strictly from unmixed spatial edges,
//     so uniform LPPV occlusion during Distance Shadowmask partial fade or regular Shadowmask NEVER produces a false coral band!)
//   - Shadow saturation purification (_NaCastShadowSatPurify) so cast shadows stay luminous and never muddy grey!
//------------------------------------------------------------------------------------------------------------------------------
#if defined(LIL_BRP) && !defined(LIL_PASS_FORWARDADD) && !defined(LIL_OUTLINE)
void naApplySoftShadowPostShadow(inout lilFragData fd, float softCastAtten, float rtAtten, float bakedOcc, float rtFade, float3 origL, float unlitKeep, float giActive, float3 envCol)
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

        float effRecv = max(_NaCastShadowRecv, 0.0) * shadMaskW * stockRecvGate * sunPresence * unlitKeep;
        if (effRecv <= 0.001)
        {
            return;
        }

        // Slope-scale grazing anti-acne protection: on surfaces already turning away from the sun (NdotL <= 0),
        // Fusion Ramp already shades them cleanly, so soften shadowmap acne right at the grazing terminator!
        float grazingGuard = smoothstep(-0.14, 0.14, dot(N, sunL));
        float faceSoft = naGetCastShadowFaceSoft();
        float effSharpness = _NaCastShadowSharpness * (1.0 - faceSoft * 0.65);

        float rawAtten = saturate(softCastAtten);
        // Derive Sigmoid reshaping & coral SSS strictly from true spatial shadow edges (never from uniform LPPV probe occlusion!):
        //   - LIGHTMAP_ON: static shadowmask / realtime shadow are both true 2D spatial maps -> reshape & edge-SSS rawAtten directly
        //   - !LIGHTMAP_ON && SHADOWS_SCREEN (BRP): reshape UNMIXED rtAtten FIRST, then re-mix with bakedOcc via UnityMixRealtimeAndBakedShadows!
        //     Edge SSS reads strictly from unmixed (rtAtten, shapedRt) weighted by (1 - rtFade) * bakedOcc ->
        //     zero false coral band on uniform LPPV occlusion during partial Distance Shadowmask fade OR regular Shadowmask at fade=0!
        //   - Pure LPPV (!SHADOWS_SCREEN && !LIGHTMAP_ON): zero reshaping, zero coral band
        float shapedAtten = rawAtten;
        float edgeRawAtten = 1.0;
        float edgeShapedAtten = 1.0;
        float spatialEdgeWeight = 0.0;
        #if defined(LIGHTMAP_ON)
            shapedAtten = naReshapeCastShadow(rawAtten, effSharpness);
            edgeRawAtten = rawAtten;
            edgeShapedAtten = shapedAtten;
            spatialEdgeWeight = 1.0;
        #elif defined(SHADOWS_SCREEN) && defined(LIL_BRP)
            float safeRt = saturate(rtAtten);
            float safeBaked = saturate(bakedOcc);
            float safeFade = saturate(rtFade);
            float shapedRt = naReshapeCastShadow(safeRt, effSharpness);
            shapedAtten = saturate(UnityMixRealtimeAndBakedShadows(shapedRt, safeBaked, safeFade));
            edgeRawAtten = safeRt;
            edgeShapedAtten = shapedRt;
            spatialEdgeWeight = saturate(1.0 - safeFade) * safeBaked;
        #elif defined(SHADOWS_SCREEN)
            shapedAtten = naReshapeCastShadow(rawAtten, effSharpness);
            edgeRawAtten = rawAtten;
            edgeShapedAtten = shapedAtten;
            spatialEdgeWeight = 1.0;
        #endif

        float effAtten = lerp(1.0, shapedAtten, grazingGuard);

        float castAmt = saturate(1.0 - effAtten);
        float litMask = lerp(0.45, 1.0, saturate(fd.shadowmix));
        float mixAmt = saturate(castAmt * saturate(effRecv) * litMask);

        // Purify shadow albedo chroma slightly inside cast shadow so white cloth & skin stay vivid & clean (zero muddy grey!)
        float3 curCol = fd.col.rgb;
        float satPurify = max(_NaCastShadowSatPurify, 0.0) * (1.0 - mono);
        if (satPurify > 0.001)
        {
            float luma = dot(curCol, NA_CAST_SHADOW_LUMA);
            float3 pureCol = max(lerp(float3(luma, luma, luma), curCol, 1.0 + satPurify * 0.28), 0.0);
            curCol = lerp(curCol, pureCol, mixAmt * 0.85);
        }

        // Adjust only luminance so deepening a shadow does not amplify its color cast.
        float3 baseTint = naResolveCastShadowBaseTint(mono, giActive, envCol);
        float baseLuma = max(dot(baseTint, NA_CAST_SHADOW_LUMA), 1e-4);
        float depthPow = lerp(0.88, 1.24, saturate(effRecv * 0.68));
        float targetLuma = pow(baseLuma, depthPow);
        float3 tintedCol = clamp(baseTint * (targetLuma / baseLuma), 0.04, 1.0);
        float darkCrush = saturate(-_NaDarkShadowLift);
        float3 castTint = tintedCol * (1.0 - darkCrush * 0.90);
        // Carry some of the lit-side highlight compression into the cast tint to preserve contrast.
        if (naIsBloomGuardEnabled() && naIsFinite3(curCol))
        {
            float curPeak = max(curCol.r, max(curCol.g, curCol.b));
            float guardCeil = naGetBloomGuardCeiling();
            if (curPeak > guardCeil * 0.68)
            {
                float mappedLitPeak = naSoftShoulderScalar(curPeak, guardCeil, 0.68);
                float contrastComp = clamp(mappedLitPeak / max(curPeak, 1e-4), 0.55, 1.0);
                castTint *= contrastComp;
            }
        }
        float3 shadowedCol = naBlendCastShadowFaceWarmth(curCol, curCol * castTint, mixAmt, mono);

        // Cast-Shadow Terminator Warm Subsurface Scattering Red/Coral Edge:
        // Strictly derived from unmixed spatial edge (edgeRawAtten / edgeShapedAtten) & weighted by spatialEdgeWeight!
        #if defined(SHADOWS_SCREEN) || defined(LIGHTMAP_ON)
            float edgeStr = max(_NaCastShadowEdgeSSS, 0.0);
            float edgeSunGate = smoothstep(0.08, 0.55, dirSunPeak) * sunPresence * spatialEdgeWeight;
            if (edgeStr > 0.001 && edgeSunGate > 0.001)
            {
                float rawPenumbra = saturate(edgeRawAtten * (1.0 - edgeRawAtten) * 4.0);
                float shpPenumbra = saturate(edgeShapedAtten * (1.0 - edgeShapedAtten) * 4.0);
                // Bias slightly toward the shadow-entry side (edgeRawAtten ~ 0.35..0.62) for genuine light-bleed-into-shadow feel
                float entryBias = smoothstep(0.06, 0.48, edgeRawAtten) * smoothstep(0.96, 0.48, edgeRawAtten) * 1.15;
                float sssRibbon = saturate(max(shpPenumbra, max(rawPenumbra * 0.80, entryBias * 0.72))) * grazingGuard * litMask;
                float faceEdgeDamp = 1.0 - faceSoft * 0.72;
                float3 edgeCol = naIsFinite3(_NaCastShadowEdgeColor.rgb) ? max(_NaCastShadowEdgeColor.rgb, 0.0) : float3(1.0, 0.42, 0.28);
                edgeCol = lerp(edgeCol, lilGray(edgeCol).xxx, mono);
                float ribbonWeight = saturate(sssRibbon * edgeStr * saturate(effRecv) * faceEdgeDamp * edgeSunGate * 0.72);

                float3 sunSssLight = min(dirSunCol, _LightMaxLimit);
                shadowedCol = lerp(shadowedCol, shadowedCol * (edgeCol * 1.20), ribbonWeight * 0.55)
                            + fd.albedo * edgeCol * sunSssLight * (ribbonWeight * 0.16);
            }
        #endif

        if (naIsFinite3(shadowedCol))
        {
            fd.col.rgb = max(shadowedCol, 0.0);
            fd.shadowmix = min(fd.shadowmix, lerp(1.0, effAtten, saturate(effRecv)));
        }
    #endif
}
#else
void naApplySoftShadowPostShadow(inout lilFragData fd, float softCastAtten, float rtAtten, float bakedOcc, float rtFade, float3 origL, float unlitKeep, float giActive, float3 envCol) {}
#endif

#endif // NATOON_SOFT_SHADOW_INCLUDED
