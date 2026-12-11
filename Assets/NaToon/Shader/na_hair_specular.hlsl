//------------------------------------------------------------------------------------------------------------------------------
// NaToon v2.8 Natural Feathered Silk & 3D-Clump-Hugging Hair Angel Ring (na_hair_specular.hlsl)
// Clean-room stylized anime hair specular:
//   - ForwardBase-only: real-time Point / Spot Lights (ForwardAdd) NEVER stamp unwanted extra rings onto hair!
//   - Default View-Locked Crown Halo (_NaHairLightFollow = 0): stays gracefully on the bangs/crown regardless of light direction,
//     gliding subtly with camera vertical pitch; smooth 0..1 blend to follow main directional light when desired.
//   - Pattern Mode 0 (Default — Natural Feathered Strands): organic non-repeating domain-warped anime brush arches coupled with
//     real 3D hair-clump surface geometry (dot(meshN, bakedN) crease taper + clump curvature tilt) and layered pearl core + silky
//     translucent halo -> eliminates robotic procedural-noise / electrocardiogram look!
//   - Pattern Mode 1 (Spherical Neat Zigzag): classic disciplined alternating M/W triangular crown ribbon.
//   - Pattern Mode 2 (UV Strand) & Mode 3 (Custom Shift Texture) also supported cleanly.
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_HAIR_SPECULAR_INCLUDED
#define NATOON_HAIR_SPECULAR_INCLUDED

#if defined(LIL_BRP) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD)) && !defined(LIL_OUTLINE)

float naKajiyaKayLobe(float3 T, float3 H, float exponent)
{
    float dotTH = clamp(dot(T, H), -1.0, 1.0);
    float sinTH = sqrt(max(1.0 - dotTH * dotTH, 0.0));
    float dirAtten = smoothstep(-1.0, -0.35, dotTH);
    return dirAtten * pow(max(sinTH, 1e-4), max(exponent, 1.0));
}

float3 naRotateVectorAroundAxis(float3 v, float3 axis, float rad)
{
    float s = sin(rad);
    float c = cos(rad);
    return v * c + cross(axis, v) * s + axis * dot(axis, v) * (1.0 - c);
}

float naHairHash11(float p)
{
    p = frac(p * 0.1031);
    p *= p + 33.33;
    p *= p + p;
    return frac(p);
}

// Mode 0: Fine Combed Silky Hair Filaments (anti-aliased vertical hair fibers ||||||| + sleek curved upper arc!)
// Combines multi-scale hair-thin combed bristles (120..210 around 360 deg with GPU fwidth AA so zero shimmer at distance!)
// with organic non-repeating clump grouping so the highlight reads as real lustrous hair fibers rather than a blurred wave!
void naEvaluateSilkyCombedFibers(float ringU, float density, out float outUpperShift, out float outLowerShift, out float outFiberSheen)
{
    float a = ringU * 6.28318530718;

    // Gentle non-repeating periodic domain warp (0 back seam, breaks uniform repetition)
    float wU = frac(ringU
        + sin(a * 3.0 + 0.65) * 0.011
        + sin(a * 5.0 - 1.25) * 0.006
        + cos(a * 8.0 + 2.05) * 0.003);

    float D = max(floor(density + 0.5), 6.0);

    // 1. Sleek broad crown arch (upper edge stays clean & graceful)
    float macroArc = sin(a * 3.0 + 0.4) * 0.14 + sin(a * 6.0 - 0.8) * 0.08;

    // 2. Medium hair-lock bundles (~1.3x density -> ~28 around head -> ~10 organic locks across bangs)
    float nClump = max(floor(D * 1.35 + 0.5), 8.0);
    float cPhase = wU * nClump;
    float cId = fmod(floor(cPhase) + nClump * 32.0, nClump);
    float cF = frac(cPhase);
    float cArch = pow(saturate(sin(cF * 3.14159265)), 0.78);
    float cLen = lerp(0.35, 1.0, naHairHash11(cId * 2.17 + 4.3));

    // 3. Hair-thin combed vertical silk fibers (5.5x & 9.0x density -> 120..200 fine filaments around head!)
    float nFine1 = floor(D * 5.5 + 0.5);
    float nFine2 = floor(D * 9.0 + 0.5);
    float fine1 = 0.5 + 0.5 * sin(wU * nFine1 * 6.28318530718 + sin(a * 11.0) * 1.2);
    float fine2 = 0.5 + 0.5 * sin(wU * nFine2 * 6.28318530718 + 1.9);
    // Sharpened silk hair fiber gleam peaks (bright fine strands separated by slender dark hair valleys!)
    float combedStrands = saturate(pow(fine1, 1.35) * 0.62 + pow(fine2, 1.65) * 0.38);

    // Per-strand bristle length (feathers the lower edge into delicate combed hair tips)
    float bristleLen = cArch * cLen * 0.52 + combedStrands * 0.58 - 0.42;

    // Automatic screen-space anti-aliasing: continuous trig derivative (0 wrap seam at azimuth ±pi!),
    // keeps fine hair fibers crisp close-up and smoothly blends to silk sheen far away (zero shimmer!)
    float2 ringDir = float2(cos(a), sin(a));
    float fw = length(fwidth(ringDir)) * (nFine1 * 0.15915494309);
    float aa = saturate(1.0 - fw * 0.55);

    outUpperShift = macroArc * 0.45 + (cArch * cLen - 0.5) * 0.16;
    outLowerShift = macroArc * 0.30 + lerp(cArch * cLen - 0.45, bristleLen, aa) * 0.92;

    // Vertical silk filament striation inside the highlight band (eliminates flat milky plastic look!)
    float rawSheen = lerp(0.28, 1.24, saturate(combedStrands * 0.72 + cArch * 0.35));
    outFiberSheen = lerp(lerp(0.75, 1.08, cArch), rawSheen, aa);
}

// Mode 1: Classic disciplined alternating M/W triangular crown zigzag (integer-periodic around 360 deg -> 0 wrap seam)
float naEvaluateSphericalNeatZigzag(float ringU, float teethCount)
{
    float N = max(floor(teethCount + 0.5), 4.0);
    float phase = ringU * N;
    float id = fmod(floor(phase) + N * 32.0, N);
    float f = frac(phase);

    float tri = 1.0 - abs(f * 2.0 - 1.0);
    float sharpTri = pow(saturate(tri), 1.18);

    float altHeight = (fmod(id, 2.0) < 0.5) ? 1.0 : 0.72;
    float subtleVar = lerp(0.93, 1.07, naHairHash11(id * 1.73 + 5.1));
    float mainWave = sharpTri * (altHeight * subtleVar);

    float subTri = 1.0 - abs(frac(phase * 2.0) * 2.0 - 1.0);
    float wave = mainWave * 0.88 + subTri * 0.12;
    return wave * 2.0 - 1.0;
}

// Mode 2: UV-space strand zigzag fallback (for avatars with cleanly unwrapped uniform hair UV strips)
float naEvaluateUVStrandZigzag(float2 uv, float tangentRotateDeg, float freq)
{
    float rad = tangentRotateDeg * 0.0174532925;
    float acrossU = uv.x * cos(rad) - uv.y * sin(rad);
    float f = max(freq, 4.0);
    return naEvaluateSphericalNeatZigzag(frac(acrossU), f);
}

void naApplyHairKajiyaKay(inout lilFragData fd, float4 bakedSphereData, float giActive, float3 giDomDirWS, float3 giDomColor, float giDirectionality, float hasVertexLights, float unlitKeep)
{
    if (_NaUseHairSpec < 0.5 || unlitKeep <= 0.001) return;

    float mono = saturate(_MonochromeLighting);
    float3 meshN = naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0));
    float3 origN = naSafeNormalize(fd.origN, meshN);
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));

    // 1. Resolve Hair Shading Normal based on selected Normal Source mode
    float hasBaked = step(0.5, bakedSphereData.w);
    float3 bakedN = naSafeNormalize(bakedSphereData.xyz, meshN);
    float smoothFactor = saturate(_NaHairNormalSmooth);

    float3 hairN = meshN;
    if (_NaHairNormalSource < 0.5)
    {
        hairN = (hasBaked > 0.5) ? naSafeNormalize(lerp(meshN, bakedN, smoothFactor), bakedN) : meshN;
    }
    else if (_NaHairNormalSource < 1.5)
    {
        hairN = (hasBaked > 0.5) ? bakedN : meshN;
    }
    else if (_NaHairNormalSource < 2.5)
    {
        hairN = meshN;
    }
    else
    {
        hairN = origN;
    }

    // 2. Construct Smooth Strand Flow Tangent (meridian running upward along the spherical cranium)
    float3 upAxisWS = naSafeNormalize(mul((float3x3)LIL_MATRIX_M, float3(0.0, 1.0, 0.0)), float3(0.0, 1.0, 0.0));
    float3 smoothFlow = upAxisWS - hairN * dot(upAxisWS, hairN);
    if (dot(smoothFlow, smoothFlow) < 1e-6)
    {
        float3 fallbackAxis = float3(0.0, 0.0, 1.0);
        smoothFlow = fallbackAxis - hairN * dot(fallbackAxis, hairN);
    }
    smoothFlow = naSafeNormalize(smoothFlow, float3(0.0, 1.0, 0.0));

    float3 uvB = naSafeNormalize(fd.TBN[1], smoothFlow);
    if (_NaHairZigzagMode > 1.5 && abs(_NaHairTangentRotate) > 0.01)
    {
        uvB = naSafeNormalize(naRotateVectorAroundAxis(uvB, hairN, _NaHairTangentRotate * 0.0174532925), uvB);
    }
    if (dot(uvB, smoothFlow) < 0.0)
    {
        uvB = -uvB;
    }

    float flowBlend = (_NaHairNormalSource > 2.5) ? (smoothFactor * 0.35) : smoothFactor;
    float3 strandT = naSafeNormalize(lerp(uvB, smoothFlow, flowBlend), smoothFlow);

    // 3. Procedural Hair-Lock Center Ridge Fresnel + 3D Crease Mask:
    //    Compares actual 3D bangs normal (meshN) vs smooth skull sphere (bakedN) with ZERO extra texture needed!
    //    Peaks along the shiny center crest of every 3D hair lock and tapers gently into real inter-lock grooves & side edges!
    float clumpCreaseMask = 1.0;
    float clumpCurvTilt = 0.0;
    float lockRidgeFresnel = 1.0;
    if (hasBaked > 0.5)
    {
        float clumpAlign = saturate(dot(meshN, bakedN));
        clumpCreaseMask = smoothstep(0.42, 0.88, clumpAlign);
        clumpCurvTilt = clamp(dot(meshN - bakedN, smoothFlow), -0.45, 0.45);
        float3 lockSide = naSafeNormalize(cross(bakedN, smoothFlow), float3(1.0, 0.0, 0.0));
        lockRidgeFresnel = 1.0 - saturate(abs(dot(meshN, lockSide)) * 1.35);
    }

    // 4. View-Locked Crown Key Direction (default _NaHairLightFollow = 0) vs Main Light Follow (0..1)
    //    In ForwardAdd, keeps the EXACT same view-locked crown halo shape (zero chaotic extra rings!)
    //    while picking up each local lamp's directional color so dark multi-light rooms keep a lustrous multi-colored halo!
    float3 viewLockedL = naSafeNormalize(V + upAxisWS * 0.95, upAxisWS);
    float3 effL = viewLockedL;
    float3 lightCol = float3(0.0, 0.0, 0.0);

    #if defined(UNITY_PASS_FORWARDADD)
        float3 ptL = naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));
        float lampFace = smoothstep(-0.28, 0.52, dot(hairN, ptL));
        float3 rawAddL = naIsFinite3(fd.lightColor) ? max(fd.lightColor, 0.0) : float3(0.0, 0.0, 0.0);
        lightCol = rawAddL * (lampFace * max(_NaAddLightSpecScale, 0.0) * 0.62);
        if (max(max(lightCol.r, lightCol.g), lightCol.b) <= 1e-4) return;
    #else
        float3 mainL = naSafeNormalize(fd.L, viewLockedL);
        float lightFollow = saturate(_NaHairLightFollow);
        lightCol = naIsFinite3(fd.lightColor) ? min(max(fd.lightColor, 0.0), _LightMaxLimit) : float3(1.0, 1.0, 1.0);
        if (giActive > 0.001)
        {
            if (giDirectionality > 0.08 && lightFollow > 0.001)
            {
                float giWeight = saturate(giActive * giDirectionality * 0.32) * lightFollow;
                mainL = naSafeNormalize(lerp(mainL, naSafeNormalize(giDomDirWS, mainL), giWeight), mainL);
            }
            float3 giCol = lerp(giDomColor, lilGray(giDomColor).xxx, mono);
            lightCol = max(lightCol, giCol * (giActive * 0.45));
        }
        // Gently fold VRChat's 4 Non-Important Vertex Point Lights into crown halo color in dark rooms!
        float vlGain = max(_VertexLightStrength, 0.0);
        if (hasVertexLights > 0.5 && _NaUseMultiLight > 0.5 && _NaAddLightVertexPerPixel > 0.5 && vlGain > 1e-4)
        {
            float3 vDirs[4];
            float vAtt[4];
            float3 vCols[4];
            naUnpackVertexLights4(fd.positionWS, vDirs, vAtt, vCols);
            float3 vlSum = float3(0.0, 0.0, 0.0);
            [unroll]
            for (int vk = 0; vk < 4; vk++)
            {
                float3 vc = naIsFinite3(vCols[vk]) ? max(vCols[vk], 0.0) : float3(0.0, 0.0, 0.0);
                vc = lerp(vc, lilGray(vc).xxx, mono);
                float va = naShapeMultiLightFalloff(vAtt[vk], _NaAddLightFalloff);
                float vf = smoothstep(-0.28, 0.52, dot(hairN, vDirs[vk]));
                vlSum += vc * (va * vf * vlGain * max(_NaAddLightStrength, 0.0) * 0.52);
            }
            lightCol += min(vlSum, float3(1.5, 1.5, 1.5));
        }
        effL = naSafeNormalize(lerp(viewLockedL, mainL, lightFollow), viewLockedL);
    #endif

    float3 H = naSafeNormalize(effL + V, hairN);

    // 5. Pattern Evaluation:
    //    Mode 0 (Default): Natural Feathered Strands (organic varied locks + 3D clump crease hugging!)
    //    Mode 1: Spherical Neat Zigzag (classic crisp M/W crown ribbon)
    //    Mode 2: UV Strand Zigzag
    //    Mode 3 (or legacy _NaHairUseShiftTex = 1): Custom Shift Texture
    float rawShift = 0.0;
    float upperShift = 0.0;
    float strandLuster = 1.0;
    bool isNaturalMode = (_NaHairZigzagMode < 0.5) && (_NaHairUseShiftTex < 0.5);
    bool useShiftTex = (_NaHairZigzagMode > 2.5) || (_NaHairUseShiftTex > 0.5);

    if (useShiftTex)
    {
        float texSample = LIL_SAMPLE_2D_LOD(_NaHairShiftTex, lil_sampler_linear_repeat, fd.uv0, 0).r;
        rawShift = (texSample - 0.5) * 2.0;
        upperShift = rawShift * 0.25;
    }
    else if (_NaHairZigzagMode < 1.5)
    {
        float3 azimWS = (hasBaked > 0.5) ? bakedN : hairN;
        float3 localN = naSafeNormalize(mul((float3x3)LIL_MATRIX_I_M, azimWS), float3(0.0, 0.0, 1.0));
        float azimuth = atan2(localN.x, localN.z);
        float ringU = frac(azimuth * 0.15915494309 + 0.5 + _NaHairTangentRotate * (1.0 / 360.0));
        float poleAtten = smoothstep(0.96, 0.72, abs(localN.y));

        if (isNaturalMode)
        {
            float fiberSheen = 1.0;
            naEvaluateSilkyCombedFibers(ringU, _NaHairShiftScale, upperShift, rawShift, fiberSheen);
            rawShift *= poleAtten;
            upperShift *= poleAtten;
            // Couple with actual 3D hair lock curvature + procedural G-channel ridge Fresnel & painted dark-crevice respect!
            rawShift += clumpCurvTilt * 0.34;
            upperShift += clumpCurvTilt * 0.16;
            float lockMask = lerp(0.32, 1.06, lockRidgeFresnel * 0.55 + clumpCreaseMask * 0.45);
            strandLuster = fiberSheen * lockMask;
        }
        else
        {
            rawShift = naEvaluateSphericalNeatZigzag(ringU, _NaHairShiftScale) * poleAtten;
            upperShift = rawShift * 0.20;
        }
    }
    else
    {
        rawShift = naEvaluateUVStrandZigzag(fd.uv0, _NaHairTangentRotate, _NaHairShiftScale);
        upperShift = rawShift * 0.25;
    }

    float shiftAmp = max(_NaHairShiftAmp, 0.0);
    float shiftOffset = rawShift * (shiftAmp * (isNaturalMode ? 0.95 : 1.15));
    float upperShiftOffset = upperShift * (shiftAmp * (isNaturalMode ? 0.85 : 1.15));

    // 6. Dual-Layer Kajiya-Kay: R (Primary Combed Silk Angel Ring) & TRT (Secondary Hair-Tinted Translucent Sheen)
    float3 T1 = naSafeNormalize(strandT + (_NaHairSpec1Shift + shiftOffset) * hairN, strandT);
    float3 T2 = naSafeNormalize(strandT + (_NaHairSpec2Shift + shiftOffset * 0.55) * hairN, strandT);

    float w1 = clamp(_NaHairSpec1Width, 0.02, 0.85);
    float w2 = clamp(_NaHairSpec2Width, 0.04, 0.95);
    float exp1 = clamp(1.8 / (w1 * w1) - 1.0, 6.0, 360.0);
    float exp2 = clamp(1.8 / (w2 * w2) - 1.0, 3.0, 140.0);

    float rawSpec1 = naKajiyaKayLobe(T1, H, exp1);
    float rawSpec2 = naKajiyaKayLobe(T2, H, exp2);

    // Layered Fine-Fiber Pearl Core + Translucent Hair-Silk Halo (ZERO flat chalky rubber-band look!)
    float celSharp = saturate(_NaHairCelSharpness);
    float celSoft = lerp(0.34, 0.035, celSharp);
    float spec1;
    if (isNaturalMode)
    {
        // Modulate lobe BEFORE edge shaping so fine combed silk fibers carve razor-delicate needle tips along the bottom border!
        float combedLobe = saturate(rawSpec1 * lerp(0.65, 1.25, saturate(strandLuster * 0.85)));
        float fiberCore = smoothstep(0.44 - celSoft, 0.44 + celSoft, combedLobe);
        float silkyVeil = pow(combedLobe, 1.25);
        spec1 = saturate(lerp(silkyVeil, fiberCore * 0.72 + silkyVeil * 0.36, celSharp) * lerp(0.45, 1.12, saturate(strandLuster)));
    }
    else
    {
        float celSpec1 = smoothstep(0.34 - celSoft, 0.34 + celSoft, rawSpec1);
        spec1 = lerp(rawSpec1, celSpec1, celSharp);
    }

    float celSpec2 = smoothstep(0.24 - celSoft * 1.6, 0.24 + celSoft * 1.6, rawSpec2);
    float spec2 = lerp(rawSpec2, celSpec2, celSharp * 0.45) * lerp(1.0, saturate(strandLuster), 0.40);

    // Stylized Upper Hard-Cut Mask:
    // Upper border follows smooth curved arc (upperShiftOffset), cleanly framing the fine combed silk strands below!
    float upperCut = saturate(_NaHairUpperCut);
    if (upperCut > 0.001)
    {
        float3 cutT = naSafeNormalize(strandT + (_NaHairSpec1Shift + upperShiftOffset) * hairN, strandT);
        float cutDotTH = dot(cutT, H);
        float cutThreshold = -0.08 - _NaHairUpperCutOffset;
        float cutSoft = lerp(0.24, 0.025, upperCut);
        float cutMask = smoothstep(cutThreshold - cutSoft, cutThreshold + cutSoft, cutDotTH);
        spec1 *= lerp(1.0, cutMask, upperCut);

        float cutMask2 = smoothstep(cutThreshold - cutSoft * 2.4, cutThreshold + cutSoft * 2.4, cutDotTH);
        spec2 *= lerp(1.0, cutMask2, upperCut * 0.40);
    }

    float nv = saturate(abs(dot(hairN, V)));
    float viewFade = isNaturalMode ? smoothstep(0.10, 0.50, nv) : smoothstep(0.02, 0.20, nv);
    float shadowGate = lerp(saturate(_NaHairShadowClamp), 1.0, saturate(fd.shadowmix));

    // Hair-chroma translucent silk tinting: keeps luster vivid and jewel-like on silver, red, blonde & dark hair (never milky fog!)
    float hairLum = dot(fd.albedo, float3(0.2126, 0.7152, 0.0722));
    float3 hairChroma = max(lerp(float3(hairLum, hairLum, hairLum), fd.albedo, 1.0 + 0.45 * (1.0 - mono)), 0.0);
    float3 silkTint1 = lerp(float3(1.0, 1.0, 1.0), saturate(hairChroma + 0.45), isNaturalMode ? 0.38 : 0.22);
    float3 spec1Col = lerp(_NaHairSpec1Color.rgb, lilGray(_NaHairSpec1Color.rgb).xxx, mono);
    float3 spec2Col = lerp(_NaHairSpec2Color.rgb, lilGray(_NaHairSpec2Color.rgb).xxx, mono);
    float3 col1 = spec1Col * silkTint1 * (_NaHairSpec1Strength * spec1);
    float3 col2 = spec2Col * max(hairChroma, 0.18) * (_NaHairSpec2Strength * spec2 * 1.15);
    float3 totalSpec = (col1 + col2) * lightCol * (viewFade * shadowGate);

    // 7. Hair Crown Soft Up-Light (ForwardBase only)
    float3 upLightAdd = float3(0.0, 0.0, 0.0);
    #if !defined(UNITY_PASS_FORWARDADD)
        if (_NaHairUpLight > 0.001)
        {
            float crownMask = pow(saturate(dot(hairN, upAxisWS) * 0.5 + 0.5), 1.8);
            upLightAdd = fd.albedo * lightCol * (crownMask * saturate(_NaHairUpLight) * 0.24);
        }
    #endif

    float3 result = (totalSpec + upLightAdd) * unlitKeep;
    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (naIsFinite1(alphaMask) && alphaMask > 1e-4 && naIsFinite3(result))
    {
        #if defined(UNITY_PASS_FORWARDADD)
            fd.col.rgb = max(fd.col.rgb + max(result, 0.0) * alphaMask, 0.0);
        #else
            float3 unpremulCol = max(fd.col.rgb / alphaMask, 0.0);
            float3 softAdded = max(result, 0.0);
            bool guardEnabled = naIsBloomGuardEnabled();
            float hairCeil = guardEnabled ? max(naGetBloomGuardCeiling() * 1.06, 0.94) : 1.35;
            float3 headroom = max(hairCeil - unpremulCol, guardEnabled ? 0.04 : 0.14);
            float3 outCol = (unpremulCol + softAdded * (headroom / (headroom + softAdded * 0.50))) * alphaMask;
            if (naIsFinite3(outCol)) fd.col.rgb = outCol;
        #endif
    }
}

#else
void naApplyHairKajiyaKay(inout lilFragData fd, float4 bakedSphereData, float giActive, float3 giDomDirWS, float3 giDomColor, float giDirectionality, float hasVertexLights, float unlitKeep) {}
#endif

#endif // NATOON_HAIR_SPECULAR_INCLUDED
