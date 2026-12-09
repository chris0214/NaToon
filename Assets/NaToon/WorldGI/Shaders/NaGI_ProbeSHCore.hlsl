//------------------------------------------------------------------------------------------------------------------------------
// NaGI Shared Cubemap -> 4x1 L0/L1 Spherical Harmonics GPU Quadrature Core (NaGI_ProbeSHCore.hlsl)
// Shared by both:
//   - Hidden/NaToon/NaGI_ProbeToSH (Graphics.Blit local preview)
//   - NaToon/World/NaGI ProbeToSH (CustomRenderTexture) (VRChat World DoubleBuffered CRT)
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NAGI_PROBE_SH_CORE_INCLUDED
#define NAGI_PROBE_SH_CORE_INCLUDED

TextureCube<float4> _ProbeCube;
SamplerState sampler_ProbeCube;
float _Gain;

bool NaProbeIsFinite3(float3 v)
{
    return ((asuint(v.x) & 0x7F800000u) != 0x7F800000u) &&
           ((asuint(v.y) & 0x7F800000u) != 0x7F800000u) &&
           ((asuint(v.z) & 0x7F800000u) != 0x7F800000u);
}

bool NaProbeIsFinite4(float4 v)
{
    return NaProbeIsFinite3(v.xyz) && ((asuint(v.w) & 0x7F800000u) != 0x7F800000u);
}

float3 NaProbeCubeFaceDir(int face, float u, float v)
{
    // Standard Unity / DirectX cubemap face axes for u,v in [-1, 1]
    if (face == 0) return float3( 1.0,   -v,   -u); // +X
    if (face == 1) return float3(-1.0,   -v,    u); // -X
    if (face == 2) return float3(   u,  1.0,    v); // +Y
    if (face == 3) return float3(   u, -1.0,   -v); // -Y
    if (face == 4) return float3(   u,   -v,  1.0); // +Z
    return                float3(  -u,   -v, -1.0); // -Z
}

// Integrates 32x32 HDR cubemap (mip 2, 384 solid-angle-weighted samples) into one 4x1 SH slot:
//   slot 0: L0.rgb  |  slot 1: L1r.xyz  |  slot 2: L1g.xyz  |  slot 3: L1b.xyz
float4 NaIntegrateProbeSHSlot(float uvX)
{
    int slot = clamp((int)floor(saturate(uvX) * 4.0), 0, 3);

    const int N = 8;
    float3 sumL0  = 0.0;
    float3 sumL1r = 0.0;
    float3 sumL1g = 0.0;
    float3 sumL1b = 0.0;
    float  weightSum = 0.0;

    [loop]
    for (int face = 0; face < 6; face++)
    {
        for (int iy = 0; iy < N; iy++)
        {
            float v = ((iy + 0.5) / (float)N) * 2.0 - 1.0;
            for (int ix = 0; ix < N; ix++)
            {
                float u = ((ix + 0.5) / (float)N) * 2.0 - 1.0;
                float3 rawDir = NaProbeCubeFaceDir(face, u, v);
                float lenSq = dot(rawDir, rawDir);
                float invLen = rsqrt(lenSq);
                float3 dir = rawDir * invLen;

                // Exact cubemap differential solid angle: dOmega proportional to (1 + u^2 + v^2)^(-3/2)
                float dOmega = invLen * invLen * invLen;

                float3 rawC = _ProbeCube.SampleLevel(sampler_ProbeCube, dir, 2.0).rgb;
                if (!NaProbeIsFinite3(rawC))
                {
                    rawC = 0.0;
                }
                float3 c = min(max(rawC, 0.0), float3(8.0, 8.0, 8.0)) * _Gain;

                sumL0  += c * dOmega;
                sumL1r += dir * (c.r * dOmega);
                sumL1g += dir * (c.g * dOmega);
                sumL1b += dir * (c.b * dOmega);
                weightSum += dOmega;
            }
        }
    }

    float invW = rcp(max(weightSum, 1e-4));
    float3 L0  = sumL0 * invW;
    float3 L1r = sumL1r * (invW * 1.85);
    float3 L1g = sumL1g * (invW * 1.85);
    float3 L1b = sumL1b * (invW * 1.85);

    if (slot == 0) return float4(L0,  1.0);
    if (slot == 1) return float4(L1r, 1.0);
    if (slot == 2) return float4(L1g, 1.0);
    return                float4(L1b, 1.0);
}

#endif // NAGI_PROBE_SH_CORE_INCLUDED
