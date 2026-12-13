#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace lilToon
{
    public enum NaToonMaterialRole
    {
        Face,
        Skin,
        Hair,
        Cloth,
        MetalHard,
        Eye,
        Effect
    }

    public enum NaToonStylePresetId
    {
        Balanced    = 0, // 自然均衡（默认）
        WarmSoft    = 1, // 暖调柔透
        BrightCrisp = 2, // 清透高亮
        CoolSharp   = 3  // 冷峻锐利
    }

    public enum NaToonLightingAtmosphereId
    {
        SoftAnime    = 0, // 柔和二次元
        Balanced     = 1, // 自然均衡（默认）
        HighContrast = 2, // 暗调高反差
        PitchDark    = 3  // 极致暗黑
    }

    /// <summary>
    /// Shared single-source-of-truth for NaToon style presets, material role detection,
    /// and 1:1 HLSL-matched live Procedural Ramp preview rendering.
    /// </summary>
    public static class NaToonStylePresets
    {
        public static readonly string[] PresetDisplayNames =
        {
            "自然均衡 (默认)",
            "暖调柔透",
            "清透高亮",
            "冷峻锐利"
        };

        public static readonly string[] AtmosphereDisplayNames =
        {
            "柔和二次元",
            "自然均衡",
            "暗调高反差",
            "极致暗黑"
        };

        public static void GetLightingAtmosphereParams(
            NaToonLightingAtmosphereId tier,
            out float worldMatch,
            out float darkControl,
            out float bakedProbeBounce)
        {
            switch (tier)
            {
                case NaToonLightingAtmosphereId.SoftAnime:
                    worldMatch = 0.58f;
                    darkControl = 0.60f;
                    bakedProbeBounce = 0.85f;
                    return;
                case NaToonLightingAtmosphereId.HighContrast:
                    worldMatch = 0.92f;
                    darkControl = -0.35f;
                    bakedProbeBounce = 0.55f;
                    return;
                case NaToonLightingAtmosphereId.PitchDark:
                    worldMatch = 1.00f;
                    darkControl = -1.00f;
                    bakedProbeBounce = 0.25f;
                    return;
                default:
                    worldMatch = 0.78f;
                    darkControl = 0.38f;
                    bakedProbeBounce = 0.80f;
                    return;
            }
        }

        public static void ApplyLightingAtmosphere(Material mat, NaToonLightingAtmosphereId tier, bool recordUndo = true)
        {
            if (mat == null) return;
            if (DetectRole(mat) == NaToonMaterialRole.Effect) return;
            GetLightingAtmosphereParams(tier, out float wm, out float dc, out float bp);
            if (recordUndo) Undo.RecordObject(mat, "Apply NaToon Lighting Atmosphere");
            SetF(mat, "_NaUseRealtimeGI", 1f);
            SetF(mat, "_NaWorldLightMatch", wm);
            SetF(mat, "_NaDarkShadowLift", dc);
            SetF(mat, "_NaBakedProbeBounce", bp);
            EditorUtility.SetDirty(mat);
        }

        public static readonly string[] RoleDisplayNames =
        {
            "脸部 (Face)",
            "皮肤 (Skin)",
            "头发 (Hair)",
            "衣服布料 (Cloth)",
            "金属/硬面 (Metal/Shoe)",
            "眼睛 (Eye)",
            "特效/忽略 (Effect)"
        };

        private const string RoleTagKey = "NaToonRole";

        public static readonly string[] RoleShortNames =
        {
            "脸部",
            "皮肤",
            "头发",
            "衣服",
            "硬面",
            "眼睛",
            "忽略"
        };

        public static void SetRoleOverride(Material mat, NaToonMaterialRole role, bool recordUndo = true)
        {
            if (mat == null) return;
            if (recordUndo) Undo.RecordObject(mat, "Set NaToon Material Role");
            mat.SetOverrideTag(RoleTagKey, role.ToString());
            EditorUtility.SetDirty(mat);
        }

        public static bool TryGetRoleOverride(Material mat, out NaToonMaterialRole role)
        {
            role = NaToonMaterialRole.Cloth;
            if (mat == null) return false;
            string tag = mat.GetTag(RoleTagKey, false, "");
            if (string.IsNullOrEmpty(tag)) return false;
            return Enum.TryParse(tag, true, out role) && Enum.IsDefined(typeof(NaToonMaterialRole), role);
        }

        public static NaToonMaterialRole DetectRole(Material mat)
        {
            if (mat == null) return NaToonMaterialRole.Cloth;
            if (TryGetRoleOverride(mat, out NaToonMaterialRole savedRole))
                return savedRole;

            string raw = mat.name;
            string n = raw.ToLowerInvariant();
            var tokens = TokenizeAsciiWords(raw);

            bool isGlasses = n.Contains("eyeglass") || n.Contains("glasses") || HasAnyToken(tokens, "glass");
            bool isBrow = n.Contains("eyebrow") || HasAnyToken(tokens, "brow", "brows");
            bool hasFaceToken = n.Contains("face") || isBrow || HasAnyToken(tokens, "head", "cheek", "mouth", "kao")
                             || raw.Contains("顔") || raw.Contains("かお") || raw.Contains("脸") || raw.Contains("面");
            bool isHairToken = n.Contains("hair") || n.Contains("bang") || n.Contains("ahoge") || n.Contains("ponytail")
                            || n.Contains("twintail") || n.Contains("pigtail") || n.Contains("sidetail")
                            || HasAnyToken(tokens, "twin", "twins", "kami")
                            || raw.Contains("髪") || raw.Contains("かみ") || raw.Contains("刘海")
                            || (raw.Contains("发") && !raw.Contains("发光"));

            if (n.Contains("effect") || n.Contains("aura") || n.Contains("halo") || n.Contains("namida") ||
                HasAnyToken(tokens, "fx", "vfx", "tear", "tears", "sweat") ||
                (!hasFaceToken && n.Contains("expression")) ||
                raw.Contains("エフェクト") || raw.Contains("特效") || raw.Contains("涙") || raw.Contains("泪") || raw.Contains("汗"))
                return NaToonMaterialRole.Effect;

            if ((!isGlasses && !isBrow && n.Contains("eye")) ||
                HasAnyToken(tokens, "lash", "lashes") || n.Contains("eyelash") ||
                n.Contains("iris") || n.Contains("pupil") || n.Contains("hitomi") ||
                (!isHairToken && (n.Contains("highlight") || n.Contains("hilight") || raw.Contains("ハイライト") || raw.Contains("高光"))) ||
                raw.Contains("目") || raw.Contains("瞳") || raw.Contains("まつ") || raw.Contains("眼") || raw.Contains("睫"))
                return NaToonMaterialRole.Eye;

            if (hasFaceToken)
                return NaToonMaterialRole.Face;

            if (isHairToken)
                return NaToonMaterialRole.Hair;

            if (isGlasses || n.Contains("metal") || n.Contains("shoe") || n.Contains("boot") || n.Contains("buckle") ||
                n.Contains("leather") || n.Contains("belt") || n.Contains("jewelry") || n.Contains("armor") ||
                n.Contains("zipper") || n.Contains("accessor") ||
                HasAnyToken(tokens, "zip", "acc") ||
                raw.Contains("靴") || raw.Contains("鞋") || raw.Contains("金属") || raw.Contains("金具") || raw.Contains("革") || raw.Contains("アクセ"))
                return NaToonMaterialRole.MetalHard;

            if (n.Contains("skin") || n.Contains("hada") || n.Contains("karada") ||
                HasAnyToken(tokens, "body", "leg", "legs", "hand", "hands", "arm", "arms") ||
                raw.Contains("体") || raw.Contains("肌") || raw.Contains("からだ") || raw.Contains("肤") || raw.Contains("身"))
                return NaToonMaterialRole.Skin;

            return NaToonMaterialRole.Cloth;
        }

        private static List<string> TokenizeAsciiWords(string raw)
        {
            var tokens = new List<string>(8);
            if (string.IsNullOrEmpty(raw)) return tokens;
            int start = -1;
            for (int i = 0; i < raw.Length; i++)
            {
                char c = raw[i];
                bool isAsciiLetter = (c >= 'a' && c <= 'z') || (c >= 'A' && c <= 'Z');
                if (!isAsciiLetter)
                {
                    if (start >= 0) { tokens.Add(raw.Substring(start, i - start).ToLowerInvariant()); start = -1; }
                    continue;
                }
                if (start < 0)
                {
                    start = i;
                }
                else if (c >= 'A' && c <= 'Z')
                {
                    char prev = raw[i - 1];
                    bool prevLower = prev >= 'a' && prev <= 'z';
                    bool nextLower = (i + 1 < raw.Length) && raw[i + 1] >= 'a' && raw[i + 1] <= 'z';
                    if (prevLower || (prev >= 'A' && prev <= 'Z' && nextLower))
                    {
                        tokens.Add(raw.Substring(start, i - start).ToLowerInvariant());
                        start = i;
                    }
                }
            }
            if (start >= 0) tokens.Add(raw.Substring(start).ToLowerInvariant());
            return tokens;
        }

        private static bool HasAnyToken(List<string> tokens, params string[] candidates)
        {
            for (int i = 0; i < tokens.Count; i++)
            {
                string t = tokens[i];
                for (int j = 0; j < candidates.Length; j++)
                {
                    if (t == candidates[j]) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Distinguishes animal tails (e.g., Tail, FoxTail, CatTail) from hair tails (Ponytail, Twintail, Pigtail, SideTail).
        /// </summary>
        public static bool IsNonHairTailName(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string n = name.ToLowerInvariant();
            if (!n.Contains("tail")) return false;
            string compact = n.Replace("_", "").Replace("-", "").Replace(" ", "");
            return !(compact.Contains("ponytail") || compact.Contains("twintail") || compact.Contains("pigtail") ||
                     compact.Contains("sidetail") || compact.Contains("hair") || name.Contains("髪") || name.Contains("发"));
        }

        /// <summary>
        /// Shared Hair-renderer classifier used by Avatar conversion, Health Check, and Hair Normal Baker.
        /// </summary>
        public static bool IsHairRenderer(Renderer renderer)
        {
            if (renderer == null) return false;
            if (IsNonHairTailName(renderer.name)) return false;
            var mats = renderer.sharedMaterials;
            if (mats == null) return false;
            for (int i = 0; i < mats.Length; i++)
            {
                Material m = mats[i];
                if (m == null) continue;
                if (DetectRole(m) == NaToonMaterialRole.Hair ||
                    (m.HasProperty("_NaUseHairSpec") && m.GetFloat("_NaUseHairSpec") > 0.5f))
                {
                    return true;
                }
            }
            return false;
        }

        public static void ApplyStylePreset(
            Material mat,
            NaToonStylePresetId preset,
            NaToonMaterialRole? roleOverride = null,
            bool recordUndo = true,
            bool excludeFaceFromRamp = true,
            bool excludeSkinFromRamp = true,
            bool enableClothGGX = false,
            bool? enableRampOverride = null,
            bool? enableGGXOverride = null,
            bool? enableBlushOverride = null,
            bool? enableOutlineOverride = null,
            bool? enableHairSpecOverride = null,
            bool? enableMultiLightOverride = null,
            int? rampModeOverride = null,
            bool? enableGTTonemapOverride = null,
            bool? enableFabricSheenOverride = null,
            bool? enableHeightGradOverride = null,
            int? hairZigzagModeOverride = null,
            bool? enableHairShiftTexOverride = null,
            float? ggxUseSmoothMapOverride = null,
            bool? enableIBLOverride = null,
            bool? enableLTCGIOverride = null,
            int? tonemapModeOverride = null,
            float? bloomGuardLimitOverride = null)
        {
            if (mat == null) return;
            NaToonMaterialRole role = roleOverride ?? DetectRole(mat);
            if (role == NaToonMaterialRole.Effect) return;

            if (recordUndo) Undo.RecordObject(mat, "Apply NaToon Style Preset");

            bool isFace = role == NaToonMaterialRole.Face;
            bool isSkin = role == NaToonMaterialRole.Skin;
            bool isHair = role == NaToonMaterialRole.Hair;
            bool isMetal = role == NaToonMaterialRole.MetalHard;
            bool isEye = role == NaToonMaterialRole.Eye;
            bool isOrganicSkin = isFace || isSkin;
            bool rampExcluded = enableRampOverride.HasValue
                ? !enableRampOverride.Value
                : (isEye || (isFace && excludeFaceFromRamp) || (isSkin && excludeSkinFromRamp));

            // Crisp sculpted Ramp on clothes/hair/accessories; soft clean face & skin when excluded!
            float rampBlend = isEye ? 0.25f : 0.88f;
            float rampShift = 0.0f;
            float rampSoft = isOrganicSkin ? 0.16f : 0.07f;
            float rampContrast = isOrganicSkin ? 0.55f : 0.84f;
            float rampSat = isOrganicSkin ? 0.45f : 0.65f;
            Color shadowTint = isOrganicSkin
                ? new Color(0.78f, 0.64f, 0.72f, 1f)
                : new Color(0.62f, 0.66f, 0.86f, 1f);
            Color termColor = isOrganicSkin
                ? new Color(1.00f, 0.48f, 0.36f, 1f)
                : new Color(0.92f, 0.80f, 0.90f, 1f);
            float termWidth = isOrganicSkin ? 0.16f : 0.12f;
            float termStrength = isOrganicSkin ? 0.55f : 0.28f;
            float faceProtect = isFace ? 0.78f : (isSkin ? 0.35f : (isEye ? 0.90f : 0.0f));
            float rampGICouple = 0.55f;
            bool useFabricSheen = role == NaToonMaterialRole.Cloth;
            float fabricSheenStr = 0.38f;
            float fabricSheenRough = 0.58f;
            Color fabricSheenCol = new Color(0.96f, 0.97f, 1.02f, 1f);

            bool useHeightGrad = !isEye;
            float heightStr = 0.40f;
            Color heightBottom = new Color(0.78f, 0.80f, 0.90f, 1f);
            Color heightTop = new Color(1.04f, 1.02f, 1.00f, 1f);

            // Visible translucent 1-NoV grazing blush on Face & Skin
            bool useSkinBlush = enableBlushOverride ?? (isFace || isSkin);
            Color blushColor = new Color(1.00f, 0.42f, 0.36f, 1f);
            float blushStr = isFace ? 0.26f : 0.30f;
            float blushPow = 2.6f;

            bool shaderHasOutline = mat.shader != null && mat.shader.name.Contains("Outline");
            bool useColoredOutline = enableOutlineOverride ?? (!isEye && shaderHasOutline);
            float olAlbedoTint = 0.86f;
            float olDarken = isFace ? 0.52f : (isSkin ? 0.48f : 0.38f);
            float olSat = 0.60f;
            float olLightResp = 0.68f;
            Color olLit = new Color(1.16f, 1.06f, 0.98f, 1f);
            Color olShadow = new Color(0.56f, 0.54f, 0.72f, 1f);
            float olDistFade = 0.50f;

            // Hair Kajiya-Kay: View-Locked Crown Halo + Fine Combed Vertical Silk Fibers
            bool useHairSpec = enableHairSpecOverride ?? false;
            float hairLightFollow = 0.0f;
            float hairSmooth = 0.94f;
            Color hairC1 = new Color(1.00f, 0.96f, 0.95f, 1f);
            float hairS1Shift = 0.04f;
            float hairS1Width = 0.14f;
            float hairS1Str = 0.88f;
            float hairUpperCut = 0.64f;
            float hairUpperCutOff = 0.06f;
            float hairCelSharp = 0.48f;
            float hairWaveScale = 22.0f;
            float hairWaveAmp = 0.28f;
            Color hairC2 = new Color(0.68f, 0.78f, 1.00f, 1f);
            float hairS2Shift = -0.14f;
            float hairS2Width = 0.28f;
            float hairS2Str = 0.42f;
            float hairUpLight = 0.14f;
            float hairShadowClamp = 0.62f;

            // GGX Dispersion Specular (always initialize clean healthy values even when off on cotton Cloth!)
            bool useGGX = enableGGXOverride.HasValue
                ? enableGGXOverride.Value
                : (isMetal || (role == NaToonMaterialRole.Cloth && enableClothGGX));
            float ggxRough = isMetal ? 0.20f : 0.28f;
            float ggxScale = 0.95f;
            float ggxFalloff = 1.40f;
            float ggxStr = isMetal ? 1.20f : 0.85f;
            Color ggxCore = new Color(1.00f, 0.99f, 0.97f, 1f);
            float ggxDisp = isMetal ? 0.75f : 0.55f;
            float ggxHue = 0.12f;
            float ggxAlbedoTint = isMetal ? 0.42f : 0.30f;
            float ggxShadowClamp = 0.05f;

            switch (preset)
            {
                case NaToonStylePresetId.WarmSoft:
                    rampSoft = isOrganicSkin ? 0.14f : 0.07f;
                    rampContrast = isOrganicSkin ? 0.52f : 0.76f;
                    rampSat = 0.70f;
                    shadowTint = isOrganicSkin
                        ? new Color(0.80f, 0.64f, 0.68f, 1f)
                        : new Color(0.70f, 0.68f, 0.86f, 1f);
                    termColor = isOrganicSkin
                        ? new Color(1.00f, 0.44f, 0.26f, 1f)
                        : new Color(1.00f, 0.74f, 0.64f, 1f);
                    termWidth = isOrganicSkin ? 0.18f : 0.14f;
                    termStrength = isOrganicSkin ? 0.72f : 0.36f;
                    heightStr = 0.34f;
                    olDarken = isFace ? 0.56f : 0.44f;
                    olSat = 0.75f;
                    olLit = new Color(1.22f, 1.08f, 0.94f, 1f);
                    hairUpperCut = 0.24f;
                    hairCelSharp = 0.56f;
                    hairWaveScale = 17.0f;
                    hairWaveAmp = 0.26f;
                    hairS1Str = 0.82f;
                    hairC1 = new Color(1.00f, 0.95f, 0.88f, 1f);
                    hairC2 = new Color(0.96f, 0.76f, 0.62f, 1f);
                    ggxFalloff = 1.65f;
                    ggxDisp = 0.48f;
                    ggxStr = isMetal ? 1.00f : 0.75f;
                    blushStr = isFace ? 0.30f : 0.35f;
                    break;

                case NaToonStylePresetId.BrightCrisp:
                    rampSoft = 0.12f;
                    rampContrast = isOrganicSkin ? 0.48f : 0.70f;
                    rampSat = 0.54f;
                    shadowTint = isOrganicSkin
                        ? new Color(0.76f, 0.64f, 0.78f, 1f)
                        : new Color(0.64f, 0.70f, 0.90f, 1f);
                    termColor = isOrganicSkin
                        ? new Color(1.00f, 0.56f, 0.44f, 1f)
                        : new Color(0.86f, 0.82f, 0.96f, 1f);
                    termWidth = 0.15f;
                    termStrength = isOrganicSkin ? 0.50f : 0.22f;
                    heightStr = 0.52f;
                    heightBottom = new Color(0.74f, 0.76f, 0.88f, 1f);
                    heightTop = new Color(1.05f, 1.03f, 1.01f, 1f);
                    olDarken = isFace ? 0.54f : 0.42f;
                    olLightResp = 0.80f;
                    hairUpperCut = 0.38f;
                    hairCelSharp = 0.46f;
                    hairWaveScale = 18.0f;
                    hairWaveAmp = 0.22f;
                    hairS1Str = 0.84f;
                    hairUpLight = 0.18f;
                    ggxRough = isMetal ? 0.22f : 0.28f;
                    ggxDisp = 0.58f;
                    ggxStr = isMetal ? 1.10f : 0.85f;
                    break;

                case NaToonStylePresetId.CoolSharp:
                    rampSoft = 0.05f;
                    rampContrast = isOrganicSkin ? 0.64f : 1.02f;
                    rampSat = 0.46f;
                    shadowTint = isOrganicSkin
                        ? new Color(0.68f, 0.58f, 0.70f, 1f)
                        : new Color(0.54f, 0.58f, 0.78f, 1f);
                    termColor = isOrganicSkin
                        ? new Color(1.00f, 0.52f, 0.42f, 1f)
                        : new Color(0.84f, 0.80f, 0.94f, 1f);
                    termWidth = 0.10f;
                    termStrength = isOrganicSkin ? 0.42f : 0.18f;
                    heightStr = 0.46f;
                    heightBottom = new Color(0.70f, 0.72f, 0.82f, 1f);
                    olDarken = isFace ? 0.44f : 0.30f;
                    olSat = 0.42f;
                    olShadow = new Color(0.45f, 0.46f, 0.62f, 1f);
                    hairUpperCut = 0.84f;
                    hairUpperCutOff = 0.02f;
                    hairCelSharp = 0.72f;
                    hairWaveScale = 20.0f;
                    hairWaveAmp = 0.26f;
                    hairS1Width = 0.13f;
                    hairS1Str = 0.94f;
                    hairC1 = new Color(1.00f, 0.98f, 1.00f, 1f);
                    hairC2 = new Color(0.58f, 0.74f, 1.00f, 1f);
                    hairS2Str = 0.46f;
                    hairUpLight = 0.18f;
                    ggxRough = isMetal ? 0.17f : 0.24f;
                    ggxFalloff = 1.30f;
                    ggxStr = isMetal ? 1.50f : 1.05f;
                    ggxDisp = 0.90f;
                    ggxHue = 0.18f;
                    blushStr = isFace ? 0.24f : 0.28f;
                    break;
            }

            // Write Ramp (Preserves tri-state 0=Off / 1=Procedural / 2=Custom Texture when rampModeOverride is supplied!)
            float targetRampMode = rampModeOverride.HasValue
                ? Mathf.Clamp(rampModeOverride.Value, 0, 2)
                : (rampExcluded ? 0f : 1f);
            SetF(mat, "_NaRampMode", targetRampMode);
            SetF(mat, "_NaRampBlend", rampBlend);
            SetF(mat, "_NaRampShift", rampShift);
            SetF(mat, "_NaRampSoftness", rampSoft);
            SetF(mat, "_NaRampContrast", rampContrast);
            SetF(mat, "_NaRampShadowSat", rampSat);
            SetC(mat, "_NaRampShadowTint", shadowTint);
            SetC(mat, "_NaRampTermColor", termColor);
            SetF(mat, "_NaRampTermWidth", termWidth);
            SetF(mat, "_NaRampTermStrength", termStrength);
            SetF(mat, "_NaRampFaceProtect", faceProtect);
            SetF(mat, "_NaRampGICoupling", rampGICouple);

            // Charlie Sheen Fabric & Fur Velvet (SIGGRAPH 2017 — default subtle on Cloth only!)
            SetF(mat, "_NaUseFabricSheen", (enableFabricSheenOverride ?? useFabricSheen) ? 1f : 0f);
            SetF(mat, "_NaSheenStrength", fabricSheenStr);
            SetF(mat, "_NaSheenRoughness", fabricSheenRough);
            SetC(mat, "_NaSheenColor", fabricSheenCol);

            // Height Gradient
            SetF(mat, "_NaUseHeightGrad", (enableHeightGradOverride ?? useHeightGrad) ? 1f : 0f);
            SetF(mat, "_NaHeightGradStrength", heightStr);
            SetC(mat, "_NaHeightGradBottomColor", heightBottom);
            SetC(mat, "_NaHeightGradTopColor", heightTop);

            // Skin 1-NoV Grazing Blush
            SetF(mat, "_NaUseSkinRimSSS", useSkinBlush ? 1f : 0f);
            SetC(mat, "_NaSkinRimSSSColor", blushColor);
            SetF(mat, "_NaSkinRimSSSStrength", blushStr);
            SetF(mat, "_NaSkinRimSSSPower", blushPow);

            // Colored Dynamic Outline
            SetF(mat, "_NaUseColoredOutline", useColoredOutline ? 1f : 0f);
            SetF(mat, "_NaOutlineAlbedoTint", olAlbedoTint);
            SetF(mat, "_NaOutlineDarken", olDarken);
            SetF(mat, "_NaOutlineSatBoost", olSat);
            SetF(mat, "_NaOutlineLightResponse", olLightResp);
            SetC(mat, "_NaOutlineLitColor", olLit);
            SetC(mat, "_NaOutlineShadowColor", olShadow);
            SetF(mat, "_NaOutlineDistFade", olDistFade);

            // Hair Kajiya-Kay
            SetF(mat, "_NaUseHairSpec", useHairSpec ? 1f : 0f);
            if (isHair || useHairSpec)
            {
                SetF(mat, "_NaHairLightFollow", hairLightFollow);
                SetF(mat, "_NaHairNormalSmooth", hairSmooth);
                SetC(mat, "_NaHairSpec1Color", hairC1);
                SetF(mat, "_NaHairSpec1Shift", hairS1Shift);
                SetF(mat, "_NaHairSpec1Width", hairS1Width);
                SetF(mat, "_NaHairSpec1Strength", hairS1Str);
                SetF(mat, "_NaHairUpperCut", hairUpperCut);
                SetF(mat, "_NaHairUpperCutOffset", hairUpperCutOff);
                SetF(mat, "_NaHairCelSharpness", hairCelSharp);
                SetF(mat, "_NaHairZigzagMode", hairZigzagModeOverride.HasValue ? Mathf.Clamp(hairZigzagModeOverride.Value, 0, 3) : 0f);
                SetF(mat, "_NaHairUseShiftTex", (enableHairShiftTexOverride ?? false) ? 1f : 0f);
                SetF(mat, "_NaHairShiftScale", hairWaveScale);
                SetF(mat, "_NaHairShiftAmp", hairWaveAmp);
                SetC(mat, "_NaHairSpec2Color", hairC2);
                SetF(mat, "_NaHairSpec2Shift", hairS2Shift);
                SetF(mat, "_NaHairSpec2Width", hairS2Width);
                SetF(mat, "_NaHairSpec2Strength", hairS2Str);
                SetF(mat, "_NaHairUpLight", hairUpLight);
                SetF(mat, "_NaHairShadowClamp", hairShadowClamp);
            }

            // Stylized GGX Dispersion (always write clean defaults so manually toggling ON works immediately!)
            SetF(mat, "_NaUseGGXSpec", useGGX ? 1f : 0f);
            SetF(mat, "_NaGGXRoughness", ggxRough);
            SetF(mat, "_NaGGXScale", ggxScale);
            SetF(mat, "_NaGGXFalloff", ggxFalloff);
            SetF(mat, "_NaGGXStrength", ggxStr);
            SetC(mat, "_NaGGXCoreColor", ggxCore);
            SetF(mat, "_NaGGXDispersion", ggxDisp);
            SetF(mat, "_NaGGXHueShift", ggxHue);
            SetF(mat, "_NaGGXAlbedoTint", ggxAlbedoTint);
            SetF(mat, "_NaGGXShadowClamp", ggxShadowClamp);
            SetF(mat, "_NaGGXUseSmoothMap", ggxUseSmoothMapOverride ?? 0f);

            // Scene IBL Environment Micro-Reflection (calibrated defaults ready when toggled ON; off by default to preserve 100% baseline parity)
            SetF(mat, "_NaUseIBL", (enableIBLOverride ?? false) ? 1f : 0f);
            SetF(mat, "_NaIBLStrength", isMetal ? 0.55f : 0.35f);
            SetF(mat, "_NaIBLRoughness", isMetal ? 0.22f : 0.44f);
            SetF(mat, "_NaIBLMetallic", isMetal ? 0.72f : 0.08f);
            // Preserve the artist-selected IBL map weight.

            // Real-Time Multi-Light v4.3 (Punctual Depth Rim, 4-Vertex-Light Per-Pixel, Falloff Focus, Shadowless Translucent, Pseudo-SSS & Spec Boost)
            ApplyMultiLightBlendMode(mat, enableMultiLight: enableMultiLightOverride ?? true, recordUndo: false);
            SetF(mat, "_NaAddLightThru", 0.42f);
            SetF(mat, "_NaAddLightStrength", 0.92f);
            SetF(mat, "_NaAddLightSoftness", 0.62f);
            SetF(mat, "_NaAddLightRim", isFace ? 0.32f : 0.56f);
            SetF(mat, "_NaAddLightRimDepthMix", 0.78f);
            SetF(mat, "_NaAddLightRimWidth", isFace ? 2.2f : 2.8f);
            SetF(mat, "_NaAddLightFalloff", 0.45f);
            SetF(mat, "_NaAddLightVertexPerPixel", 1f);
            SetF(mat, "_NaAddLightLimit", 0.95f);
            SetF(mat, "_NaAddLightFaceSoft", isFace ? 0.78f : (isSkin ? 0.35f : 0.0f));
            SetF(mat, "_NaAddLightSSS", isFace ? 0.65f : (isSkin ? 0.55f : 0.0f));
            SetC(mat, "_NaAddLightSSSColor", new Color(1.0f, 0.34f, 0.22f, 1.0f));
            SetF(mat, "_NaAddLightSpecScale", 1.25f);
            SetF(mat, "_NaWorldLightMatch", 0.78f);
            SetF(mat, "_NaDarkShadowLift", 0.38f);
            SetF(mat, "_NaGIFaceCleanliness", isFace ? 0.76f : (isSkin ? 0.42f : 0.18f));
            SetF(mat, "_NaBakedProbeBounce", 0.80f);
            SetF(mat, "_NaUseLTCGI", (enableLTCGIOverride ?? true) ? 1f : 0f);
            SetF(mat, "_NaLTCGIDiffuseStr", 0.85f);
            SetF(mat, "_NaLTCGISpecStr", isFace ? 0.35f : 0.65f);
            SetF(mat, "_NaLTCGIRoughness", isMetal ? 0.22f : 0.38f);

            // Colored Outline Multi-Light v4.0 & Hair Shadow Pitch Anti-Drift
            SetF(mat, "_NaOutlineMultiLight", isFace ? 0.55f : 0.80f);
            SetF(mat, "_NaOutlineMultiLightOffset", 0.15f);
            SetF(mat, "_NaHairShadowUpClamp", 0.65f);

            // Decoupled Self/Cast-Shadow v4.0 (Sigmoid Clarity, Warm Terminator SSS, Anti-Mud Purify & 10-step SSCS)
            SetCastShadowDefaults(mat, isFace, isSkin);
            SetC(mat, "_NaCastShadowTint", new Color(0.58f, 0.59f, 0.68f, 1.0f));
            SetF(mat, "_NaCastShadowSharpness", isFace ? 0.22f : 0.44f);
            SetC(mat, "_NaCastShadowEdgeColor", new Color(1.0f, 0.42f, 0.28f, 1.0f));
            SetF(mat, "_NaCastShadowSatPurify", 0.48f);
            SetF(mat, "_NaSSCSViewBias", isFace ? 0.25f : 0.40f);
            SetC(mat, "_NaSSCSColor", new Color(0.48f, 0.46f, 0.68f, 1.0f));

            // Keep the legacy boolean override for existing callers; the three-mode override takes precedence.
            if (tonemapModeOverride.HasValue)
            {
                SetF(mat, "_NaUseGTTonemap", Mathf.Clamp(tonemapModeOverride.Value, 0, 2));
            }
            else if (enableGTTonemapOverride.HasValue)
            {
                SetF(mat, "_NaUseGTTonemap", enableGTTonemapOverride.Value ? 1f : 0f);
            }
            if (bloomGuardLimitOverride.HasValue)
            {
                SetF(mat, "_NaBloomGuardLimit", Mathf.Clamp(bloomGuardLimitOverride.Value, 0.55f, 2.0f));
            }

            EditorUtility.SetDirty(mat);
        }

        private static void SetCastShadowDefaults(Material mat, bool isFace, bool isSkin)
        {
            SetF(mat, "_NaCastShadowRecv", isFace ? 0.60f : (isSkin ? 0.72f : 0.85f));
            SetF(mat, "_NaCastShadowFaceSoft", isFace ? 0.75f : (isSkin ? 0.20f : 0f));
            SetF(mat, "_NaCastShadowFaceWarmth", isFace ? 0.45f : (isSkin ? 0.25f : 0f));
            SetF(mat, "_NaCastShadowEdgeSSS", isFace ? 0.10f : (isSkin ? 0.62f : 0.45f));
            SetF(mat, "_NaAddLightShadowStr", isFace ? 0.60f : (isSkin ? 0.80f : 0.92f));
        }

        public static void ApplyFaceNaturalShadowDefaults(Material mat, bool recordUndo = true)
        {
            if (mat == null || !mat.HasProperty("_NaCastShadowRecv")) return;
            if (recordUndo) Undo.RecordObject(mat, "Apply Face Cast Shadow Defaults");
            SetCastShadowDefaults(mat, isFace: true, isSkin: false);
            EditorUtility.SetDirty(mat);
        }

        /// <summary>
        /// Single source of truth for switching Style Presets while preserving all user-configured feature switches
        /// (tri-state Ramp mode, Multi-Light, GT Tonemap, Fabric Sheen, Height Grad, Hair Shift/Zigzag, GGX SmoothMap).
        /// Shared by both NaToonAcceptanceWindow (Studio) and NaToonInspector.
        /// </summary>
        public static void ApplyStylePresetPreservingUserModes(Material m, NaToonStylePresetId preset, bool recordUndo = true)
        {
            if (m == null) return;
            int keepRampMode       = m.HasProperty("_NaRampMode") ? Mathf.Clamp(Mathf.RoundToInt(m.GetFloat("_NaRampMode")), 0, 2) : 0;
            bool keepBlush         = m.HasProperty("_NaUseSkinRimSSS") && m.GetFloat("_NaUseSkinRimSSS") > 0.5f;
            bool keepOutline       = m.HasProperty("_NaUseColoredOutline") && m.GetFloat("_NaUseColoredOutline") > 0.5f;
            bool keepHair          = m.HasProperty("_NaUseHairSpec") && m.GetFloat("_NaUseHairSpec") > 0.5f;
            bool keepGGX           = m.HasProperty("_NaUseGGXSpec") && m.GetFloat("_NaUseGGXSpec") > 0.5f;
            bool keepMultiLight    = !m.HasProperty("_NaUseMultiLight") || m.GetFloat("_NaUseMultiLight") > 0.5f;
            int keepTonemapMode    = m.HasProperty("_NaUseGTTonemap") ? Mathf.Clamp(Mathf.RoundToInt(m.GetFloat("_NaUseGTTonemap")), 0, 2) : 1;
            float keepBloomLimit   = m.HasProperty("_NaBloomGuardLimit") ? m.GetFloat("_NaBloomGuardLimit") : 0.88f;
            bool keepFabricSheen   = m.HasProperty("_NaUseFabricSheen") && m.GetFloat("_NaUseFabricSheen") > 0.5f;
            bool keepHeightGrad    = m.HasProperty("_NaUseHeightGrad") && m.GetFloat("_NaUseHeightGrad") > 0.5f;
            int keepHairZigzag     = m.HasProperty("_NaHairZigzagMode") ? Mathf.Clamp(Mathf.RoundToInt(m.GetFloat("_NaHairZigzagMode")), 0, 3) : 0;
            bool keepHairShiftTex  = m.HasProperty("_NaHairUseShiftTex") && m.GetFloat("_NaHairUseShiftTex") > 0.5f;
            float keepGGXSmoothMap = m.HasProperty("_NaGGXUseSmoothMap") ? m.GetFloat("_NaGGXUseSmoothMap") : 0f;
            bool keepIBL           = m.HasProperty("_NaUseIBL") && m.GetFloat("_NaUseIBL") > 0.5f;
            bool keepLTCGI         = !m.HasProperty("_NaUseLTCGI") || m.GetFloat("_NaUseLTCGI") > 0.5f;

            ApplyStylePreset(
                m, preset, null,
                recordUndo: recordUndo,
                enableClothGGX: keepGGX,
                enableRampOverride: keepRampMode > 0,
                enableGGXOverride: keepGGX,
                enableBlushOverride: keepBlush,
                enableOutlineOverride: keepOutline,
                enableHairSpecOverride: keepHair,
                enableMultiLightOverride: keepMultiLight,
                rampModeOverride: keepRampMode,
                enableFabricSheenOverride: keepFabricSheen,
                enableHeightGradOverride: keepHeightGrad,
                hairZigzagModeOverride: keepHairZigzag,
                enableHairShiftTexOverride: keepHairShiftTex,
                ggxUseSmoothMapOverride: keepGGXSmoothMap,
                enableIBLOverride: keepIBL,
                enableLTCGIOverride: keepLTCGI,
                tonemapModeOverride: keepTonemapMode,
                bloomGuardLimitOverride: keepBloomLimit);
        }

        // Screen-space rim cannot reproduce stock rim textures or their per-pixel masks.
        internal static bool PreserveStockRim(Material m, NaToonMaterialRole role)
        {
            return m.HasProperty("_UseRim") && m.GetFloat("_UseRim") > 0.5f &&
                (role == NaToonMaterialRole.Face || role == NaToonMaterialRole.Eye ||
                 (m.HasProperty("_RimColorTex") && m.GetTexture("_RimColorTex") != null));
        }

        public static void ApplyQualityTier(Material m, int shadowMode, bool enable)
        {
            if (m == null) return;
            var role = DetectRole(m);
            if (role == NaToonMaterialRole.Effect) return;
            Undo.RecordObject(m, "NaToon Quality Tier");
            bool shadows = enable && role != NaToonMaterialRole.Eye;
            SetF(m, "_NaSoftShadowMode", shadows ? shadowMode : 0f);
            // Quality changes must not overwrite the per-material contact shadow toggle.
            if (!shadows) SetF(m, "_NaUseSSCS", 0f);
            SetF(m, "_NaUseSSRim", shadows && !PreserveStockRim(m, role) ? 1f : 0f);
            SetF(m, "_NaUseRealtimeGI", enable ? 1f : 0f);
            EditorUtility.SetDirty(m);
        }

        // Explicit upgrade only. Re-running conversion must never reset an existing tuned clone.
        public static bool ProtectEyeHighlights(Material m)
        {
            if (m == null || !m.HasProperty("_NaProtectHighlights")) return false;
            var role = DetectRole(m);
            if (role != NaToonMaterialRole.Eye && role != NaToonMaterialRole.Face) return false;
            Undo.RecordObject(m, "Protect NaToon Eye Highlights");
            SetF(m, "_NaProtectHighlights", 1f);
            var source = NaToonAvatarTool.FindOriginalMaterial(m);
            if (source != null && source.HasProperty("_UseRim") && source.GetFloat("_UseRim") > 0.5f)
                SetF(m, "_UseRim", 1f);
            if (PreserveStockRim(m, role)) SetF(m, "_NaUseSSRim", 0f);
            if (role == NaToonMaterialRole.Eye)
            {
                foreach (var property in new[] { "_NaUseGTTonemap", "_NaSoftShadowMode", "_NaUseSSCS",
                    "_NaUseSSRim", "_NaRampMode", "_NaUseHeightGrad", "_NaUseHairShadow", "_NaUseHairSpec",
                    "_NaUseGGXSpec", "_NaUseFabricSheen", "_NaUseSkinRimSSS", "_NaUseMetalMatCap" })
                    SetF(m, property, 0f);
            }
            EditorUtility.SetDirty(m);
            return true;
        }

        // Only disable NaToon effects. Source shader settings are not a reversible preset.
        public static void DisableAllNaToonFeatures(Material m, bool recordUndo = true)
        {
            if (m == null) return;
            if (recordUndo) Undo.RecordObject(m, "Disable All NaToon Features");
            SetF(m, "_NaSoftShadowMode", 0f);
            SetF(m, "_NaCastShadowRecv", 0f);
            SetF(m, "_NaCastShadowFaceWarmth", 0f);
            SetF(m, "_NaUseSSCS", 0f);
            SetF(m, "_NaUseSSRim", 0f);
            SetF(m, "_NaUseHairShadow", 0f);
            SetF(m, "_NaUseRealtimeGI", 0f);
            SetF(m, "_NaUseLTCGI", 0f);
            SetF(m, "_NaRampMode", 0f);
            SetF(m, "_NaUseHeightGrad", 0f);
            SetF(m, "_NaUseSkinRimSSS", 0f);
            SetF(m, "_NaUseColoredOutline", 0f);
            SetF(m, "_NaUseHairSpec", 0f);
            SetF(m, "_NaUseGGXSpec", 0f);
            SetF(m, "_NaUseIBL", 0f);
            SetF(m, "_NaUseFabricSheen", 0f);
            SetF(m, "_NaUseStockings", 0f);
            SetF(m, "_NaUseMetalMatCap", 0f);
            SetF(m, "_NaUseGTTonemap", 0f);
            ApplyMultiLightBlendMode(m, enableMultiLight: false, recordUndo: false);
            SetF(m, "_NaWorldLightMatch", 0f);
            SetF(m, "_NaDarkShadowLift", 0f);
            SetF(m, "_NaBakedProbeBounce", 0f);
            EditorUtility.SetDirty(m);
        }

        /// <summary>
        /// Switches ForwardAdd BlendOp cleanly between NaToon Soft-Wrap Multi-Light (Add + Vertex Lights)
        /// and Stock lilToon compatibility (Max). Never modifies stock Assets/lilToon/.
        /// </summary>
        public static void ApplyMultiLightBlendMode(Material mat, bool enableMultiLight, bool recordUndo = true)
        {
            if (mat == null) return;
            if (recordUndo) Undo.RecordObject(mat, enableMultiLight ? "Enable NaToon Real-Time Multi-Light" : "Restore Stock lilToon Max Blend");
            SetF(mat, "_NaUseMultiLight", enableMultiLight ? 1f : 0f);
            SetF(mat, "_BlendOpFA", enableMultiLight ? 0f : 4f);        // 0 = BlendOp.Add, 4 = BlendOp.Max
            SetF(mat, "_SrcBlendFA", 1f);                               // BlendMode.One
            SetF(mat, "_DstBlendFA", 1f);                               // BlendMode.One
            SetF(mat, "_OutlineBlendOpFA", enableMultiLight ? 0f : 4f); // Punctual Lit Outline Add blend!
            SetF(mat, "_OutlineSrcBlendFA", 1f);
            SetF(mat, "_OutlineDstBlendFA", 1f);
            SetF(mat, "_VertexLightStrength", enableMultiLight ? 0.70f : 0f);
            EditorUtility.SetDirty(mat);
        }

        /// <summary>
        /// Upgrades a non-Outline NaToon material to its exact matching *Outline shader variant
        /// so Colored Dynamic Outline & Multi-Light Outline work immediately without hunting through lilToon render modes.
        /// </summary>
        public static bool SwitchToOutlineShader(Material mat, bool recordUndo = true)
        {
            if (mat == null || mat.shader == null) return false;
            string name = mat.shader.name;
            if (name.Contains("Outline")) return true;

            string targetName = null;
            if (name == "NaToon") targetName = "Hidden/NaToon/OpaqueOutline";
            else if (name == "Hidden/NaToon/Cutout") targetName = "Hidden/NaToon/CutoutOutline";
            else if (name == "Hidden/NaToon/Transparent") targetName = "Hidden/NaToon/TransparentOutline";
            else if (name == "Hidden/NaToon/OnePassTransparent") targetName = "Hidden/NaToon/OnePassTransparentOutline";
            else if (name == "Hidden/NaToon/TwoPassTransparent") targetName = "Hidden/NaToon/TwoPassTransparentOutline";
            if (string.IsNullOrEmpty(targetName)) return false;

            Shader target = Shader.Find(targetName);
            if (target == null) return false;

            int savedQueue = lilMaterialUtils.GetTrueRenderQueue(mat);
            if (recordUndo) Undo.RecordObject(mat, "Switch NaToon Material To Outline Shader");
            mat.shader = target;
            mat.renderQueue = savedQueue;
            if (mat.HasProperty("_OutlineWidth") && mat.GetFloat("_OutlineWidth") < 0.005f)
            {
                mat.SetFloat("_OutlineWidth", 0.05f);
            }
            if (mat.HasProperty("_NaUseMultiLight") && mat.GetFloat("_NaUseMultiLight") > 0.5f)
            {
                SetF(mat, "_OutlineBlendOpFA", 0f);
                SetF(mat, "_OutlineSrcBlendFA", 1f);
                SetF(mat, "_OutlineDstBlendFA", 1f);
            }
            EditorUtility.SetDirty(mat);
            return true;
        }

        /// <summary>
        /// Inspects active global/scene GI inputs so Inspector & Studio can honestly show whether GI sliders have live data or are sleeping.
        /// </summary>
        public static string DescribeLiveGISource(out bool hasActiveSource)
        {
            bool hasVRCLV = Shader.GetGlobalFloat("_UdonLightVolumeEnabled") > 0.5f;
            bool hasNaGI  = Shader.GetGlobalFloat("_UdonNaGI_Enabled") > 0.5f;
            bool hasLTCGI = Shader.GetGlobalFloat("_Udon_LTCGI_GlobalEnable") > 0.5f;
            bool hasBakedProbes = LightmapSettings.lightProbes != null && LightmapSettings.lightProbes.count > 0;
            bool hasDirectionalAmbient = RenderSettings.ambientMode == UnityEngine.Rendering.AmbientMode.Skybox
                || (RenderSettings.ambientMode == UnityEngine.Rendering.AmbientMode.Trilight &&
                    (Vector4.Distance(RenderSettings.ambientSkyColor, RenderSettings.ambientGroundColor) > 0.14f));

            var active = new List<string>();
            if (hasVRCLV) active.Add("VRC Light Volumes 3D 体积光");
            if (hasNaGI)  active.Add("NaGI 实时环境探针");
            if (hasLTCGI) active.Add("LTCGI 实时面光源");
            if (!hasVRCLV && !hasNaGI)
            {
                if (hasBakedProbes) active.Add("Unity 烘焙探针 (SH9)");
                else if (hasDirectionalAmbient) active.Add("天空/三色环境方向梯度 (SH9)");
            }

            hasActiveSource = active.Count > 0;
            if (hasActiveSource)
            {
                return "当前生效 GI 源：" + string.Join(" + ", active);
            }
            return "当前场景无活跃 GI 源（休眠中 · 拖动下方 GI 滑条暂时不会有变化；请开启场景实时探针或切换至含烘焙探针/Light Volumes 的地图）";
        }

        private static readonly Color[] s_RampPreviewPixels = new Color[128 * 16];
        private static readonly Dictionary<int, int> s_RampPreviewHashCache = new Dictionary<int, int>();

        /// <summary>
        /// Renders a 1:1 CPU preview of naEvaluateProceduralRampMult (from na_fusion_ramp.hlsl) into a 128x16 Texture2D
        /// so the artist sees exact shadow depth, terminator warm band, and softness live in the Inspector / Studio GUI.
        /// Uses a reusable pixel buffer + parameter hash cache so idle OnGUI repaints do ZERO allocation and ZERO GPU upload!
        /// </summary>
        public static void UpdateRampPreviewTexture(
            ref Texture2D tex,
            float shift,
            float softness,
            float contrast,
            Color shadowTint,
            Color termColor,
            float termWidth,
            float termStrength,
            float faceProtect)
        {
            const int width = 128;
            const int height = 16;

            int paramHash;
            unchecked
            {
                paramHash = 17;
                paramHash = paramHash * 31 + shift.GetHashCode();
                paramHash = paramHash * 31 + softness.GetHashCode();
                paramHash = paramHash * 31 + contrast.GetHashCode();
                paramHash = paramHash * 31 + shadowTint.GetHashCode();
                paramHash = paramHash * 31 + termColor.GetHashCode();
                paramHash = paramHash * 31 + termWidth.GetHashCode();
                paramHash = paramHash * 31 + termStrength.GetHashCode();
                paramHash = paramHash * 31 + faceProtect.GetHashCode();
            }

            bool created = false;
            if (tex == null)
            {
                tex = new Texture2D(width, height, TextureFormat.RGBA32, false, false)
                {
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                created = true;
            }

            int texId = tex.GetInstanceID();
            if (!created && s_RampPreviewHashCache.TryGetValue(texId, out int lastHash) && lastHash == paramHash)
            {
                return;
            }

            Color[] pixels = s_RampPreviewPixels;
            float center = Mathf.Clamp01(0.5f - shift);
            float effSoft = Mathf.Max(0.01f, Mathf.Lerp(softness, Mathf.Max(softness, 0.24f), faceProtect));
            float effDepth = Mathf.Clamp01(contrast * (1.0f - faceProtect * 0.38f));
            float darkFloor = Mathf.Lerp(1.0f, 0.44f, effDepth);
            float effTermW = Mathf.Max(0.015f, termWidth);
            float effTermStr = Mathf.Max(termStrength, 0.0f) * (1.0f - faceProtect * 0.62f);

            // Preview over neutral warm-ivory swatch (top half) and pure white multiplier (bottom half)
            Color swatch = new Color(0.95f, 0.87f, 0.83f, 1f);

            for (int x = 0; x < width; x++)
            {
                float litFactor = x / (float)(width - 1);
                float rampU = Mathf.Clamp01((litFactor - (center - effSoft)) / Mathf.Max(2.0f * effSoft, 1e-4f));
                float litMask = rampU * rampU * (3.0f - 2.0f * rampU);

                Color shadowMult = Color.Lerp(Color.white, shadowTint * darkFloor, effDepth);
                float distToBorder = (litFactor - (center - effTermW * 0.12f)) / effTermW;
                float termBell = Mathf.Exp(-distToBorder * distToBorder * 3.0f);
                float termWeight = Mathf.Clamp01(termBell * effTermStr * 0.78f);
                Color termShift = Color.Lerp(Color.white, termColor * 1.15f, termWeight);

                Color baseRamp = Color.Lerp(shadowMult, Color.white, litMask);
                Color mult = new Color(
                    Mathf.Clamp01(baseRamp.r * termShift.r),
                    Mathf.Clamp01(baseRamp.g * termShift.g),
                    Mathf.Clamp01(baseRamp.b * termShift.b),
                    1f);

                Color skinSample = new Color(
                    Mathf.Clamp01(mult.r * swatch.r),
                    Mathf.Clamp01(mult.g * swatch.g),
                    Mathf.Clamp01(mult.b * swatch.b),
                    1f);

                // Subtle marker tick at the exact light/shadow border center
                bool isCenterTick = Mathf.Abs(litFactor - center) < (1.0f / width);

                for (int y = 0; y < height; y++)
                {
                    Color c = (y < height / 2) ? mult : skinSample;
                    if (isCenterTick && (y < 3 || y >= height - 3))
                    {
                        c = new Color(1f, 0.95f, 0.35f, 1f);
                    }
                    pixels[y * width + x] = c;
                }
            }

            tex.SetPixels(pixels);
            tex.Apply(false, false);
            if (s_RampPreviewHashCache.Count > 64) s_RampPreviewHashCache.Clear();
            s_RampPreviewHashCache[texId] = paramHash;
        }

        /// <summary>
        /// Checks if a custom Hair Shift grayscale texture was accidentally imported with sRGB ON (which shifts
        /// neutral 0.5 gray down to 0.214 in Linear space) and offers a 1-click fix right in the GUI.
        /// </summary>
        public static void DrawShiftTexLinearWarning(Texture tex)
        {
            if (tex == null) return;
            string assetPath = AssetDatabase.GetAssetPath(tex);
            if (string.IsNullOrEmpty(assetPath)) return;
            var imp = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (imp == null || !imp.sRGBTexture) return;

            EditorGUILayout.HelpBox(
                $"Shift 噪波图「{tex.name}」当前开启了 sRGB (Color Texture)，在线性空间会把中性灰 0.5 压暗到 0.214，导致天使环整体偏位。修改会影响所有引用这张图的材质。共享贴图请先复制并重新指定。",
                MessageType.Warning);
            if (GUILayout.Button("一键改为线性灰度 (关闭 sRGB 并重新导入)"))
            {
                imp.sRGBTexture = false;
                imp.SaveAndReimport();
                SceneView.RepaintAll();
            }
        }

        private static void SetF(Material m, string prop, float v)
        {
            if (m.HasProperty(prop)) m.SetFloat(prop, v);
        }

        private static void SetC(Material m, string prop, Color c)
        {
            if (m.HasProperty(prop)) m.SetColor(prop, c);
        }
    }
}
#endif
