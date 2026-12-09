//------------------------------------------------------------------------------------------------------------------------------
// NaToon Per-Character Gran Turismo (Uchimura) Highlight-Preserving Tonemap (na_tonemap.hlsl)
//   - Applied in ForwardBase BEFORE_EMISSION_1ST so diffuse/GI/multi-light/specular highlights roll off smoothly without clipping
//     to chalky white, while 1st/2nd self-emission (eyes, glowing trims) stays HDR to trigger world Bloom!
//   - Blends per-channel GT filmic curve with chroma-preserving peak-ratio GT curve via _NaGTSatProtect so vivid anime pastels stay pure.
//   - Defaults OFF (_NaUseGTTonemap = 0) so characters in worlds with strong post-processing never suffer double-tonemapping.
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NATOON_TONEMAP_INCLUDED
#define NATOON_TONEMAP_INCLUDED

#if defined(LIL_BRP) && (defined(UNITY_PASS_FORWARDBASE) || defined(UNITY_PASS_FORWARDADD)) && !defined(LIL_OUTLINE)

// Standard Hajime Uchimura (2017) Gran Turismo Tonemap curve (C1 continuous, NaN-safe)
float naGTTonemapScalar(float x, float P, float a, float m, float l, float c, float b)
{
    x = max(x, 0.0);
    float l0 = ((P - m) * l) / max(a, 1e-4);
    float S0 = m + l0;
    float S1 = m + a * l0;
    float C2 = (a * P) / max(P - S1, 1e-4);
    float CP = -C2 / max(P, 1e-4);

    float w0 = 1.0 - smoothstep(0.0, max(m, 1e-4), x);
    float w2 = step(m + l0, x);
    float w1 = 1.0 - w0 - w2;

    float T = m * pow(max(x / max(m, 1e-4), 0.0), c) + b;
    float L = m + a * (x - m);
    float S = P - (P - S1) * exp(CP * (x - S0));

    return T * w0 + L * w1 + S * w2;
}

// Highlight-only shoulder roll-off for ForwardAdd / 4VL local lights (linear toe c=1.0 so dim falloff is never crushed!)
float3 naEvaluateGTForwardAdd(float3 col)
{
    if (_NaUseGTTonemap < 0.5 || _NaGTStrength <= 0.001) return col;
    col = max(col, 0.0);
    float peak = max(max(col.r, col.g), col.b);
    if (peak <= 1e-5 || !naIsFinite3(col)) return col;

    float P = 1.05;
    float a = clamp(_NaGTContrast, 0.80, 1.30);
    float m = clamp(_NaGTLinearStart, 0.15, 0.68);
    float l = 0.42;
    float c = 1.0;
    float b = 0.0;

    float3 gtChannel = float3(
        naGTTonemapScalar(col.r, P, a, m, l, c, b),
        naGTTonemapScalar(col.g, P, a, m, l, c, b),
        naGTTonemapScalar(col.b, P, a, m, l, c, b)
    );
    float mappedPeak = naGTTonemapScalar(peak, P, a, m, l, c, b);
    float3 gtChroma = col * (mappedPeak / peak);
    float3 gtFinal = lerp(gtChannel, gtChroma, saturate(_NaGTSatProtect));
    return max(lerp(col, gtFinal, saturate(_NaGTStrength * 0.85)), 0.0);
}

#if defined(UNITY_PASS_FORWARDBASE)
void naApplyGTTonemap(inout lilFragData fd)
{
    if (_NaUseGTTonemap < 0.5 || _NaGTStrength <= 0.001) return;

    float alphaMask = naGetTransparentAlphaMask(fd.col.a);
    if (alphaMask <= 1e-4) return;

    float3 col = max(fd.col.rgb / alphaMask, 0.0);
    if (!naIsFinite3(col)) return;

    float P = 1.0;
    float a = clamp(_NaGTContrast, 0.65, 1.55);
    float m = clamp(_NaGTLinearStart, 0.12, 0.68);
    float l = 0.40;
    float c = 1.33;
    float b = 0.0;

    // 1. Filmic per-channel GT curve (smoothly desaturates extreme sun/neon blowouts like cinema film)
    float3 gtChannel = float3(
        naGTTonemapScalar(col.r, P, a, m, l, c, b),
        naGTTonemapScalar(col.g, P, a, m, l, c, b),
        naGTTonemapScalar(col.b, P, a, m, l, c, b)
    );

    // 2. Chroma-preserving peak-ratio GT curve (keeps anime skin, hair & pastel fabrics saturated at high brightness)
    float peak = max(max(col.r, col.g), col.b);
    float mappedPeak = naGTTonemapScalar(peak, P, a, m, l, c, b);
    float3 gtChroma = (peak > 1e-5) ? (col * (mappedPeak / peak)) : col;

    float3 gtFinal = lerp(gtChannel, gtChroma, saturate(_NaGTSatProtect));
    float3 outCol = lerp(col, gtFinal, saturate(_NaGTStrength));
    if (naIsFinite3(outCol))
    {
        fd.col.rgb = max(outCol, 0.0) * alphaMask;
    }
}
#else
void naApplyGTTonemap(inout lilFragData fd) {}
#endif

#else
float3 naEvaluateGTForwardAdd(float3 col) { return col; }
void naApplyGTTonemap(inout lilFragData fd) {}
#endif

#endif // NATOON_TONEMAP_INCLUDED
