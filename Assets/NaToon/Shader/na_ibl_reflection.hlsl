//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.3 Restrained Scene IBL Environment Micro-Reflection (na_ibl_reflection.hlsl)
//   - Samples Unity BRP unity_SpecCube0/1 (with Box Projection & HDR decode via lilGetEnvReflection) — ZERO extra textures!
//   - Lagarde (2011) Schlick-Roughness Fresnel (F0 = 0.04 dielectric -> metallic albedo tint) for crisp dark-cloth,
//     leather, shoe, glasses & buckle contour separation without washing black fabric grey.
//   - Optional binding to stock lilToon _SmoothnessTex & _MetallicGlossMap (_NaIBLUseLilMaps).
//   - Hard Safety Gates:
//       1. Multiplies by (1.0 - saturate(-_NaDarkShadowLift)): strictly 0.0000 in -1.0 Pitch-Dark mode!
//       2. Gated by real incident/surface scene energy: strictly 0.0000 in 0-light pitch-black rooms even if the map lacks
//          a black Reflection Probe, while still lifting dark-albedo cloth in normal/dim lit rooms!
//       3. Multiplies by naGetTransparentAlphaMask(fd.col.a): zero leak on Alpha=0 transparent pixels!
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_IBL_REFLECTION_INCLUDED
#define NATOON_IBL_REFLECTION_INCLUDED

#if defined(LIL_BRP) && defined(LIL_GET_ENVIRONMENT_REFLECTION)
float3 naGetEnvReflectionSingleProbe(float3 viewDirection, float3 normalDirection, float perceptualRoughness, float3 positionWS)
{
    Unity_GlossyEnvironmentData glossIn = lilSetupGlossyEnvironmentData(viewDirection, normalDirection, perceptualRoughness);
    #if defined(UNITY_SPECCUBE_BOX_PROJECTION)
        glossIn.reflUVW = BoxProjectedCubemapDirection(glossIn.reflUVW, positionWS, unity_SpecCube0_ProbePosition, unity_SpecCube0_BoxMin, unity_SpecCube0_BoxMax);
    #endif
    return Unity_GlossyEnvironment(UNITY_PASS_TEXCUBE(unity_SpecCube0), unity_SpecCube0_HDR, glossIn);
}
#endif

#if defined(LIL_BRP) && defined(UNITY_PASS_FORWARDBASE) && !defined(LIL_OUTLINE)

void naApplyIBLReflection(inout lilFragData fd, float giActive, float3 giL0, float3 giL1r, float3 giL1g, float3 giL1b, float unlitKeep)
{
    float str = max(_NaIBLStrength, 0.0) * unlitKeep;
    if (_NaUseIBL < 0.5 || str <= 0.001) return;

    float darkCrush = saturate(-_NaDarkShadowLift);
    float crushKeep = saturate(1.0 - darkCrush);
    if (crushKeep <= 0.001) return;

    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (alphaMask <= 1e-4) return;

    // Pitch-black horror-room guard: extinguish IBL strictly to 0.0000 when the room has zero light,
    // while using incident fd.lightColor so pure-black dresses (albedo ~ 0.02) in lit/dim rooms STILL catch Fresnel edges!
    float3 safeLightCol = naIsFinite3(fd.lightColor) ? max(fd.lightColor, 0.0) : float3(0.0, 0.0, 0.0);
    float3 unpremulCol  = max(fd.col.rgb / alphaMask, 0.0);
    float incidentLum   = dot(safeLightCol, float3(0.2126, 0.7152, 0.0722));
    float surfaceLum    = dot(unpremulCol,  float3(0.2126, 0.7152, 0.0722));
    float envPresence   = max(incidentLum, surfaceLum);
    float envLightGate  = smoothstep(0.005, 0.08, envPresence);
    if (envLightGate <= 0.001) return;

    float rough = clamp(_NaIBLRoughness, 0.04, 0.98);
    float metallic = saturate(_NaIBLMetallic);
    float mapMix = saturate(_NaIBLUseLilMaps);
    if (mapMix > 0.001)
    {
        #if defined(LIL_FEATURE_REFLECTION) && defined(LIL_FEATURE_SmoothnessTex)
            float mapSmooth = LIL_SAMPLE_2D_ST(_SmoothnessTex, sampler_MainTex, fd.uvMain).r;
            float mapRough = clamp(1.0 - mapSmooth * saturate(_Smoothness), 0.04, 0.98);
            rough = lerp(rough, mapRough, mapMix);
        #endif
        #if defined(LIL_FEATURE_REFLECTION) && defined(LIL_FEATURE_MetallicGlossMap)
            float mapMetal = LIL_SAMPLE_2D_ST(_MetallicGlossMap, sampler_MainTex, fd.uvMain).r * saturate(_Metallic);
            metallic = lerp(metallic, mapMetal, mapMix);
        #endif
    }

    float3 N = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    float3 R = reflect(-V, N);

    // 1. Primary: Unity BRP Reflection Probe / Skybox cubemap (single primary probe unity_SpecCube0 -> zero unity_SpecCube1 slot leak!)
    float3 envCol = float3(0.0, 0.0, 0.0);
    if (unity_SpecCube0_HDR.x > 1e-5)
    {
        #if defined(LIL_GET_ENVIRONMENT_REFLECTION)
            float3 probeEnv = naGetEnvReflectionSingleProbe(V, N, rough, fd.positionWS);
        #else
            float3 probeEnv = lilGetEnvReflection(V, N, rough, fd.positionWS);
        #endif
        if (naIsFinite3(probeEnv)) envCol = max(probeEnv, 0.0);
    }

    // 2. Seamless Indoor Fallback: when a baked/VRCLV/NaGI indoor room has no Reflection Probe (black SpecCube),
    //    evaluate real directional scene SH along reflection vector R so dark cloth & leather still separate cleanly!
    if (giActive > 0.001)
    {
        float3 shRefl = naEvaluateGeomericsSH(giL0, giL1r, giL1g, giL1b, R);
        if (naIsFinite3(shRefl))
        {
            #if defined(UNITY_COLORSPACE_GAMMA)
                shRefl = LinearToGammaSpace(max(shRefl, 0.0));
            #else
                shRefl = max(shRefl, 0.0);
            #endif
            // Keep SH fallback smooth & understated so real Reflection Probes always dominate when present
            float roughBroaden = lerp(0.95, 0.55, rough);
            envCol = max(envCol, shRefl * (giActive * roughBroaden * 0.92));
        }
    }

    if (dot(envCol, float3(1.0, 1.0, 1.0)) <= 1e-5) return;
    envCol = lerp(envCol, lilGray(envCol).xxx, saturate(_MonochromeLighting));

    // Lagarde (2011) Schlick-Roughness Fresnel: keeps dielectric dark-cloth cores deep black while lifting grazing silhouettes
    float NoV = saturate(abs(dot(N, V)));
    float3 F0 = lerp(float3(0.04, 0.04, 0.04), max(fd.albedo, 0.04), metallic);
    float oneMinusRough = saturate(1.0 - rough);
    float3 maxF = max(float3(oneMinusRough, oneMinusRough, oneMinusRough), F0);
    float oneMinusNoV = saturate(1.0 - NoV);
    float fresnelPow = oneMinusNoV * oneMinusNoV * oneMinusNoV * oneMinusNoV;
    float3 F = F0 + (maxF - F0) * fresnelPow;

    float faceDamp = lerp(1.0, 0.25, saturate(_NaGIFaceCleanliness));
    float roomScale = clamp(envPresence * 1.80, 0.42, 1.35);
    float3 iblRaw = envCol * F * (str * faceDamp * crushKeep * envLightGate * roomScale);

    // Chroma-preserving soft-knee cap so bright HDR skyboxes never wash black fabric grey
    float peak = max(iblRaw.r, max(iblRaw.g, iblRaw.b));
    float maxCap = lerp(0.45, 1.40, metallic);
    if (peak > 1e-5)
    {
        float compPeak = (peak * maxCap) / (peak + maxCap);
        iblRaw *= (compPeak / peak);
    }

    if (naIsFinite3(iblRaw))
    {
        fd.col.rgb = max(fd.col.rgb + iblRaw * alphaMask, 0.0);
    }
}

#else
void naApplyIBLReflection(inout lilFragData fd, float giActive, float3 giL0, float3 giL1r, float3 giL1g, float3 giL1b, float unlitKeep) {}
#endif

#endif // NATOON_IBL_REFLECTION_INCLUDED
