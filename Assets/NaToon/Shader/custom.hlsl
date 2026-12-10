//------------------------------------------------------------------------------------------------------------------------------
// NaToon v4.0 Custom Material Properties & Vertex Attribute Requirements
// NOTE: Do NOT define LIL_FEATURE_VRCLIGHTVOLUMES_WITHOUTPACKAGE here!
// Stock lilToon 2.1.1's openlit_core.hlsl:65 replaces the SH evaluation normal with camera view vector V when that macro is set,
// causing room GI lighting to wildly change color as the camera orbits!
// Instead, NaToon's na_realtime_gi.hlsl includes LightVolumes.cginc directly and evaluates VRC Light Volumes v3 cleanly
// per-pixel along the TRUE world-space surface normal (100% camera-invariant!).
//------------------------------------------------------------------------------------------------------------------------------
#define LIL_V2F_FORCE_POSITION_OS
#define LIL_V2F_FORCE_TANGENT
#define LIL_REQUIRE_APP_TANGENT
#define LIL_REQUIRE_APP_TEXCOORD7

#define LIL_CUSTOM_TEXTURES \
    TEXTURE2D(_NaRampTex); \
    TEXTURE2D(_NaHairShiftTex); \
    TEXTURE2D(_NaMetalMatCapTex);

#define LIL_CUSTOM_PROPERTIES \
    float _NaSoftShadowMode; \
    float _NaSoftShadowRadius; \
    float _NaSoftShadowPenumbra; \
    float _NaSoftShadowBias; \
    float _NaCastShadowRecv; \
    float4 _NaCastShadowTint; \
    float _NaCastShadowFaceSoft; \
    float _NaCastShadowFaceWarmth; \
    float _NaCastShadowSharpness; \
    float _NaCastShadowEdgeSSS; \
    float4 _NaCastShadowEdgeColor; \
    float _NaCastShadowSatPurify; \
    float _NaUseSSCS; \
    float _NaSSCSLength; \
    float _NaSSCSThickness; \
    float _NaSSCSStrength; \
    float _NaSSCSBias; \
    float _NaSSCSViewBias; \
    float4 _NaSSCSColor; \
    float _NaUseSSRim; \
    float4 _NaSSRimColor; \
    float _NaSSRimWidth; \
    float _NaSSRimThreshold; \
    float _NaSSRimSoftness; \
    float _NaSSRimLightDirWeight; \
    float _NaSSRimFresnelMask; \
    float _NaSSRimShadowMask; \
    float _NaSSRimEnableLighting; \
    float _NaSSRimFallbackFresnel; \
    float _NaUseHairShadow; \
    float _NaHairShadowStencilRef; \
    float4 _NaHairShadowColor; \
    float4 _NaHairShadowOffset; \
    float _NaHairShadowLightFollow; \
    float _NaHairShadowDepthBias; \
    float _NaHairShadowCutoff; \
    float _NaHairShadowUpClamp; \
    float _NaUseRealtimeGI; \
    float _NaWorldLightMatch; \
    float _NaDarkShadowLift; \
    float _NaGIStrength; \
    float _NaGIShadowBounce; \
    float _NaGIFaceCleanliness; \
    float _NaGIRimCoupling; \
    float _NaGIHairShadowCoupling; \
    float _NaUseLTCGI; \
    float _NaLTCGIDiffuseStr; \
    float _NaLTCGISpecStr; \
    float _NaLTCGIRoughness; \
    float _NaLTCGIUseMaps; \
    float _NaRampMode; \
    float _NaRampBlend; \
    float _NaRampShift; \
    float _NaRampSoftness; \
    float _NaRampContrast; \
    float _NaRampShadowSat; \
    float4 _NaRampShadowTint; \
    float4 _NaRampTermColor; \
    float _NaRampTermWidth; \
    float _NaRampTermStrength; \
    float _NaRampFaceProtect; \
    float _NaRampGICoupling; \
    float _NaRampBacklightAtmo; \
    float4 _NaRampBacklightColor; \
    float _NaUseHeightGrad; \
    float _NaHeightGradBottom; \
    float _NaHeightGradTop; \
    float4 _NaHeightGradBottomColor; \
    float4 _NaHeightGradTopColor; \
    float _NaHeightGradStrength; \
    float _NaUseSkinRimSSS; \
    float4 _NaSkinRimSSSColor; \
    float _NaSkinRimSSSStrength; \
    float _NaSkinRimSSSPower; \
    float _NaUseColoredOutline; \
    float _NaOutlineAlbedoTint; \
    float _NaOutlineDarken; \
    float _NaOutlineSatBoost; \
    float _NaOutlineLightResponse; \
    float4 _NaOutlineLitColor; \
    float4 _NaOutlineShadowColor; \
    float _NaOutlineDistFade; \
    float _NaOutlineMultiLight; \
    float _NaOutlineMultiLightOffset; \
    float _NaUseHairSpec; \
    float _NaHairNormalSource; \
    float _NaHairLightFollow; \
    float _NaHairNormalSmooth; \
    float _NaHairTangentRotate; \
    float4 _NaHairSpec1Color; \
    float _NaHairSpec1Shift; \
    float _NaHairSpec1Width; \
    float _NaHairSpec1Strength; \
    float _NaHairUpperCut; \
    float _NaHairUpperCutOffset; \
    float4 _NaHairSpec2Color; \
    float _NaHairSpec2Shift; \
    float _NaHairSpec2Width; \
    float _NaHairSpec2Strength; \
    float _NaHairZigzagMode; \
    float _NaHairUseShiftTex; \
    float _NaHairCelSharpness; \
    float _NaHairShiftScale; \
    float _NaHairShiftAmp; \
    float _NaHairUpLight; \
    float _NaHairShadowClamp; \
    float _NaUseGGXSpec; \
    float _NaGGXRoughness; \
    float _NaGGXScale; \
    float _NaGGXFalloff; \
    float _NaGGXStrength; \
    float4 _NaGGXCoreColor; \
    float _NaGGXDispersion; \
    float _NaGGXHueShift; \
    float _NaGGXAlbedoTint; \
    float _NaGGXShadowClamp; \
    float _NaGGXUseSmoothMap; \
    float _NaUseIBL; \
    float _NaIBLStrength; \
    float _NaIBLRoughness; \
    float _NaIBLMetallic; \
    float _NaIBLUseLilMaps; \
    float _NaUseMultiLight; \
    float _NaAddLightMode; \
    float _NaAddLightThru; \
    float _NaAddLightStrength; \
    float _NaAddLightSoftness; \
    float _NaAddLightRim; \
    float _NaAddLightRimDepthMix; \
    float _NaAddLightRimWidth; \
    float _NaAddLightFalloff; \
    float _NaAddLightVertexPerPixel; \
    float _NaAddLightLimit; \
    float _NaAddLightFaceSoft; \
    float _NaAddLightShadowStr; \
    float _NaAddLightSSS; \
    float4 _NaAddLightSSSColor; \
    float _NaAddLightSpecScale; \
    float _NaBakedProbeBounce; \
    float _NaUseStockings; \
    float _NaStockingsBlend; \
    float _NaStockingsPower; \
    float4 _NaStockingsInsideColor; \
    float4 _NaStockingsOutsideColor; \
    float _NaStockingsSpecStr; \
    float _NaStockingsRoughness; \
    float _NaUseFabricSheen; \
    float _NaSheenStrength; \
    float _NaSheenRoughness; \
    float4 _NaSheenColor; \
    float _NaUseMetalMatCap; \
    float _NaMetalUseTex; \
    float _NaMetalUseMask; \
    float _NaMetalStrength; \
    float _NaMetalScale; \
    float4 _NaMetalLightColor; \
    float4 _NaMetalDarkColor; \
    float4 _NaMetalShadowColor; \
    float _NaMetalSpecPow; \
    float _NaMetalSpecMul; \
    float _NaMetalTopRange; \
    float4 _NaMetalTopColor; \
    float _NaUseGTTonemap; \
    float _NaGTStrength; \
    float _NaGTLinearStart; \
    float _NaGTContrast; \
    float _NaGTSatProtect;
