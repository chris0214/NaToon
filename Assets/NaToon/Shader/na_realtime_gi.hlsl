//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.3 Real-Time Global Illumination, Geomerics Non-Linear SH & Soft-Toe Dark Rescue (na_realtime_gi.hlsl)
// Unifies three 100% VRChat-legal World -> Avatar global lighting protocols:
//   1. Official VRC Light Volumes v3 (Bakery 3D Volumes + Additive Volumes + up to 128 Dynamic Point/Spot/Area Lights WITH per-light GGX specular!)
//   2. NaGI Real-Time Local Probe (_UdonNaGI_SH_Tex 4x1 GPU CRT SH Integrator or _UdonNaGI_SHAr/g/b)
//   3. Standard Unity / Bakery Baked Light Probes (SH9) & LPPV fallback (works in EVERY ordinary VRChat baked world!)
// Key mathematical guarantees (clean-room academic formulation):
//   - Per-pixel Graham Hazel / Geomerics non-linear L1 SH diffuse reconstruction: strictly non-negative (zero negative ringing),
//     energy-conserving, 100% world-normal camera-orbit invariant, with sky-up face cleanliness normal bias.
//   - Perceptual Soft-Toe Dark Exposure Lift: strictly monotonic (never flat slabs), zero-anchored (0.0000 in pitch-black horror rooms),
//     strict 1.0x identity above 0.36 linear (zero daylight washout), chroma-preserving across warm/cool/neon rooms.
//   - Anti-double-crush pure-baked decoupling + shared Body/Outline base illumination synchronization.
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_REALTIME_GI_INCLUDED
#define NATOON_REALTIME_GI_INCLUDED

// Shared GI data structures (single definition for both ForwardBase active path and ForwardAdd/stub path)
struct NaVRCLVCache
{
    float  valid;
    float  worldMatched;
    float  bakedOnlyRatio;
    float3 rescuedGeoSH;
    float3 L0;
    float3 L1r;
    float3 L1g;
    float3 L1b;
    float3 pointSpec;
    float3 dynamicPointSpec;
    float4 castShadowVolume; // Linear volume ambient RGB and validity; excludes normal-dependent point lights.
};

struct NaGIData
{
    float  active;            // 0..1 effective GI presence
    float  isBakedFallback;   // 1 when driven purely by Unity Baked Light Probes / LPPV (prevents double-counting L0!)
    float  baseInjectedMix;   // 0..1 fraction of L0 already injected into fd.lightColor by naInjectVRCLVBaseLighting
    float  worldMatched;      // 0..1 effective World Light Match already applied in BEFORE_SHADOW
    float  bakedOnlyRatio;    // 0..1 fraction of illumination coming from indirect/baked SH vs realtime directional sun
    float3 rescuedGeoSH;      // Per-pixel Geomerics + Soft-Toe rescued environment irradiance
    float3 L0;                // Combined ambient bounce RGB
    float3 L1r;               // Combined directional Red SH
    float3 L1g;               // Combined directional Green SH
    float3 L1b;               // Combined directional Blue SH
    float3 dominantDirWS;     // Normalized dominant bounce direction in World Space
    float3 dominantColor;     // Vivid bounce color from dominant direction
    float  directionality;    // 0..1 strength of directional bounce
    float3 pointSpec;         // Baked volume specular (obeys Pitch-Dark crushKeep)
    float3 dynamicPointSpec;  // Dynamic VRCLV point-light specular (preserved in Pitch-Dark mode!)
};

#if defined(LIL_BRP) && defined(UNITY_PASS_FORWARDBASE)

#ifndef VRC_LIGHT_VOLUMES_INCLUDED
    // Keep total shader texture parameters strictly <= 64 AND D3D11 sampler registers <= 16 across ALL variants
    // (including CutoutOutline & TransparentOutline with LIGHTMAP_ON + DYNAMICLIGHTMAP_ON + SHADOWS_SCREEN + SHADOWS_SHADOWMASK!)
    // while retaining 100% of VRC Light Volumes v3 3D volumes, additive volumes, 128 dynamic lights, cookies, shadows & GGX specular!
    #ifndef VRCLV_DISABLE_CLUSTERING
        #define VRCLV_DISABLE_CLUSTERING
    #endif
    #ifndef LV_SHARED_CLAMP_SAMPLER
        #define LV_SHARED_CLAMP_SAMPLER lil_sampler_linear_clamp
    #endif
    #include "VRC Light Volumes/LightVolumes.cginc"
#endif

uniform float  _UdonNaGI_Enabled;
uniform float  _UdonNaGI_UseTex;
uniform float  _UdonNaGI_ProbeBlend;
uniform float4 _UdonNaGI_ProbeCenter; // xyz = probe world pos, w = invInfluenceRadius (0 = global)
uniform float4 _UdonNaGI_SHAr;        // xyz = L1r, w = L0.r
uniform float4 _UdonNaGI_SHAg;        // xyz = L1g, w = L0.g
uniform float4 _UdonNaGI_SHAb;        // xyz = L1b, w = L0.b
Texture2D<float4> _UdonNaGI_SH_Tex;

// Exact Graham Hazel / Geomerics non-linear L1 SH diffuse reconstruction (CEDEC 2015).
// In Unity SH convention, delta-light linear magnitude |L1| = 2 * L0, so R1 = 0.5 * L1 satisfies |R1| <= L0.
// Strictly non-negative (eliminates SH truncation ringing) and energy-conserving (spherical integral == L0).
float naGeomericsChannel(float l0, float3 l1, float3 N)
{
    l0 = max(l0, 0.0);
    if (l0 <= 1e-5) return 0.0;
    float3 r1 = l1 * 0.5;
    float lenR1 = length(r1);
    if (lenR1 <= 1e-5) return l0;
    float R = saturate(lenR1 / l0);
    float3 dir = r1 / lenR1;
    float q = saturate(0.5 * (1.0 + dot(dir, N)));
    float p = 1.0 + 2.0 * R;
    float a = 1.0 - R;
    return l0 * (a + (1.0 - a) * (p + 1.0) * pow(max(q, 1e-5), p));
}

float3 naEvaluateGeomericsSH(float3 L0, float3 L1r, float3 L1g, float3 L1b, float3 N)
{
    return float3(
        naGeomericsChannel(L0.r, L1r, N),
        naGeomericsChannel(L0.g, L1g, N),
        naGeomericsChannel(L0.b, L1b, N));
}

// Perceptual Soft-Toe Dark Exposure Rescue (Linear Space):
//   - Strict zero-anchor (0.0000 -> 0.0000 in pitch-black horror rooms)
//   - Strict bright-identity (>= 0.36 linear -> 1.000x untouched in bright daylight)
//   - Strictly monotonic power toe in dim/dark rooms (preserves full 3D shading relief, never flat slabs!)
//   - Scalar luminance ratio preserves true room hue (warm baked lamp / cool window / midnight neon)
float3 naApplySoftToeDarkRescue(float3 linearCol, float liftAmt)
{
    if (!naIsFinite3(linearCol)) return 0.0;
    linearCol = max(linearCol, 0.0);
    float lift = naIsFinite1(liftAmt) ? saturate(liftAmt) : 0.0;
    if (lift <= 0.001) return linearCol;

    float lum = dot(linearCol, float3(0.2126, 0.7152, 0.0722));
    float gate = smoothstep(0.0004, 0.004, lum);
    if (gate <= 1e-4) return linearCol;

    const float xRef = 0.36;
    if (lum >= xRef) return linearCol;

    float t = saturate(lum / xRef);
    float liftedT = lerp(t, pow(max(t, 1e-5), 0.58), lift * gate);
    float targetLum = liftedT * xRef;
    return linearCol * (targetLum / max(lum, 1e-5));
}

float naGetLiveProbeWeight(float3 positionWS)
{
    if (_UdonNaGI_Enabled < 0.5)
    {
        return 0.0;
    }

    float blend = saturate(_UdonNaGI_ProbeBlend);
    float distMask = 1.0;
    if (_UdonNaGI_ProbeCenter.w > 0.0001)
    {
        float dist = length(positionWS - _UdonNaGI_ProbeCenter.xyz);
        distMask = smoothstep(1.0, 0.25, dist * _UdonNaGI_ProbeCenter.w);
    }

    return blend * distMask;
}

void naSampleLiveProbeSH(float3 positionWS, out float weight, out float3 L0, out float3 L1r, out float3 L1g, out float3 L1b)
{
    weight = naGetLiveProbeWeight(positionWS);
    L0 = 0.0; L1r = 0.0; L1g = 0.0; L1b = 0.0;
    if (weight <= 0.001)
    {
        return;
    }

    if (_UdonNaGI_UseTex > 0.5)
    {
        float4 p0 = _UdonNaGI_SH_Tex.SampleLevel(lil_sampler_linear_clamp, float2(0.125, 0.5), 0);
        float4 p1 = _UdonNaGI_SH_Tex.SampleLevel(lil_sampler_linear_clamp, float2(0.375, 0.5), 0);
        float4 p2 = _UdonNaGI_SH_Tex.SampleLevel(lil_sampler_linear_clamp, float2(0.625, 0.5), 0);
        float4 p3 = _UdonNaGI_SH_Tex.SampleLevel(lil_sampler_linear_clamp, float2(0.875, 0.5), 0);
        if (!naIsFinite4(p0) || !naIsFinite4(p1) || !naIsFinite4(p2) || !naIsFinite4(p3))
        {
            weight = 0.0;
            return;
        }
        L0  = max(p0.rgb, 0.0);
        L1r = p1.xyz;
        L1g = p2.xyz;
        L1b = p3.xyz;
    }
    else
    {
        if (!naIsFinite4(_UdonNaGI_SHAr) || !naIsFinite4(_UdonNaGI_SHAg) || !naIsFinite4(_UdonNaGI_SHAb))
        {
            weight = 0.0;
            return;
        }
        L0  = max(float3(_UdonNaGI_SHAr.w, _UdonNaGI_SHAg.w, _UdonNaGI_SHAb.w), 0.0);
        L1r = _UdonNaGI_SHAr.xyz;
        L1g = _UdonNaGI_SHAg.xyz;
        L1b = _UdonNaGI_SHAb.xyz;
    }
}

void naSampleUnityBakedProbeSH(float3 positionWS, out float valid, out float3 L0, out float3 L1r, out float3 L1g, out float3 L1b)
{
    valid = 0.0;
    L0 = 0.0; L1r = 0.0; L1g = 0.0; L1b = 0.0;

    // In Unity BRP, LIGHTMAP_ON and LIGHTPROBE_SH are mutually exclusive (UNITY_SHOULD_SAMPLE_SH == 0):
    // static lightmapped meshes do NOT receive per-object Light Probes in unity_SHAr/g/b; never overwrite unity_Lightmap with stale/ambient SH!
    #if defined(LIGHTMAP_ON)
        return;
    #endif

    float4 shAr = unity_SHAr;
    float4 shAg = unity_SHAg;
    float4 shAb = unity_SHAb;
    bool usedLPPV = false;
    #if UNITY_LIGHT_PROBE_PROXY_VOLUME
        if (unity_ProbeVolumeParams.x == 1.0)
        {
            float3 lpPos = (unity_ProbeVolumeParams.y == 1.0) ? lilOptMul(unity_ProbeVolumeWorldToObject, positionWS).xyz : positionWS;
            float3 lpCoord = (lpPos - unity_ProbeVolumeMin.xyz) * unity_ProbeVolumeSizeInv.xyz;
            lpCoord.x = clamp(lpCoord.x * 0.25, 0.5 * unity_ProbeVolumeParams.z, 0.25 - 0.5 * unity_ProbeVolumeParams.z);
            shAr = UNITY_SAMPLE_TEX3D_LOD(unity_ProbeVolumeSH, lpCoord, 0);
            lpCoord.x += 0.25;
            shAg = UNITY_SAMPLE_TEX3D_LOD(unity_ProbeVolumeSH, lpCoord, 0);
            lpCoord.x += 0.25;
            shAb = UNITY_SAMPLE_TEX3D_LOD(unity_ProbeVolumeSH, lpCoord, 0);
            usedLPPV = true;
        }
    #endif

    if (!naIsFinite4(shAr) || !naIsFinite4(shAg) || !naIsFinite4(shAb))
    {
        return;
    }

    // Recover exact spherical mean L0 (Unity subtracts L2_z0 / 3 from unity_SH*.w in non-LPPV SH9!)
    float3 shW = float3(shAr.w, shAg.w, shAb.w);
    if (!usedLPPV && naIsFinite4(unity_SHBr) && naIsFinite4(unity_SHBg) && naIsFinite4(unity_SHBb))
    {
        shW += float3(unity_SHBr.z, unity_SHBg.z, unity_SHBb.z) * 0.33333333;
    }
    L0  = max(shW, 0.0);
    L1r = shAr.xyz;
    L1g = shAg.xyz;
    L1b = shAb.xyz;
    valid = 1.0;
}

// Only cast-shadow tint uses this continuous ambient blend; base lighting and GI bounce keep their own inputs.
float4 naGetCastShadowEnvironment(float3 positionWS, NaVRCLVCache lvCache)
{
    if (!naIsFinite1(_NaDarkShadowLift))
        return 0.0;
    float keep = 1.0 - saturate(-_NaDarkShadowLift);
    if (_NaUseRealtimeGI < 0.5 || _NaWorldLightMatch <= 0.0 || _MonochromeLighting >= 0.999 || keep <= 0.0)
        return 0.0;

    float4 ambient = lvCache.castShadowVolume;
    if (ambient.w < 0.5)
    {
        float3 L1r, L1g, L1b;
        naSampleUnityBakedProbeSH(positionWS, ambient.w, ambient.rgb, L1r, L1g, L1b);
    }
    if (!naIsFinite3(ambient.rgb))
        ambient = 0.0;

    // Bound HDR values before the blend and the shared tint's optional half-precision Gamma conversion.
    const float maxProbeL0 = 65504.0;
    ambient.rgb = min(ambient.rgb, maxProbeL0);
    float probeW = naGetLiveProbeWeight(positionWS);
    if (naIsFinite1(probeW) && probeW > 0.0)
    {
        float3 liveL0;
        if (_UdonNaGI_UseTex > 0.5)
            liveL0 = _UdonNaGI_SH_Tex.SampleLevel(lil_sampler_linear_clamp, float2(0.125, 0.5), 0).rgb;
        else
            liveL0 = float3(_UdonNaGI_SHAr.w, _UdonNaGI_SHAg.w, _UdonNaGI_SHAb.w);
        if (naIsFinite3(liveL0))
            ambient = float4(lerp(ambient.rgb, clamp(liveL0, 0.0, maxProbeL0), probeW), 1.0);
    }

    ambient.rgb *= keep * keep * sqrt(keep);
    return ambient;
}

// Camera-invariant per-pixel World-Matched Base Illumination (Body + Outline!):
//   1. Evaluates VRC Light Volumes v3 ONCE per pixel (caches SH + 128-light specular for naGatherRealtimeGI).
//   2. Evaluates Geomerics non-linear L1 SH + Soft-Toe Dark Rescue across VRCLV, NaGI Probe, and Baked Light Probes,
//      smoothly synchronizing Body AND Outline to true scene lighting without flat _LightMinLimit grey washout
//      or pitch-black dark/baked collapse.
void naInjectVRCLVBaseLightingCached(inout lilFragData fd, out NaVRCLVCache lvCache)
{
    lvCache = (NaVRCLVCache)0;

    float3 safeN = naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0));
    #if !defined(LIL_OUTLINE)
        float3 facingN = naGetFacingNormal(safeN, fd.facing);
    #else
        float3 facingN = safeN;
    #endif

    // 1. Optional VRC Light Volumes v3 single-pass evaluation (strictly gated by _NaUseRealtimeGI >= 0.5 so "Disable All" restores stock lilToon!)
    //    Separates baked Light Volumes (Regular + Additive) from dynamic VRCLV Point Light Volumes so Pitch-Dark (-1.0)
    //    crushes baked room ambient cleanly while keeping dynamic VRCLV point lights alive like realtime Unity point lights!
    bool hasVRCLV = false;
    bool hasVRCLVPoints = false;
    float3 volL0 = 0.0, volL1r = 0.0, volL1g = 0.0, volL1b = 0.0;
    float3 ptL0  = 0.0, ptL1r  = 0.0, ptL1g  = 0.0, ptL1b  = 0.0;
    float3 lvL0  = 0.0, lvL1r  = 0.0, lvL1g  = 0.0, lvL1b  = 0.0;
    float3 volSpec = 0.0;
    float3 dynPtSpec = 0.0;
    if (_NaUseRealtimeGI >= 0.5 && LightVolumesEnabled() > 0.5)
    {
        LV_LightVolumeRegularSH(fd.positionWS, volL0, volL1r, volL1g, volL1b);
        LV_LightVolumeAdditiveSH(fd.positionWS, volL0, volL1r, volL1g, volL1b);

        #if !defined(LIL_OUTLINE)
            if (_NaUseGGXSpec > 0.5 && _NaGGXStrength > 0.001)
            {
                float3 safeV = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
                float lvSmooth = clamp(1.0 - _NaGGXRoughness, 0.05, 0.94);
                float3 lvF0 = lerp(float3(0.04, 0.04, 0.04), max(fd.albedo, 0.04), saturate(_NaGGXAlbedoTint));
                #if defined(LV_CUSTOM_SH_SPECULAR_BRDF)
                    volSpec = LV_SpecularBRDFSH_Custom(lvF0, lvSmooth, facingN, safeV, volL0, volL1r, volL1g, volL1b);
                #else
                    volSpec = LV_Specular(lvF0, lvSmooth, facingN, safeV, volL0, volL1r + volL1g + volL1b);
                #endif
                LV_PointLightVolumeSHSpecular(fd.positionWS, facingN, safeV, lvSmooth, lvF0, 3.0, ptL0, ptL1r, ptL1g, ptL1b, dynPtSpec);
            }
            else
            {
                LV_PointLightVolumeSH(fd.positionWS, facingN, 3.0, ptL0, ptL1r, ptL1g, ptL1b);
            }
        #else
            LV_PointLightVolumeSH(fd.positionWS, safeN, 3.0, ptL0, ptL1r, ptL1g, ptL1b);
        #endif

        if (!naIsFinite3(volL0) || !naIsFinite3(volL1r) || !naIsFinite3(volL1g) || !naIsFinite3(volL1b))
        {
            volL0 = 0.0; volL1r = 0.0; volL1g = 0.0; volL1b = 0.0;
        }
        else
        {
            volL0 = max(volL0, 0.0);
            // Cache before the LIGHTMAP_ON early return; never feed this back into base lighting.
            lvCache.castShadowVolume = float4(volL0, 1.0);
        }

        if (!naIsFinite3(ptL0) || !naIsFinite3(ptL1r) || !naIsFinite3(ptL1g) || !naIsFinite3(ptL1b))
        {
            ptL0 = 0.0; ptL1r = 0.0; ptL1g = 0.0; ptL1b = 0.0;
        }
        else
        {
            ptL0 = max(ptL0, 0.0);
            hasVRCLVPoints = (dot(ptL0, float3(1.0, 1.0, 1.0)) > 1e-5);
        }

        lvL0  = volL0  + ptL0;
        lvL1r = volL1r + ptL1r;
        lvL1g = volL1g + ptL1g;
        lvL1b = volL1b + ptL1b;
        hasVRCLV = true;
        lvCache.valid = 1.0;
        lvCache.L0 = lvL0;
        lvCache.L1r = lvL1r;
        lvCache.L1g = lvL1g;
        lvCache.L1b = lvL1b;
        lvCache.pointSpec = naIsFinite3(volSpec) ? max(volSpec, 0.0) : 0.0;
        lvCache.dynamicPointSpec = naIsFinite3(dynPtSpec) ? max(dynPtSpec, 0.0) : 0.0;
    }

    float mono = saturate(_MonochromeLighting);
    float unlit = saturate(_AsUnlit);
    float safeMaxLim = naIsFinite1(_LightMaxLimit) ? clamp(_LightMaxLimit, 0.05, 16.0) : 1.0;
    bool guardEnabled = naIsBloomGuardEnabled();
    float inputCeil = guardEnabled ? min(safeMaxLim, max(naGetBloomGuardCeiling() * 1.12, 0.96)) : safeMaxLim;
    float3 dirSunRaw = naIsFinite3(_LightColor0.rgb) ? max(_LightColor0.rgb, 0.0) : float3(0.0, 0.0, 0.0);

    // Preserve existing VRCLV base injection & camera-invariant dominant light direction when VRCLV is active
    // On LIGHTMAP_ON static meshes, preserve baked unity_Lightmap in fd.lightColor (never overwrite with VRCLV/stale SH)!
    #if !defined(LIGHTMAP_ON)
    if (hasVRCLV)
    {
        float3 mainDir = _WorldSpaceLightPos0.xyz * OpenLitLuminance(dirSunRaw);
        float3 sh9Dir = (lvL1r + lvL1g + lvL1b) * 0.3333333;
        float3 sh9DirAbs = float3(sh9Dir.x, abs(sh9Dir.y), sh9Dir.z);
        float3 customDir = ComputeCustomLightDirection(_LightDirectionOverride);
        float3 fallbackDir = float3(0.001, 0.002, 0.001);

        float3 newL = naSafeNormalize(sh9DirAbs + mainDir + customDir + fallbackDir, float3(0.0, 1.0, 0.0));
        float3 domN = (dot(sh9Dir, sh9Dir) > 1e-8) ? normalize(sh9Dir) : newL;
        float3 l1Dom = float3(dot(lvL1r, domN), dot(lvL1g, domN), dot(lvL1b, domN));

        float3 shMax = max(lvL0 + max(l1Dom, 0.0), 0.0);
        float3 shMin = max(lvL0 - max(l1Dom, 0.0) * 0.35, lvL0 * 0.55);
        #if defined(UNITY_COLORSPACE_GAMMA)
            shMax = LinearToGammaSpace(shMax);
            shMin = LinearToGammaSpace(shMin);
        #endif

        float3 rawDirect = shMax + dirSunRaw;
        float minLight = naIsFinite1(_LightMinLimit) ? _LightMinLimit : 0.0;
        float3 directLight = guardEnabled
            ? naApplySoftShoulderColor(max(rawDirect, min(minLight, safeMaxLim)), inputCeil, 0.65, 0.85)
            : clamp(rawDirect, minLight, safeMaxLim);
        directLight = lerp(directLight, lilGray(directLight).xxx, mono);
        directLight = lerp(directLight, float3(1.0, 1.0, 1.0), unlit);

        fd.L = newL;
        fd.ln = dot(fd.L, fd.N);
        fd.lightColor = directLight;
        #if !defined(LIL_OUTLINE)
            float3 indirectLight = guardEnabled
                ? naApplySoftShoulderColor(max(shMin, 0.0), inputCeil, 0.65, 0.85)
                : clamp(shMin, 0.0, safeMaxLim);
            indirectLight = lerp(indirectLight, lilGray(indirectLight).xxx, mono);
            indirectLight = lerp(indirectLight, float3(0.0, 0.0, 0.0), unlit);
            fd.indLightColor = indirectLight;
        #endif
    }
    #if defined(LIL_OUTLINE)
    else
    {
        // LIL_OUTLINE omits LIL_V2F_LIGHTDIRECTION (leaving fd.L at lilInitFragData's dummy (0,1,0)):
        // reconstruct true ForwardBase dominant light direction (Directional Sun + Baked SH9/LPPV + Custom Override)!
        float3 olMainDir = _WorldSpaceLightPos0.xyz * OpenLitLuminance(dirSunRaw);
        float olBkValid = 0.0;
        float3 olBkL0, olBkL1r, olBkL1g, olBkL1b;
        naSampleUnityBakedProbeSH(fd.positionWS, olBkValid, olBkL0, olBkL1r, olBkL1g, olBkL1b);
        float3 olShDir = (olBkValid > 0.5)
            ? ((olBkL1r + olBkL1g + olBkL1b) * 0.3333333)
            : ((unity_SHAr.xyz + unity_SHAg.xyz + unity_SHAb.xyz) * 0.3333333);
        float3 olShDirAbs = float3(olShDir.x, abs(olShDir.y), olShDir.z);
        float3 olCustomDir = ComputeCustomLightDirection(_LightDirectionOverride);
        float3 olFallbackDir = float3(0.001, 0.002, 0.001);
        fd.L = naSafeNormalize(olShDirAbs + olMainDir + olCustomDir + olFallbackDir, float3(0.0, 1.0, 0.0));
        fd.ln = dot(fd.L, fd.N);
    }
    #endif
    #else
    #if defined(LIL_OUTLINE)
    {
        float3 olMainDir = _WorldSpaceLightPos0.xyz * OpenLitLuminance(dirSunRaw);
        float3 olCustomDir = ComputeCustomLightDirection(_LightDirectionOverride);
        float3 olFallbackDir = float3(0.001, 0.002, 0.001);
        fd.L = naSafeNormalize(olMainDir + olCustomDir + olFallbackDir, float3(0.0, 1.0, 0.0));
        fd.ln = dot(fd.L, fd.N);
    }
    #endif
    return;
    #endif

    // 2. Unified World-Matched Geomerics Non-Linear SH + Bidirectional Dark Control (VRCLV -> NaGI Live Probe -> Unity Baked SH9)
    //   _NaDarkShadowLift > 0: Monotonic Soft-Toe Dark Rescue (reads baked probes cleanly in dim rooms)
    //   _NaDarkShadowLift = 0: Exact 1:1 physical probes/lights
    //   _NaDarkShadowLift < 0: Smoothly crushes ambient/probe GI toward 0.0000 (at -1.0 -> strict pure black in baked/unlit areas!)
    float crush = saturate(-_NaDarkShadowLift);
    float worldMatch = (_NaUseRealtimeGI >= 0.5) ? (max(saturate(_NaWorldLightMatch), crush) * (1.0 - unlit)) : 0.0;
    if (worldMatch <= 0.001)
    {
        return;
    }

    float probeW = 0.0;
    float3 prL0 = 0.0, prL1r = 0.0, prL1g = 0.0, prL1b = 0.0;
    naSampleLiveProbeSH(fd.positionWS, probeW, prL0, prL1r, prL1g, prL1b);

    float3 srcL0 = 0.0, srcL1r = 0.0, srcL1g = 0.0, srcL1b = 0.0;
    float3 bakedAmbientL0 = 0.0, bakedAmbientL1r = 0.0, bakedAmbientL1g = 0.0, bakedAmbientL1b = 0.0;
    bool hasSource = false;
    if (hasVRCLV && probeW > 0.001)
    {
        float mixLive = saturate(probeW * 0.65);
        srcL0  = lerp(lvL0,  max(lvL0 * 0.55 + prL0 * 0.75, prL0), mixLive);
        srcL1r = lerp(lvL1r, lvL1r * 0.55 + prL1r * 0.85, mixLive);
        srcL1g = lerp(lvL1g, lvL1g * 0.55 + prL1g * 0.85, mixLive);
        srcL1b = lerp(lvL1b, lvL1b * 0.55 + prL1b * 0.85, mixLive);
        bakedAmbientL0  = lerp(volL0,  max(volL0 * 0.55 + prL0 * 0.75, prL0), mixLive);
        bakedAmbientL1r = lerp(volL1r, volL1r * 0.55 + prL1r * 0.85, mixLive);
        bakedAmbientL1g = lerp(volL1g, volL1g * 0.55 + prL1g * 0.85, mixLive);
        bakedAmbientL1b = lerp(volL1b, volL1b * 0.55 + prL1b * 0.85, mixLive);
        hasSource = true;
    }
    else if (hasVRCLV)
    {
        srcL0 = lvL0; srcL1r = lvL1r; srcL1g = lvL1g; srcL1b = lvL1b;
        bakedAmbientL0 = volL0; bakedAmbientL1r = volL1r; bakedAmbientL1g = volL1g; bakedAmbientL1b = volL1b;
        hasSource = true;
    }
    else if (probeW > 0.001)
    {
        float bkValid = 0.0;
        float3 bkL0, bkL1r, bkL1g, bkL1b;
        naSampleUnityBakedProbeSH(fd.positionWS, bkValid, bkL0, bkL1r, bkL1g, bkL1b);
        srcL0  = lerp(bkL0,  prL0,  probeW);
        srcL1r = lerp(bkL1r, prL1r, probeW);
        srcL1g = lerp(bkL1g, prL1g, probeW);
        srcL1b = lerp(bkL1b, prL1b, probeW);
        bakedAmbientL0 = srcL0; bakedAmbientL1r = srcL1r; bakedAmbientL1g = srcL1g; bakedAmbientL1b = srcL1b;
        hasSource = true;
    }
    else
    {
        float bkValid = 0.0;
        naSampleUnityBakedProbeSH(fd.positionWS, bkValid, srcL0, srcL1r, srcL1g, srcL1b);
        bakedAmbientL0 = srcL0; bakedAmbientL1r = srcL1r; bakedAmbientL1g = srcL1g; bakedAmbientL1b = srcL1b;
        hasSource = (bkValid > 0.5);
    }

    if (!hasSource)
    {
        return;
    }

    // Sky-up normal bias on faces/skin prevents dark floor-probe blotches under cheeks/chin
    // while keeping full left/right warm-cool directional wrap and 100% camera-orbit invariance!
    #if !defined(LIL_OUTLINE)
        float upBias = saturate(_NaGIFaceCleanliness * 0.42);
    #else
        float upBias = 0.22;
    #endif
    float3 shN = naSafeNormalize(lerp(facingN, float3(0.0, 1.0, 0.0), upBias), facingN);

    float3 l1LumDir = srcL1r * 0.299 + srcL1g * 0.587 + srcL1b * 0.114;
    float l1Len = length(l1LumDir);
    float3 domDir = (l1Len > 1e-4) ? (l1LumDir / l1Len) : float3(0.0, 1.0, 0.0);

    float3 geoSH   = naEvaluateGeomericsSH(srcL0, srcL1r, srcL1g, srcL1b, shN);
    float3 geoPeak = naEvaluateGeomericsSH(srcL0, srcL1r, srcL1g, srcL1b, domDir);

    #if defined(UNITY_COLORSPACE_GAMMA)
        float3 sunLinear = GammaToLinearSpace(dirSunRaw);
    #else
        float3 sunLinear = dirSunRaw;
    #endif

    float sunLum     = dot(sunLinear, float3(0.2126, 0.7152, 0.0722));
    float geoPeakLum = dot(geoPeak,   float3(0.2126, 0.7152, 0.0722));
    float bakedOnlyRatio = saturate(geoPeakLum / max(geoPeakLum + sunLum * 2.5, 1e-4));

    // Bidirectional Dark Control:
    //   +0..+1: Monotonic Soft-Toe Dark Rescue (0.0000 in pitch-black horror rooms; 1.0x exact in bright daylight!)
    //   -0..-1: Smooth baked ambient/probe crush toward strict 0.0000 while keeping realtime sun, Unity point/spot lights,
    //           AND dynamic VRCLV Point Light Volumes vivid!
    float keepInv = saturate(1.0 - crush);
    float crushFalloff = keepInv * keepInv * sqrt(keepInv);
    float3 rescuedGeoLinear;
    if (crush > 0.001)
    {
        float3 bakedGeoSH = hasVRCLVPoints
            ? naEvaluateGeomericsSH(bakedAmbientL0, bakedAmbientL1r, bakedAmbientL1g, bakedAmbientL1b, shN)
            : geoSH;
        float3 dynPtGeoSH = hasVRCLVPoints
            ? naEvaluateGeomericsSH(ptL0, ptL1r, ptL1g, ptL1b, facingN)
            : float3(0.0, 0.0, 0.0);
        rescuedGeoLinear = max(bakedGeoSH, 0.0) * crushFalloff + max(dynPtGeoSH, 0.0);
    }
    else
    {
        rescuedGeoLinear = naApplySoftToeDarkRescue(geoSH, _NaDarkShadowLift);
    }
    float3 worldDirectLinear = sunLinear + rescuedGeoLinear;

    #if defined(UNITY_COLORSPACE_GAMMA)
        float3 worldDirect = LinearToGammaSpace(max(worldDirectLinear, 0.0));
        float3 rescuedGeo  = LinearToGammaSpace(max(rescuedGeoLinear, 0.0));
    #else
        float3 worldDirect = max(worldDirectLinear, 0.0);
        float3 rescuedGeo  = max(rescuedGeoLinear, 0.0);
    #endif

    worldDirect = guardEnabled ? naApplySoftShoulderColor(worldDirect, inputCeil, 0.65, 0.85) : min(worldDirect, safeMaxLim);
    worldDirect = lerp(worldDirect, lilGray(worldDirect).xxx, mono);
    worldDirect = lerp(worldDirect, float3(1.0, 1.0, 1.0), unlit);

    rescuedGeo = guardEnabled ? naApplySoftShoulderColor(rescuedGeo, inputCeil, 0.65, 0.85) : min(rescuedGeo, safeMaxLim);
    rescuedGeo = lerp(rescuedGeo, lilGray(rescuedGeo).xxx, mono);

    // Smoothly replace flat _LightMinLimit / shMax pedestal with true per-pixel Geomerics + Soft-Toe scene lighting!
    fd.lightColor = lerp(fd.lightColor, worldDirect, worldMatch);
    #if !defined(LIL_OUTLINE)
        float3 worldInd = lerp(rescuedGeo, float3(0.0, 0.0, 0.0), unlit);
        fd.indLightColor = lerp(fd.indLightColor, worldInd, worldMatch);
    #endif

    // In NaGI-only rooms without a strong realtime directional light, also align dominant shading vector fd.L cleanly
    if (!hasVRCLV && probeW > 0.001 && l1Len > 0.01 && sunLum < 0.05)
    {
        float3 probeDirAbs = float3(domDir.x, abs(domDir.y), domDir.z);
        fd.L = naSafeNormalize(lerp(fd.L, probeDirAbs, saturate(probeW * worldMatch * 0.85)), fd.L);
        fd.ln = dot(fd.L, fd.N);
    }

    lvCache.worldMatched = worldMatch;
    lvCache.bakedOnlyRatio = bakedOnlyRatio;
    lvCache.rescuedGeoSH = rescuedGeo;
}

void naInjectVRCLVBaseLighting(inout lilFragData fd)
{
    NaVRCLVCache unusedCache;
    naInjectVRCLVBaseLightingCached(fd, unusedCache);
}

// Evaluates ONLY the live VRC Light Volume diffuse color (WITHOUT adding baked _LightColor0 sun back in!)
// Used by static Subtractive so live colored Light Volumes survive alongside dim baked lightmaps on BOTH Body and Outline.
float3 naGetLiveVolumeDiffuseColor(NaVRCLVCache lvCache, float3 N)
{
    if (lvCache.valid < 0.5)
    {
        return float3(0.0, 0.0, 0.0);
    }
    float3 safeN = naSafeNormalize(N, float3(0.0, 1.0, 0.0));
    float3 lvCol = naEvaluateGeomericsSH(lvCache.L0, lvCache.L1r, lvCache.L1g, lvCache.L1b, safeN);
    #if defined(UNITY_COLORSPACE_GAMMA)
        lvCol = LinearToGammaSpace(max(lvCol, 0.0));
    #endif
    return naIsFinite3(lvCol) ? max(lvCol, 0.0) : float3(0.0, 0.0, 0.0);
}

#if !defined(LIL_OUTLINE)

NaGIData naGatherRealtimeGI(lilFragData fd, NaVRCLVCache lvCache)
{
    NaGIData gi = (NaGIData)0;
    gi.active = 0.0;
    gi.isBakedFallback = 0.0;
    gi.baseInjectedMix = 0.0;
    gi.worldMatched = lvCache.worldMatched;
    gi.bakedOnlyRatio = lvCache.bakedOnlyRatio;
    gi.rescuedGeoSH = lvCache.rescuedGeoSH;
    gi.L0 = 0.0; gi.L1r = 0.0; gi.L1g = 0.0; gi.L1b = 0.0;
    gi.dominantDirWS = float3(0.0, 1.0, 0.0);
    gi.dominantColor = 0.0;
    gi.directionality = 0.0;
    gi.pointSpec = 0.0;
    gi.dynamicPointSpec = 0.0;

    if (_NaUseRealtimeGI >= 0.5)
    {
        // 1. Reuse cached per-pixel VRC Light Volumes v3 result from BEFORE_SHADOW (zero redundant 3D/128-light sampling!)
        bool hasVRCLV = (lvCache.valid > 0.5);
        float3 lvL0 = lvCache.L0, lvL1r = lvCache.L1r, lvL1g = lvCache.L1g, lvL1b = lvCache.L1b;
        if (hasVRCLV)
        {
            gi.pointSpec = lvCache.pointSpec;
            gi.dynamicPointSpec = lvCache.dynamicPointSpec;
            gi.active = 1.0;
        }

        // 2. NaGI Real-Time Local Probe (32x32 Live Scene Capture -> 4x1 GPU CRT SH Integrator)
        float probeW = 0.0;
        float3 prL0 = 0.0, prL1r = 0.0, prL1g = 0.0, prL1b = 0.0;
        naSampleLiveProbeSH(fd.positionWS, probeW, prL0, prL1r, prL1g, prL1b);
        if (probeW > 0.001)
        {
            gi.active = max(gi.active, probeW);
        }

        // 3. Layer 3 Fallback: Standard Unity / Bakery Baked Light Probes (SH9) & LPPV!
        bool useBakedFallback = false;
        float3 bkL0 = 0.0, bkL1r = 0.0, bkL1g = 0.0, bkL1b = 0.0;
        if (gi.active <= 0.001 && (_NaBakedProbeBounce > 0.001 || gi.worldMatched > 0.001))
        {
            float bkValid = 0.0;
            naSampleUnityBakedProbeSH(fd.positionWS, bkValid, bkL0, bkL1r, bkL1g, bkL1b);
            if (bkValid > 0.5)
            {
                float dirEnergy = length(bkL1r) + length(bkL1g) + length(bkL1b);
                float totalEnergy = dot(bkL0, float3(1.0, 1.0, 1.0)) + dirEnergy;
                if (dirEnergy > 0.012 || (gi.worldMatched > 0.001 && totalEnergy > 0.001))
                {
                    useBakedFallback = true;
                    float dirAct = smoothstep(0.012, 0.11, dirEnergy);
                    float ambAct = (gi.worldMatched > 0.001) ? smoothstep(0.001, 0.015, totalEnergy) : 0.0;
                    gi.active = max(dirAct, ambAct);
                    gi.isBakedFallback = 1.0;
                }
            }
        }

        if (gi.active > 0.001)
        {
            if (hasVRCLV && probeW > 0.001)
            {
                float mixLive = saturate(probeW * 0.65);
                gi.L0  = lerp(lvL0,  max(lvL0 * 0.55 + prL0 * 0.75, prL0), mixLive);
                gi.L1r = lerp(lvL1r, lvL1r * 0.55 + prL1r * 0.85, mixLive);
                gi.L1g = lerp(lvL1g, lvL1g * 0.55 + prL1g * 0.85, mixLive);
                gi.L1b = lerp(lvL1b, lvL1b * 0.55 + prL1b * 0.85, mixLive);
                gi.baseInjectedMix = max(1.0 - mixLive, gi.worldMatched);
            }
            else if (hasVRCLV)
            {
                gi.L0 = lvL0; gi.L1r = lvL1r; gi.L1g = lvL1g; gi.L1b = lvL1b;
                gi.baseInjectedMix = 1.0;
            }
            else if (probeW > 0.001)
            {
                gi.L0  = prL0  * probeW;
                gi.L1r = prL1r * probeW;
                gi.L1g = prL1g * probeW;
                gi.L1b = prL1b * probeW;
                gi.baseInjectedMix = gi.worldMatched * probeW;
            }
            else if (useBakedFallback)
            {
                gi.L0 = bkL0; gi.L1r = bkL1r; gi.L1g = bkL1g; gi.L1b = bkL1b;
                gi.baseInjectedMix = gi.worldMatched;
            }

            float3 l1LumDir = gi.L1r * 0.299 + gi.L1g * 0.587 + gi.L1b * 0.114;
            float3 l1MaxDir = gi.L1r + gi.L1g + gi.L1b;
            float lumLen = length(l1LumDir);
            float maxLen = length(l1MaxDir);
            float3 domDir = (lumLen > 1e-4) ? (l1LumDir / lumLen) : ((maxLen > 1e-4) ? (l1MaxDir / maxLen) : float3(0.0, 1.0, 0.0));

            float l0Lum = max(dot(gi.L0, float3(0.299, 0.587, 0.114)), 0.05);
            gi.dominantDirWS = domDir;
            gi.directionality = saturate(max(lumLen, maxLen * 0.35) / max(l0Lum * 1.15, 0.10));
            gi.dominantColor = naEvaluateGeomericsSH(gi.L0, gi.L1r, gi.L1g, gi.L1b, domDir);
            // Match the baked diffuse falloff. Do not attenuate live probes or dynamic point lights.
            if (useBakedFallback)
            {
                float keep = saturate(1.0 + _NaDarkShadowLift);
                gi.dominantColor *= keep * keep * sqrt(keep);
            }
        }
    }

    return gi;
}

void naApplyRealtimeGIPostShadow(inout lilFragData fd, NaGIData gi, float unlitKeep, float castShadowAtten)
{
    float crush = saturate(-_NaDarkShadowLift);
    float crushKeep = 1.0 - crush;

    // When _NaDarkShadowLift < 0 on materials using stock lilToon shadow (_NaRampMode == 0, e.g. Face/Skin),
    // smoothly deepen unlit back-facing directional shadow toward pure dark so all parts match Ramp crush!
    if (_NaUseRealtimeGI >= 0.5 && crush > 0.001 && unlitKeep > 0.001 && _NaRampMode < 0.5)
    {
        float backDarken = lerp(1.0 - crush * 0.96, 1.0, saturate(fd.shadowmix));
        fd.col.rgb = max(fd.col.rgb * lerp(1.0, backDarken, crush * unlitKeep), 0.0);
    }

    if (_NaUseRealtimeGI < 0.5 || gi.active <= 0.001 || unlitKeep <= 0.001 || (_NaGIStrength <= 0.001 && gi.isBakedFallback < 0.5 && gi.worldMatched <= 0.001))
    {
        return;
    }

    float mono = saturate(_MonochromeLighting);
    float safeMaxLim = naIsFinite1(_LightMaxLimit) ? clamp(_LightMaxLimit, 0.05, 16.0) : 1.0;
    float3 baseN = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 charUpWS = naSafeNormalize(mul((float3x3)LIL_MATRIX_M, float3(0.0, 1.0, 0.0)), float3(0.0, 1.0, 0.0));
    float3 charFwdWS = naSafeNormalize(mul((float3x3)LIL_MATRIX_M, float3(0.0, 0.0, 1.0)), float3(0.0, 0.0, 1.0));
    float3 blendedRef = naSafeNormalize(baseN * 0.65 + charFwdWS * 0.25 + charUpWS * 0.10, baseN);
    float3 smoothRefN = naSafeNormalize(lerp(baseN, blendedRef, _NaGIFaceCleanliness * 0.55), baseN);
    float shadowMask = 1.0 - saturate(fd.shadowmix);
    float faceAtten = lerp(1.0, 0.72, _NaGIFaceCleanliness);

    // Direct + Indirect energy floor & anime shadow chroma purification (eliminates both pure-baked double-shadow crush
    // and overly dark grey shadows in bright sunlit rooms, while keeping dark neon rooms deep and pitch-black rooms 0.0000!):
    //   - Bright Daylight Room: high rescuedGeoSH softly keeps shadows airy and luminous (Direct * Ramp + Indirect).
    //   - Dark Neon Room: low rescuedGeoSH keeps unlit shadows deep & moody so realtime colored lights pop.
    //   - Pure Baked Room (bakedOnlyRatio -> 1): full Geomerics SH directional shading with zero double-crush.
    // Skybox SH does not contain the realtime caster, so it must not fill that shadow back in.
    float castIndScale = (gi.isBakedFallback > 0.5 && naIsFinite1(castShadowAtten) && castShadowAtten < 0.99)
        ? lerp(0.38, 1.0, saturate(castShadowAtten))
        : 1.0;
    float indirectFloorWeight = saturate(gi.worldMatched * lerp(0.68, 1.0, gi.bakedOnlyRatio)) * unlitKeep * crushKeep * castIndScale;
    if (indirectFloorWeight > 0.001)
    {
        float albedoLum = dot(fd.albedo, float3(0.2126, 0.7152, 0.0722));
        float chromaBoost = shadowMask * 0.34 * lerp(1.0, 0.55, _NaGIFaceCleanliness) * (1.0 - mono);
        float3 purifiedAlbedo = max(lerp(float3(albedoLum, albedoLum, albedoLum), fd.albedo, 1.0 + chromaBoost), 0.0);
        float sculptHold = lerp(lerp(0.76, 0.86, gi.bakedOnlyRatio), 1.0, saturate(fd.shadowmix));
        float3 targetIndCol = min(purifiedAlbedo * gi.rescuedGeoSH * sculptHold, fd.albedo * safeMaxLim) * castIndScale;
        if (naIsFinite3(targetIndCol))
        {
            fd.col.rgb = lerp(fd.col.rgb, max(fd.col.rgb, targetIndCol), indirectFloorWeight);
        }
    }

    // Layer 3 Baked Light Probe / LPPV Directional SH Path
    // Scales legacy post-shadow modulation down by (1 - worldMatched * 0.85) so zero double-counting occurs
    // when per-pixel Geomerics SH is already injected in BEFORE_SHADOW, while preserving 100% legacy behavior at _NaWorldLightMatch = 0!
    if (gi.isBakedFallback > 0.5)
    {
        float residualFactor = saturate(1.0 - gi.worldMatched * 0.85);
        float bakedStr = max(_NaBakedProbeBounce, 0.0) * gi.active * unlitKeep * residualFactor * crushKeep;
        if (bakedStr <= 0.001) return;

        float3 shUpN = naSafeNormalize(lerp(smoothRefN, float3(0.0, 1.0, 0.0), saturate(_NaGIFaceCleanliness * 0.35)), smoothRefN);
        float3 fullSH = naEvaluateGeomericsSH(gi.L0, gi.L1r, gi.L1g, gi.L1b, shUpN);
        if (!naIsFinite3(fullSH)) return;
        fullSH = lerp(fullSH, lilGray(fullSH).xxx, mono);
        float3 baseL0 = lerp(gi.L0, lilGray(gi.L0).xxx, mono);

        float3 dirGain = max(fullSH - baseL0, 0.0);
        dirGain = dirGain / (1.0 + dirGain * 0.55);

        float3 dirRatio = clamp(fullSH / max(baseL0, float3(0.06, 0.06, 0.06)), 0.42, 1.35);
        float shadeBlend = saturate(bakedStr * 0.42 * faceAtten);
        float3 shadedCol = fd.col.rgb * lerp(float3(1.0, 1.0, 1.0), min(dirRatio, float3(1.0, 1.0, 1.0)), shadeBlend);

        float sideWeight = lerp(0.55, 0.55 + max(_NaGIShadowBounce, 0.0) * 0.95, shadowMask);

        float shLum = dot(fullSH, float3(0.299, 0.587, 0.114));
        float shMax = max(fullSH.r, max(fullSH.g, fullSH.b));
        float shMin = min(fullSH.r, min(fullSH.g, fullSH.b));
        float shChroma = saturate((shMax - shMin) / max(shMax, 0.05)) * (1.0 - mono);
        float3 shTint = clamp(fullSH / max(shLum, 0.08), 0.38, 1.65);
        shadedCol = lerp(shadedCol, shadedCol * shTint, saturate(bakedStr * faceAtten * sideWeight * shChroma * 0.54));

        float3 rawBounce = fd.albedo * dirGain * (bakedStr * faceAtten * sideWeight * 0.92);
        float3 maxCeil = max(fd.albedo * safeMaxLim, shadedCol);
        float3 headroom = max(maxCeil - shadedCol, 0.0);
        float3 safeBounce = (rawBounce * headroom) / (headroom + rawBounce + 1e-4);
        fd.col.rgb = max(shadedCol + safeBounce, 0.0);
        return;
    }

    // Conservative per-light specular from VRC Light Volumes v3 (soft-knee clamped!):
    //   - Baked volume specular (gi.pointSpec) obeys crushKeep so Pitch-Dark rooms stay 0.0000
    //   - Dynamic point-light specular (gi.dynamicPointSpec) stays active even in Pitch-Dark mode!
    float3 safePtSpec = float3(0.0, 0.0, 0.0);
    if (_NaUseGGXSpec > 0.5 && _NaGGXStrength > 0.001)
    {
        float3 rawSpecIn = gi.pointSpec * crushKeep + gi.dynamicPointSpec;
        if (dot(rawSpecIn, float3(1.0, 1.0, 1.0)) > 1e-5)
        {
            float3 ptSpecCol = lerp(rawSpecIn, lilGray(rawSpecIn).xxx, mono);
            float3 scaledSpec = ptSpecCol * (max(_NaGGXStrength, 0.0) * max(_NaAddLightSpecScale, 0.0) * faceAtten * 0.48 * unlitKeep);
            safePtSpec = scaledSpec / (1.0 + scaledSpec * 0.75);
        }
    }

    if (_NaGIStrength <= 0.001)
    {
        fd.col.rgb = max(fd.col.rgb + safePtSpec, 0.0);
        return;
    }

    float3 dirL1 = float3(dot(gi.L1r, smoothRefN), dot(gi.L1g, smoothRefN), dot(gi.L1b, smoothRefN));
    // Separate directional wall-bounce contrast (L1) from bright neutral white room pedestal (L0)
    // so colored walls/screens dye shadows & silhouettes richly while pure neutral rooms stay 100% uncolored!
    // When gi.baseInjectedMix > 0 (VRCLV / NaGI already injected into fd.lightColor), suppress lit-side L0
    // pedestal so neutral white rooms NEVER double-count brightness while shadow sides & colored L1 walls shine!
    float l0ResidualWeight = lerp(0.58, shadowMask * 0.36, saturate(gi.baseInjectedMix));
    float3 vividDir = max(gi.L0 * l0ResidualWeight + max(dirL1, 0.0) * lerp(1.65, 1.05, saturate(gi.baseInjectedMix)), 0.0);
    float3 tintRefDir = max(gi.L0 * 0.58 + dirL1 * 1.65, 0.0);
    vividDir = lerp(vividDir, lilGray(vividDir).xxx, mono);
    tintRefDir = lerp(tintRefDir, lilGray(tintRefDir).xxx, mono);

    float vividLum = dot(vividDir, float3(0.299, 0.587, 0.114));
    float maxC = max(tintRefDir.r, max(tintRefDir.g, tintRefDir.b));
    float minC = min(tintRefDir.r, min(tintRefDir.g, tintRefDir.b));
    float chroma = saturate((maxC - minC) / max(maxC, 0.05)) * (1.0 - mono);

    float3 purifiedIrr = lerp(vividDir, max(vividDir, float3(vividLum, vividLum, vividLum) * 0.80), _NaGIFaceCleanliness * 0.45);
    float3 bounceIrr = purifiedIrr * lerp(0.55, 1.30, chroma);
    // Chroma-preserving scalar peak compression (NEVER per-channel Reinhard, which bleaches bright colored GI back to white!)
    float bouncePeak = max(bounceIrr.r, max(bounceIrr.g, bounceIrr.b));
    if (bouncePeak > 1e-4)
    {
        bounceIrr *= rcp(1.0 + bouncePeak * 0.42);
    }

    float sideWeight = lerp(0.42, 0.42 + max(_NaGIShadowBounce, 0.0) * 1.05, shadowMask);
    // Prevent double-adding live NaGI / VRCLV diffuse energy when BEFORE_SHADOW already injected rescuedGeoSH!
    float liveInjectDamp = lerp(1.0, 0.22, saturate(gi.worldMatched * gi.baseInjectedMix));
    float effStrength = max(_NaGIStrength, 0.0) * gi.active * sideWeight * faceAtten * liveInjectDamp * unlitKeep * crushKeep;

    float3 diffuseBounce = fd.albedo * bounceIrr * effStrength;
    float tintLum = dot(tintRefDir, float3(0.299, 0.587, 0.114));
    float3 tintTarget = fd.col.rgb * clamp(tintRefDir / max(tintLum, 0.10), 0.28, 2.15);
    float vividChroma = saturate(chroma * 1.55);
    float tintMix = saturate(max(_NaGIStrength, 0.0) * gi.active * lerp(0.46, 1.0, shadowMask) * vividChroma * 0.85 * faceAtten * unlitKeep * crushKeep);

    float3 baseTinted = lerp(fd.col.rgb, tintTarget, tintMix);
    float3 rawLiveBounce = diffuseBounce * 0.80;
    float3 liveCeil = max(fd.albedo * safeMaxLim, baseTinted);
    float3 liveHeadroom = max(liveCeil - baseTinted, 0.0);
    float3 safeLiveBounce = (rawLiveBounce * liveHeadroom) / (liveHeadroom + rawLiveBounce + 1e-4);

    fd.col.rgb = max(baseTinted + safeLiveBounce + safePtSpec, 0.0);
}

#endif // !LIL_OUTLINE

#undef VRC_LIGHT_VOLUMES_INCLUDED

#else

void naInjectVRCLVBaseLightingCached(inout lilFragData fd, out NaVRCLVCache lvCache) { lvCache = (NaVRCLVCache)0; }
void naInjectVRCLVBaseLighting(inout lilFragData fd) {}
float3 naGetLiveVolumeDiffuseColor(NaVRCLVCache lvCache, float3 N) { return float3(0.0, 0.0, 0.0); }
float4 naGetCastShadowEnvironment(float3 positionWS, NaVRCLVCache lvCache) { return 0.0; }

#if !defined(LIL_PASS_FORWARDADD) && !defined(LIL_OUTLINE)
NaGIData naGatherRealtimeGI(lilFragData fd, NaVRCLVCache lvCache)
{
    NaGIData gi = (NaGIData)0;
    gi.dominantDirWS = float3(0.0, 1.0, 0.0);
    return gi;
}

void naApplyRealtimeGIPostShadow(inout lilFragData fd, NaGIData gi, float unlitKeep, float castShadowAtten) {}
#endif

#endif // LIL_BRP && UNITY_PASS_FORWARDBASE

#endif // NATOON_REALTIME_GI_INCLUDED
