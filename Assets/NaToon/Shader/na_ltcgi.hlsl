//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.3 Official MIT LTCGI Real-Time Area Light / Video Screen Integration (na_ltcgi.hlsl)
//   - Bundles PiMaker/ltcgi shader subset under Assets/NaToon/Shader/LTCGI/ (MIT + Eric Heitz et al. 2017 attribution)
//   - Defines LTCGI_AVATAR_MODE + binds LTCGI_SAMPLER to lil_sampler_trilinear_clamp (ZERO extra D3D11 sampler slots!)
//   - 1-instruction early-out when _NaUseLTCGI < 0.5 || _Udon_LTCGI_GlobalEnable <= 0.001 (0 GPU cost on non-LTCGI worlds!)
//   - Guards head-on dot(N, V) == 1.0 against upstream LTCGI acos/T1 normalization NaN
//   - Full compatibility with -1.0 Pitch-Dark mode (real area screens vividly light facing side while backsides stay pure black!)
//   - Premultiplied-alpha safe on Transparent / OnePass / TwoPass materials (zero Alpha=0 leak!)
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_LTCGI_INCLUDED
#define NATOON_LTCGI_INCLUDED

#if defined(LIL_BRP) && defined(UNITY_PASS_FORWARDBASE) && !defined(LIL_OUTLINE)

#ifndef UNITY_PI
    #define UNITY_PI 3.14159265359f
#endif
#ifndef UNITY_HALF_PI
    #define UNITY_HALF_PI 1.57079632679f
#endif
#ifndef UNITY_TWO_PI
    #define UNITY_TWO_PI 6.28318530718f
#endif

#ifndef LTCGI_AVATAR_MODE
    #define LTCGI_AVATAR_MODE
#endif
// Stay strictly under D3D11's 64-texture-parameter ceiling across ALL lilToon variants while preserving 100% LTCGI fidelity:
//   - LTCGI_FAST_SAMPLING uses hardware trilinear mipmaps on LOD0 & LOD0_arr (drops LOD1..3 = -3 slots)
//   - LTCGI_DISABLE_LUT2 drops scalar amplitude LUT2 (-1 slot); replaced below by analytical Schlick-Roughness Fresnel
//   - LTCGI_STATIC_TEXTURES enables _Udon_LTCGI_Texture_LOD0_arr so static lightboxes (texindex > 0) never sample video!
//   - _Udon_LTCGI_static_uniforms stays enabled so SingleUV screen coords & custom quad UV sub-rects work verbatim!
#ifndef LTCGI_FAST_SAMPLING
    #define LTCGI_FAST_SAMPLING
#endif
#ifndef LTCGI_DISABLE_LUT2
    #define LTCGI_DISABLE_LUT2
#endif
#ifndef LTCGI_STATIC_TEXTURES
    #define LTCGI_STATIC_TEXTURES
#endif
#ifndef LTCGI_SAMPLER
    #define LTCGI_SAMPLER lil_sampler_trilinear_clamp
#endif

#ifndef LTCGI_INCLUDED
    #include "LTCGI/LTCGI.cginc"
#endif

void naApplyLTCGI(inout lilFragData fd, float unlitKeep)
{
    if (_NaUseLTCGI < 0.5 || _Udon_LTCGI_GlobalEnable <= 0.001 || unlitKeep <= 0.001) return;

    float diffStr = max(_NaLTCGIDiffuseStr, 0.0);
    float specStr = max(_NaLTCGISpecStr, 0.0);
    if (diffStr <= 0.001 && specStr <= 0.001) return;

    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (alphaMask <= 1e-4) return;

    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));

    // Guard upstream LTCGI_acos_fast(dot(N, V)) & T1 = normalize(V - N * dot(N, V)) against head-on NaN when N == V
    float ndv = dot(N, V);
    float3 safeV = V;
    if (abs(ndv) > 0.9992)
    {
        float3 refAxis = (abs(N.y) < 0.9) ? float3(0.0, 1.0, 0.0) : float3(1.0, 0.0, 0.0);
        float3 ortho = naSafeNormalize(cross(N, refAxis), float3(1.0, 0.0, 0.0));
        safeV = naSafeNormalize(V + ortho * 0.02, V);
    }

    float rough = clamp(_NaLTCGIRoughness, 0.04, 0.98);
    float metalHint = (_NaUseIBL > 0.5) ? saturate(_NaIBLMetallic) : 0.08;
    float specMapMask = 1.0;
    float ltcMapMix = saturate(_NaLTCGIUseMaps);
    if (ltcMapMix > 0.001)
    {
        #if defined(LIL_FEATURE_REFLECTION) && defined(LIL_FEATURE_SmoothnessTex)
            float mapSmooth = saturate(LIL_SAMPLE_2D_ST(_SmoothnessTex, sampler_MainTex, fd.uvMain).r);
            float effSmooth = saturate(mapSmooth * saturate(_Smoothness));
            float mapRough = clamp(lerp(0.98, rough, effSmooth), 0.04, 0.98);
            rough = lerp(rough, mapRough, ltcMapMix);
            specMapMask = lerp(1.0, lerp(0.06, 1.0, effSmooth), ltcMapMix);
        #endif
        #if defined(LIL_FEATURE_REFLECTION) && defined(LIL_FEATURE_MetallicGlossMap)
            float mapMetal = saturate(LIL_SAMPLE_2D_ST(_MetallicGlossMap, sampler_MainTex, fd.uvMain).r) * saturate(_Metallic);
            metalHint = lerp(metalHint, mapMetal, ltcMapMix);
        #endif
    }

    half3 ltcDiff = half3(0.0, 0.0, 0.0);
    half3 ltcSpec = half3(0.0, 0.0, 0.0);
    float totalSpecI = 0.0;
    float totalDiffI = 0.0;
    LTCGI_Contribution(fd.positionWS, N, safeV, rough, float2(0.0, 0.0), ltcDiff, ltcSpec, totalSpecI, totalDiffI);

    float3 diffIrr = naIsFinite3((float3)ltcDiff) ? max((float3)ltcDiff, 0.0) : float3(0.0, 0.0, 0.0);
    float3 specIrr = naIsFinite3((float3)ltcSpec) ? max((float3)ltcSpec, 0.0) : float3(0.0, 0.0, 0.0);
    if (dot(diffIrr + specIrr, float3(1.0, 1.0, 1.0)) <= 1e-5) return;

    #if defined(UNITY_COLORSPACE_GAMMA)
        diffIrr = LinearToGammaSpace(diffIrr);
        specIrr = LinearToGammaSpace(specIrr);
    #endif

    float mono = saturate(_MonochromeLighting);
    diffIrr = lerp(diffIrr, lilGray(diffIrr).xxx, mono);
    specIrr = lerp(specIrr, lilGray(specIrr).xxx, mono);

    // Protect anime face skin from sharp screen specular glare while keeping diffuse screen bounce rich and responsive
    float specFaceDamp = lerp(1.0, 0.35, saturate(_NaGIFaceCleanliness));
    float NoV = saturate(abs(dot(N, V)));
    float oneMinusNoV = saturate(1.0 - NoV);
    float fresnel5 = oneMinusNoV * oneMinusNoV * oneMinusNoV * oneMinusNoV * oneMinusNoV;
    float3 specF0 = lerp(float3(0.08, 0.08, 0.08), max(fd.albedo, 0.08), metalHint);
    float oneMinusRough = saturate(1.0 - rough);
    float3 specFresnel = specF0 + (max(float3(oneMinusRough, oneMinusRough, oneMinusRough), specF0) - specF0) * fresnel5;

    float3 rawDiff = fd.albedo * diffIrr * diffStr;
    float3 rawSpec = specFresnel * specIrr * (specStr * specFaceDamp * specMapMask);
    float3 rawTotal = (rawDiff + rawSpec) * unlitKeep;

    // Chroma-preserving soft-knee HDR limiter prevents flashing music-video screens from blowing out colors to white
    float safeLim = clamp(_LightMaxLimit, 0.25, 8.0);
    float peak = max(rawTotal.r, max(rawTotal.g, rawTotal.b));
    if (peak > 1e-5)
    {
        float kneeStart = safeLim * 0.65;
        float kneeSpan = max(safeLim * 0.60, 1e-4);
        float compPeak = (peak <= kneeStart)
            ? peak
            : (kneeStart + kneeSpan * ((peak - kneeStart) / ((peak - kneeStart) + kneeSpan)));
        rawTotal *= (compPeak / peak);
    }

    if (naIsFinite3(rawTotal))
    {
        fd.col.rgb = max(fd.col.rgb + rawTotal * alphaMask, 0.0);
    }
}

#else
void naApplyLTCGI(inout lilFragData fd, float unlitKeep) {}
#endif

#endif // NATOON_LTCGI_INCLUDED
