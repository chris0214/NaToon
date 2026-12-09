//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.0 High-Quality Stylized Screen-Space Contact Self-Shadows (na_sscs.hlsl)
//   - Upgraded 10-step IGN-jittered raymarch in _CameraDepthTexture
//   - Camera-distance adaptive thickness & ray scaling (razor-clean close-up portraits + crisp full-body folds, zero thick black halos!)
//   - Tri-source ray guidance: Physical Main Light -> Live GI Dominant Bounce -> Strongest BRP Vertex Point Light in dark night rooms!
//   - Anti-mud saturation-purified anime contact tinting + gentle cheek protection
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_SSCS_INCLUDED
#define NATOON_SSCS_INCLUDED

#if !defined(LIL_PASS_FORWARDADD) && !defined(LIL_OUTLINE)

float naComputeSSCS(lilFragData fd, float3 trueOrigL, float giActive, float3 giDomDirWS, float giDirectionality, float hasVertexLights)
{
    if (_NaUseSSCS < 0.5 || _NaSSCSStrength <= 0.001 || !naHasDepthTex())
    {
        return 1.0;
    }

    float lenSqOrig = dot(trueOrigL, trueOrigL);
    float3 physL = (lenSqOrig > 1e-6) ? (trueOrigL * rsqrt(lenSqOrig)) : naSafeNormalize(fd.L, float3(0.0, 1.0, 0.0));
    float mainLum = dot(max(fd.lightColor, 0.0), float3(0.2126, 0.7152, 0.0722));

    // 1. In dim indoor/multi-light rooms, guide ray using dominant live GI direction when available
    bool hasAltGuide = false;
    if (giActive > 0.05 && giDirectionality > 0.08)
    {
        float giGuide = saturate((0.50 - mainLum) * 2.0) * saturate(giActive * giDirectionality * 1.45);
        if (giGuide > 0.05)
        {
            physL = naSafeNormalize(lerp(physL, naSafeNormalize(giDomDirWS, physL), giGuide), physL);
            hasAltGuide = true;
        }
    }

    // 2. Fallback in night rooms with Non-Important Unity Vertex Lights: steer contact shadow toward strongest local lamp!
    #if defined(LIL_BRP)
        if (hasVertexLights > 0.5 && !hasAltGuide && mainLum < 0.45)
        {
            float3 vDirs[4];
            float vAtt[4];
            float3 vCols[4];
            naUnpackVertexLights4(fd.positionWS, vDirs, vAtt, vCols);
            float bestScore = 0.0;
            float3 bestDir = physL;
            [unroll]
            for (int k = 0; k < 4; k++)
            {
                float s = vAtt[k] * dot(max(vCols[k], 0.0), float3(0.299, 0.587, 0.114));
                if (s > bestScore) { bestScore = s; bestDir = vDirs[k]; }
            }
            if (bestScore > 0.04)
            {
                float vlGuide = saturate((0.45 - mainLum) * 2.2) * smoothstep(0.04, 0.25, bestScore);
                physL = naSafeNormalize(lerp(physL, bestDir, vlGuide), physL);
            }
        }
    #endif

    // Stylized camera-biased top-front self-shadow direction (grounds chin, collar, sleeves & ribbons cleanly)
    float3 upWS = naSafeNormalize(mul((float3x3)LIL_MATRIX_M, float3(0.0, 1.0, 0.0)), float3(0.0, 1.0, 0.0));
    float3 V = naSafeNormalize(fd.V, float3(0.0, 0.0, 1.0));
    float3 stylizedTopL = naSafeNormalize(V * 0.42 + upWS * 0.90, upWS);
    float3 lightDir = naSafeNormalize(lerp(physL, stylizedTopL, saturate(_NaSSCSViewBias)), stylizedTopL);

    float3 faceN = naGetFacingNormal(naSafeNormalize(fd.N, float3(0.0, 1.0, 0.0)), fd.facing);
    float ndotl = dot(faceN, lightDir);
    if (ndotl <= 0.02)
    {
        return 1.0;
    }

    float fragEyeDepth = naWorldToEyeDepth(fd.positionWS);
    float2 centerUV = naWorldToScreenUV(fd.positionWS);
    float centerEyeDepth = naSampleEyeDepthUV(centerUV);
    if (abs(centerEyeDepth - fragEyeDepth) > max(0.10, fragEyeDepth * 0.07))
    {
        return 1.0;
    }

    // Distance-adaptive thickness & bias: prevents thick dark halos on close-ups while keeping full-body crevices sharp!
    float distAdapt = clamp(fragEyeDepth / 1.55, 0.45, 1.75);
    float effBias = _NaSSCSBias * lerp(0.75, 1.35, saturate((fragEyeDepth - 0.5) / 2.5));
    float effThickness = _NaSSCSThickness * distAdapt;
    float effRayLen = _NaSSCSLength * lerp(0.85, 1.20, saturate((fragEyeDepth - 0.6) / 2.2));
    float3 startWS = fd.positionWS + faceN * effBias;

    const int STEPS = 10;
    float stepLen = effRayLen / (float)STEPS;
    float jitter = naInterleavedGradientNoise(fd.positionCS.xy);
    float occlusion = 0.0;

    [unroll]
    for (int i = 0; i < STEPS; i++)
    {
        float t = ((float)i + 0.25 + jitter * 0.75) * stepLen;
        float3 sampleWS = startWS + lightDir * t;
        float rayEyeDepth = naWorldToEyeDepth(sampleWS);
        if (rayEyeDepth <= 0.02)
        {
            break;
        }
        float2 sampleUV = naWorldToScreenUV(sampleWS);
        if (!naIsInsideStereoEyeUV(sampleUV))
        {
            break;
        }

        float rawDepth = naSampleRawDepthUV(sampleUV);
        if (naIsSkyDepth(rawDepth)) continue;

        float sceneEyeDepth = naRawDepthToEye(rawDepth);
        float depthDiff = rayEyeDepth - sceneEyeDepth;

        if (depthDiff > effBias && depthDiff < effThickness)
        {
            float distFade = 1.0 - ((float)i / (float)STEPS) * 0.62;
            float nearRamp = smoothstep(effBias, effBias + effThickness * 0.22, depthDiff);
            float thickFade = 1.0 - saturate((depthDiff - effThickness * 0.58) / max(effThickness * 0.42, 1e-4));
            occlusion = max(occlusion, distFade * nearRamp * thickFade);
        }
    }

    float grazingFade = smoothstep(0.02, 0.24, ndotl);
    return 1.0 - saturate(occlusion * _NaSSCSStrength * grazingFade);
}

void naApplySSCSPostShadow(inout lilFragData fd, float naSSCSFactor, float unlitKeep)
{
    if (_NaUseSSCS < 0.5 || naSSCSFactor >= 0.999 || unlitKeep <= 0.001)
    {
        return;
    }

    float shadMaskW = naGetShadowExclusionWeight(fd.uvMain);
    if (shadMaskW <= 0.001)
    {
        return;
    }

    float mono = saturate(_MonochromeLighting);
    float contactAmt = saturate(1.0 - naSSCSFactor) * (1.0 - saturate(_NaCastShadowFaceSoft) * 0.48) * shadMaskW * unlitKeep;
    float3 baseTint = naIsFinite3(_NaSSCSColor.rgb) ? clamp(_NaSSCSColor.rgb, 0.05, 1.0) : float3(0.48, 0.46, 0.68);
    baseTint = lerp(baseTint, lilGray(baseTint).xxx, mono);
    float3 effTint = pow(baseTint, lerp(1.0, 1.48, saturate(_NaSSCSStrength * 0.85)));
    float mixAmt = saturate(contactAmt * lerp(0.54, 1.0, saturate(fd.shadowmix)));

    // Gentle saturation purification inside micro contact crevices so jaw/collar/folds never turn muddy grey
    float3 curCol = fd.col.rgb;
    float luma = dot(curCol, float3(0.2126, 0.7152, 0.0722));
    float3 pureCol = max(lerp(float3(luma, luma, luma), curCol, 1.0 + 0.24 * (1.0 - mono)), 0.0);
    curCol = lerp(curCol, pureCol, mixAmt * 0.55);

    float3 outCol = lerp(curCol, curCol * effTint, mixAmt);
    if (naIsFinite3(outCol))
    {
        fd.col.rgb = max(outCol, 0.0);
    }
}

#endif

#endif // NATOON_SSCS_INCLUDED
