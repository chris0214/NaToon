#if UNITY_EDITOR
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace lilToon
{
    /// <summary>
    /// Diagnostic result returned by NaToonAvatarHealthCheck.RunAvatarHealthCheck.
    /// Kept purely data-driven & UI-independent so Studio GUI and automated regression tests share one source of truth.
    /// </summary>
    public sealed class AvatarHealthCheckReport
    {
        public readonly List<Material> MultiLightDesyncMats = new List<Material>();
        public readonly List<Material> OutlineMismatchMats = new List<Material>();
        public readonly List<Material> BadFaceStencilMats = new List<Material>();
        public readonly List<Material> BadHairStencilMats = new List<Material>();
        public readonly List<Material> ActiveFakeShadows = new List<Material>();
        public readonly List<Renderer> UnbakedHairRenderers = new List<Renderer>();
        public readonly List<TextureImporter> SrgbShiftImporters = new List<TextureImporter>();
        public readonly List<string> SrgbShiftTexNames = new List<string>();
        public readonly List<AnimationClip> RevertingSwapClips = new List<AnimationClip>();

        public int FixableIssueCategoryCount =>
            (MultiLightDesyncMats.Count > 0 ? 1 : 0) +
            (OutlineMismatchMats.Count > 0 ? 1 : 0) +
            ((BadFaceStencilMats.Count > 0 || BadHairStencilMats.Count > 0) ? 1 : 0) +
            (ActiveFakeShadows.Count > 0 ? 1 : 0) +
            (UnbakedHairRenderers.Count > 0 ? 1 : 0) +
            (SrgbShiftImporters.Count > 0 ? 1 : 0) +
            (RevertingSwapClips.Count > 0 ? 1 : 0);
    }

    /// <summary>
    /// Pure logic module for VRChat Pre-Upload 7-Point Health Check, Safe Auto-Fix, and Per-Renderer Height Calibration.
    /// </summary>
    public static class NaToonAvatarHealthCheck
    {
        public static AvatarHealthCheckReport RunAvatarHealthCheck(
            GameObject avatarRoot,
            List<Material> allMats,
            List<Material> hairMats,
            List<Material> faceMats)
        {
            var rpt = new AvatarHealthCheckReport();

            if (allMats != null)
            {
                foreach (var m in allMats)
                {
                    if (m == null || m.shader == null) continue;
                    string sName = m.shader.name;
                    bool isOnePass = sName.Contains("OnePassTransparent");

                    if (!isOnePass && GetF(m, "_NaUseMultiLight", 0f) > 0.5f)
                    {
                        bool bodyBad = m.HasProperty("_BlendOpFA") && m.GetFloat("_BlendOpFA") >= 0.5f;
                        bool olBad = sName.Contains("Outline") && m.HasProperty("_OutlineBlendOpFA") && m.GetFloat("_OutlineBlendOpFA") >= 0.5f;
                        if (bodyBad || olBad) rpt.MultiLightDesyncMats.Add(m);
                    }
                    if (GetF(m, "_NaUseColoredOutline", 0f) > 0.5f && !sName.Contains("Outline"))
                    {
                        rpt.OutlineMismatchMats.Add(m);
                    }

                    bool usesShiftTex = GetF(m, "_NaHairUseShiftTex", 0f) > 0.5f || GetF(m, "_NaHairZigzagMode", 0f) >= 2.5f;
                    if (GetF(m, "_NaUseHairSpec", 0f) > 0.5f && usesShiftTex && m.HasProperty("_NaHairShiftTex"))
                    {
                        Texture tex = m.GetTexture("_NaHairShiftTex");
                        if (tex != null)
                        {
                            string path = AssetDatabase.GetAssetPath(tex);
                            var imp = !string.IsNullOrEmpty(path) ? AssetImporter.GetAtPath(path) as TextureImporter : null;
                            if (imp != null && imp.sRGBTexture && !rpt.SrgbShiftImporters.Contains(imp))
                            {
                                rpt.SrgbShiftImporters.Add(imp);
                                rpt.SrgbShiftTexNames.Add(tex.name);
                            }
                        }
                    }
                }
            }

            bool anyHairShadowOn = hairMats != null && hairMats.Any(m => GetF(m, "_NaUseHairShadow", 0f) > 0.5f);
            if (anyHairShadowOn)
            {
                if (faceMats != null)
                {
                    foreach (var fm in faceMats)
                    {
                        if (Mathf.RoundToInt(GetF(fm, "_StencilRef", 0f)) != 86 ||
                            Mathf.RoundToInt(GetF(fm, "_StencilComp", 8f)) != (int)CompareFunction.Always ||
                            Mathf.RoundToInt(GetF(fm, "_StencilPass", 0f)) != (int)StencilOp.Replace)
                        {
                            rpt.BadFaceStencilMats.Add(fm);
                        }
                    }
                }
                foreach (var hm in hairMats)
                {
                    if (GetF(hm, "_NaUseHairShadow", 0f) > 0.5f &&
                        Mathf.RoundToInt(GetF(hm, "_NaHairShadowStencilRef", 0f)) != 86)
                    {
                        rpt.BadHairStencilMats.Add(hm);
                    }
                }
            }

            if (avatarRoot != null)
            {
                rpt.ActiveFakeShadows.AddRange(
                    avatarRoot.GetComponentsInChildren<Renderer>(true)
                        .SelectMany(r => r.sharedMaterials)
                        .Where(m => m != null && m.shader != null
                            && (m.shader.name.Contains("FakeShadow") || m.name.ToLowerInvariant().Contains("fakeshadow"))
                            && (!m.HasProperty("_Invisible") || m.GetFloat("_Invisible") < 0.5f)
                            && (!m.HasProperty("_ColorMask") || m.GetFloat("_ColorMask") > 0.5f))
                        .Distinct());

                bool anyHairUV7Wanted = hairMats != null && hairMats.Any(m => GetF(m, "_NaUseHairSpec", 0f) > 0.5f && GetF(m, "_NaHairNormalSource", 0f) < 1.5f);
                if (anyHairUV7Wanted)
                {
                    foreach (var r in avatarRoot.GetComponentsInChildren<Renderer>(true))
                    {
                        if (r == null) continue;
                        if (r.name.ToLowerInvariant().Contains("tail")) continue;
                        bool isHairR = r.sharedMaterials.Any(m => m != null && (
                            NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair ||
                            (m.HasProperty("_NaUseHairSpec") && m.GetFloat("_NaUseHairSpec") > 0.5f)));
                        if (!isHairR) continue;
                        Mesh mesh = NaToonHairNormalBaker.GetSharedMesh(r);
                        if (mesh != null && !NaToonHairNormalBaker.HasBakedUV7SphericalNormals(mesh))
                            rpt.UnbakedHairRenderers.Add(r);
                    }
                }

                rpt.RevertingSwapClips.AddRange(NaToonAnimationRemapper.FindMaterialSwapClipsRevertingToStock(avatarRoot));
            }

            return rpt;
        }

        public static void ApplyAllAutoFixes(GameObject avatarRoot, AvatarHealthCheckReport rpt, List<Material> hairMats)
        {
            if (rpt == null) return;

            foreach (var m in rpt.MultiLightDesyncMats) NaToonStylePresets.ApplyMultiLightBlendMode(m, true, recordUndo: true);
            foreach (var m in rpt.OutlineMismatchMats) NaToonStylePresets.SwitchToOutlineShader(m, recordUndo: true);

            foreach (var fm in rpt.BadFaceStencilMats)
            {
                Undo.RecordObject(fm, "Fix Face Stencil 86");
                SetF(fm, "_StencilRef", 86f);
                SetF(fm, "_StencilComp", (float)CompareFunction.Always);
                SetF(fm, "_StencilPass", (float)StencilOp.Replace);
                SetF(fm, "_NaUseHairShadow", 0f);
                EditorUtility.SetDirty(fm);
            }
            foreach (var hm in rpt.BadHairStencilMats)
            {
                Undo.RecordObject(hm, "Fix Hair Stencil 86");
                SetF(hm, "_NaHairShadowStencilRef", 86f);
                EditorUtility.SetDirty(hm);
            }
            if (rpt.BadFaceStencilMats.Count > 0 && hairMats != null)
            {
                foreach (var hm in hairMats)
                {
                    Undo.RecordObject(hm, "Sync Hair Stencil");
                    SetF(hm, "_NaHairShadowStencilRef", 86f);
                    EditorUtility.SetDirty(hm);
                }
            }
            foreach (var fm in rpt.ActiveFakeShadows)
            {
                Undo.RecordObject(fm, "Disable Legacy FakeShadow");
                SetF(fm, "_Invisible", 1f);
                SetF(fm, "_ColorMask", 0f);
                SetF(fm, "_ZWrite", 0f);
                SetF(fm, "_StencilComp", (float)CompareFunction.Never);
                EditorUtility.SetDirty(fm);
            }
            if (rpt.UnbakedHairRenderers.Count > 0 && avatarRoot != null)
            {
                NaToonAvatarTool.BakeHairUV7ForAvatar(avatarRoot);
            }
            foreach (var imp in rpt.SrgbShiftImporters)
            {
                imp.sRGBTexture = false;
                imp.SaveAndReimport();
            }
            if (rpt.RevertingSwapClips.Count > 0 && avatarRoot != null)
            {
                // Non-destructive animation-only remap: preserves EVERY tuned NaToon material & GUID untouched!
                NaToonAnimationRemapper.RemapRevertingSwapAnimationsOnly(avatarRoot);
            }

            AssetDatabase.SaveAssets();
        }

        public static int CalibrateHeightRangeForAvatar(GameObject avatarRoot, IEnumerable<Material> mats)
        {
            if (avatarRoot == null || mats == null) return 0;
            float minY = float.MaxValue, maxY = float.MinValue;
            var matRenderers = new Dictionary<Material, List<Renderer>>();
            foreach (var r in avatarRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                minY = Mathf.Min(minY, r.bounds.min.y);
                maxY = Mathf.Max(maxY, r.bounds.max.y);
                foreach (var sm in r.sharedMaterials)
                {
                    if (sm == null) continue;
                    if (!matRenderers.TryGetValue(sm, out var list))
                    {
                        list = new List<Renderer>();
                        matRenderers[sm] = list;
                    }
                    if (!list.Contains(r)) list.Add(r);
                }
            }
            if (maxY <= minY + 0.1f) return 0;

            float rootOriginY = avatarRoot.transform.position.y;
            int mixedOriginSharedCount = 0;

            foreach (var m in mats)
            {
                if (m == null) continue;
                float originY = rootOriginY;
                if (matRenderers.TryGetValue(m, out var owners) && owners.Count > 0)
                {
                    float minOrigin = float.MaxValue, maxOrigin = float.MinValue;
                    Renderer primary = owners[0];
                    float bestSpan = -1f;
                    foreach (var r in owners)
                    {
                        float ry = r.transform.position.y;
                        minOrigin = Mathf.Min(minOrigin, ry);
                        maxOrigin = Mathf.Max(maxOrigin, ry);
                        float span = r.bounds.size.y;
                        if (span > bestSpan)
                        {
                            bestSpan = span;
                            primary = r;
                        }
                    }
                    originY = primary.transform.position.y;
                    if (maxOrigin - minOrigin > 0.05f) mixedOriginSharedCount++;
                }

                // Matches shader relY = fd.positionWS.y - unity_ObjectToWorld._m13 per renderer origin!
                Undo.RecordObject(m, "Calibrate Height Gradient Range");
                SetF(m, "_NaHeightGradBottom", minY - originY);
                SetF(m, "_NaHeightGradTop", maxY - originY);
                EditorUtility.SetDirty(m);
            }

            return mixedOriginSharedCount;
        }

        private static float GetF(Material m, string prop, float fallback)
            => (m != null && m.HasProperty(prop)) ? m.GetFloat(prop) : fallback;

        private static void SetF(Material m, string prop, float val)
        {
            if (m != null && m.HasProperty(prop)) m.SetFloat(prop, val);
        }
    }
}
#endif
