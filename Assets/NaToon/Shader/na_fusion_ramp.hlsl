//------------------------------------------------------------------------------------------------------------------------------
// NaToon Procedural Shadow Ramp, Vertical Height Gradient & Skin 1-NoV Grazing Blush (na_fusion_ramp.hlsl)
// Clean-room anime shading enhancement:
//   - Procedural 1D Shadow Ramp with warm chromatic Terminator Band & dark-side saturation purification
//   - Optional Custom 1D Ramp Texture slot (mode 2)
//   - Face Cleanliness Protection (prevents low-poly cheek polygon creases)
//   - Automatic NaGI ambient color-temperature coupling (day/night warm<->cool shift driven by live room GI)
//   - 3-Stage Vertical Character Height Gradient (top focal lift / bottom grounding, camera-invariant)
//   - Skin 1-NoV Grazing Subsurface Blush (zero NdotL cheek-crease artifacts)
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_FUSION_RAMP_INCLUDED
#define NATOON_FUSION_RAMP_INCLUDED

#if defined(LIL_BRP) && defined(UNITY_PASS_FORWARDBASE) && !defined(LIL_OUTLINE)

//------------------------------------------------------------------------------------------------------------------------------
// Shared Safe Color / Math Helpers (NaN-free, fast-math safe)
//------------------------------------------------------------------------------------------------------------------------------
float3 naRampPurifyAlbedo(float3 albedo, float satBoost)
{
    float luma = dot(albedo, float3(0.2126, 0.7152, 0.0722));
    float3 sat = lerp(float3(luma, luma, luma), albedo, 1.0 + max(satBoost, 0.0) * 0.75);
    return max(sat, 0.0);
}

float3 naRampComputeGIChroma(float3 giCol)
{
    float luma = dot(giCol, float3(0.2126, 0.7152, 0.0722));
    if (luma < 1e-4 || !naIsFinite1(luma))
    {
        return float3(1.0, 1.0, 1.0);
    }
    float3 norm = giCol / max(luma, 1e-4);
    // Clamp extremes so strong neon rooms gently bias the shadow temperature instead of breaking skin hue
    return clamp(norm, 0.45, 1.65);
}

//------------------------------------------------------------------------------------------------------------------------------
// Core Procedural Fusion Ramp Evaluator (Mirrored 1:1 in C# NaToonInspector Live Ramp Preview!)
//------------------------------------------------------------------------------------------------------------------------------
float3 naEvaluateProceduralRampMult(
    float litFactor,
    float center,
    float soft,
    float contrast,
    float3 shadowTint,
    float3 termColor,
    float termWidth,
    float termStrength,
    float faceProtect,
    float darkCrush,
    out float outLitMask)
{
    float crush = saturate(darkCrush);
    float effSoft = max(0.01, lerp(soft, max(soft, 0.24), faceProtect * (1.0 - crush * 0.5)));
    float rampU = saturate((litFactor - (center - effSoft)) / max(2.0 * effSoft, 1e-4));
    // Smooth Hermite S-curve for crisp yet anti-aliased anime terminator
    float litMask = rampU * rampU * (3.0 - 2.0 * rampU);
    outLitMask = litMask;

    // Shadow depth multiplier (face protection softly relaxes deep shadow contrast on cheeks;
    // negative _NaDarkShadowLift smoothly unlocks darkFloor from 0.44 down to strict 0.0!)
    float baseDepth = saturate(contrast * (1.0 - faceProtect * 0.38));
    float effDepth = saturate(lerp(baseDepth, max(baseDepth, 1.0), crush));
    float minFloor = lerp(0.44, 0.0, crush);
    float darkFloor = lerp(1.0, minFloor, effDepth);
    float3 shadowMult = lerp(float3(1.0, 1.0, 1.0), shadowTint * darkFloor, effDepth);

    // Warm/chromatic terminator scatter band centered slightly into shadow entry edge
    float effTermW = max(0.015, termWidth);
    float distToBorder = (litFactor - (center - effTermW * 0.12)) / effTermW;
    float termBell = exp(-distToBorder * distToBorder * 3.0);
    // Protect faces from narrow red cheek lines while keeping silhouette/neck/cloth crisp
    float effTermStr = max(termStrength, 0.0) * (1.0 - faceProtect * 0.62);
    float termWeight = saturate(termBell * effTermStr * 0.78);
    // Subtle luminous boost on terminator so warm orange/peach glow pops cleanly without muddying
    float3 termShift = lerp(float3(1.0, 1.0, 1.0), termColor * 1.15, termWeight);

    float3 baseRamp = lerp(shadowMult, float3(1.0, 1.0, 1.0), litMask);
    return max(baseRamp * termShift, 0.0);
}

//------------------------------------------------------------------------------------------------------------------------------
// Apply Fusion Shadow Ramp Post-Shadow (100% Camera-Orbit Invariant!)
// Called in BEFORE_RIMSHADE right after stock lilToon shadow & BEFORE NaGI bounce so GI illuminates the shadow cleanly.
//------------------------------------------------------------------------------------------------------------------------------
void naApplyFusionShadowRamp(inout lilFragData fd, float giActive, float3 giL0, float3 giDomColor, float bakedOnlyWorldMix, float4 naDecal2nd, float4 naDecal3rd)
{
    float nonUnlit = 1.0 - saturate(_AsUnlit);
    if (_NaRampMode < 0.5 || _NaRampBlend <= 0.001 || nonUnlit <= 0.001) return;

    // Respect stock lilToon _UseShadow toggle & painted _ShadowStrengthMask exclusions (skips _ShadowMaskType == 1 SDF Face maps!)
    float shadowMaskWeight = naGetShadowExclusionWeight(fd.uvMain);
    if (shadowMaskWeight <= 0.001) return;

    float mono = saturate(_MonochromeLighting);
    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 L = naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));
    float rawNdotL = dot(N, L);

    float faceProt = saturate(_NaRampFaceProtect);
    float halfLambert = rawNdotL * 0.5 + 0.5;
    // Soften low-poly facial normal breaks while keeping body/cloth shading crisp
    halfLambert = lerp(halfLambert, saturate(halfLambert * 0.82 + 0.18), faceProt * 0.65);

    // Keep NOL shading cleanly decoupled from Cast/Self Shadows (cast shadows are applied next by naApplySoftShadowPostShadow
    // so silky Vogel PCF / Lite PCSS penumbras are never re-hardened or ringed by the Ramp terminator band!)
    float litFactor = saturate(halfLambert);

    // Backface optional shadow consistency
    #if defined(LIL_FEATURE_SHADOW)
        float bfFactor = (fd.facing < 0.0) ? (1.0 - saturate(_BackfaceForceShadow)) : 1.0;
        litFactor *= bfFactor;
    #endif

    float center = saturate(0.5 - _NaRampShift);
    float litMask = litFactor;
    float3 rampMult = float3(1.0, 1.0, 1.0);

    // NaGI auto warm/cool shadow-tint temperature coupling (0% view-dependent!)
    float3 effShadowTint = lerp(_NaRampShadowTint.rgb, lilGray(_NaRampShadowTint.rgb).xxx, mono);
    float3 effTermColor  = lerp(_NaRampTermColor.rgb, lilGray(_NaRampTermColor.rgb).xxx, mono);
    if (giActive > 0.001 && _NaRampGICoupling > 0.001 && mono < 0.999)
    {
        float3 giChroma = naRampComputeGIChroma(giL0 + giDomColor * 0.5);
        float giCouple = saturate(giActive * _NaRampGICoupling * 0.62) * (1.0 - mono);
        effShadowTint = lerp(effShadowTint, effShadowTint * lerp(float3(1.0, 1.0, 1.0), giChroma, 0.65), giCouple);
    }

    // Prevent double-shadow crush in pure-baked / dark-ambient worlds where per-pixel Geomerics SH already carries full 3D shading;
    // when user intentionally dials negative _NaDarkShadowLift (crush > 0), unlock full shadow contrast down to 0.0!
    float darkCrush = saturate(-_NaDarkShadowLift);
    float effContrast = lerp(_NaRampContrast * (1.0 - saturate(bakedOnlyWorldMix) * 0.72), max(_NaRampContrast, 1.0), darkCrush);

    if (_NaRampMode < 1.5)
    {
        // Mode 1: Procedural Fusion Ramp
        rampMult = naEvaluateProceduralRampMult(
            litFactor,
            center,
            _NaRampSoftness,
            effContrast,
            effShadowTint,
            effTermColor,
            _NaRampTermWidth,
            _NaRampTermStrength,
            faceProt,
            darkCrush,
            litMask);
    }
    else
    {
        // Mode 2: Custom 1D Ramp Texture (pure dynamic float branch — 100% animatable via VRChat FX/Gesture AnimationClips!)
        float sampleU = saturate(litFactor + _NaRampShift);
        float effSoft = max(0.02, _NaRampSoftness);
        litMask = smoothstep(center - effSoft, center + effSoft, litFactor);
        float3 texRamp = LIL_SAMPLE_2D_LOD(_NaRampTex, lil_sampler_linear_clamp, float2(sampleU, 0.5), 0).rgb;
        texRamp = lerp(texRamp * (1.0 - darkCrush), texRamp, litMask);
        float effDepth = saturate(lerp(effContrast * (1.0 - faceProt * 0.35), max(effContrast, 1.0), darkCrush));
        rampMult = lerp(float3(1.0, 1.0, 1.0), texRamp * lerp(float3(1.0, 1.0, 1.0), effShadowTint, 0.25 * (1.0 - litMask)), effDepth);
    }

    // Purify shadow albedo chroma so shadow side never goes muddy grey
    float3 purifiedAlbedo = naRampPurifyAlbedo(fd.albedo, _NaRampShadowSat * (1.0 - faceProt * 0.45) * (1.0 - mono));
    float3 baseAlbedo = lerp(purifiedAlbedo, fd.albedo, litMask);

    // Respect stock lighting & _LightMaxLimit (lil_pass_forward_normal already added fd.addLightColor into fd.lightColor before BEFORE_RIMSHADE)
    float3 safeLight = naIsFinite3(fd.lightColor) ? max(fd.lightColor, 0.0) : float3(1.0, 1.0, 1.0);
    float3 safeAddLight = naIsFinite3(fd.addLightColor) ? max(fd.addLightColor, 0.0) : float3(0.0, 0.0, 0.0);
    float3 safeMainLight = max(safeLight - safeAddLight, 0.0);
    float3 targetCol = baseAlbedo * rampMult * safeMainLight + fd.albedo * safeAddLight;
    targetCol = min(targetCol, fd.albedo * _LightMaxLimit);

    // Preserve stock lilToon unlit 2nd/3rd decal layers (matches lil_pass_forward_normal.hlsl:463-468)
    #if defined(LIL_FEATURE_MAIN2ND)
        if (_UseMain2ndTex) targetCol = lilBlendColor(targetCol, naDecal2nd.rgb, naDecal2nd.a - naDecal2nd.a * _Main2ndEnableLighting, _Main2ndTexBlendMode);
    #endif
    #if defined(LIL_FEATURE_MAIN3RD)
        if (_UseMain3rdTex) targetCol = lilBlendColor(targetCol, naDecal3rd.rgb, naDecal3rd.a - naDecal3rd.a * _Main3rdEnableLighting, _Main3rdTexBlendMode);
    #endif

    float blend = saturate(_NaRampBlend) * shadowMaskWeight * nonUnlit;
    if (naIsFinite3(targetCol))
    {
        fd.col.rgb = lerp(fd.col.rgb, targetCol, blend);
        // Update fd.shadowmix so downstream GGX specular shadow-clamp & SS Rim agree with the Ramp terminator!
        fd.shadowmix = saturate(lerp(fd.shadowmix, litMask, blend));
    }
}

//------------------------------------------------------------------------------------------------------------------------------
// 3-Stage Vertical Character Height Gradient ("Top Focal Lift / Bottom Grounding")
// Uses renderer-relative world height so it stays locked to feet->head even when walking upstairs!
//------------------------------------------------------------------------------------------------------------------------------
void naApplyHeightGradient(inout lilFragData fd, float unlitKeep)
{
    float effStr = saturate(_NaHeightGradStrength) * unlitKeep;
    if (_NaUseHeightGrad < 0.5 || effStr <= 0.001) return;

    float relY = fd.positionWS.y - unity_ObjectToWorld._m13;
    float span = max(_NaHeightGradTop - _NaHeightGradBottom, 0.05);
    float h = saturate((relY - _NaHeightGradBottom) / span);

    // 3-stage smooth curve: Bottom (0.0) -> Mid Neutral (0.45..0.60) -> Top Focal Lift (1.0)
    float lowMask  = 1.0 - smoothstep(0.0, 0.52, h);
    float highMask = smoothstep(0.48, 1.0, h);

    float mono = saturate(_MonochromeLighting);
    float3 botCol = lerp(_NaHeightGradBottomColor.rgb, lilGray(_NaHeightGradBottomColor.rgb).xxx, mono);
    float3 topCol = lerp(_NaHeightGradTopColor.rgb, lilGray(_NaHeightGradTopColor.rgb).xxx, mono);

    float3 gradTint = float3(1.0, 1.0, 1.0);
    gradTint = lerp(gradTint, botCol, lowMask);
    gradTint = lerp(gradTint, topCol, highMask);

    float3 tinted = fd.col.rgb * lerp(float3(1.0, 1.0, 1.0), gradTint, effStr);
    if (naIsFinite3(tinted))
    {
        fd.col.rgb = max(tinted, 0.0);
    }
}

//------------------------------------------------------------------------------------------------------------------------------
// X-Toon 2D Backlight Atmosphere (Barla et al., NPAR / ACM)
// Extends 1D NdotL cel shading with a 2nd camera-to-light backlight axis D = Backlight(V, L):
//   - Front-lit viewing (dot(V, -L) <= 0): 0% alteration -> keeps full crisp anime shadow depth!
//   - Backlit viewing (camera looking toward light behind character): lifts shadowed planes with airy
//     sky/sunset translucency & soft contour scatter (strictly energy-scaled -> 0 in dark rooms!).
//------------------------------------------------------------------------------------------------------------------------------
void naApplyXToonBacklightAtmo(inout lilFragData fd, float unlitKeep)
{
    float atmoStr = saturate(_NaRampBacklightAtmo) * unlitKeep;
    if (atmoStr <= 0.001) return;

    float3 safeLight = naIsFinite3(fd.lightColor) ? max(fd.lightColor, 0.0) : float3(0.0, 0.0, 0.0);
    float lightLum = dot(safeLight, float3(0.2126, 0.7152, 0.0722));
    float energyGate = smoothstep(0.06, 0.45, lightLum);
    if (energyGate <= 0.001) return;

    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    float3 L = naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));
    float backAlign = saturate(dot(V, -L) * 0.5 + 0.5);
    float backAxis = smoothstep(0.46, 0.96, backAlign);
    if (backAxis <= 0.001) return;

    float shadowSide = 1.0 - saturate(fd.shadowmix);
    float nvAbs = saturate(fd.nvabs);
    float contourLift = lerp(0.58, 1.0, pow(1.0 - nvAbs, 1.55));

    float mono = saturate(_MonochromeLighting);
    float3 atmoTint = naIsFinite3(_NaRampBacklightColor.rgb) ? max(_NaRampBacklightColor.rgb, 0.0) : float3(0.76, 0.84, 1.02);
    atmoTint = lerp(atmoTint, lilGray(atmoTint).xxx, mono);

    float3 clampedLight = min(safeLight, clamp(_LightMaxLimit, 0.05, 8.0));
    float3 airyShadowTarget = max(fd.albedo * atmoTint * clampedLight * lerp(0.72, 1.02, contourLift), fd.col.rgb);
    float blendAmt = saturate(atmoStr * backAxis * energyGate * lerp(0.14, 0.68, shadowSide) * contourLift);

    float3 outCol = lerp(fd.col.rgb, airyShadowTarget, blendAmt);
    if (naIsFinite3(outCol))
    {
        fd.col.rgb = max(outCol, 0.0);
    }
}

//------------------------------------------------------------------------------------------------------------------------------
// Skin 1-NoV Grazing Soft Subsurface Blush (0 NdotL cheek-crease risk)
// Combines smooth view-grazing contour translucency (calibrated for flattened anime head normals!) with gentle soft
// shadow-penumbra warmth, using energy-proportional chromatic tint so dim/dark rooms NEVER over-blush!
//------------------------------------------------------------------------------------------------------------------------------
void naApplySkinRimSSS(inout lilFragData fd, float unlitKeep)
{
    float str = saturate(_NaSkinRimSSSStrength) * unlitKeep;
    if (_NaUseSkinRimSSS < 0.5 || str <= 0.001) return;

    // Use fd.nvabs (|dot(N,V)|) so Cull Off backfaces with _FlipNormal == 0 never saturate nv to 0 and turn 100% red!
    float nv = saturate(fd.nvabs);
    // Anime face normals are often flattened forward (nv ~ 0.65..0.95 across cheeks/jaw).
    // Remapping grazing from [0..0.68] ensures curved cheeks, jaw, ears, shoulders & thighs read clearly!
    float rawGraze = saturate((1.0 - nv) / 0.68);
    float effPow = clamp(_NaSkinRimSSSPower * 0.42, 0.45, 4.5);
    float grazing = pow(rawGraze, effPow);

    // Gentle shadow-entry subsurface scatter warmth (uses smooth shadowmix, never harsh raw NdotL!)
    float shMix = saturate(fd.shadowmix);
    float penumbraSSS = saturate(shMix * (1.0 - shMix) * 4.0) * 0.55;

    float mask = saturate(max(grazing, penumbraSSS * 0.85));

    // Proportional illumination scaling guarantees strict 0.0 in pitch-black horror rooms AND natural subtle warmth in 0.14 dim rooms!
    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (alphaMask <= 1e-4) return;
    float3 unpremulCol = max(fd.col.rgb / alphaMask, 0.0);
    float illumEnergy = dot(unpremulCol, float3(0.2126, 0.7152, 0.0722));
    float darkCut = smoothstep(0.005, 0.06, illumEnergy);
    if (darkCut <= 0.001) return;

    float propEnergy = min(illumEnergy, 1.15) * darkCut;
    float3 effBlushCol = lerp(_NaSkinRimSSSColor.rgb, lilGray(_NaSkinRimSSSColor.rgb).xxx, saturate(_MonochromeLighting));
    float tintWeight = saturate(mask * str * 0.92 * smoothstep(0.02, 0.45, illumEnergy));

    float3 sssTint = lerp(float3(1.0, 1.0, 1.0), effBlushCol, tintWeight);
    float3 tinted = unpremulCol * sssTint;
    float3 warmGlow = effBlushCol * fd.albedo * (mask * str * 0.22 * propEnergy);
    float3 finalCol = (tinted + warmGlow) * alphaMask;

    if (naIsFinite3(finalCol))
    {
        fd.col.rgb = max(finalCol, 0.0);
    }
}

#else
void naApplyFusionShadowRamp(inout lilFragData fd, float giActive, float3 giL0, float3 giDomColor, float bakedOnlyWorldMix, float4 naDecal2nd, float4 naDecal3rd) {}
void naApplyHeightGradient(inout lilFragData fd, float unlitKeep) {}
void naApplyXToonBacklightAtmo(inout lilFragData fd, float unlitKeep) {}
void naApplySkinRimSSS(inout lilFragData fd, float unlitKeep) {}
#endif

#endif // NATOON_FUSION_RAMP_INCLUDED
