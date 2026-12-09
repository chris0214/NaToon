//------------------------------------------------------------------------------------------------------------------------------
// NaGI World Surface Include (v2.1 — Oriented Dual-Foot Shoe-Shaped Contact AO + Subtle Wall-Only Bounce)
// Drop-in HLSL snippet for ANY custom VRChat World shader!
// Reads VRChat Udon-legal _UdonNaGI_* globals and computes:
//   1. Left & Right oriented sneaker-sole contact shadows (Heel -> Toe segments, zero artificial giant circle!)
//   2. Ultra-subtle vertical wall-corner proximity AO & whisper-soft wall-only costume bounce (zero bright floor halo!)
//------------------------------------------------------------------------------------------------------------------------------
#ifndef NAGI_WORLD_INCLUDE_HLSL
#define NAGI_WORLD_INCLUDE_HLSL

uniform float  _UdonNaGI_CapsuleCount;
uniform float  _UdonNaGI_CapsuleAOStrength;
uniform float  _UdonNaGI_FootSoftness;
uniform float4 _UdonNaGI_CapsuleA[8];     // xyz = hips/lower torso anchor, w = torso radius
uniform float4 _UdonNaGI_CapsuleB[8];     // xyz = head anchor, w = bounce reach (m)
uniform float4 _UdonNaGI_CapsuleColor[8]; // rgb = linear costume bounce hue, a = wall bounce weight
uniform float4 _UdonNaGI_FootL_Heel[8];   // xyz = left sneaker heel sole, w = shoe half-width
uniform float4 _UdonNaGI_FootL_Toe[8];    // xyz = left sneaker toe sole,  w = shoe half-width
uniform float4 _UdonNaGI_FootR_Heel[8];   // xyz = right sneaker heel sole, w = shoe half-width
uniform float4 _UdonNaGI_FootR_Toe[8];    // xyz = right sneaker toe sole,  w = shoe half-width

float naEvalShoeContactAO(float3 worldPos, float3 N, float3 heel, float3 toe, float shoeHalfWidth)
{
    float3 seg = toe - heel;
    float segLenSq = max(dot(seg, seg), 1e-5);
    float t = saturate(dot(worldPos - heel, seg) / segLenSq);
    float3 closest = heel + seg * t;

    float3 delta = closest - worldPos;
    // Slightly compress horizontal spread & keep vertical lift fade realistic (lifting foot fades shadow cleanly)
    float horizDist = length(delta.xz);
    float vertDist = max(delta.y, 0.0);

    // Distance outside the shoe sole capsule footprint (0 directly under sole, positive outside)
    float softScale = (_UdonNaGI_FootSoftness > 0.05) ? _UdonNaGI_FootSoftness : 1.0;
    float softSq = softScale * softScale;
    float footprintDist = max(horizDist - shoeHalfWidth * 0.88, 0.0);
    // Crisp feathered falloff tightly hugging the actual sneaker sole silhouette (zero forward toe spill!)
    float coreShadow = exp(-(footprintDist * footprintDist) / max(shoeHalfWidth * shoeHalfWidth * 0.68 * softSq, 0.0005));
    // Gentle subtle secondary softness right around sole rim
    float softPenumbra = exp(-(footprintDist * footprintDist) / max(shoeHalfWidth * shoeHalfWidth * 2.60 * softSq, 0.0020));

    // Height attenuation: strong when sole touches floor, smoothly vanishes as foot lifts 0.35m+ off ground
    float liftFade = exp(-vertDist * 5.2);
    // Only darken upward-facing floor/step surfaces beneath the sole (smooth fade above sole prevents hard 12cm step cliff)
    float upMask = saturate(N.y * 1.15) * smoothstep(-0.08, 0.01, delta.y);

    return saturate((coreShadow * 0.78 + softPenumbra * 0.22) * liftFade * upMask);
}

void naEvaluateAvatarWorldFeedback(float3 worldPos, float3 worldNormal, out float outAO, out float3 outBounce)
{
    outAO = 1.0;
    outBounce = float3(0.0, 0.0, 0.0);

    int count = (int)min(_UdonNaGI_CapsuleCount, 8.0);
    if (count <= 0)
    {
        return;
    }

    float lenSqN = dot(worldNormal, worldNormal);
    float3 N = (lenSqN > 1e-8) ? (worldNormal * rsqrt(lenSqN)) : float3(0.0, 1.0, 0.0);
    float combinedOcc = 0.0;
    // Bounce applies ONLY to vertical walls (zero bright glowing ring on horizontal floors!)
    float verticalWallMask = smoothstep(0.65, 0.20, abs(N.y));

    [loop]
    for (int i = 0; i < count; i++)
    {
        // 1. Oriented Left & Right Shoe Sole Contact Shadows (matches exact sneaker footprints!)
        float occL = naEvalShoeContactAO(worldPos, N, _UdonNaGI_FootL_Heel[i].xyz, _UdonNaGI_FootL_Toe[i].xyz, max(_UdonNaGI_FootL_Heel[i].w, 0.03));
        float occR = naEvalShoeContactAO(worldPos, N, _UdonNaGI_FootR_Heel[i].xyz, _UdonNaGI_FootR_Toe[i].xyz, max(_UdonNaGI_FootR_Heel[i].w, 0.03));
        float footOcc = saturate(max(occL, occR) + min(occL, occR) * 0.25);

        // 2. Soft Torso Proximity AO ONLY for vertical walls (when avatar leans close to a wall!)
        float3 A = _UdonNaGI_CapsuleA[i].xyz;
        float  R = max(_UdonNaGI_CapsuleA[i].w, 0.08);
        float3 B = _UdonNaGI_CapsuleB[i].xyz;
        float  reach = max(_UdonNaGI_CapsuleB[i].w, 0.35);
        float4 col = _UdonNaGI_CapsuleColor[i];

        float3 AB = B - A;
        float t = saturate(dot(worldPos - A, AB) / max(dot(AB, AB), 1e-4));
        float3 closest = A + AB * t;
        float3 toCap = closest - worldPos;
        float distSq = dot(toCap, toCap);
        float dist = sqrt(max(distSq, 1e-6));
        float3 dir = toCap / dist;

        float wallOcc = 0.0;
        if (verticalWallMask > 0.001)
        {
            float cosTheta = saturate(dot(N, dir));
            float rSq = R * R;
            wallOcc = (rSq / (distSq + rSq * 1.25)) * cosTheta * verticalWallMask * 0.65;

            // Whisper-subtle costume bounce ONLY on vertical walls (never creates a bright circle on the floor!)
            if (col.a > 0.001 && dist < reach)
            {
                float falloff = 1.0 - saturate(dist / reach);
                falloff = falloff * falloff;
                outBounce += col.rgb * (col.a * falloff * cosTheta * verticalWallMask * 0.22);
            }
        }

        float occ = saturate(max(footOcc, wallOcc) * _UdonNaGI_CapsuleAOStrength);
        combinedOcc = max(combinedOcc, occ);
    }

    outAO = 1.0 - saturate(combinedOcc * 0.72);
}

#endif // NAGI_WORLD_INCLUDE_HLSL
