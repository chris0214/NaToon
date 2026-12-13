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
        public readonly List<Material> BadHairShadowQueueMats = new List<Material>();
        public readonly List<Material> HairShadowDepthQueueConflictMats = new List<Material>();
        public readonly List<Material> ActiveFakeShadows = new List<Material>();
        public readonly List<Renderer> UnbakedHairRenderers = new List<Renderer>();
        public readonly List<TextureImporter> SrgbShiftImporters = new List<TextureImporter>();
        public readonly List<string> SrgbShiftTexNames = new List<string>();
        public readonly List<AnimationClip> RevertingSwapClips = new List<AnimationClip>();
        public int ExpectedHairStencilRef = 86;
        public int MaxFaceStencilQueue = -1;
        public bool MissingFaceReceiver;
        public readonly List<Renderer> OccupiedUV7 = new List<Renderer>();
        public bool CanReplaceFakeShadow => MaxFaceStencilQueue >= 0 && BadFaceStencilMats.Count == 0 &&
            BadHairStencilMats.Count == 0 && BadHairShadowQueueMats.Count == 0 && HairShadowDepthQueueConflictMats.Count == 0;

        public int FixableIssueCategoryCount =>
            (MultiLightDesyncMats.Count > 0 ? 1 : 0) +
            (OutlineMismatchMats.Count > 0 ? 1 : 0) +
            ((BadFaceStencilMats.Count > 0 || BadHairStencilMats.Count > 0 || BadHairShadowQueueMats.Count > 0) ? 1 : 0) +
            (ActiveFakeShadows.Count > 0 ? 1 : 0) +
            (UnbakedHairRenderers.Count > 0 ? 1 : 0) +
            (RevertingSwapClips.Count > 0 ? 1 : 0);

        public int ManualWarningCategoryCount =>
            (MissingFaceReceiver ? 1 : 0) + (OccupiedUV7.Count > 0 ? 1 : 0) +
            (SrgbShiftImporters.Count > 0 ? 1 : 0) + (HairShadowDepthQueueConflictMats.Count > 0 ? 1 : 0);
    }

    /// <summary>
    /// Pure logic module for VRChat Pre-Upload 7-Point Health Check, Safe Auto-Fix, and Per-Renderer Height Calibration.
    /// </summary>
    public static class NaToonAvatarHealthCheck
    {
        public const int CameraDepthTextureMaxQueue = 2500;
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
                int expectedRef = ResolveExpectedHairStencilRef(faceMats, hairMats);
                rpt.ExpectedHairStencilRef = expectedRef;

                int maxFaceQueue = -1;
                if (faceMats != null)
                {
                    foreach (var fm in faceMats)
                    {
                        if (!IsStencilHairShadowFaceCandidate(fm, expectedRef)) continue;
                        // Use Unity's effective Material.renderQueue (NOT serialized m_CustomRenderQueue which is -1 for "From Shader"!)
                        int fmQueue = fm.renderQueue;
                        if (fmQueue > maxFaceQueue) maxFaceQueue = fmQueue;
                        if (Mathf.RoundToInt(GetF(fm, "_StencilRef", 0f)) != expectedRef ||
                            Mathf.RoundToInt(GetF(fm, "_StencilComp", 8f)) != (int)CompareFunction.Always ||
                            Mathf.RoundToInt(GetF(fm, "_StencilPass", 0f)) != (int)StencilOp.Replace)
                        {
                            rpt.BadFaceStencilMats.Add(fm);
                        }
                    }
                }
                rpt.MaxFaceStencilQueue = maxFaceQueue;
                rpt.MissingFaceReceiver = maxFaceQueue < 0;
                foreach (var hm in hairMats)
                {
                    if (GetF(hm, "_NaUseHairShadow", 0f) > 0.5f)
                    {
                        if (Mathf.RoundToInt(GetF(hm, "_NaHairShadowStencilRef", 0f)) != expectedRef)
                        {
                            rpt.BadHairStencilMats.Add(hm);
                        }
                        // Same-queue Face & Hair (hm.renderQueue == maxFaceQueue) is NOT guaranteed to draw Face before bangs!
                        if (maxFaceQueue >= 0 && hm.renderQueue <= maxFaceQueue)
                        {
                            // Unity Built-in _CameraDepthTexture only includes queues <= 2500. Never silently push a <=2500
                            // Opaque/Cutout hair material above 2500; surface it as an explicit manual depth/queue conflict!
                            bool crossesDepthBoundary = hm.renderQueue <= CameraDepthTextureMaxQueue
                                                     && (maxFaceQueue + 1) > CameraDepthTextureMaxQueue;
                            if (crossesDepthBoundary)
                            {
                                rpt.HairShadowDepthQueueConflictMats.Add(hm);
                            }
                            else
                            {
                                rpt.BadHairShadowQueueMats.Add(hm);
                            }
                        }
                    }
                }
            }

            if (avatarRoot != null)
            {
                // Only flag legacy lilToon FakeShadow materials when NaToon Stencil Hair Shadow is active
                // and the material actually exposes lilToon visibility/mask properties that can be safely disabled.
                if (anyHairShadowOn && !rpt.MissingFaceReceiver && rpt.HairShadowDepthQueueConflictMats.Count == 0)
                {
                    rpt.ActiveFakeShadows.AddRange(
                        avatarRoot.GetComponentsInChildren<Renderer>(true)
                            .SelectMany(r => r.sharedMaterials)
                            .Where(NaToonAvatarTool.IsActiveFakeShadow)
                            .Distinct());
                }

                foreach (var r in avatarRoot.GetComponentsInChildren<Renderer>(true))
                {
                    if (!NaToonStylePresets.IsHairRenderer(r)) continue;
                    // Only require UV7 on renderers whose own hair materials actually use UV7 hair specular!
                    bool rendererWantsUV7 = r.sharedMaterials != null && r.sharedMaterials.Any(m =>
                        m != null && m.shader != null && m.shader.name.Contains("NaToon") &&
                        GetF(m, "_NaUseHairSpec", 0f) > 0.5f && GetF(m, "_NaHairNormalSource", 0f) < 1.5f);
                    if (!rendererWantsUV7) continue;

                    Mesh mesh = NaToonHairNormalBaker.GetSharedMesh(r);
                    if (NaToonHairNormalBaker.HasUV7Conflict(r, mesh)) rpt.OccupiedUV7.Add(r);
                    else if (mesh != null && !NaToonHairNormalBaker.HasBakedUV7SphericalNormals(mesh))
                        rpt.UnbakedHairRenderers.Add(r);
                }

                rpt.RevertingSwapClips.AddRange(NaToonAnimationRemapper.FindMaterialSwapClipsRevertingToStock(avatarRoot));
            }

            return rpt;
        }

        public static void ApplyAllAutoFixes(GameObject avatarRoot, AvatarHealthCheckReport rpt, List<Material> hairMats)
        {
            if (rpt == null) return;

            foreach (var m in rpt.MultiLightDesyncMats) if (m != null) NaToonStylePresets.ApplyMultiLightBlendMode(m, true, recordUndo: true);
            foreach (var m in rpt.OutlineMismatchMats) if (m != null) NaToonStylePresets.SwitchToOutlineShader(m, recordUndo: true);

            int targetRef = rpt.ExpectedHairStencilRef > 0 ? rpt.ExpectedHairStencilRef : 86;
            foreach (var fm in rpt.BadFaceStencilMats)
            {
                if (fm == null) continue;
                Undo.RecordObject(fm, "Fix Face Hair Shadow Stencil");
                SetF(fm, "_StencilRef", targetRef);
                SetF(fm, "_StencilComp", (float)CompareFunction.Always);
                SetF(fm, "_StencilPass", (float)StencilOp.Replace);
                SetF(fm, "_NaUseHairShadow", 0f);
                EditorUtility.SetDirty(fm);
            }
            foreach (var hm in rpt.BadHairStencilMats)
            {
                if (hm == null) continue;
                Undo.RecordObject(hm, "Fix Hair Shadow Stencil");
                SetF(hm, "_NaHairShadowStencilRef", targetRef);
                EditorUtility.SetDirty(hm);
            }
            if (rpt.BadFaceStencilMats.Count > 0 && hairMats != null)
            {
                foreach (var hm in hairMats)
                {
                    if (hm == null || GetF(hm, "_NaUseHairShadow", 0f) <= 0.5f) continue;
                    Undo.RecordObject(hm, "Sync Hair Shadow Stencil");
                    SetF(hm, "_NaHairShadowStencilRef", targetRef);
                    EditorUtility.SetDirty(hm);
                }
            }
            if (rpt.BadHairShadowQueueMats.Count > 0 && rpt.MaxFaceStencilQueue >= 0)
            {
                int targetHairQueue = rpt.MaxFaceStencilQueue + 1;
                foreach (var hm in rpt.BadHairShadowQueueMats)
                {
                    if (hm == null) continue;
                    // Defensive guard: never silently cross Unity Built-in _CameraDepthTexture's 2500 threshold!
                    if (hm.renderQueue <= CameraDepthTextureMaxQueue && targetHairQueue > CameraDepthTextureMaxQueue) continue;
                    Undo.RecordObject(hm, "Fix Hair Shadow RenderQueue Order");
                    hm.renderQueue = targetHairQueue;
                    EditorUtility.SetDirty(hm);
                }
            }
            if (rpt.ActiveFakeShadows.Count > 0)
            {
                // Non-destructive clone & renderer slot swap so shared vendor FakeShadow .mat assets are NEVER mutated in-place!
                NaToonAvatarTool.DisableFakeShadowMaterialsNonDestructively(avatarRoot, rpt.ActiveFakeShadows);
            }
            if (rpt.UnbakedHairRenderers.Count > 0)
            {
                // Only bake the specifically unbaked hair renderers so manually proxy-baked / tuned hair meshes are NEVER overwritten!
                NaToonAvatarTool.BakeHairUV7ForRenderers(rpt.UnbakedHairRenderers, skipAlreadyBaked: true);
            }
            // Texture importer settings are shared by every user of that asset. Warn only.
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

        internal static bool IsStencilHairShadowFaceCandidate(Material m, int targetStencilRef)
        {
            if (m == null || !m.HasProperty("_StencilRef") || targetStencilRef <= 0 || targetStencilRef > 255) return false;
            int writeMask = Mathf.RoundToInt(GetF(m, "_StencilWriteMask", 255f));
            if ((writeMask & targetStencilRef) != targetStencilRef) return false;
            string lower = m.name.ToLowerInvariant();
            if (lower.Contains("brow") || lower.Contains("lash") ||
                lower.Contains("mouth") || lower.Contains("teeth") || lower.Contains("tongue") ||
                lower.Contains("headphone") || lower.Contains("headband") || lower.Contains("headset"))
                return false;

            int curRef = Mathf.RoundToInt(GetF(m, "_StencilRef", 0f));
            int curComp = Mathf.RoundToInt(GetF(m, "_StencilComp", (float)CompareFunction.Always));
            int curPass = Mathf.RoundToInt(GetF(m, "_StencilPass", (float)StencilOp.Keep));
            // Preserve intentional non-default custom stencil setups (e.g. eyebrow-through-hair readers/writers on other refs)
            bool hasCustomOtherStencil =
                (curComp != (int)CompareFunction.Always && curRef != targetStencilRef) ||
                (curRef != 0 && curRef != targetStencilRef && curPass != (int)StencilOp.Keep);
            return !hasCustomOtherStencil;
        }

        internal static int ResolveExpectedHairStencilRef(List<Material> faceMats, List<Material> hairMats)
        {
            var activeHairRefs = new HashSet<int>();
            int firstHairRef = 0;
            if (hairMats != null)
            {
                foreach (var hm in hairMats)
                {
                    if (hm == null || GetF(hm, "_NaUseHairShadow", 0f) <= 0.5f) continue;
                    int r = Mathf.RoundToInt(GetF(hm, "_NaHairShadowStencilRef", 86f));
                    if (r > 0 && r <= 255)
                    {
                        if (firstHairRef == 0) firstHairRef = r;
                        activeHairRefs.Add(r);
                    }
                }
            }

            // 1. Prefer an existing Face writer whose ref already matches an active Hair caster (or 86 if present)
            int firstFaceWriterRef = 0;
            int matchedFaceRef = 0;
            if (faceMats != null)
            {
                foreach (var fm in faceMats)
                {
                    if (fm == null) continue;
                    string lower = fm.name.ToLowerInvariant();
                    if (lower.Contains("brow") || lower.Contains("lash") || lower.Contains("mouth") ||
                        lower.Contains("teeth") || lower.Contains("tongue"))
                        continue;
                    int r = Mathf.RoundToInt(GetF(fm, "_StencilRef", 0f));
                    int comp = Mathf.RoundToInt(GetF(fm, "_StencilComp", (float)CompareFunction.Always));
                    int pass = Mathf.RoundToInt(GetF(fm, "_StencilPass", (float)StencilOp.Keep));
                    if (r > 0 && r <= 255 && comp == (int)CompareFunction.Always && pass == (int)StencilOp.Replace)
                    {
                        if (firstFaceWriterRef == 0 || r == 86) firstFaceWriterRef = r;
                        if (activeHairRefs.Contains(r) && (matchedFaceRef == 0 || r == 86)) matchedFaceRef = r;
                    }
                }
            }

            if (matchedFaceRef > 0) return matchedFaceRef;
            if (firstFaceWriterRef > 0) return firstFaceWriterRef;
            if (firstHairRef > 0) return firstHairRef;
            return 86;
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
