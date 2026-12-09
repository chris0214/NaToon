//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.0.1 Unity-Native Screen-Space Depth & Shared Alpha/Falloff Utilities
// - Standard ComputeScreenPos + Perspective/Orthographic Eye Depth (zero flicker in SceneView, Iso, GameView, Mirrors, VR)
// - VRChat Mirror Mode Guard (_VRChatMirrorMode > 0.5 -> clean Fresnel fallback, zero phantom depth silhouettes in Full-Res Mirrors!)
// - Canonical Premultiplied-Alpha helper (naGetTransparentAlphaMask) matching stock lilToon LIL_PREMULTIPLY 1:1
// - Shared Physical Stage-Focus Distance Attenuation helper (naShapeMultiLightFalloff)
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_DEPTH_UTILS_INCLUDED
#define NATOON_DEPTH_UTILS_INCLUDED

// VRChat built-in global mirror flag (0 = normal camera, 1 = VR mirror, 2 = Desktop mirror; defaults to 0 in Unity Editor)
uniform float _VRChatMirrorMode;

float3 naSafeNormalize(float3 v, float3 fallback)
{
    float lenSq = dot(v, v);
    return (lenSq > 1e-8) ? (v * rsqrt(lenSq)) : fallback;
}

bool naIsFinite1(float x)
{
    return (asuint(x) & 0x7F800000u) != 0x7F800000u;
}

bool naIsFinite3(float3 v)
{
    return naIsFinite1(v.x) && naIsFinite1(v.y) && naIsFinite1(v.z);
}

bool naIsFinite4(float4 v)
{
    return naIsFinite1(v.x) && naIsFinite1(v.y) && naIsFinite1(v.z) && naIsFinite1(v.w);
}

// Matches lil_common_frag.hlsl LIL_PREMULTIPLY 1:1 so post-premultiply specular/metal/SSS/tonemap modules
// NEVER leak opaque highlights onto Alpha=0 transparent pixels in Transparent / OnePass / TwoPass shaders!
float naGetTransparentAlphaMask(float colAlpha)
{
    #if defined(LIL_RENDER) && LIL_RENDER == 2 && !defined(LIL_REFRACTION)
        #if defined(LIL_PASS_FORWARDADD)
            return saturate(colAlpha * _AlphaBoostFA);
        #else
            return saturate(colAlpha);
        #endif
    #else
        return 1.0;
    #endif
}

// Camera-facing normal helper for Cull Off double-sided meshes when stock lilToon _FlipNormal == 0 (default):
// Prevents negative dot(N, V) from saturating to 0.0 and triggering 100% Fresnel/Blush/SSCS across hood/skirt interiors!
float3 naGetFacingNormal(float3 N, float facing)
{
    #if !defined(LIL_OUTLINE)
        return (facing < 0.0 && _FlipNormal < 0.5) ? -N : N;
    #else
        return N;
    #endif
}

// Returns [0..1] unlit 2nd/3rd decal coverage mask (1.0 = opaque unlit badge/paw/tattoo that must ignore shadows/GI/blush)
float naGetUnlitDecalMask(float4 naDecal2nd, float4 naDecal3rd)
{
    float litKeep = 1.0;
    #if defined(LIL_FEATURE_MAIN2ND) && !defined(LIL_OUTLINE)
        if (_UseMain2ndTex) litKeep *= saturate(1.0 - (naDecal2nd.a - naDecal2nd.a * _Main2ndEnableLighting));
    #endif
    #if defined(LIL_FEATURE_MAIN3RD) && !defined(LIL_OUTLINE)
        if (_UseMain3rdTex) litKeep *= saturate(1.0 - (naDecal3rd.a - naDecal3rd.a * _Main3rdEnableLighting));
    #endif
    return saturate(1.0 - litKeep);
}

// Shared _ShadowStrengthMask & _UseShadow exclusion helper (protects eye sclera & teeth on merged Face+Eye Booth materials!)
// Respects _ShadowMaskType == 1 (Flat Face normal mode) so flat-masked faces still receive gentle cast shadows properly.
float naGetShadowExclusionWeight(float2 uvMain)
{
    #if defined(LIL_FEATURE_SHADOW) && !defined(LIL_LITE) && !defined(LIL_GEM) && !defined(LIL_OUTLINE)
        if (!_UseShadow || _ShadowStrength <= 0.001) return 0.0;
        float w = 1.0;
        #if defined(LIL_FEATURE_ShadowStrengthMask)
            float4 naSsm = LIL_SAMPLE_2D(_ShadowStrengthMask, lil_sampler_linear_repeat, uvMain);
            if (_ShadowMaskType == 0)      w *= saturate(naSsm.r);
            else if (_ShadowMaskType == 2) w *= saturate(naSsm.a);
        #endif
        return saturate(w);
    #elif defined(LIL_LITE) && !defined(LIL_OUTLINE)
        return _UseShadow ? 1.0 : 0.0;
    #elif !defined(LIL_FEATURE_SHADOW) && !defined(LIL_LITE) && !defined(LIL_GEM) && !defined(LIL_OUTLINE)
        // lilToon's build optimizer only strips LIL_FEATURE_SHADOW when _UseShadow == 0 across all avatar materials & clips!
        return 0.0;
    #else
        return 1.0;
    #endif
}

// Shared stage-focus distance attenuation shaper (used by ForwardAdd body, 4-Vertex-Lights, and ForwardAdd Outline!)
float naShapeMultiLightFalloff(float rawDistAtten, float focus)
{
    float d = max(rawDistAtten, 0.0);
    float f = saturate(focus);
    if (f <= 0.001 || d <= 1e-5) return d;

    float shaped = pow(saturate(d), lerp(1.0, 2.05, f)) * lerp(1.0, 1.32, f);
    return (d > 1.0) ? (d * lerp(1.0, 1.32, f)) : shaped;
}

//------------------------------------------------------------------------------------------------------------------------------
// Single Source of Truth for Stock lilToon Smoothness & Metallic Map Sampling (Editor & Build-Optimized Parity!)
// When lilToon's build optimizer strips LIL_FEATURE_REFLECTION (because stock _UseReflection == 0), lil_common_input_base.hlsl
// omits _Smoothness, _Metallic, _SmoothnessTex_ST, and _MetallicGlossMap_ST even while ShaderLab Properties still bind them.
// Re-declaring those exact uniforms here guarantees 100% identical Editor-vs-Build results across MatCap, GGX, IBL, and LTCGI.
//------------------------------------------------------------------------------------------------------------------------------
#if defined(LIL_BRP) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD)) && !defined(LIL_LITE) && !defined(LIL_OUTLINE)
    #if !defined(LIL_MULTI)
        #if !defined(LIL_FEATURE_REFLECTION)
            float4 _MetallicGlossMap_ST;
            float  _Metallic;
        #endif
        #if !defined(LIL_FEATURE_REFLECTION) && !defined(LIL_REFRACTION_BLUR2)
            float4 _SmoothnessTex_ST;
        #endif
        #if !defined(LIL_FEATURE_REFLECTION) && !defined(LIL_GEM) && !defined(LIL_REFRACTION_BLUR2)
            float  _Smoothness;
        #endif
    #else
        #if !defined(LIL_MULTI_INPUTS_REFLECTION)
            float4 _MetallicGlossMap_ST;
            float  _Metallic;
        #endif
        #if !defined(LIL_MULTI_INPUTS_REFLECTION) && !defined(LIL_REFRACTION_BLUR2)
            float4 _SmoothnessTex_ST;
        #endif
        #if !defined(LIL_MULTI_INPUTS_REFLECTION) && !defined(LIL_GEM) && !defined(LIL_REFRACTION_BLUR2)
            float  _Smoothness;
        #endif
    #endif

float naSampleLilSmoothness(float2 uvMain)
{
    #if defined(LIL_FEATURE_SmoothnessTex)
        float mapSmooth = saturate(LIL_SAMPLE_2D_ST(_SmoothnessTex, sampler_MainTex, uvMain).r);
    #else
        float mapSmooth = 1.0; // Unassigned _SmoothnessTex defaults to "white" in ShaderLab Properties
    #endif
    return saturate(mapSmooth * saturate(_Smoothness));
}

// When fallbackIfZero >= 0 and _Metallic <= 0.001, uses fallbackIfZero (artist ergonomics for MatCap / IBL);
// when fallbackIfZero < 0, multiplies strictly by saturate(_Metallic) (LTCGI dielectric/metal separation).
float naSampleLilMetallic(float2 uvMain, float fallbackIfZero)
{
    #if defined(LIL_FEATURE_MetallicGlossMap)
        float mapMetal = saturate(LIL_SAMPLE_2D_ST(_MetallicGlossMap, sampler_MainTex, uvMain).r);
    #else
        float mapMetal = 1.0; // Unassigned _MetallicGlossMap defaults to "white" in ShaderLab Properties
    #endif
    float scale = (fallbackIfZero >= 0.0 && _Metallic <= 0.001) ? saturate(fallbackIfZero) : saturate(_Metallic);
    return saturate(mapMetal * scale);
}
#endif

// Shared Unity BRP 4 Non-Important Vertex Point Lights unpacker (single source of truth across Multi-Light, Hair, Sheen, Outline & SSCS)
#if defined(LIL_BRP)
void naUnpackVertexLights4(float3 positionWS, out float3 outDirs[4], out float outAttens[4], out float3 outCols[4])
{
    float4 toX = unity_4LightPosX0 - positionWS.x;
    float4 toY = unity_4LightPosY0 - positionWS.y;
    float4 toZ = unity_4LightPosZ0 - positionWS.z;
    float4 distSq = max(toX * toX + toY * toY + toZ * toZ, 1e-5);
    float4 invD = rsqrt(distSq);
    float4 rawAtten = saturate(saturate((25.0 - distSq * unity_4LightAtten0) * 0.111375) / (0.987725 + distSq * unity_4LightAtten0));

    outDirs[0] = float3(toX.x, toY.x, toZ.x) * invD.x;
    outDirs[1] = float3(toX.y, toY.y, toZ.y) * invD.y;
    outDirs[2] = float3(toX.z, toY.z, toZ.z) * invD.z;
    outDirs[3] = float3(toX.w, toY.w, toZ.w) * invD.w;

    outAttens[0] = rawAtten.x;
    outAttens[1] = rawAtten.y;
    outAttens[2] = rawAtten.z;
    outAttens[3] = rawAtten.w;

    outCols[0] = unity_LightColor[0].rgb;
    outCols[1] = unity_LightColor[1].rgb;
    outCols[2] = unity_LightColor[2].rgb;
    outCols[3] = unity_LightColor[3].rgb;
}
#endif

float naWorldToEyeDepth(float3 positionWS)
{
    return max(-lilTransformWStoVS(positionWS).z, 1e-4);
}

float2 naWorldToScreenUV(float3 positionWS)
{
    float4 clipPos = lilTransformWStoCS(positionWS);
    #if defined(LIL_BRP)
        float4 screenPos = ComputeScreenPos(clipPos);
        return screenPos.xy / max(screenPos.w, 1e-5);
    #else
        float2 ndc = clipPos.xy / max(clipPos.w, 1e-5);
        float2 uv = ndc * 0.5 + 0.5;
        #if UNITY_UV_STARTS_AT_TOP
            if (_ProjectionParams.x < 0.0) uv.y = 1.0 - uv.y;
        #endif
        return uv;
    #endif
}

bool naIsSkyDepth(float rawDepth)
{
    #if UNITY_REVERSED_Z
        return rawDepth <= 0.00001;
    #else
        return rawDepth >= 0.99999;
    #endif
}

float2 naScaleStereoUVOffset(float2 uvOffset)
{
    #if defined(UNITY_SINGLE_PASS_STEREO)
        uvOffset.x *= unity_StereoScaleOffset[unity_StereoEyeIndex].x;
    #endif
    return uvOffset;
}

bool naIsInsideStereoEyeUV(float2 uv)
{
    #if defined(UNITY_SINGLE_PASS_STEREO)
        float4 scaleOffset = unity_StereoScaleOffset[unity_StereoEyeIndex];
        float padX = max(1e-4, 0.55 * scaleOffset.x / max(LIL_SCREENPARAMS.x, 1.0));
        float minX = scaleOffset.z + padX;
        float maxX = scaleOffset.z + scaleOffset.x - padX;
        return (uv.x > minX && uv.x < maxX && uv.y > 0.001 && uv.y < 0.999);
    #else
        return (uv.x > 0.001 && uv.x < 0.999 && uv.y > 0.001 && uv.y < 0.999);
    #endif
}

float2 naClampStereoUV(float2 screenUV)
{
    float2 uv = saturate(screenUV);
    #if defined(UNITY_SINGLE_PASS_STEREO)
        float4 scaleOffset = unity_StereoScaleOffset[unity_StereoEyeIndex];
        // Reserve > 0.5 full-atlas texel on each side so bilinear sampling never bleeds across the eye seam.
        float halfTexelPad = max(1e-4, 0.55 * scaleOffset.x / max(LIL_SCREENPARAMS.x, 1.0));
        float minX = scaleOffset.z + halfTexelPad;
        float maxX = scaleOffset.z + scaleOffset.x - halfTexelPad;
        uv.x = clamp(uv.x, min(minX, maxX), max(minX, maxX));
    #endif
    return uv;
}

float naSampleRawDepthUV(float2 screenUV)
{
    float2 uv = naClampStereoUV(screenUV);
    #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
        return LIL_SAMPLE_2D_ARRAY_LOD(_CameraDepthTexture, lil_sampler_linear_clamp, uv, (float)unity_StereoEyeIndex, 0).r;
    #else
        return LIL_SAMPLE_2D_LOD(_CameraDepthTexture, lil_sampler_linear_clamp, uv, 0).r;
    #endif
}

float naRawDepthToEye(float rawDepth)
{
    if (naIsSkyDepth(rawDepth)) return 10000.0;
    #if defined(LIL_BRP)
        // Orthographic cameras (Unity SceneView Iso / Ortho photo cams) store linear depth rather than perspective Z!
        if (unity_OrthoParams.w > 0.5)
        {
            #if defined(UNITY_REVERSED_Z)
                return lerp(_ProjectionParams.z, _ProjectionParams.y, rawDepth);
            #else
                return lerp(_ProjectionParams.y, _ProjectionParams.z, rawDepth);
            #endif
        }
        return LinearEyeDepth(rawDepth);
    #else
        return LinearEyeDepth(rawDepth, _ZBufferParams);
    #endif
}

float naSampleEyeDepthUV(float2 screenUV)
{
    return naRawDepthToEye(naSampleRawDepthUV(screenUV));
}

// Robust depth-texture presence check:
// Rejects VRChat Mirrors (_VRChatMirrorMode > 0.5, where _CameraDepthTexture holds main-camera depth even at Full-Res!)
// and dummy 1x1/4x4 buffers while tolerating <=4px HiDPI/SceneView rounding.
bool naHasDepthTex()
{
    if (_VRChatMirrorMode > 0.5) return false;
    #if defined(LIL_BRP) && !defined(SHADER_API_GLES) && !defined(SHADER_API_GLES3) && !defined(SHADER_API_WEBGL)
        uint w = 0, h = 0;
        #if defined(UNITY_STEREO_INSTANCING_ENABLED) || defined(UNITY_STEREO_MULTIVIEW_ENABLED)
            uint el = 0;
            _CameraDepthTexture.GetDimensions(w, h, el);
        #else
            _CameraDepthTexture.GetDimensions(w, h);
        #endif
        if (w <= 16 || h <= 16) return false;
        float scrW = max(LIL_SCREENPARAMS.x, 1.0);
        float scrH = max(LIL_SCREENPARAMS.y, 1.0);
        float tolW = max(16.0, scrW * 0.05);
        float tolH = max(16.0, scrH * 0.05);
        bool matchSingleEye = (abs((float)w - scrW) <= tolW);
        bool matchDoubleWideSPS = (abs((float)w - scrW * 2.0) <= tolW * 2.0);
        return (matchSingleEye || matchDoubleWideSPS) && (abs((float)h - scrH) <= tolH);
    #else
        return LIL_ENABLED_DEPTH_TEX;
    #endif
}

#endif // NATOON_DEPTH_UTILS_INCLUDED
