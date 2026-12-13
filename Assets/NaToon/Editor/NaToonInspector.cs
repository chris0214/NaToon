#if UNITY_EDITOR
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace lilToon
{
    public class NaToonInspector : lilToonInspector
    {
        private const string ShaderNameRoot = "NaToon";

        private static bool s_FoldRamp = false;
        private static bool s_FoldOutline = false;
        private static bool s_FoldHairSpec = false;
        private static bool s_FoldGGX = false;
        private static bool s_FoldGI = true;
        private static bool s_FoldSSRim = false;
        private static bool s_FoldShadow = false;
        private static bool s_FoldHairShadow = false;
        private static bool s_FoldStockings = false;
        private static bool s_FoldMetalMatCap = false;
        private static bool s_FoldGTTonemap = false;

        private static Texture2D s_InspectorRampPreviewTex;

        static NaToonInspector()
        {
            AssemblyReloadEvents.beforeAssemblyReload += CleanupStaticPreviewTexture;
        }

        private static void CleanupStaticPreviewTexture()
        {
            if (s_InspectorRampPreviewTex != null)
            {
                Object.DestroyImmediate(s_InspectorRampPreviewTex);
                s_InspectorRampPreviewTex = null;
            }
        }

        // 1. Fusion Shadow Ramp, Height Gradient & Skin 1-NoV Blush (v2.4)
        private MaterialProperty _NaRampMode;
        private MaterialProperty _NaRampTex;
        private MaterialProperty _NaRampBlend;
        private MaterialProperty _NaRampShift;
        private MaterialProperty _NaRampSoftness;
        private MaterialProperty _NaRampContrast;
        private MaterialProperty _NaRampShadowSat;
        private MaterialProperty _NaRampShadowTint;
        private MaterialProperty _NaRampTermColor;
        private MaterialProperty _NaRampTermWidth;
        private MaterialProperty _NaRampTermStrength;
        private MaterialProperty _NaRampFaceProtect;
        private MaterialProperty _NaRampGICoupling;

        private MaterialProperty _NaUseHeightGrad;
        private MaterialProperty _NaHeightGradBottom;
        private MaterialProperty _NaHeightGradTop;
        private MaterialProperty _NaHeightGradBottomColor;
        private MaterialProperty _NaHeightGradTopColor;
        private MaterialProperty _NaHeightGradStrength;

        private MaterialProperty _NaUseSkinRimSSS;
        private MaterialProperty _NaSkinRimSSSColor;
        private MaterialProperty _NaSkinRimSSSStrength;
        private MaterialProperty _NaSkinRimSSSPower;

        // 2. Light-Responsive Colored Dynamic Outline (v2.4)
        private MaterialProperty _NaUseColoredOutline;
        private MaterialProperty _NaOutlineAlbedoTint;
        private MaterialProperty _NaOutlineDarken;
        private MaterialProperty _NaOutlineSatBoost;
        private MaterialProperty _NaOutlineLightResponse;
        private MaterialProperty _NaOutlineLitColor;
        private MaterialProperty _NaOutlineShadowColor;
        private MaterialProperty _NaOutlineDistFade;
        private MaterialProperty _NaOutlineMultiLight;
        private MaterialProperty _NaOutlineMultiLightOffset;

        // 3. Hair Kajiya-Kay Angel Ring (v2.6)
        private MaterialProperty _NaUseHairSpec;
        private MaterialProperty _NaHairNormalSource;
        private MaterialProperty _NaHairLightFollow;
        private MaterialProperty _NaHairNormalSmooth;
        private MaterialProperty _NaHairTangentRotate;
        private MaterialProperty _NaHairSpec1Color;
        private MaterialProperty _NaHairSpec1Shift;
        private MaterialProperty _NaHairSpec1Width;
        private MaterialProperty _NaHairSpec1Strength;
        private MaterialProperty _NaHairUpperCut;
        private MaterialProperty _NaHairUpperCutOffset;
        private MaterialProperty _NaHairSpec2Color;
        private MaterialProperty _NaHairSpec2Shift;
        private MaterialProperty _NaHairSpec2Width;
        private MaterialProperty _NaHairSpec2Strength;
        private MaterialProperty _NaHairZigzagMode;
        private MaterialProperty _NaHairShiftTex;
        private MaterialProperty _NaHairUseShiftTex;
        private MaterialProperty _NaHairCelSharpness;
        private MaterialProperty _NaHairShiftScale;
        private MaterialProperty _NaHairShiftAmp;
        private MaterialProperty _NaHairUpLight;
        private MaterialProperty _NaHairShadowClamp;

        // 4. Stylized Custom GGX Specular Dispersion / Oil-Film (v2.5)
        private MaterialProperty _NaUseGGXSpec;
        private MaterialProperty _NaGGXRoughness;
        private MaterialProperty _NaGGXScale;
        private MaterialProperty _NaGGXFalloff;
        private MaterialProperty _NaGGXStrength;
        private MaterialProperty _NaGGXCoreColor;
        private MaterialProperty _NaGGXDispersion;
        private MaterialProperty _NaGGXHueShift;
        private MaterialProperty _NaGGXAlbedoTint;
        private MaterialProperty _NaGGXShadowClamp;
        private MaterialProperty _NaGGXUseSmoothMap;
        private MaterialProperty _NaUseIBL;
        private MaterialProperty _NaIBLStrength;
        private MaterialProperty _NaIBLRoughness;
        private MaterialProperty _NaIBLMetallic;
        private MaterialProperty _NaIBLUseLilMaps;

        // 5. Real-Time Global Illumination, Baked Light Probes & Real-Time Multi-Light (v2.0 + v3.0)
        private MaterialProperty _NaUseRealtimeGI;
        private MaterialProperty _NaWorldLightMatch;
        private MaterialProperty _NaDarkShadowLift;
        private MaterialProperty _NaGIStrength;
        private MaterialProperty _NaGIShadowBounce;
        private MaterialProperty _NaGIFaceCleanliness;
        private MaterialProperty _NaGIRimCoupling;
        private MaterialProperty _NaGIHairShadowCoupling;
        private MaterialProperty _NaUseLTCGI;
        private MaterialProperty _NaLTCGIDiffuseStr;
        private MaterialProperty _NaLTCGISpecStr;
        private MaterialProperty _NaLTCGIRoughness;
        private MaterialProperty _NaLTCGIUseMaps;
        private MaterialProperty _NaUseMultiLight;
        private MaterialProperty _NaAddLightMode;
        private MaterialProperty _NaAddLightThru;
        private MaterialProperty _NaAddLightStrength;
        private MaterialProperty _NaAddLightSoftness;
        private MaterialProperty _NaAddLightRim;
        private MaterialProperty _NaAddLightRimDepthMix;
        private MaterialProperty _NaAddLightRimWidth;
        private MaterialProperty _NaAddLightFalloff;
        private MaterialProperty _NaAddLightVertexPerPixel;
        private MaterialProperty _NaAddLightLimit;
        private MaterialProperty _NaAddLightFaceSoft;
        private MaterialProperty _NaAddLightShadowStr;
        private MaterialProperty _NaAddLightSSS;
        private MaterialProperty _NaAddLightSSSColor;
        private MaterialProperty _NaAddLightSpecScale;
        private MaterialProperty _NaBakedProbeBounce;

        // 6. Screen-Space Equal-Width Rim Light
        private MaterialProperty _NaUseSSRim;
        private MaterialProperty _NaSSRimColor;
        private MaterialProperty _NaSSRimWidth;
        private MaterialProperty _NaSSRimThreshold;
        private MaterialProperty _NaSSRimSoftness;
        private MaterialProperty _NaSSRimLightDirWeight;
        private MaterialProperty _NaSSRimFresnelMask;
        private MaterialProperty _NaSSRimShadowMask;
        private MaterialProperty _NaSSRimEnableLighting;
        private MaterialProperty _NaSSRimFallbackFresnel;

        // 7. Dual-Tier Soft Shadow, Decoupled Cast/Self-Shadow & Micro Contact Shadows (SSCS)
        private MaterialProperty _NaSoftShadowMode;
        private MaterialProperty _NaSoftShadowRadius;
        private MaterialProperty _NaSoftShadowPenumbra;
        private MaterialProperty _NaSoftShadowBias;
        private MaterialProperty _NaCastShadowRecv;
        private MaterialProperty _NaCastShadowTint;
        private MaterialProperty _NaCastShadowFaceSoft;
        private MaterialProperty _NaCastShadowFaceWarmth;
        private MaterialProperty _NaCastShadowSharpness;
        private MaterialProperty _NaCastShadowEdgeSSS;
        private MaterialProperty _NaCastShadowEdgeColor;
        private MaterialProperty _NaCastShadowSatPurify;
        private MaterialProperty _NaUseSSCS;
        private MaterialProperty _NaSSCSLength;
        private MaterialProperty _NaSSCSThickness;
        private MaterialProperty _NaSSCSStrength;
        private MaterialProperty _NaSSCSBias;
        private MaterialProperty _NaSSCSViewBias;
        private MaterialProperty _NaSSCSColor;

        // 8. World-Space Stencil Hair Cast Shadow
        private MaterialProperty _NaUseHairShadow;
        private MaterialProperty _NaHairShadowStencilRef;
        private MaterialProperty _NaHairShadowColor;
        private MaterialProperty _NaHairShadowOffset;
        private MaterialProperty _NaHairShadowLightFollow;
        private MaterialProperty _NaHairShadowDepthBias;
        private MaterialProperty _NaHairShadowCutoff;
        private MaterialProperty _NaHairShadowUpClamp;

        // 9. Stockings / Sheer Silk & SIGGRAPH 2017 Charlie Sheen Fabric Velvet (v4.3)
        private MaterialProperty _NaUseStockings;
        private MaterialProperty _NaStockingsBlend;
        private MaterialProperty _NaStockingsPower;
        private MaterialProperty _NaStockingsInsideColor;
        private MaterialProperty _NaStockingsOutsideColor;
        private MaterialProperty _NaStockingsSpecStr;
        private MaterialProperty _NaStockingsRoughness;
        private MaterialProperty _NaUseFabricSheen;
        private MaterialProperty _NaSheenStrength;
        private MaterialProperty _NaSheenRoughness;
        private MaterialProperty _NaSheenColor;

        // 10. Dual-Color Metal MatCap (v4.0)
        private MaterialProperty _NaUseMetalMatCap;
        private MaterialProperty _NaMetalUseTex;
        private MaterialProperty _NaMetalMatCapTex;
        private MaterialProperty _NaMetalUseMask;
        private MaterialProperty _NaMetalStrength;
        private MaterialProperty _NaMetalScale;
        private MaterialProperty _NaMetalLightColor;
        private MaterialProperty _NaMetalDarkColor;
        private MaterialProperty _NaMetalShadowColor;
        private MaterialProperty _NaMetalSpecPow;
        private MaterialProperty _NaMetalSpecMul;
        private MaterialProperty _NaMetalTopRange;
        private MaterialProperty _NaMetalTopColor;

        // 11. Per-Character GT Tonemapping (v4.0)
        private MaterialProperty _NaUseGTTonemap;
        private MaterialProperty _NaProtectHighlights;
        private MaterialProperty _NaBloomGuardLimit;
        private static readonly string[] TonemapModeLabels = { "关闭 (0)", "防爆护色·防 Bloom (1，推荐)", "电影感 GT Tonemap (2)" };
        private MaterialProperty _NaGTStrength;
        private MaterialProperty _NaGTLinearStart;
        private MaterialProperty _NaGTContrast;
        private MaterialProperty _NaGTSatProtect;

        private static readonly string[] RampModeLabels =
        {
            "关闭 (沿用原版 lilToon 阴影)",
            "程序化融合 Ramp (零贴图 · 推荐)",
            "自定义 1D Ramp 贴图"
        };

        private static readonly string[] HairNormalSourceLabels =
        {
            "自动 (优先 UV7 烘焙球面法线，无则平滑)",
            "强制 UV7 独立槽球形法线",
            "纯零烘焙平滑发丝流向",
            "模型原法线 (适配 Blender 法线传递)"
        };

        private static readonly string[] HairZigzagModeLabels =
        {
            "细梳丝滑发缕 (推荐)",
            "球面工整锯齿 (传统 M/W 折线)",
            "UV 发束锯齿 (按发片 UV 排布)",
            "自定义 Shift 灰度图"
        };

        private static readonly string[] SoftShadowModeLabels =
        {
            "关闭 (Off)",
            "省电档：旋转泊松/Vogel PCF (Eco)",
            "高画质档：轻量 Lite PCSS (High)"
        };

        protected override void LoadCustomProperties(MaterialProperty[] props, Material material)
        {
            isCustomShader = true;
            isShowRenderMode = true;
            ReplaceToCustomShaders();

            _NaRampMode             = FindProperty("_NaRampMode", props, false);
            _NaRampTex              = FindProperty("_NaRampTex", props, false);
            _NaRampBlend            = FindProperty("_NaRampBlend", props, false);
            _NaRampShift            = FindProperty("_NaRampShift", props, false);
            _NaRampSoftness         = FindProperty("_NaRampSoftness", props, false);
            _NaRampContrast         = FindProperty("_NaRampContrast", props, false);
            _NaRampShadowSat        = FindProperty("_NaRampShadowSat", props, false);
            _NaRampShadowTint       = FindProperty("_NaRampShadowTint", props, false);
            _NaRampTermColor        = FindProperty("_NaRampTermColor", props, false);
            _NaRampTermWidth        = FindProperty("_NaRampTermWidth", props, false);
            _NaRampTermStrength     = FindProperty("_NaRampTermStrength", props, false);
            _NaRampFaceProtect      = FindProperty("_NaRampFaceProtect", props, false);
            _NaRampGICoupling       = FindProperty("_NaRampGICoupling", props, false);

            _NaUseHeightGrad        = FindProperty("_NaUseHeightGrad", props, false);
            _NaHeightGradBottom     = FindProperty("_NaHeightGradBottom", props, false);
            _NaHeightGradTop        = FindProperty("_NaHeightGradTop", props, false);
            _NaHeightGradBottomColor= FindProperty("_NaHeightGradBottomColor", props, false);
            _NaHeightGradTopColor   = FindProperty("_NaHeightGradTopColor", props, false);
            _NaHeightGradStrength   = FindProperty("_NaHeightGradStrength", props, false);

            _NaUseSkinRimSSS        = FindProperty("_NaUseSkinRimSSS", props, false);
            _NaSkinRimSSSColor      = FindProperty("_NaSkinRimSSSColor", props, false);
            _NaSkinRimSSSStrength   = FindProperty("_NaSkinRimSSSStrength", props, false);
            _NaSkinRimSSSPower      = FindProperty("_NaSkinRimSSSPower", props, false);

            _NaUseColoredOutline    = FindProperty("_NaUseColoredOutline", props, false);
            _NaOutlineAlbedoTint    = FindProperty("_NaOutlineAlbedoTint", props, false);
            _NaOutlineDarken        = FindProperty("_NaOutlineDarken", props, false);
            _NaOutlineSatBoost      = FindProperty("_NaOutlineSatBoost", props, false);
            _NaOutlineLightResponse = FindProperty("_NaOutlineLightResponse", props, false);
            _NaOutlineLitColor      = FindProperty("_NaOutlineLitColor", props, false);
            _NaOutlineShadowColor   = FindProperty("_NaOutlineShadowColor", props, false);
            _NaOutlineDistFade      = FindProperty("_NaOutlineDistFade", props, false);
            _NaOutlineMultiLight    = FindProperty("_NaOutlineMultiLight", props, false);
            _NaOutlineMultiLightOffset = FindProperty("_NaOutlineMultiLightOffset", props, false);

            _NaUseHairSpec          = FindProperty("_NaUseHairSpec", props, false);
            _NaHairNormalSource     = FindProperty("_NaHairNormalSource", props, false);
            _NaHairLightFollow      = FindProperty("_NaHairLightFollow", props, false);
            _NaHairNormalSmooth     = FindProperty("_NaHairNormalSmooth", props, false);
            _NaHairTangentRotate    = FindProperty("_NaHairTangentRotate", props, false);
            _NaHairSpec1Color       = FindProperty("_NaHairSpec1Color", props, false);
            _NaHairSpec1Shift       = FindProperty("_NaHairSpec1Shift", props, false);
            _NaHairSpec1Width       = FindProperty("_NaHairSpec1Width", props, false);
            _NaHairSpec1Strength    = FindProperty("_NaHairSpec1Strength", props, false);
            _NaHairUpperCut         = FindProperty("_NaHairUpperCut", props, false);
            _NaHairUpperCutOffset   = FindProperty("_NaHairUpperCutOffset", props, false);
            _NaHairSpec2Color       = FindProperty("_NaHairSpec2Color", props, false);
            _NaHairSpec2Shift       = FindProperty("_NaHairSpec2Shift", props, false);
            _NaHairSpec2Width       = FindProperty("_NaHairSpec2Width", props, false);
            _NaHairSpec2Strength    = FindProperty("_NaHairSpec2Strength", props, false);
            _NaHairZigzagMode       = FindProperty("_NaHairZigzagMode", props, false);
            _NaHairShiftTex         = FindProperty("_NaHairShiftTex", props, false);
            _NaHairUseShiftTex      = FindProperty("_NaHairUseShiftTex", props, false);
            _NaHairCelSharpness     = FindProperty("_NaHairCelSharpness", props, false);
            _NaHairShiftScale       = FindProperty("_NaHairShiftScale", props, false);
            _NaHairShiftAmp         = FindProperty("_NaHairShiftAmp", props, false);
            _NaHairUpLight          = FindProperty("_NaHairUpLight", props, false);
            _NaHairShadowClamp      = FindProperty("_NaHairShadowClamp", props, false);

            _NaUseGGXSpec           = FindProperty("_NaUseGGXSpec", props, false);
            _NaGGXRoughness         = FindProperty("_NaGGXRoughness", props, false);
            _NaGGXScale             = FindProperty("_NaGGXScale", props, false);
            _NaGGXFalloff           = FindProperty("_NaGGXFalloff", props, false);
            _NaGGXStrength          = FindProperty("_NaGGXStrength", props, false);
            _NaGGXCoreColor         = FindProperty("_NaGGXCoreColor", props, false);
            _NaGGXDispersion        = FindProperty("_NaGGXDispersion", props, false);
            _NaGGXHueShift          = FindProperty("_NaGGXHueShift", props, false);
            _NaGGXAlbedoTint        = FindProperty("_NaGGXAlbedoTint", props, false);
            _NaGGXShadowClamp       = FindProperty("_NaGGXShadowClamp", props, false);
            _NaGGXUseSmoothMap      = FindProperty("_NaGGXUseSmoothMap", props, false);
            _NaUseIBL               = FindProperty("_NaUseIBL", props, false);
            _NaIBLStrength          = FindProperty("_NaIBLStrength", props, false);
            _NaIBLRoughness         = FindProperty("_NaIBLRoughness", props, false);
            _NaIBLMetallic          = FindProperty("_NaIBLMetallic", props, false);
            _NaIBLUseLilMaps        = FindProperty("_NaIBLUseLilMaps", props, false);

            _NaUseRealtimeGI        = FindProperty("_NaUseRealtimeGI", props, false);
            _NaWorldLightMatch      = FindProperty("_NaWorldLightMatch", props, false);
            _NaDarkShadowLift       = FindProperty("_NaDarkShadowLift", props, false);
            _NaGIStrength           = FindProperty("_NaGIStrength", props, false);
            _NaGIShadowBounce       = FindProperty("_NaGIShadowBounce", props, false);
            _NaGIFaceCleanliness    = FindProperty("_NaGIFaceCleanliness", props, false);
            _NaGIRimCoupling        = FindProperty("_NaGIRimCoupling", props, false);
            _NaGIHairShadowCoupling = FindProperty("_NaGIHairShadowCoupling", props, false);
            _NaUseLTCGI             = FindProperty("_NaUseLTCGI", props, false);
            _NaLTCGIDiffuseStr      = FindProperty("_NaLTCGIDiffuseStr", props, false);
            _NaLTCGISpecStr         = FindProperty("_NaLTCGISpecStr", props, false);
            _NaLTCGIRoughness       = FindProperty("_NaLTCGIRoughness", props, false);
            _NaLTCGIUseMaps         = FindProperty("_NaLTCGIUseMaps", props, false);
            _NaUseMultiLight        = FindProperty("_NaUseMultiLight", props, false);
            _NaAddLightMode         = FindProperty("_NaAddLightMode", props, false);
            _NaAddLightThru         = FindProperty("_NaAddLightThru", props, false);
            _NaAddLightStrength     = FindProperty("_NaAddLightStrength", props, false);
            _NaAddLightSoftness     = FindProperty("_NaAddLightSoftness", props, false);
            _NaAddLightRim          = FindProperty("_NaAddLightRim", props, false);
            _NaAddLightRimDepthMix  = FindProperty("_NaAddLightRimDepthMix", props, false);
            _NaAddLightRimWidth     = FindProperty("_NaAddLightRimWidth", props, false);
            _NaAddLightFalloff      = FindProperty("_NaAddLightFalloff", props, false);
            _NaAddLightVertexPerPixel = FindProperty("_NaAddLightVertexPerPixel", props, false);
            _NaAddLightLimit        = FindProperty("_NaAddLightLimit", props, false);
            _NaAddLightFaceSoft     = FindProperty("_NaAddLightFaceSoft", props, false);
            _NaAddLightShadowStr    = FindProperty("_NaAddLightShadowStr", props, false);
            _NaAddLightSSS          = FindProperty("_NaAddLightSSS", props, false);
            _NaAddLightSSSColor     = FindProperty("_NaAddLightSSSColor", props, false);
            _NaAddLightSpecScale    = FindProperty("_NaAddLightSpecScale", props, false);
            _NaBakedProbeBounce     = FindProperty("_NaBakedProbeBounce", props, false);

            _NaUseSSRim             = FindProperty("_NaUseSSRim", props, false);
            _NaSSRimColor           = FindProperty("_NaSSRimColor", props, false);
            _NaSSRimWidth           = FindProperty("_NaSSRimWidth", props, false);
            _NaSSRimThreshold       = FindProperty("_NaSSRimThreshold", props, false);
            _NaSSRimSoftness        = FindProperty("_NaSSRimSoftness", props, false);
            _NaSSRimLightDirWeight  = FindProperty("_NaSSRimLightDirWeight", props, false);
            _NaSSRimFresnelMask     = FindProperty("_NaSSRimFresnelMask", props, false);
            _NaSSRimShadowMask      = FindProperty("_NaSSRimShadowMask", props, false);
            _NaSSRimEnableLighting  = FindProperty("_NaSSRimEnableLighting", props, false);
            _NaSSRimFallbackFresnel = FindProperty("_NaSSRimFallbackFresnel", props, false);

            _NaSoftShadowMode       = FindProperty("_NaSoftShadowMode", props, false);
            _NaSoftShadowRadius     = FindProperty("_NaSoftShadowRadius", props, false);
            _NaSoftShadowPenumbra   = FindProperty("_NaSoftShadowPenumbra", props, false);
            _NaSoftShadowBias       = FindProperty("_NaSoftShadowBias", props, false);
            _NaCastShadowRecv       = FindProperty("_NaCastShadowRecv", props, false);
            _NaCastShadowTint       = FindProperty("_NaCastShadowTint", props, false);
            _NaCastShadowFaceSoft   = FindProperty("_NaCastShadowFaceSoft", props, false);
            _NaCastShadowFaceWarmth = FindProperty("_NaCastShadowFaceWarmth", props, false);
            _NaCastShadowSharpness  = FindProperty("_NaCastShadowSharpness", props, false);
            _NaCastShadowEdgeSSS    = FindProperty("_NaCastShadowEdgeSSS", props, false);
            _NaCastShadowEdgeColor  = FindProperty("_NaCastShadowEdgeColor", props, false);
            _NaCastShadowSatPurify  = FindProperty("_NaCastShadowSatPurify", props, false);

            _NaUseSSCS              = FindProperty("_NaUseSSCS", props, false);
            _NaSSCSLength           = FindProperty("_NaSSCSLength", props, false);
            _NaSSCSThickness        = FindProperty("_NaSSCSThickness", props, false);
            _NaSSCSStrength         = FindProperty("_NaSSCSStrength", props, false);
            _NaSSCSBias             = FindProperty("_NaSSCSBias", props, false);
            _NaSSCSViewBias         = FindProperty("_NaSSCSViewBias", props, false);
            _NaSSCSColor            = FindProperty("_NaSSCSColor", props, false);

            _NaUseHairShadow        = FindProperty("_NaUseHairShadow", props, false);
            _NaHairShadowStencilRef = FindProperty("_NaHairShadowStencilRef", props, false);
            _NaHairShadowColor      = FindProperty("_NaHairShadowColor", props, false);
            _NaHairShadowOffset     = FindProperty("_NaHairShadowOffset", props, false);
            _NaHairShadowLightFollow= FindProperty("_NaHairShadowLightFollow", props, false);
            _NaHairShadowDepthBias  = FindProperty("_NaHairShadowDepthBias", props, false);
            _NaHairShadowCutoff     = FindProperty("_NaHairShadowCutoff", props, false);
            _NaHairShadowUpClamp    = FindProperty("_NaHairShadowUpClamp", props, false);

            _NaUseStockings         = FindProperty("_NaUseStockings", props, false);
            _NaStockingsBlend       = FindProperty("_NaStockingsBlend", props, false);
            _NaStockingsPower       = FindProperty("_NaStockingsPower", props, false);
            _NaStockingsInsideColor = FindProperty("_NaStockingsInsideColor", props, false);
            _NaStockingsOutsideColor= FindProperty("_NaStockingsOutsideColor", props, false);
            _NaStockingsSpecStr     = FindProperty("_NaStockingsSpecStr", props, false);
            _NaStockingsRoughness   = FindProperty("_NaStockingsRoughness", props, false);
            _NaUseFabricSheen       = FindProperty("_NaUseFabricSheen", props, false);
            _NaSheenStrength        = FindProperty("_NaSheenStrength", props, false);
            _NaSheenRoughness       = FindProperty("_NaSheenRoughness", props, false);
            _NaSheenColor           = FindProperty("_NaSheenColor", props, false);

            _NaUseMetalMatCap       = FindProperty("_NaUseMetalMatCap", props, false);
            _NaMetalUseTex          = FindProperty("_NaMetalUseTex", props, false);
            _NaMetalMatCapTex       = FindProperty("_NaMetalMatCapTex", props, false);
            _NaMetalUseMask         = FindProperty("_NaMetalUseMask", props, false);
            _NaMetalStrength        = FindProperty("_NaMetalStrength", props, false);
            _NaMetalScale           = FindProperty("_NaMetalScale", props, false);
            _NaMetalLightColor      = FindProperty("_NaMetalLightColor", props, false);
            _NaMetalDarkColor       = FindProperty("_NaMetalDarkColor", props, false);
            _NaMetalShadowColor     = FindProperty("_NaMetalShadowColor", props, false);
            _NaMetalSpecPow         = FindProperty("_NaMetalSpecPow", props, false);
            _NaMetalSpecMul         = FindProperty("_NaMetalSpecMul", props, false);
            _NaMetalTopRange        = FindProperty("_NaMetalTopRange", props, false);
            _NaMetalTopColor        = FindProperty("_NaMetalTopColor", props, false);

            _NaUseGTTonemap         = FindProperty("_NaUseGTTonemap", props, false);
            _NaProtectHighlights    = FindProperty("_NaProtectHighlights", props, false);
            _NaBloomGuardLimit      = FindProperty("_NaBloomGuardLimit", props, false);
            _NaGTStrength           = FindProperty("_NaGTStrength", props, false);
            _NaGTLinearStart        = FindProperty("_NaGTLinearStart", props, false);
            _NaGTContrast           = FindProperty("_NaGTContrast", props, false);
            _NaGTSatProtect         = FindProperty("_NaGTSatProtect", props, false);
        }

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] props)
        {
            var targets = materialEditor != null ? materialEditor.targets : null;
            int count = targets != null ? targets.Length : 0;
            Shader[] preShaders = count > 0 ? new Shader[count] : null;
            bool[] preSyncedAdd = count > 0 ? new bool[count] : null;
            for (int i = 0; i < count; i++)
            {
                if (targets[i] is Material m && m != null && m.shader != null && m.shader.name.Contains(ShaderNameRoot))
                {
                    preShaders[i] = m.shader;
                    bool mlOn = m.HasProperty("_NaUseMultiLight") && m.GetFloat("_NaUseMultiLight") > 0.5f;
                    bool faAdd = !m.HasProperty("_BlendOpFA") || m.GetFloat("_BlendOpFA") < 0.5f;
                    bool olAdd = !m.shader.name.Contains("Outline") || !m.HasProperty("_OutlineBlendOpFA") || m.GetFloat("_OutlineBlendOpFA") < 0.5f;
                    preSyncedAdd[i] = mlOn && faAdd && olAdd;
                }
            }

            base.OnGUI(materialEditor, props);

            for (int i = 0; i < count; i++)
            {
                if (preShaders[i] == null || !(targets[i] is Material m) || m == null || m.shader == null) continue;
                bool shaderChanged = m.shader != preShaders[i];
                if (!m.shader.name.Contains(ShaderNameRoot))
                {
                    if (shaderChanged)
                    {
                        Debug.LogWarning($"[NaToon] 材质「{m.name}」已切换为非 NaToon 着色器（{m.shader.name}）。NaToon 仅扩展 10 种基础/描边渲染模式，Fur / Gem / Refraction / Lite / Multi 等高级模式由原版 lilToon 处理。");
                    }
                    continue;
                }

                // Preserve NaToon Multi-Light Add blend ops whenever stock lilToon SetupMaterialWithRenderingMode / Preset resets _BlendOpFA to Max(4)
                // (without overwriting the user's custom _VertexLightStrength, and skipping OnePassTransparent which has no ForwardAdd pass!)
                bool mlOnNow = m.HasProperty("_NaUseMultiLight") && m.GetFloat("_NaUseMultiLight") > 0.5f;
                if (mlOnNow && !m.shader.name.Contains("OnePassTransparent") && (preSyncedAdd[i] || shaderChanged))
                {
                    bool changedBlend = false;
                    if (m.HasProperty("_BlendOpFA") && m.GetFloat("_BlendOpFA") >= 0.5f)
                    {
                        m.SetFloat("_BlendOpFA", 0f);
                        if (m.HasProperty("_SrcBlendFA")) m.SetFloat("_SrcBlendFA", 1f);
                        if (m.HasProperty("_DstBlendFA")) m.SetFloat("_DstBlendFA", 1f);
                        changedBlend = true;
                    }
                    if (m.shader.name.Contains("Outline") && m.HasProperty("_OutlineBlendOpFA") && m.GetFloat("_OutlineBlendOpFA") >= 0.5f)
                    {
                        m.SetFloat("_OutlineBlendOpFA", 0f);
                        if (m.HasProperty("_OutlineSrcBlendFA")) m.SetFloat("_OutlineSrcBlendFA", 1f);
                        if (m.HasProperty("_OutlineDstBlendFA")) m.SetFloat("_OutlineDstBlendFA", 1f);
                        changedBlend = true;
                    }
                    if (changedBlend) EditorUtility.SetDirty(m);
                }
            }
        }

        protected override void ReplaceToCustomShaders()
        {
            lts     = Shader.Find(ShaderNameRoot);
            ltsc    = Shader.Find("Hidden/" + ShaderNameRoot + "/Cutout");
            ltst    = Shader.Find("Hidden/" + ShaderNameRoot + "/Transparent");
            ltsot   = Shader.Find("Hidden/" + ShaderNameRoot + "/OnePassTransparent");
            ltstt   = Shader.Find("Hidden/" + ShaderNameRoot + "/TwoPassTransparent");

            ltso    = Shader.Find("Hidden/" + ShaderNameRoot + "/OpaqueOutline");
            ltsco   = Shader.Find("Hidden/" + ShaderNameRoot + "/CutoutOutline");
            ltsto   = Shader.Find("Hidden/" + ShaderNameRoot + "/TransparentOutline");
            ltsoto  = Shader.Find("Hidden/" + ShaderNameRoot + "/OnePassTransparentOutline");
            ltstto  = Shader.Find("Hidden/" + ShaderNameRoot + "/TwoPassTransparentOutline");
        }

        protected override void DrawCustomProperties(Material material)
        {
            EditorGUILayout.Space(4);
            NaToonMaterialRole detectedRole = NaToonStylePresets.DetectRole(material);

            // Compact 3-line top toolbar (no outer nested foldout — flat lilToon-style sections directly below!)
            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentBrand);
            EditorGUILayout.BeginHorizontal();
            bool roleMixed = false;
            ForEachTargetMaterial(material, m =>
            {
                if (m != null && NaToonStylePresets.DetectRole(m) != detectedRole) roleMixed = true;
            });
            bool prevRoleMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = roleMixed;
            EditorGUI.BeginChangeCheck();
            int nextRoleIdx = EditorGUILayout.Popup("NaToon 部位", (int)detectedRole, NaToonStylePresets.RoleDisplayNames);
            EditorGUI.showMixedValue = prevRoleMixed;
            if (EditorGUI.EndChangeCheck())
            {
                ForEachTargetMaterial(material, m => NaToonStylePresets.SetRoleOverride(m, (NaToonMaterialRole)nextRoleIdx, recordUndo: true));
            }
            if (GUILayout.Button("NaToon", GUILayout.Width(58f), GUILayout.Height(18f)))
            {
                NaToonAcceptanceWindow.OpenWindow();
            }
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(2);
            if (roleMixed || detectedRole == NaToonMaterialRole.Eye || detectedRole == NaToonMaterialRole.Face)
            {
                if (GUILayout.Button(new GUIContent("保护眼睛高光", "只处理眼睛和脸部。恢复作者开启的边缘光，眼睛同时关闭防爆、附加阴影和材质特效。可撤销。"), EditorStyles.miniButton))
                    ForEachTargetMaterial(material, m => NaToonStylePresets.ProtectEyeHighlights(m));
            }
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("风格", GUILayout.Width(30f));
            if (GUILayout.Button("自然均衡", EditorStyles.miniButtonLeft, GUILayout.Height(19f)))
                ForEachTargetMaterial(material, m => NaToonStylePresets.ApplyStylePresetPreservingUserModes(m, NaToonStylePresetId.Balanced));
            if (GUILayout.Button("暖调柔透", EditorStyles.miniButtonMid, GUILayout.Height(19f)))
                ForEachTargetMaterial(material, m => NaToonStylePresets.ApplyStylePresetPreservingUserModes(m, NaToonStylePresetId.WarmSoft));
            if (GUILayout.Button("清透高亮", EditorStyles.miniButtonMid, GUILayout.Height(19f)))
                ForEachTargetMaterial(material, m => NaToonStylePresets.ApplyStylePresetPreservingUserModes(m, NaToonStylePresetId.BrightCrisp));
            if (GUILayout.Button("冷峻锐利", EditorStyles.miniButtonRight, GUILayout.Height(19f)))
                ForEachTargetMaterial(material, m => NaToonStylePresets.ApplyStylePresetPreservingUserModes(m, NaToonStylePresetId.CoolSharp));
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(2);
            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("光影", GUILayout.Width(30f));
            if (GUILayout.Button("高画质", EditorStyles.miniButtonLeft, GUILayout.Height(19f))) ForEachTargetMaterial(material, m => ApplyCoreLightingPreset(m, eco: false));
            if (GUILayout.Button("省电档", EditorStyles.miniButtonMid, GUILayout.Height(19f))) ForEachTargetMaterial(material, m => ApplyCoreLightingPreset(m, eco: true));
            if (GUILayout.Button("关闭特效", EditorStyles.miniButtonMid, GUILayout.Height(19f))) ForEachTargetMaterial(material, m => NaToonStylePresets.DisableAllNaToonFeatures(m));
            if (GUILayout.Button(new GUIContent("定位原件", "在 Project 中定位当前材质的 lilToon 原件，以便对照设置。"), EditorStyles.miniButtonRight, GUILayout.Height(19f)))
            {
                var source = NaToonAvatarTool.FindOriginalMaterial(material);
                if (source != null) EditorGUIUtility.PingObject(source);
                else Debug.LogWarning("[NaToon] 找不到对应的 lilToon 源材质。请检查源文件是否仍在工程中。", material);
            }
            EditorGUILayout.EndHorizontal();
            NaToonEditorUI.EndCard();

            // Flat 1-level sections exposing ALL NaToon parameters directly (matches native lilToon ergonomics!)
            DrawRealtimeGISection(material);
            DrawRampSection();
            DrawSoftShadowSection();
            DrawSSRimSection();
            DrawColoredOutlineSection(material);
            DrawHairKajiyaKaySection();
            DrawHairCastShadowSection(material);
            DrawGGXSection();
            DrawStockingsSection();
            DrawMetalMatCapSection();
            DrawGTTonemapSection();
        }

        private void DrawRampSection()
        {
            bool anyOn = (_NaRampMode != null && _NaRampMode.floatValue > 0.5f)
                      || (_NaUseSkinRimSSS != null && _NaUseSkinRimSSS.floatValue > 0.5f);
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldRamp, "阴影色带 (Ramp) & 渐变", NaToonEditorUI.AccentRamp, anyOn)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentRamp);
            if (_NaRampMode != null)
            {
                int prevMode = Mathf.Clamp((int)_NaRampMode.floatValue, 0, 2);
                bool prevMixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = _NaRampMode.hasMixedValue;
                EditorGUI.BeginChangeCheck();
                int nextMode = EditorGUILayout.Popup("Shadow Ramp 模式", prevMode, RampModeLabels);
                EditorGUI.showMixedValue = prevMixed;
                if (EditorGUI.EndChangeCheck()) _NaRampMode.floatValue = nextMode;

                if (prevMode > 0)
                {
                    // Live 1:1 Procedural Ramp Preview Bar!
                    if (prevMode == 1 && _NaRampShift != null && _NaRampSoftness != null && _NaRampContrast != null &&
                        _NaRampShadowTint != null && _NaRampTermColor != null && _NaRampTermWidth != null &&
                        _NaRampTermStrength != null && _NaRampFaceProtect != null)
                    {
                        NaToonStylePresets.UpdateRampPreviewTexture(
                            ref s_InspectorRampPreviewTex,
                            _NaRampShift.floatValue,
                            _NaRampSoftness.floatValue,
                            _NaRampContrast.floatValue,
                            _NaRampShadowTint.colorValue,
                            _NaRampTermColor.colorValue,
                            _NaRampTermWidth.floatValue,
                            _NaRampTermStrength.floatValue,
                            _NaRampFaceProtect.floatValue);

                        Rect previewRect = GUILayoutUtility.GetRect(10f, 26f, GUILayout.ExpandWidth(true));
                        EditorGUI.DrawPreviewTexture(previewRect, s_InspectorRampPreviewTex, null, ScaleMode.StretchToFill);
                        EditorGUI.DrawRect(new Rect(previewRect.x, previewRect.y, previewRect.width, 1f), new Color(0, 0, 0, 0.45f));
                        EditorGUI.DrawRect(new Rect(previewRect.x, previewRect.yMax - 1f, previewRect.width, 1f), new Color(0, 0, 0, 0.45f));
                        EditorGUILayout.LabelField("▲ 实时色带预览（左=暗部 / 黄标=明暗分界 / 右=亮面；上排=暖肤预览 / 下排=纯倍率）", EditorStyles.miniLabel);
                    }
                    else if (prevMode == 2 && _NaRampTex != null)
                    {
                        m_MaterialEditor.TexturePropertySingleLine(new GUIContent("自定义 1D Ramp 贴图"), _NaRampTex);
                    }

                    EditorGUI.indentLevel++;
                    DrawProp(_NaRampBlend, "Ramp 混合权重");
                    DrawProp(_NaRampContrast, "明暗对比 / 暗部压深");
                    DrawProp(_NaRampShift, "明暗分界偏移");
                    DrawProp(_NaRampSoftness, "交界软硬 (小=硬切 / 大=柔和)");
                    DrawProp(_NaRampShadowSat, "暗部饱和度提纯 (防发灰)");
                    DrawProp(_NaRampShadowTint, "暗部冷暖色调");
                    if (prevMode == 1)
                    {
                        DrawProp(_NaRampTermColor, "交界线色散暖边色");
                        DrawProp(_NaRampTermWidth, "交界线色散宽度");
                        DrawProp(_NaRampTermStrength, "交界线色散强度");
                    }
                    DrawProp(_NaRampFaceProtect, "脸部洁净保护 (防低模颊纹)");
                    DrawProp(_NaRampGICoupling, "联动 NaGI 自动切冷暖 Ramp");
                    EditorGUI.indentLevel--;
                }
            }

            EditorGUILayout.Space(3);
            if (_NaUseHeightGrad != null)
            {
                if (DrawToggle(_NaUseHeightGrad, "开启角色上下三段视觉渐变 (顶亮底沉)"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaHeightGradStrength, "渐变强度");
                    DrawProp(_NaHeightGradBottom, "脚底高度起点 Y (米)");
                    DrawProp(_NaHeightGradTop, "头顶高度终点 Y (米)");
                    DrawProp(_NaHeightGradBottomColor, "脚部压沉色调");
                    DrawProp(_NaHeightGradTopColor, "上部提亮色调");
                    EditorGUI.indentLevel--;
                }
            }

            EditorGUILayout.Space(3);
            if (_NaUseSkinRimSSS != null)
            {
                if (DrawToggle(_NaUseSkinRimSSS, "开启皮肤 1-NoV 视角边缘柔透红 (无颊纹)"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaSkinRimSSSColor, "透红血色色调");
                    DrawProp(_NaSkinRimSSSStrength, "透红强度");
                    DrawProp(_NaSkinRimSSSPower, "边缘收窄锐度 (Power)");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawColoredOutlineSection(Material material)
        {
            bool olOn = _NaUseColoredOutline != null && _NaUseColoredOutline.floatValue > 0.5f;
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldOutline, "彩色描边", NaToonEditorUI.AccentRamp, olOn)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentRamp);
            if (_NaUseColoredOutline != null)
            {
                bool anyMissingOutlineShader = false;
                ForEachTargetMaterial(material, m =>
                {
                    if (m != null && m.shader != null && !m.shader.name.Contains("Outline"))
                        anyMissingOutlineShader = true;
                });
                bool showOutline = DrawToggle(_NaUseColoredOutline, "开启受光彩色描边 (需使用带描边渲染模式)");
                if (showOutline && anyMissingOutlineShader)
                {
                    EditorGUILayout.HelpBox("当前材质使用的是无描边版着色器，描边滑条暂时看不到效果。点击下方按钮即可无损切到对应的带描边 Shader。", MessageType.Warning);
                    if (GUILayout.Button("一键切换为带描边 Shader (保留所有参数)"))
                    {
                        ForEachTargetMaterial(material, m => NaToonStylePresets.SwitchToOutlineShader(m, recordUndo: true));
                    }
                }
                if (showOutline)
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaOutlineAlbedoTint, "原图底色自动染色比例");
                    DrawProp(_NaOutlineDarken, "线条压暗系数");
                    DrawProp(_NaOutlineSatBoost, "线条饱和度提纯");
                    DrawProp(_NaOutlineLightResponse, "受光响应强度 (亮浅暗深)");
                    DrawProp(_NaOutlineLitColor, "受光侧提亮暖调");
                    DrawProp(_NaOutlineShadowColor, "背光侧压深冷调");
                    DrawProp(_NaOutlineDistFade, "远距防糊黑块柔化");
                    DrawProp(_NaOutlineMultiLight, "多光源迎光侧点亮描边强度");
                    DrawProp(_NaOutlineMultiLightOffset, "多光源描边迎光触发范围");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawHairKajiyaKaySection()
        {
            bool hairOn = _NaUseHairSpec != null && _NaUseHairSpec.floatValue > 0.5f;
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldHairSpec, "头发高光 (Kajiya-Kay)", NaToonEditorUI.AccentHair, hairOn)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentHair);
            if (_NaUseHairSpec != null)
            {
                if (DrawToggle(_NaUseHairSpec, "开启头发 Kajiya-Kay 双层天使环 (仅头发材质)"))
                {
                    if (_NaHairNormalSource != null)
                    {
                        int src = Mathf.Clamp((int)_NaHairNormalSource.floatValue, 0, 3);
                        bool prevSrcMixed = EditorGUI.showMixedValue;
                        EditorGUI.showMixedValue = _NaHairNormalSource.hasMixedValue;
                        EditorGUI.BeginChangeCheck();
                        src = EditorGUILayout.Popup("法线来源槽位", src, HairNormalSourceLabels);
                        EditorGUI.showMixedValue = prevSrcMixed;
                        if (EditorGUI.EndChangeCheck()) _NaHairNormalSource.floatValue = src;
                    }
                    if (GUILayout.Button("打开头发球形法线烘焙工具 (写入独立 UV7 槽)"))
                    {
                        NaToonHairNormalBaker.OpenWindow();
                    }

                    EditorGUI.indentLevel++;
                    DrawProp(_NaHairLightFollow, "主光方向跟随 (0=视角头顶锁定)");
                    DrawProp(_NaHairNormalSmooth, "球面流向平滑度 (越高越整齐)");
                    DrawProp(_NaHairTangentRotate, "锯齿环水平相位微调 (度)");
                    DrawProp(_NaHairSpec1Color, "主天使环颜色 (R层 HDR)");
                    DrawProp(_NaHairSpec1Strength, "主天使环强度");
                    DrawProp(_NaHairSpec1Shift, "主天使环上下偏移");
                    DrawProp(_NaHairSpec1Width, "主天使环带宽");
                    DrawProp(_NaHairUpperCut, "发环上沿硬切锐度");
                    DrawProp(_NaHairUpperCutOffset, "上沿硬切位置");
                    DrawProp(_NaHairCelSharpness, "边缘锐度 (0=丝滑手绘 / 1=硬边赛璐璐)");
                    DrawProp(_NaHairSpec2Color, "次级柔光带颜色 (TRT层 HDR)");
                    DrawProp(_NaHairSpec2Strength, "次级柔光带强度");
                    DrawProp(_NaHairSpec2Shift, "次级柔光带偏移");
                    DrawProp(_NaHairSpec2Width, "次级柔光带宽");
                    int prevZMode = _NaHairZigzagMode != null ? Mathf.Clamp((int)_NaHairZigzagMode.floatValue, 0, 3) : 0;
                    if (_NaHairUseShiftTex != null && _NaHairUseShiftTex.floatValue > 0.5f) prevZMode = 3;
                    bool prevZMixed = EditorGUI.showMixedValue;
                    EditorGUI.showMixedValue = (_NaHairZigzagMode != null && _NaHairZigzagMode.hasMixedValue) ||
                                               (_NaHairUseShiftTex != null && _NaHairUseShiftTex.hasMixedValue);
                    EditorGUI.BeginChangeCheck();
                    int nextZMode = EditorGUILayout.Popup("天使环形态模式", prevZMode, HairZigzagModeLabels);
                    EditorGUI.showMixedValue = prevZMixed;
                    if (EditorGUI.EndChangeCheck())
                    {
                        if (_NaHairZigzagMode != null) _NaHairZigzagMode.floatValue = nextZMode;
                        if (_NaHairUseShiftTex != null) _NaHairUseShiftTex.floatValue = nextZMode == 3 ? 1f : 0f;
                    }
                    if (prevZMode == 3 && _NaHairShiftTex != null)
                    {
                        m_MaterialEditor.TexturePropertySingleLine(new GUIContent("自定义 Shift 噪波图"), _NaHairShiftTex);
                        NaToonStylePresets.DrawShiftTexLinearWarning(_NaHairShiftTex.textureValue);
                    }
                    else
                    {
                        DrawProp(_NaHairShiftScale, prevZMode <= 1 ? "发束/锯齿疏密度 (整圈)" : "UV 发束锯齿密度");
                    }
                    DrawProp(_NaHairShiftAmp, "发束起伏幅度 (小=丝滑 / 大=锐齿)");
                    DrawProp(_NaHairUpLight, "头顶柔光补光 (防背光死黑)");
                    DrawProp(_NaHairShadowClamp, "暗部天使环保留度");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawGGXSection()
        {
            bool ggxOn = _NaUseGGXSpec != null && _NaUseGGXSpec.floatValue > 0.5f;
            bool iblOn = _NaUseIBL != null && _NaUseIBL.floatValue > 0.5f;
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldGGX, "GGX 高光 & 场景环境微反射 (IBL)", NaToonEditorUI.AccentSpec, ggxOn || iblOn)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentSpec);
            if (_NaUseGGXSpec != null)
            {
                if (DrawToggle(_NaUseGGXSpec, "开启风格化 GGX 高光色散"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaGGXStrength, "高光总强度");
                    DrawProp(_NaGGXRoughness, "粗糙度 (小=金属漆皮 / 大=丝缎)");
                    DrawProp(_NaGGXScale, "高光缩放 (HighlightScale)");
                    DrawProp(_NaGGXFalloff, "边缘锐化幂次 (FalloffPower)");
                    DrawProp(_NaGGXCoreColor, "高光核心色 (HDR)");
                    DrawProp(_NaGGXDispersion, "边缘色散 / 油膜彩边强度");
                    DrawProp(_NaGGXHueShift, "油膜色相偏移");
                    DrawProp(_NaGGXAlbedoTint, "金属/原图底色染色比例");
                    DrawProp(_NaGGXShadowClamp, "暗部高光残留上限 (防脏)");
                    DrawProp(_NaGGXUseSmoothMap, "叠加原版 Smoothness 贴图权重");
                    EditorGUI.indentLevel--;
                }
            }
            if (_NaUseIBL != null)
            {
                EditorGUILayout.Space(3);
                if (DrawToggle(_NaUseIBL, "开启场景 IBL 环境微反射 (黑衣/皮革轮廓)"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaIBLStrength, "环境反射强度");
                    DrawProp(_NaIBLRoughness, "反射粗糙度 (小=镜面 / 大=哑光布料)");
                    DrawProp(_NaIBLMetallic, "金属度 (0=非金属菲涅尔 / 1=金属着色)");
                    DrawProp(_NaIBLUseLilMaps, "联动原版 Metallic / Smoothness 贴图");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawRealtimeGISection(Material material)
        {
            bool mlOrGiOn = (_NaUseMultiLight != null && _NaUseMultiLight.floatValue > 0.5f)
                         || (_NaUseRealtimeGI != null && _NaUseRealtimeGI.floatValue > 0.5f);
            string mlBadge = (_NaUseMultiLight != null && _NaUseMultiLight.floatValue > 0.5f)
                ? ((_NaAddLightMode != null && _NaAddLightMode.floatValue > 0.5f) ? "无影通透" : "实体受影")
                : (mlOrGiOn ? "仅 GI" : "已关闭");
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldGI, "多光源 & 环境光 GI", NaToonEditorUI.AccentLight, mlOrGiOn, mlBadge)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentLight);
            if (_NaUseMultiLight != null)
            {
                bool anyNoForwardAdd = false;
                bool mlFlagOn = _NaUseMultiLight.floatValue > 0.5f;
                bool mlBlendSynced = true;
                ForEachTargetMaterial(material, m =>
                {
                    if (m == null || m.shader == null) return;
                    string sName = m.shader.name;
                    if (sName.Contains("OnePassTransparent"))
                    {
                        anyNoForwardAdd = true;
                        return;
                    }
                    if (!m.HasProperty("_NaUseMultiLight") || m.GetFloat("_NaUseMultiLight") <= 0.5f) return;
                    if (m.HasProperty("_BlendOpFA") && m.GetFloat("_BlendOpFA") >= 0.5f) mlBlendSynced = false;
                    if (sName.Contains("Outline") && m.HasProperty("_OutlineBlendOpFA") && m.GetFloat("_OutlineBlendOpFA") >= 0.5f) mlBlendSynced = false;
                });

                bool mlOn = mlFlagOn && mlBlendSynced;
                bool prevMlMixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = _NaUseMultiLight.hasMixedValue;
                EditorGUI.BeginChangeCheck();
                mlOn = EditorGUILayout.Toggle("开启实时点光/聚光多光源互动 (Add 柔叠加)", mlOn);
                EditorGUI.showMixedValue = prevMlMixed;
                if (EditorGUI.EndChangeCheck())
                {
                    ForEachTargetMaterial(material, m => NaToonStylePresets.ApplyMultiLightBlendMode(m, mlOn, recordUndo: true));
                }

                if (mlFlagOn && !mlBlendSynced)
                {
                    EditorGUILayout.HelpBox("当前材质的 ForwardAdd 混合模式仍为原版 Max（常见于右键新建材质），多光源柔叠加尚未完全生效。点击下方按钮一键同步即可。", MessageType.Warning);
                    if (GUILayout.Button("一键同步多光源 Add 混合状态"))
                    {
                        ForEachTargetMaterial(material, m =>
                        {
                            if (m != null && m.HasProperty("_NaUseMultiLight") && m.GetFloat("_NaUseMultiLight") > 0.5f)
                                NaToonStylePresets.ApplyMultiLightBlendMode(m, true, recordUndo: true);
                        });
                    }
                }

                if (anyNoForwardAdd)
                {
                    EditorGUILayout.HelpBox("提示：当前为 OnePass 半透明着色器（lilToon 原生无 ForwardAdd 通道），多光源由 4 盏非重要点光源逐像素引擎与 Light Volumes GI 提供；如需完整 ForwardAdd 局部光阴影，请使用 Opaque / Cutout / Transparent / TwoPassTransparent。", MessageType.Info);
                }

                if (mlFlagOn)
                {
                    EditorGUI.indentLevel++;
                    bool isTranslucent = _NaAddLightMode != null && _NaAddLightMode.floatValue > 0.5f;
                    if (_NaAddLightMode != null)
                    {
                        int displayMode = _NaAddLightMode.hasMixedValue ? -1 : (isTranslucent ? 1 : 0);
                        int nextMode = NaToonEditorUI.DrawSegmentedTabs(displayMode, new[] { "实体受影模式", "无影立体通透" }, NaToonEditorUI.AccentLight, 22f);
                        if (nextMode >= 0 && nextMode != displayMode) _NaAddLightMode.floatValue = nextMode;
                    }
                    if (isTranslucent)
                    {
                        DrawProp(_NaAddLightThru, "逆光次表面透射光晕 (0=纯无影立体 / 0.4=清透边缘)");
                    }
                    DrawProp(_NaAddLightStrength, "点光/聚光响应强度");
                    DrawProp(_NaAddLightSoftness, "受光柔和度 (0=动漫切边 / 1=丝滑柔光)");
                    DrawProp(_NaAddLightRim, "点光源轮廓边缘光强度");
                    DrawProp(_NaAddLightRimDepthMix, "边缘光风格 (0=菲涅尔 / 1=深度等宽彩边)");
                    DrawProp(_NaAddLightRimWidth, "深度等宽彩边像素宽度 (px)");
                    DrawProp(_NaAddLightFalloff, "距离衰减聚焦度 (0=默认 / 1=舞台聚光)");
                    bool perPxVL = DrawToggle(_NaAddLightVertexPerPixel, "4 盏非重要点光源逐像素方向化 (VRChat 零开销)");
                    if (material != null && material.HasProperty("_VertexLightStrength"))
                    {
                        string vlLabel = perPxVL ? "4 盏非重要点光源独立强度" : "原版顶点点光源补光 (_VertexLightStrength)";
                        float curVL = material.GetFloat("_VertexLightStrength");
                        bool vlMixed = false;
                        ForEachTargetMaterial(material, m =>
                        {
                            if (m != null && m.HasProperty("_VertexLightStrength") && Mathf.Abs(m.GetFloat("_VertexLightStrength") - curVL) > 1e-5f)
                                vlMixed = true;
                        });
                        bool prevVlMixed = EditorGUI.showMixedValue;
                        EditorGUI.showMixedValue = vlMixed;
                        EditorGUI.BeginChangeCheck();
                        float nextVL = EditorGUILayout.Slider(vlLabel, curVL, 0f, 1.0f);
                        EditorGUI.showMixedValue = prevVlMixed;
                        if (EditorGUI.EndChangeCheck())
                        {
                            ForEachTargetMaterial(material, m =>
                            {
                                if (m == null || !m.HasProperty("_VertexLightStrength")) return;
                                Undo.RecordObject(m, "Edit Vertex Light Strength");
                                m.SetFloat("_VertexLightStrength", nextVL);
                                EditorUtility.SetDirty(m);
                            });
                        }
                    }
                    DrawProp(_NaAddLightLimit, "多灯防爆白上限 (Soft-Knee)");
                    DrawProp(_NaAddLightFaceSoft, "脸部点光防颊纹柔化");
                    if (!isTranslucent)
                    {
                        DrawProp(_NaAddLightShadowStr, "局部光投射阴影强度 (点/聚光灯)");
                    }
                    bool showAddLightSSS = _NaAddLightSSS != null && _NaAddLightSSS.floatValue > 0.001f;
                    DrawProp(_NaAddLightSSS, "局部光皮肤 SSS 散射强度");
                    if (showAddLightSSS)
                    {
                        DrawProp(_NaAddLightSSSColor, "局部光 SSS 散射色调");
                    }
                    DrawProp(_NaAddLightSpecScale, "局部光 GGX 高光增益");
                    EditorGUI.indentLevel--;
                }
            }

            EditorGUILayout.Space(3);
            if (_NaUseRealtimeGI != null)
            {
                if (DrawToggle(_NaUseRealtimeGI, "开启实时 GI & 普通地图烘焙探针方向解码"))
                {
                    bool giActiveNow;
                    string giInfo = NaToonStylePresets.DescribeLiveGISource(out giActiveNow);
                    EditorGUILayout.HelpBox(giInfo, giActiveNow ? MessageType.Info : MessageType.Warning);
                    EditorGUI.indentLevel++;
                    EditorGUILayout.BeginHorizontal();
                    for (int t = 0; t < NaToonStylePresets.AtmosphereDisplayNames.Length; t++)
                    {
                        if (GUILayout.Button(NaToonStylePresets.AtmosphereDisplayNames[t], GUILayout.Height(20f)))
                        {
                            var tier = (NaToonLightingAtmosphereId)t;
                            ForEachTargetMaterial(material, m => NaToonStylePresets.ApplyLightingAtmosphere(m, tier, recordUndo: true));
                            SceneView.RepaintAll();
                        }
                    }
                    EditorGUILayout.EndHorizontal();
                    DrawProp(_NaWorldLightMatch, "环境光照融入度 (0 仍保留体积光)");
                    DrawProp(_NaBakedProbeBounce, "普通地图烘焙探针方向互动 (Light Probes)");
                    DrawProp(_NaGIStrength, "3D 体积光 / 实时探针反弹强度");
                    DrawProp(_NaGIShadowBounce, "暗部吃场景反色比例");
                    DrawProp(_NaGIFaceCleanliness, "脸部纯净防发灰保护");
                    DrawProp(_NaGIRimCoupling, "等宽边缘光自动跟随环境染色");
                    DrawProp(_NaGIHairShadowCoupling, "刘海阴影跟随实时强光方向");
                    DrawProp(_NaRampGICoupling, "Shadow Ramp 冷暖自动随环境偏移");
                    EditorGUI.indentLevel--;
                }
            }
            DrawProp(_NaDarkShadowLift, "暗部控制 (也影响局部灯光和反射)");
            if (_NaUseLTCGI != null)
            {
                EditorGUILayout.Space(3);
                if (DrawToggle(_NaUseLTCGI, "开启 LTCGI 实时屏幕 / 面光源响应 (无 LTCGI 地图零开销)"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaLTCGIDiffuseStr, "屏幕漫反射照亮强度");
                    DrawProp(_NaLTCGISpecStr, "屏幕镜面高光反射强度");
                    DrawProp(_NaLTCGIRoughness, "屏幕高光粗糙度");
                    DrawProp(_NaLTCGIUseMaps, "联动 Smoothness / Metallic 贴图");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawSSRimSection()
        {
            bool rimOn = _NaUseSSRim != null && _NaUseSSRim.floatValue > 0.5f;
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldSSRim, "屏幕空间边缘光 (SS Rim)", NaToonEditorUI.AccentShadow, rimOn)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentShadow);
            if (_NaUseSSRim != null)
            {
                if (DrawToggle(_NaUseSSRim, "开启屏幕空间等宽边缘光"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaSSRimColor, "边缘光颜色与强度 (HDR)");
                    DrawProp(_NaSSRimWidth, "屏幕空间宽度 (px@1080p)");
                    DrawProp(_NaSSRimThreshold, "深度跳变阈值 (米)");
                    DrawProp(_NaSSRimSoftness, "边缘柔和度");
                    DrawProp(_NaSSRimLightDirWeight, "主光方向亮度权重");
                    DrawProp(_NaSSRimFresnelMask, "菲涅耳平面防误触");
                    DrawProp(_NaSSRimShadowMask, "暗部遮罩比例");
                    DrawProp(_NaSSRimEnableLighting, "受环境主光染色");
                    DrawToggle(_NaSSRimFallbackFresnel, "无深度图时自动回退菲涅耳");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawSoftShadowSection()
        {
            bool shOn = (_NaSoftShadowMode != null && _NaSoftShadowMode.floatValue > 0.5f)
                     || (_NaUseSSCS != null && _NaUseSSCS.floatValue > 0.5f);
            string shTxt = _NaSoftShadowMode != null && _NaSoftShadowMode.floatValue > 1.5f ? "高画质 PCSS"
                : (_NaSoftShadowMode != null && _NaSoftShadowMode.floatValue > 0.5f ? "省电 Eco" : (shOn ? "仅 SSCS" : "已关闭"));
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldShadow, "软阴影 & 接触阴影 (SSCS)", NaToonEditorUI.AccentShadow, shOn, shTxt)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentShadow);
            if (_NaSoftShadowMode != null)
            {
                int prevMode = Mathf.Clamp((int)_NaSoftShadowMode.floatValue, 0, 2);
                bool prevShMixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = _NaSoftShadowMode.hasMixedValue;
                EditorGUI.BeginChangeCheck();
                int nextMode = EditorGUILayout.Popup("软阴影档位 (平行/聚光/点光)", prevMode, SoftShadowModeLabels);
                EditorGUI.showMixedValue = prevShMixed;
                if (EditorGUI.EndChangeCheck()) _NaSoftShadowMode.floatValue = nextMode;
                if (prevMode > 0)
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaSoftShadowRadius, "软化半径 (Radius)");
                    if (prevMode == 2)
                    {
                        DrawProp(_NaSoftShadowPenumbra, "近实远虚半影 (Penumbra)");
                        DrawProp(_NaSoftShadowBias, "遮挡深度偏移 (Bias)");
                    }
                    EditorGUI.indentLevel--;
                }
            }

            EditorGUILayout.Space(2);
            DrawProp(_NaCastShadowRecv, "主光自阴影 / 场景投影接收强度");
            DrawProp(_NaCastShadowTint, "自阴影 / 投影染色色调");
            DrawProp(_NaCastShadowFaceSoft, "脸部防丑鼻影保护 (柔边/抑红边/减轻接触阴影)");
            DrawProp(_NaCastShadowFaceWarmth, "主光投影暖色洁净保护 (防脸发灰)");
            DrawProp(_NaCastShadowSharpness, "投射阴影清晰度重塑 (0=写实柔影 / 1=清晰卡通影)");
            bool showEdgeSSS = _NaCastShadowEdgeSSS != null && _NaCastShadowEdgeSSS.floatValue > 0.001f;
            DrawProp(_NaCastShadowEdgeSSS, "投射阴影边缘暖色散射红边强度");
            if (showEdgeSSS)
            {
                DrawProp(_NaCastShadowEdgeColor, "投射阴影暖色红边色调");
            }
            DrawProp(_NaCastShadowSatPurify, "投射阴影暗部饱和度提纯 (防发灰)");

            EditorGUILayout.Space(3);
            if (_NaUseSSCS != null)
            {
                if (DrawToggle(_NaUseSSCS, "开启屏幕空间微距接触自阴影 (SSCS)"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaSSCSStrength, "微距自阴影强度");
                    DrawProp(_NaSSCSViewBias, "风格化偏顶视角自阴影混合");
                    DrawProp(_NaSSCSColor, "微距自阴影色调");
                    DrawProp(_NaSSCSLength, "探测距离 (米)");
                    DrawProp(_NaSSCSThickness, "深度厚度窗口");
                    DrawProp(_NaSSCSBias, "起始偏移 (防自遮挡)");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawHairCastShadowSection(Material material)
        {
            bool hsOn = _NaUseHairShadow != null && _NaUseHairShadow.floatValue > 0.5f;
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldHairShadow, "刘海阴影 (Stencil 86)", NaToonEditorUI.AccentHair, hsOn)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentHair);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("设为脸部接收者 (Stencil 86)"))
            {
                ForEachTargetMaterial(material, m =>
                {
                    Undo.RecordObject(m, "Set NaToon Face Stencil Receiver");
                    m.SetFloat("_StencilRef", 86f);
                    m.SetFloat("_StencilComp", (float)CompareFunction.Always);
                    m.SetFloat("_StencilPass", (float)StencilOp.Replace);
                    m.SetFloat("_NaUseHairShadow", 0f);
                    EditorUtility.SetDirty(m);
                });
            }
            if (GUILayout.Button("设为刘海投影者 (Stencil 86)"))
            {
                ForEachTargetMaterial(material, m =>
                {
                    Undo.RecordObject(m, "Set NaToon Hair Shadow Caster");
                    m.SetFloat("_NaUseHairShadow", 1f);
                    m.SetFloat("_NaHairShadowStencilRef", 86f);
                    EditorUtility.SetDirty(m);
                });
            }
            EditorGUILayout.EndHorizontal();

            if (_NaUseHairShadow != null)
            {
                if (DrawToggle(_NaUseHairShadow, "开启刘海投影到脸部 (仅头发材质开启)"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaHairShadowStencilRef, "目标脸部 Stencil Ref");
                    DrawProp(_NaHairShadowColor, "投影色调与浓度 (Alpha)");
                    if (_NaHairShadowOffset != null)
                    {
                        DrawVector4ComponentSlider(material, "_NaHairShadowOffset", 2, "手动 X 轴偏移 (左 - / 右 +)", -0.04f, 0.04f);
                        DrawVector4ComponentSlider(material, "_NaHairShadowOffset", 3, "手动 Y 轴偏移 (下 - / 上 +)", -0.04f, 0.04f);
                        DrawVector4ComponentSlider(material, "_NaHairShadowOffset", 0, "随主光水平偏移幅度", 0.0f, 0.04f);
                        DrawVector4ComponentSlider(material, "_NaHairShadowOffset", 1, "随主光竖直偏移幅度", 0.0f, 0.04f);
                    }
                    DrawProp(_NaHairShadowLightFollow, "跟随主光方向比例");
                    DrawProp(_NaHairShadowUpClamp, "仰拍/俯拍视角防漂移收紧");
                    DrawProp(_NaHairShadowDepthBias, "防弧面穿模深度保护 (建议 0.006)");
                    DrawProp(_NaHairShadowCutoff, "发丝透明裁剪阈值");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawStockingsSection()
        {
            bool stOn = (_NaUseFabricSheen != null && _NaUseFabricSheen.floatValue > 0.5f)
                     || (_NaUseStockings != null && _NaUseStockings.floatValue > 0.5f);
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldStockings, "布料微绒 & 丝袜轻纱", NaToonEditorUI.AccentSpec, stOn)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentSpec);
            if (_NaUseFabricSheen != null)
            {
                if (DrawToggle(_NaUseFabricSheen, "开启布料/毛衣/兽耳微绒柔光 (Charlie Sheen · 零贴图)"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaSheenStrength, "微绒柔光强度");
                    DrawProp(_NaSheenRoughness, "绒毛蓬松度 / 粗糙度 (越大越软绵)");
                    DrawProp(_NaSheenColor, "微绒高光色调 (HDR)");
                    EditorGUI.indentLevel--;
                }
            }
            EditorGUILayout.Space(3);
            if (_NaUseStockings != null)
            {
                if (DrawToggle(_NaUseStockings, "开启丝袜 / 轻纱专项模块 (零贴图即可生效)"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaStockingsBlend, "丝袜透肉混合比例");
                    DrawProp(_NaStockingsPower, "丹尼数 / 透肉收窄指数 (越大越厚)");
                    DrawProp(_NaStockingsInsideColor, "正面透肉肤色 (Inside)");
                    DrawProp(_NaStockingsOutsideColor, "边缘厚丝袜色 (Outside)");
                    DrawProp(_NaStockingsSpecStr, "织物绒毛柔散射高光强度");
                    DrawProp(_NaStockingsRoughness, "织物高光粗糙度");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawMetalMatCapSection()
        {
            bool mtOn = _NaUseMetalMatCap != null && _NaUseMetalMatCap.floatValue > 0.5f;
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldMetalMatCap, "金属 MatCap", NaToonEditorUI.AccentSpec, mtOn)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentSpec);
            if (_NaUseMetalMatCap != null)
            {
                if (DrawToggle(_NaUseMetalMatCap, "开启金属双色 MatCap (支持零贴图程序化反射)"))
                {
                    EditorGUI.indentLevel++;
                    DrawProp(_NaMetalStrength, "金属质感总强度");
                    DrawProp(_NaMetalUseMask, "绑定 lilToon Metallic 贴图遮罩 (共享材质时推荐)");
                    if (DrawToggle(_NaMetalUseTex, "使用自定义 MatCap 贴图 (关闭=内置程序化金属球)") && _NaMetalMatCapTex != null)
                    {
                        m_MaterialEditor.TexturePropertySingleLine(new GUIContent("自定义金属 MatCap 贴图"), _NaMetalMatCapTex);
                    }
                    DrawProp(_NaMetalScale, "水平拉伸比例");
                    DrawProp(_NaMetalLightColor, "金属亮部反射色调 (HDR)");
                    DrawProp(_NaMetalDarkColor, "金属暗部环境色调");
                    DrawProp(_NaMetalShadowColor, "阴影区金属压暗色调");
                    DrawProp(_NaMetalSpecMul, "金属高光强度");
                    DrawProp(_NaMetalSpecPow, "金属高光锐度 (Power)");
                    DrawProp(_NaMetalTopRange, "顶层卡通硬切阈值");
                    DrawProp(_NaMetalTopColor, "顶层硬切高光色 (HDR)");
                    EditorGUI.indentLevel--;
                }
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawGTTonemapSection()
        {
            if (_NaUseGTTonemap == null) return;
            int mode = Mathf.Clamp(Mathf.RoundToInt(_NaUseGTTonemap.floatValue), 0, TonemapModeLabels.Length - 1);
            bool mixed = _NaUseGTTonemap.hasMixedValue;
            if (!NaToonEditorUI.DrawSectionHeader(ref s_FoldGTTonemap, "高光防爆 & GT 护色", NaToonEditorUI.AccentOk, mixed || mode > 0)) return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentOk);
            bool prevMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            int next = EditorGUILayout.Popup("高光处理模式", mixed ? -1 : mode, TonemapModeLabels);
            EditorGUI.showMixedValue = prevMixed;
            if (EditorGUI.EndChangeCheck() && next >= 0)
            {
                m_MaterialEditor.RegisterPropertyChangeUndo("更改高光处理模式");
                _NaUseGTTonemap.floatValue = next;
            }

            if (_NaProtectHighlights != null)
                DrawToggle(_NaProtectHighlights, "保护原材质高光和不受光贴花");
            if (!mixed && mode > 0)
            {
                if (mode == 1)
                    EditorGUILayout.HelpBox("亮度在上限的 0～68% 内原样保留，高光柔和压低，以减少常见 Bloom 阈值下的泛白。自发光 Bloom 完整保留，可用 VRChat 轮盘动画调节材质参数。", MessageType.Info);
                EditorGUI.indentLevel++;
                DrawProp(_NaBloomGuardLimit, "防爆高光上限（推荐 0.85～0.92）");
                if (mode == 2)
                {
                    DrawProp(_NaGTStrength, "护色防爆混合强度");
                    DrawProp(_NaGTLinearStart, "线性保真区上限 (压顶起点)");
                    DrawProp(_NaGTContrast, "中灰微对比度");
                }
                DrawProp(_NaGTSatProtect, "动漫高光色度保真");
                EditorGUI.indentLevel--;
            }
            NaToonEditorUI.EndCard();
        }

        private void DrawProp(MaterialProperty prop, string label)
        {
            if (prop != null) m_MaterialEditor.ShaderProperty(prop, label);
        }

        // Returns the PRE-CHANGE value so conditional child layouts stay identical between Layout and MouseUp/Repaint events.
        private bool DrawToggle(MaterialProperty prop, string label)
        {
            if (prop == null) return false;
            bool prevVal = prop.floatValue > 0.5f;
            bool prevMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = prop.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            bool nextVal = EditorGUILayout.Toggle(label, prevVal);
            EditorGUI.showMixedValue = prevMixed;
            if (EditorGUI.EndChangeCheck()) prop.floatValue = nextVal ? 1f : 0f;
            return prevVal;
        }

        private void DrawVector4ComponentSlider(Material fallback, string propName, int compIndex, string label, float min, float max)
        {
            float firstVal = 0f;
            bool hasFirst = false;
            bool mixed = false;
            ForEachTargetMaterial(fallback, m =>
            {
                if (m == null || !m.HasProperty(propName)) return;
                float v = m.GetVector(propName)[compIndex];
                if (!hasFirst) { firstVal = v; hasFirst = true; }
                else if (Mathf.Abs(v - firstVal) > 1e-5f) { mixed = true; }
            });
            if (!hasFirst) return;

            bool prevMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = mixed;
            EditorGUI.BeginChangeCheck();
            float nextVal = EditorGUILayout.Slider(label, firstVal, min, max);
            EditorGUI.showMixedValue = prevMixed;
            if (EditorGUI.EndChangeCheck())
            {
                ForEachTargetMaterial(fallback, m =>
                {
                    if (m == null || !m.HasProperty(propName)) return;
                    Undo.RecordObject(m, "Edit " + propName);
                    Vector4 vec = m.GetVector(propName);
                    vec[compIndex] = nextVal;
                    m.SetVector(propName, vec);
                    EditorUtility.SetDirty(m);
                });
            }
        }

        private void ForEachTargetMaterial(Material fallback, System.Action<Material> action)
        {
            if (m_MaterialEditor != null && m_MaterialEditor.targets != null && m_MaterialEditor.targets.Length > 0)
            {
                foreach (var obj in m_MaterialEditor.targets)
                {
                    if (obj is Material m) action(m);
                }
            }
            else if (fallback != null)
            {
                action(fallback);
            }
        }

        private static void ApplyCoreLightingPreset(Material m, bool eco)
        {
            NaToonStylePresets.ApplyQualityTier(m, eco ? 1 : 2, true);
            var role = NaToonStylePresets.DetectRole(m);
            if (role == NaToonMaterialRole.Eye || role == NaToonMaterialRole.Effect) return;
            m.SetFloat("_NaSoftShadowRadius", eco ? 2.4f : 3.2f);
            m.SetFloat("_NaSoftShadowPenumbra", 0.75f);
            m.SetFloat("_NaSoftShadowBias", 0.004f);
            m.SetFloat("_NaSSCSLength", 0.06f);
            m.SetFloat("_NaSSCSThickness", 0.025f);
            m.SetFloat("_NaSSCSStrength", 0.65f);
            m.SetFloat("_NaSSCSBias", 0.003f);
            m.SetFloat("_NaSSRimWidth", 2.4f);
            m.SetFloat("_NaSSRimThreshold", 0.05f);
            m.SetFloat("_NaSSRimSoftness", 0.08f);
            m.SetFloat("_NaSSRimLightDirWeight", 0.85f);
            m.SetFloat("_NaSSRimFresnelMask", 0.45f);
            m.SetFloat("_NaSSRimShadowMask", 0.35f);
            m.SetFloat("_NaSSRimEnableLighting", 0.75f);
            m.SetFloat("_NaSSRimFallbackFresnel", 1f);
            EditorUtility.SetDirty(m);
        }
    }
}
#endif
