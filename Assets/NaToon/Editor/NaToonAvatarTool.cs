#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Rendering;
using UnityEngine;
using UnityEngine.Rendering;

namespace lilToon
{
    public sealed class NaToonConversionReport
    {
        public int ConvertedMaterialCount;
        public int ConvertedVariantCount;
        public readonly List<string> ConversionFailures = new List<string>();
        public int PreservedExistingNaToonCount;
        public int DisabledFakeShadowCount;
        public readonly List<string> SkippedSpecialMaterials = new List<string>();
        public readonly Dictionary<Material, Material> MaterialMap = new Dictionary<Material, Material>();
        public readonly HashSet<Material> NewlyConvertedMaterials = new HashSet<Material>();
        public readonly List<AnimationClip> AffectedAnimationClips = new List<AnimationClip>();
        public int AffectedClipKeyframeCount;
        public int RemappedAnimationClipCount;
        public int RemappedControllerCount;
        public int RemainingSwapClipCount;
        public string OutputFolder;
        public string ClonedAnimationFolder;
        internal HashSet<Material> SelectedSources;
        internal readonly HashSet<Renderer> ChangedRenderers = new HashSet<Renderer>();
        internal bool Includes(Material source) => SelectedSources == null || SelectedSources.Contains(source);
    }

    /// <summary>
    /// NaToon production user-facing Avatar material conversion, UV7 hair batch baking,
    /// shader mapping, and 16-shader compilation verification.
    /// Animation material-swap remapping lives in NaToonAnimationRemapper; Health Check lives in NaToonAvatarHealthCheck.
    /// Zero dependency on any commercial avatar, Bakery, or VRChat SDK.
    /// </summary>
    public static class NaToonAvatarTool
    {
        private const string DefaultClonedMatFolder = "Assets/NaToon_Materials";
        internal const string SourceGuidTagKey = "NaToonSourceGuid";
        internal const string RepairInputTagKey = "NaToonRepairInputGuid";
        internal const string SourceNameTagKey = "NaToonSourceName";

        public static void ClearWorldGIGlobals()
        {
            Shader.SetGlobalFloat("_UdonNaGI_Enabled", 0f);
            Shader.SetGlobalFloat("_UdonNaGI_UseTex", 0f);
            Shader.SetGlobalFloat("_UdonNaGI_ProbeBlend", 0f);
            Shader.SetGlobalFloat("_UdonNaGI_CapsuleCount", 0f);
            Shader.SetGlobalTexture("_UdonNaGI_SH_Tex", Texture2D.blackTexture);
            Shader.SetGlobalFloat("_UdonLightVolumeEnabled", 0f);
            Shader.SetGlobalFloat("_UdonPointLightVolumeCount", 0f);
            Shader.SetGlobalFloat("_Udon_LTCGI_GlobalEnable", 0f);
            Shader.SetGlobalInt("_Udon_LTCGI_ScreenCount", 0);
        }

        //----------------------------------------------------------------------------------------------------------------------
        // Menu Items for User One-Click Workflow
        //----------------------------------------------------------------------------------------------------------------------
        [MenuItem("NaToon/一键转换选中角色", false, 10)]
        public static void ConvertSelectedAvatarToNaToon()
        {
            GameObject go = Selection.activeGameObject;
            if (go == null)
            {
                EditorUtility.DisplayDialog("NaToon", "请先在 Hierarchy 中选中一个角色根节点。", "确定");
                return;
            }

            ConvertWithDialog(go);
        }

        public static List<Material> ScanConvertibleMaterials(GameObject root)
        {
            if (root == null) return new List<Material>();
            return root.GetComponentsInChildren<Renderer>(true).SelectMany(r => r.sharedMaterials)
                .Concat(NaToonAnimationRemapper.SwapMaterials(root)).Distinct()
                .Where(m => NaToonMaterialOwnership.ClassifySourceMaterial(m) == NaToonMaterialEligibility.ConvertibleLilToon)
                .OrderBy(m => m.name).ToList();
        }

        internal static void ConvertWithDialog(GameObject go, HashSet<Material> selected = null)
        {
            string targetFolder = BuildAvatarMaterialFolder(go);
            var report = ConvertAvatarHierarchyToNaToonWithReport(go, targetFolder, true, true, false, selected);
            int bakedHairCount = selected == null
                ? BakeHairUV7ForAvatar(go, skipAlreadyBaked: true, newlyConvertedMaterials: report.NewlyConvertedMaterials)
                : BakeHairUV7ForRenderers(report.ChangedRenderers, true, true, report.NewlyConvertedMaterials, false);

            if (report.AffectedAnimationClips.Count > 0)
            {
                bool remapNow = EditorUtility.DisplayDialog(
                    "检测到换装/切材质动画",
                    $"检测到该角色的 Animator / FX 控制器中有 {report.AffectedAnimationClips.Count} 个动画剪辑（{report.AffectedClipKeyframeCount} 个关键帧）引用了被转换的原版材质。\n\n" +
                    $"如果不重映射，播放这些动画时材质会切回原版 lilToon。\n\n" +
                    $"是否无损复制受影响动画与原生 AnimatorController 副本到「{targetFolder}/Animations」并自动重映射到 NaToon 材质？（兼容 VRChat FX Playable Layers，绝不修改原始动画与控制器）",
                    "无损重映射动画（推荐）", "暂不处理");
                if (remapNow)
                {
                    NaToonAnimationRemapper.RemapAvatarAnimationsNonDestructive(go, report.MaterialMap, targetFolder + "/Animations", report);
                }
            }

            AssetDatabase.SaveAssets();
            SceneView.RepaintAll();

            string preservedLine = report.PreservedExistingNaToonCount > 0
                ? $"• 已原样保留先前调好的 NaToon 材质：{report.PreservedExistingNaToonCount} 个（不重置参数）\n"
                : "";
            string variantLine = report.ConvertedVariantCount > 0
                ? $"• 其中 {report.ConvertedVariantCount} 个材质变体已转为独立副本，原材质的继承关系不变。\n"
                : "";
            string failureLine = report.ConversionFailures.Count > 0
                ? $"• 转换失败 {report.ConversionFailures.Count} 个，已保留原绑定。\n{string.Join("\n", report.ConversionFailures.Take(4))}\n"
                : "";
            string skippedLine = report.SkippedSpecialMaterials.Count > 0
                ? $"• 已保留未转换的特殊 lilToon 材质（Fur/Gem/Refraction/Multi/Tessellation/Overlay/OutlineOnly）：{report.SkippedSpecialMaterials.Count} 个（{string.Join("、", report.SkippedSpecialMaterials.Take(4))}{(report.SkippedSpecialMaterials.Count > 4 ? "…" : "")}）\n"
                : "";
            string animLine = report.RemappedAnimationClipCount > 0
                ? $"• 已无损重映射换装动画：{report.RemappedAnimationClipCount} 个剪辑（输出至 {report.ClonedAnimationFolder}）\n"
                : "";
            if (report.RemainingSwapClipCount > 0)
                animLine += $"• 仍有 {report.RemainingSwapClipCount} 个换装动画引用原材质，请在上传体检中复查。\n";

            Debug.Log($"[NaToon] 一键转换结果：{go.name}（目录 {targetFolder}，新转 {report.ConvertedMaterialCount} 个，失败 {report.ConversionFailures.Count} 个，保留已有 NaToon {report.PreservedExistingNaToonCount} 个，跳过特殊材质 {report.SkippedSpecialMaterials.Count} 个，烘焙头发 UV7：{bakedHairCount} 个，受影响动画：{report.AffectedAnimationClips.Count} 个，已重映射：{report.RemappedAnimationClipCount} 个）");
            EditorUtility.DisplayDialog(
                report.ConversionFailures.Count == 0 ? "NaToon 一键转换完成" : "NaToon 部分材质未转换",
                $"角色「{go.name}」转换结果（原版 lilToon 材质、原动画与原控制器均未修改）：\n\n" +
                failureLine +
                $"• 新材质目录：{targetFolder}\n" +
                $"• 本次新转换 NaToon 材质：{report.ConvertedMaterialCount} 个\n" +
                variantLine + preservedLine +
                $"• 自动烘焙 UV7 球形法线头发网格：{bakedHairCount} 个\n" +
                skippedLine +
                animLine +
                $"\n接下来可点击菜单「NaToon / NaToon」选风格或做 VRChat 上传前体检。",
                "好的");
        }

        [MenuItem("NaToon/诊断/验证 Shader 编译", false, 90)]
        public static void MenuVerifyNaToonShaders()
        {
            int errors, warnings;
            int total = VerifyNaToonShaders(out errors, out warnings);
            EditorUtility.DisplayDialog(
                "NaToon Shader 编译体检",
                $"共检查 {total} 个 NaToon 着色器：\n• 编译错误：{errors}\n• 编译警告：{warnings}\n\n详细信息已输出至 Unity Console。",
                "确定");
        }

        public static string BuildAvatarMaterialFolder(GameObject root)
        {
            if (root != null)
            {
                // If this avatar already holds converted NaToon materials under DefaultClonedMatFolder, reuse its exact folder!
                string normDefault = DefaultClonedMatFolder + "/";
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    foreach (var m in r.sharedMaterials)
                    {
                        if (m == null || m.shader == null || !m.shader.name.Contains("NaToon")) continue;
                        string p = AssetDatabase.GetAssetPath(m)?.Replace('\\', '/') ?? "";
                        if (p.StartsWith(normDefault, StringComparison.OrdinalIgnoreCase))
                        {
                            string dir = Path.GetDirectoryName(p)?.Replace('\\', '/');
                            if (!string.IsNullOrEmpty(dir)) return dir;
                        }
                    }
                }
            }

            string previous = NaToonRestore.PreviousFolder(root);
            if (previous != null && previous.StartsWith(DefaultClonedMatFolder + "/", StringComparison.OrdinalIgnoreCase))
                return previous;
            string safeName = SanitizeAssetName(root != null ? root.name : "Avatar");
            string baseFolder = DefaultClonedMatFolder + "/" + safeName;
            // Prevent a second avatar with the same root GameObject name from overwriting an existing avatar's tuned materials!
            if (AssetDatabase.IsValidFolder(baseFolder))
            {
                string[] existingMats = AssetDatabase.FindAssets("t:Material", new[] { baseFolder });
                if (existingMats != null && existingMats.Length > 0)
                {
                    return AssetDatabase.GenerateUniqueAssetPath(baseFolder);
                }
            }
            return baseFolder;
        }

        //----------------------------------------------------------------------------------------------------------------------
        // Shader Classification & Mapping (Self-Contained — Zero Dependency on lilShaderUtils!)
        //----------------------------------------------------------------------------------------------------------------------
        public static bool IsUnsupportedSpecialLilToonShader(Shader src)
        {
            if (src == null) return false;
            string lower = src.name.ToLowerInvariant();
            if (!lower.Contains("liltoon")) return false;
            if (lower.Contains("natoon") || lower.Contains("fakeshadow")) return false;
            return lower.Contains("fur") || lower.Contains("gem") || lower.Contains("refraction") ||
                   lower.Contains("multi") || lower.Contains("tessellation") || lower.Contains("overlay") ||
                   lower.Contains("outlineonly") || lower.Contains("lite");
        }

        public static Shader MapToNaToonShader(Shader src)
        {
            if (src == null) return Shader.Find("NaToon");
            string name = src.name;
            if (name.Contains("NaToon") || name.Contains("FakeShadow")) return src;
            if (IsUnsupportedSpecialLilToonShader(src)) return src;

            string lower   = name.ToLowerInvariant();
            bool isOutline = lower.Contains("outline");
            bool isCutout  = lower.Contains("cutout");
            bool isTrans   = lower.Contains("transparent");
            bool isOnePass = lower.Contains("onepass");
            bool isTwoPass = lower.Contains("twopass");

            string targetName = "NaToon";
            if (isTrans)
            {
                if (isTwoPass) targetName = isOutline ? "Hidden/NaToon/TwoPassTransparentOutline" : "Hidden/NaToon/TwoPassTransparent";
                else if (isOnePass) targetName = isOutline ? "Hidden/NaToon/OnePassTransparentOutline" : "Hidden/NaToon/OnePassTransparent";
                else targetName = isOutline ? "Hidden/NaToon/TransparentOutline" : "Hidden/NaToon/Transparent";
            }
            else if (isCutout)
            {
                targetName = isOutline ? "Hidden/NaToon/CutoutOutline" : "Hidden/NaToon/Cutout";
            }
            else if (isOutline)
            {
                targetName = "Hidden/NaToon/OpaqueOutline";
            }

            Shader dst = Shader.Find(targetName);
            if (dst == null)
            {
                Debug.LogError("[NaToon] Could not find shader: " + targetName);
                return src;
            }
            return dst;
        }

        //----------------------------------------------------------------------------------------------------------------------
        // Avatar Hierarchy Conversion & Single-Material Conversion
        //----------------------------------------------------------------------------------------------------------------------
        public static void ConvertAvatarHierarchyToNaToon(GameObject root, string matSaveFolder, bool highQuality, bool cloneMaterials)
        {
            ConvertAvatarHierarchyToNaToonWithReport(root, matSaveFolder, highQuality, cloneMaterials, autoRemapAnimations: false);
        }

        public static NaToonConversionReport ConvertAvatarHierarchyToNaToonWithReport(
            GameObject root,
            string matSaveFolder,
            bool highQuality,
            bool cloneMaterials,
            bool autoRemapAnimations = false,
            HashSet<Material> selectedSources = null)
        {
            if (string.IsNullOrEmpty(matSaveFolder) && root != null)
            {
                matSaveFolder = BuildAvatarMaterialFolder(root);
            }
            var report = new NaToonConversionReport { OutputFolder = matSaveFolder, SelectedSources = selectedSources };
            if (root == null) return report;
            if (cloneMaterials) EnsureAssetFolder(matSaveFolder);

            var matCache = report.MaterialMap;
            var usedAssetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skippedSet = new HashSet<Material>();
            var preservedSet = new HashSet<Material>();
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            const int faceStencilRef = 86;

            // Pre-pass: index every proven existing NaToon material on the avatar AND in matSaveFolder
            // so hierarchy order can NEVER let a newly added stock accessory overwrite an existing tuned NaToon material.
            var materialIndex = new NaToonMaterialIndex(usedAssetPaths);
            materialIndex.IndexAvatarAndFolder(root, cloneMaterials ? matSaveFolder : null);

            foreach (var r in renderers)
            {
                var mats = r.sharedMaterials;
                bool changed = false;

                for (int i = 0; i < mats.Length; i++)
                {
                    Material srcMat = mats[i];
                    if (srcMat == null || srcMat.shader == null) continue;

                    NaToonMaterialEligibility eligibility = NaToonMaterialOwnership.ClassifySourceMaterial(srcMat);

                    // Preserve already-converted NaToon materials untouched so adding a new stock lilToon accessory
                    // and re-running one-click conversion NEVER resets the user's previously tuned materials!
                    if (eligibility == NaToonMaterialEligibility.AlreadyNaToon)
                    {
                        materialIndex.IndexMaterial(srcMat);
                        matCache[srcMat] = srcMat;
                        if (preservedSet.Add(srcMat)) report.PreservedExistingNaToonCount++;
                        continue;
                    }

                    // Always check current source shader eligibility BEFORE attempting clone reuse so a source material
                    // that was later switched to a special shader (Fur/Gem/Refraction/etc.) is skipped, not downgraded!
                    if (eligibility == NaToonMaterialEligibility.UnsupportedSpecial)
                    {
                        if (skippedSet.Add(srcMat))
                        {
                            string entry = $"{srcMat.name} ({srcMat.shader.name})";
                            report.SkippedSpecialMaterials.Add(entry);
                            Debug.LogWarning($"[NaToon] 跳过特殊 lilToon 材质以避免特征丢失：{entry}");
                        }
                        continue;
                    }

                    if (eligibility == NaToonMaterialEligibility.NonLilToon || !report.Includes(srcMat)) continue;

                    // If an already-tuned NaToon clone for this exact convertible lilToon source already exists,
                    // reuse it directly instead of overwriting its tuned parameters with defaults!
                    if (eligibility == NaToonMaterialEligibility.ConvertibleLilToon &&
                        cloneMaterials &&
                        materialIndex.TryFindProvenMatch(srcMat, out Material reusedTuned) &&
                        reusedTuned != null)
                    {
                        matCache[srcMat] = reusedTuned;
                        if (preservedSet.Add(reusedTuned)) report.PreservedExistingNaToonCount++;
                        if (reusedTuned != srcMat)
                        {
                            mats[i] = reusedTuned;
                            changed = true;
                        }
                        continue;
                    }

                    Material converted = ConvertSingleMaterialIfSupported(
                        srcMat, matSaveFolder, highQuality, cloneMaterials, faceStencilRef,
                        matCache, usedAssetPaths, skippedSet, report);
                    if (converted != null)
                    {
                        materialIndex.IndexMaterial(converted);
                        if (converted != srcMat)
                        {
                            mats[i] = converted;
                            changed = true;
                        }
                    }
                }

                if (changed)
                {
                    Undo.RecordObject(r, "Assign NaToon Materials");
                    report.ChangedRenderers.Add(r);
                    r.sharedMaterials = mats;
                    EditorUtility.SetDirty(r);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(r);
                }
            }

            // Wait until every slot has been converted. Never remove the original shadow
            // on a hair-only avatar, an invalid receiver, or an unresolved draw-order conflict.
            if (cloneMaterials && (selectedSources == null || report.ChangedRenderers.Any(NaToonStylePresets.IsHairRenderer)) &&
                renderers.Any(r => r.sharedMaterials.Any(IsLilToonFakeShadowMaterial)))
            {
                var current = renderers.Where(r => r.enabled && r.gameObject.activeInHierarchy)
                    .SelectMany(r => r.sharedMaterials).Where(m => m != null && m.HasProperty("_NaUseHairShadow")).Distinct().ToList();
                var hair = current.Where(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair).ToList();
                var face = current.Where(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Face).ToList();
                var check = NaToonAvatarHealthCheck.RunAvatarHealthCheck(null, current, hair, face);
                if (check.CanReplaceFakeShadow)
                    DisableFakeShadowMaterialsNonDestructively(root,
                        renderers.SelectMany(r => r.sharedMaterials).Where(IsActiveFakeShadow), report, usedAssetPaths);
            }

            // Scan Animator / VRCAvatarDescriptor AnimationClips for material-swap curves (strictly read-only;
            // RemapAvatarAnimationsNonDestructive converts any unmapped stock materials AFTER indexing existing tuned clones!)
            NaToonAnimationRemapper.ScanAnimationMaterialReferences(
                root, matSaveFolder, highQuality, cloneMaterials, faceStencilRef,
                matCache, usedAssetPaths, skippedSet, report, convertUnmappedMaterials: false);

            report.RemainingSwapClipCount = report.AffectedAnimationClips.Count;
            if (autoRemapAnimations && report.AffectedAnimationClips.Count > 0 && cloneMaterials)
            {
                NaToonAnimationRemapper.RemapAvatarAnimationsNonDestructive(root, matCache, matSaveFolder + "/Animations", report);
            }

            return report;
        }

        /// <summary>
        /// Returns a globally unique source asset key. Standalone assets use their GUID (backward-compatible with
        /// existing NaToonSourceGuid tags); embedded sub-assets (such as FBX-embedded materials) append ":localId"
        /// so multiple sub-assets inside the same FBX never collide during animation remapping.
        /// </summary>
        internal static string ComputeSourceAssetKey(UnityEngine.Object asset)
        {
            if (asset == null) return "";
            if (AssetDatabase.TryGetGUIDAndLocalFileIdentifier(asset, out string guid, out long localId) && !string.IsNullOrEmpty(guid))
            {
                if (!AssetDatabase.IsMainAsset(asset) && localId != 0)
                {
                    return $"{guid}:{localId}";
                }
                return guid;
            }
            string assetPath = AssetDatabase.GetAssetPath(asset);
            return !string.IsNullOrEmpty(assetPath) ? AssetDatabase.AssetPathToGUID(assetPath) : "";
        }

        internal static bool HasSavedSceneOrPrefabReference(string assetPath)
        {
            // Called only on rebake / re-remap of a generated asset, not during UI polling.
            var containers = AssetDatabase.FindAssets("t:Prefab", new[] { "Assets" })
                .Concat(AssetDatabase.FindAssets("t:Scene", new[] { "Assets" }))
                .Select(AssetDatabase.GUIDToAssetPath).Where(p => p.EndsWith(".prefab") || p.EndsWith(".unity")).ToArray();
            return containers.Length > 0 && AssetDatabase.GetDependencies(containers, true).Contains(assetPath);
        }

        internal static Material FindOriginalMaterial(Material m, bool fakeShadow = false)
        {
            string key = m.GetTag(SourceGuidTagKey, false, "");
            if (string.IsNullOrEmpty(key)) return null;
            string path = AssetDatabase.GUIDToAssetPath(key.Split(':')[0]);
            if (string.IsNullOrEmpty(path)) return null;
            return AssetDatabase.LoadAllAssetsAtPath(path).OfType<Material>().FirstOrDefault(src =>
                src != m && ComputeSourceAssetKey(src) == key &&
                NaToonMaterialOwnership.ClassifySourceMaterial(src) == (fakeShadow
                    ? NaToonMaterialEligibility.FakeShadow : NaToonMaterialEligibility.ConvertibleLilToon));
        }

        internal static bool IsActiveFakeShadow(Material m)
        {
            return IsLilToonFakeShadowMaterial(m) && (m.HasProperty("_Invisible") || m.HasProperty("_ColorMask"))
                && (!m.HasProperty("_Invisible") || m.GetFloat("_Invisible") < 0.5f)
                && (!m.HasProperty("_ColorMask") || m.GetFloat("_ColorMask") > 0.5f);
        }

        internal static bool IsLilToonFakeShadowMaterial(Material mat)
        {
            if (mat == null || mat.shader == null) return false;
            string sName = mat.shader.name;
            return sName.Contains("lilToon") && (sName.Contains("FakeShadow") ||
                mat.name.IndexOf("FakeShadow", StringComparison.OrdinalIgnoreCase) >= 0);
        }

        internal static string ComputeShortSourceTag(UnityEngine.Object asset, string fallbackKey)
        {
            string sourceKey = ComputeSourceAssetKey(asset);
            if (!string.IsNullOrEmpty(sourceKey))
            {
                // Standalone asset GUID -> preserve exact 8-char GUID prefix for backward compatibility
                if (!sourceKey.Contains(":") && sourceKey.Length >= 8)
                {
                    return sourceKey.Substring(0, 8);
                }
                unchecked
                {
                    uint h = 2166136261u;
                    for (int i = 0; i < sourceKey.Length; i++)
                    {
                        h ^= sourceKey[i];
                        h *= 16777619u;
                    }
                    return h.ToString("x8");
                }
            }
            unchecked
            {
                int hash = 17;
                if (!string.IsNullOrEmpty(fallbackKey))
                {
                    for (int i = 0; i < fallbackKey.Length; i++) hash = hash * 31 + fallbackKey[i];
                }
                if (asset != null) hash = hash * 31 + asset.GetInstanceID();
                return (hash & 0x7FFFFFFF).ToString("x8");
            }
        }

        private static string ResolveUniqueMaterialOutputPath(
            string matSaveFolder,
            Material srcMat,
            string suffix,
            HashSet<string> usedAssetPaths,
            bool allowReuseOwnedSameSource = false)
        {
            string normFolder = matSaveFolder.Replace('\\', '/').TrimEnd('/');
            string srcPath = AssetDatabase.GetAssetPath(srcMat)?.Replace('\\', '/') ?? "";
            bool srcIsAlreadyConverted = srcMat != null && srcMat.shader != null && srcMat.shader.name.Contains("NaToon");
            if (srcIsAlreadyConverted &&
                !string.IsNullOrEmpty(srcPath) &&
                srcPath.StartsWith(normFolder + "/", StringComparison.OrdinalIgnoreCase) &&
                srcPath.EndsWith(suffix + ".mat", StringComparison.OrdinalIgnoreCase))
            {
                usedAssetPaths.Add(srcPath);
                return srcPath;
            }

            string baseName = SanitizeAssetName(srcMat.name);
            if (baseName.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                baseName = baseName.Substring(0, baseName.Length - suffix.Length);
            }
            string tag = ComputeShortSourceTag(srcMat, srcMat.name);
            string srcKey = ComputeSourceAssetKey(srcMat);

            bool IsSlotUsable(string path)
            {
                NaToonPathSlotStatus slot = NaToonMaterialOwnership.InspectMaterialOutputSlot(
                    path, srcMat, srcPath, srcKey, suffix, usedAssetPaths);
                if (slot == NaToonPathSlotStatus.Available) return true;
                return allowReuseOwnedSameSource && slot == NaToonPathSlotStatus.OwnedBySameSource;
            }

            string candidate = $"{normFolder}/{baseName}_{tag}{suffix}.mat";
            int dedupe = 2;
            while (!IsSlotUsable(candidate))
            {
                candidate = $"{normFolder}/{baseName}_{tag}_{dedupe}{suffix}.mat";
                dedupe++;
            }
            usedAssetPaths.Add(candidate);
            return candidate;
        }

        internal static Material ConvertSingleMaterialIfSupported(
            Material srcMat,
            string matSaveFolder,
            bool highQuality,
            bool cloneMaterials,
            int faceStencilRef,
            Dictionary<Material, Material> matCache,
            HashSet<string> usedAssetPaths,
            HashSet<Material> skippedSet,
            NaToonConversionReport report)
        {
            if (srcMat == null || srcMat.shader == null) return null;
            if (matCache.TryGetValue(srcMat, out Material cached)) return cached;

            string shaderName = srcMat.shader.name;
            NaToonMaterialEligibility eligibility = NaToonMaterialOwnership.ClassifySourceMaterial(srcMat);

            // Already NaToon -> preserve untouched!
            if (eligibility == NaToonMaterialEligibility.AlreadyNaToon)
            {
                matCache[srcMat] = srcMat;
                return srcMat;
            }

            // Only the avatar-wide pass can establish that the replacement shadow works.
            if (eligibility == NaToonMaterialEligibility.FakeShadow) return null;

            // Preserve special lilToon shaders (Fur, Gem, Refraction, Multi, Tessellation, Overlay, OutlineOnly) untouched!
            if (eligibility == NaToonMaterialEligibility.UnsupportedSpecial)
            {
                if (skippedSet.Add(srcMat))
                {
                    string entry = $"{srcMat.name} ({shaderName})";
                    report.SkippedSpecialMaterials.Add(entry);
                    Debug.LogWarning($"[NaToon] 跳过特殊 lilToon 材质以避免特征丢失：{entry}");
                }
                return null;
            }

            if (eligibility != NaToonMaterialEligibility.ConvertibleLilToon) return null;

            Material Fail(string reason)
            {
                if (skippedSet.Add(srcMat))
                {
                    string message = $"「{srcMat.name}」{reason}";
                    report.ConversionFailures.Add(message);
                    Debug.LogWarning("[NaToon] " + message, srcMat);
                }
                return null;
            }

            if (srcMat.isVariant && !cloneMaterials)
                return Fail("不能直接修改材质变体的 Shader，请使用副本转换。");

            Shader targetShader = MapToNaToonShader(srcMat.shader);
            if (targetShader == null || !targetShader.name.Contains("NaToon"))
                return Fail($"找不到与「{shaderName}」对应的 NaToon 着色器。");

            // Take the visible values from the currently bound material, even when the
            // original identified for restore is several failed V5.0 conversions away.
            Material origin = NaToonMaterialOwnership.VariantOrigin(srcMat);
            Material dstMat = cloneMaterials ? CreateIndependentCopy(srcMat) : srcMat;
            if (!cloneMaterials) Undo.RecordObject(dstMat, "Convert Material To NaToon");
            // A variant can inherit a custom queue while its serialized queue is still -1.
            int savedQueue = srcMat.isVariant && srcMat.renderQueue != srcMat.shader.renderQueue
                ? srcMat.renderQueue : lilMaterialUtils.GetTrueRenderQueue(dstMat);
            dstMat.shader = targetShader;
            if (dstMat.isVariant || dstMat.shader != targetShader)
            {
                if (cloneMaterials) UnityEngine.Object.DestroyImmediate(dstMat);
                return Fail("无法切换到目标 Shader。");
            }
            dstMat.renderQueue = savedQueue;

            if (cloneMaterials)
            {
                // Persist only after the shader switch succeeds. Never overwrite legacy copies.
                string path = ResolveUniqueMaterialOutputPath(matSaveFolder, origin, "_NaToon", usedAssetPaths);
                dstMat.name = Path.GetFileNameWithoutExtension(path);
                AssetDatabase.CreateAsset(dstMat, path);
                if (AssetDatabase.LoadAssetAtPath<Material>(path) != dstMat || dstMat.shader != targetShader)
                {
                    if (!AssetDatabase.Contains(dstMat)) UnityEngine.Object.DestroyImmediate(dstMat);
                    return Fail("无法保存有效的 NaToon 副本。");
                }
            }

            ApplyInitialNaToonMaterialDefaults(dstMat, highQuality, faceStencilRef);

            string origSrcKey = ComputeSourceAssetKey(origin);
            if (!string.IsNullOrEmpty(origSrcKey))
            {
                dstMat.SetOverrideTag(SourceGuidTagKey, origSrcKey);
                dstMat.SetOverrideTag(SourceNameTagKey, origin.name);
                // Distinct failed copies of the same variant can have different user edits.
                if (origin != srcMat) dstMat.SetOverrideTag(RepairInputTagKey, ComputeSourceAssetKey(srcMat));
            }

            EditorUtility.SetDirty(dstMat);
            matCache[srcMat] = dstMat;
            report.NewlyConvertedMaterials.Add(dstMat);
            if (srcMat.isVariant) report.ConvertedVariantCount++;
            report.ConvertedMaterialCount++;
            return dstMat;
        }

        private static Material CreateDisabledFakeShadowClone(Material srcMat, string matSaveFolder,
            Dictionary<Material, Material> matCache, HashSet<string> usedAssetPaths, NaToonConversionReport report)
        {
            var hiddenMat = CreateIndependentCopy(srcMat);
            hiddenMat.name = srcMat.name + "_DisabledForNaToon";
            if (hiddenMat.HasProperty("_Invisible"))   hiddenMat.SetFloat("_Invisible", 1f);
            if (hiddenMat.HasProperty("_ColorMask"))   hiddenMat.SetFloat("_ColorMask", 0f);
            if (hiddenMat.HasProperty("_ZWrite"))      hiddenMat.SetFloat("_ZWrite", 0f);
            if (hiddenMat.HasProperty("_StencilComp")) hiddenMat.SetFloat("_StencilComp", (float)CompareFunction.Never);
            if (hiddenMat.HasProperty("_Color"))
            {
                Color c = hiddenMat.GetColor("_Color");
                c.a = 0f;
                hiddenMat.SetColor("_Color", c);
            }

            string origSrcKey = ComputeSourceAssetKey(srcMat);
            if (!string.IsNullOrEmpty(origSrcKey))
            {
                hiddenMat.SetOverrideTag(SourceGuidTagKey, origSrcKey);
                hiddenMat.SetOverrideTag(SourceNameTagKey, srcMat.name);
            }
            string path = ResolveUniqueMaterialOutputPath(matSaveFolder, srcMat, "_DisabledForNaToon", usedAssetPaths, allowReuseOwnedSameSource: false);
            AssetDatabase.CreateAsset(hiddenMat, path);
            if (AssetDatabase.LoadAssetAtPath<Material>(path) != hiddenMat) return null;
            EditorUtility.SetDirty(hiddenMat);
            matCache[srcMat] = hiddenMat;
            report.DisabledFakeShadowCount++;
            return hiddenMat;
        }

        internal static void DisableFakeShadowMaterialsNonDestructively(GameObject avatarRoot, IEnumerable<Material> activeFakeShadows,
            NaToonConversionReport report = null, HashSet<string> usedAssetPaths = null)
        {
            if (avatarRoot == null || activeFakeShadows == null) return;
            var targets = new HashSet<Material>(activeFakeShadows.Where(IsActiveFakeShadow));
            if (targets.Count == 0) return;

            string matSaveFolder = report?.OutputFolder ?? BuildAvatarMaterialFolder(avatarRoot);
            EnsureAssetFolder(matSaveFolder);
            report ??= new NaToonConversionReport { OutputFolder = matSaveFolder };
            var matCache = report.MaterialMap;
            usedAssetPaths ??= new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var r in avatarRoot.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                var mats = r.sharedMaterials;
                bool changed = false;
                for (int i = 0; i < mats.Length; i++)
                {
                    Material srcMat = mats[i];
                    if (srcMat == null || !targets.Contains(srcMat)) continue;

                    if (!matCache.TryGetValue(srcMat, out Material disabledMat))
                        disabledMat = CreateDisabledFakeShadowClone(srcMat, matSaveFolder, matCache, usedAssetPaths, report);

                    if (disabledMat != null && disabledMat != srcMat)
                    {
                        mats[i] = disabledMat;
                        changed = true;
                    }
                }

                if (changed)
                {
                    Undo.RecordObject(r, "Replace Legacy FakeShadow With Disabled Clone");
                    r.sharedMaterials = mats;
                    EditorUtility.SetDirty(r);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(r);
                }
            }
        }

        private static Material CreateIndependentCopy(Material source)
        {
            var copy = new Material(source);
            // Unity copies the parent link as well. Flatten only the transient copy
            // before setting the shader, so inherited values and local overrides survive.
            if (copy.isVariant) copy.parent = null;
            return copy;
        }

        private static void ApplyInitialNaToonMaterialDefaults(Material dstMat, bool highQuality, int faceStencilRef)
        {
            NaToonMaterialRole role = NaToonStylePresets.DetectRole(dstMat);
            bool isFace = role == NaToonMaterialRole.Face;
            bool isSkin = role == NaToonMaterialRole.Skin;
            bool isFaceEffect = role == NaToonMaterialRole.Effect;
            bool isHair = role == NaToonMaterialRole.Hair;
            bool isEye = role == NaToonMaterialRole.Eye;

            if (isFaceEffect)
            {
                NaToonStylePresets.ApplyMultiLightBlendMode(dstMat, enableMultiLight: false, recordUndo: false);
                dstMat.SetFloat("_NaUseGTTonemap", 0f);
            }
            else
            {
                NaToonStylePresets.ApplyStylePreset(dstMat, NaToonStylePresetId.Balanced, role, recordUndo: false,
                    tonemapModeOverride: isEye ? 0 : 1, bloomGuardLimitOverride: 0.88f);
            }

            // 1. Dual-tier Soft Shadow (Eco=1, High=2)
            dstMat.SetFloat("_NaSoftShadowMode", (isFaceEffect || isEye) ? 0f : (highQuality ? 2f : 1f));
            dstMat.SetFloat("_NaSoftShadowRadius", highQuality ? 3.2f : 2.4f);
            dstMat.SetFloat("_NaSoftShadowPenumbra", 0.75f);
            dstMat.SetFloat("_NaSoftShadowBias", 0.004f);

            // 2. Screen-Space Contact Shadows (SSCS)
            // Some avatars share one Body material between the face and the rest of the skin.
            dstMat.SetFloat("_NaUseSSCS", (isFace || isSkin || isFaceEffect || isEye) ? 0f : 1f);
            dstMat.SetFloat("_NaSSCSLength", isFace ? 0.045f : 0.07f);
            dstMat.SetFloat("_NaSSCSThickness", 0.028f);
            dstMat.SetFloat("_NaSSCSStrength", isFace ? 0.50f : 0.72f);
            dstMat.SetFloat("_NaSSCSBias", 0.0028f);

            // 3. Screen-Space Equal-Width Rim Light
            bool preserveRim = NaToonStylePresets.PreserveStockRim(dstMat, role);
            dstMat.SetFloat("_NaProtectHighlights", (isEye || isFace || preserveRim) ? 1f : 0f);
            dstMat.SetFloat("_NaUseSSRim", (isFaceEffect || isEye || preserveRim) ? 0f : 1f);
            if (!isFaceEffect && !isEye && !preserveRim && dstMat.HasProperty("_UseRim") && dstMat.GetFloat("_UseRim") > 0.5f
                && (!dstMat.HasProperty("_RimBlendMode") || Mathf.RoundToInt(dstMat.GetFloat("_RimBlendMode")) == 1))
            {
                dstMat.SetFloat("_UseRim", 0f);
            }
            dstMat.SetColor("_NaSSRimColor", isFace
                ? new Color(1.02f, 0.96f, 0.94f, 0.60f)
                : new Color(1.00f, 0.99f, 1.02f, 0.78f));
            dstMat.SetFloat("_NaSSRimWidth", isFace ? 1.8f : 3.2f);
            dstMat.SetFloat("_NaSSRimThreshold", 0.045f);
            dstMat.SetFloat("_NaSSRimSoftness", 0.055f);
            dstMat.SetFloat("_NaSSRimLightDirWeight", 0.80f);
            dstMat.SetFloat("_NaSSRimFresnelMask", isFace ? 0.55f : 0.35f);
            dstMat.SetFloat("_NaSSRimShadowMask", 0.25f);
            dstMat.SetFloat("_NaSSRimEnableLighting", 0.72f);
            dstMat.SetFloat("_NaSSRimFallbackFresnel", 1f);

            // 4. World-Space Stencil Face Hair Cast Shadow
            if (isFace)
            {
                if (NaToonAvatarHealthCheck.IsStencilHairShadowFaceCandidate(dstMat, faceStencilRef))
                {
                    dstMat.SetFloat("_StencilRef", faceStencilRef);
                    dstMat.SetFloat("_StencilComp", (float)CompareFunction.Always);
                    dstMat.SetFloat("_StencilPass", (float)StencilOp.Replace);
                }
                dstMat.SetFloat("_NaUseHairShadow", 0f);
                if (dstMat.HasProperty("_ShadowReceive")) dstMat.SetFloat("_ShadowReceive", 0.50f);
            }
            else if (isHair)
            {
                dstMat.SetFloat("_NaUseHairShadow", 1f);
                dstMat.SetFloat("_NaHairShadowStencilRef", faceStencilRef);
                dstMat.SetColor("_NaHairShadowColor", new Color(0.76f, 0.60f, 0.64f, 0.68f));
                dstMat.SetVector("_NaHairShadowOffset", new Vector4(0.011f, 0.013f, 0.0f, 0.0f));
                dstMat.SetFloat("_NaHairShadowLightFollow", 0.88f);
                dstMat.SetFloat("_NaHairShadowDepthBias", 0.006f);
                dstMat.SetFloat("_NaHairShadowCutoff", 0.05f);
                dstMat.SetFloat("_NaHairShadowUpClamp", 0.65f);
            }
            else
            {
                dstMat.SetFloat("_NaUseHairShadow", 0f);
            }

            // 5. Real-Time Global Illumination & Multi-Light Interaction
            dstMat.SetFloat("_NaUseRealtimeGI", isFaceEffect ? 0f : 1f);
            dstMat.SetFloat("_NaWorldLightMatch", isFaceEffect ? 0f : 0.78f);
            dstMat.SetFloat("_NaDarkShadowLift", isFaceEffect ? 0f : 0.38f);
            dstMat.SetFloat("_NaGIStrength", 0.85f);
            dstMat.SetFloat("_NaGIShadowBounce", 0.70f);
            dstMat.SetFloat("_NaGIFaceCleanliness", isFace ? 0.76f : (isSkin ? 0.42f : 0.18f));
            dstMat.SetFloat("_NaGIRimCoupling", 0.80f);
            dstMat.SetFloat("_NaGIHairShadowCoupling", 0.60f);
            dstMat.SetFloat("_NaUseLTCGI", isFaceEffect ? 0f : 1f);
            dstMat.SetFloat("_NaLTCGIDiffuseStr", 0.85f);
            dstMat.SetFloat("_NaLTCGISpecStr", isFace ? 0.35f : 0.65f);
            dstMat.SetFloat("_NaLTCGIRoughness", role == NaToonMaterialRole.MetalHard ? 0.22f : 0.38f);
            dstMat.SetFloat("_NaUseIBL", 0f);
        }

        //----------------------------------------------------------------------------------------------------------------------
        // Public Compatibility Forwarding Delegates (Implementation owned by NaToonAnimationRemapper)
        //----------------------------------------------------------------------------------------------------------------------
        public static List<AnimationClip> FindMaterialSwapClipsRevertingToStock(GameObject root)
            => NaToonAnimationRemapper.FindMaterialSwapClipsRevertingToStock(root);

        public static NaToonConversionReport RemapRevertingSwapAnimationsOnly(GameObject root, string targetFolder = null)
            => NaToonAnimationRemapper.RemapRevertingSwapAnimationsOnly(root, targetFolder);

        public static int RemapAvatarAnimationsNonDestructive(
            GameObject root,
            Dictionary<Material, Material> matMap,
            string animSaveFolder,
            NaToonConversionReport report = null)
            => NaToonAnimationRemapper.RemapAvatarAnimationsNonDestructive(root, matMap, animSaveFolder, report);

        //----------------------------------------------------------------------------------------------------------------------
        // Hair UV7 Batch Baker, Asset Path Helpers & 16-Shader Compiler Verifier
        //----------------------------------------------------------------------------------------------------------------------
        public static int BakeHairUV7ForAvatar(GameObject root, bool skipAlreadyBaked = true)
        {
            if (root == null) return 0;
            return BakeHairUV7ForRenderers(root.GetComponentsInChildren<Renderer>(true), skipAlreadyBaked,
                preserveExplicitCustomMode: false, enableHairSpecOnBaked: true);
        }

        public static int BakeHairUV7ForAvatar(GameObject root, bool skipAlreadyBaked, HashSet<Material> newlyConvertedMaterials)
        {
            if (root == null) return 0;
            bool preserveExisting = newlyConvertedMaterials != null;
            return BakeHairUV7ForRenderers(
                root.GetComponentsInChildren<Renderer>(true),
                skipAlreadyBaked,
                preserveExplicitCustomMode: preserveExisting,
                forceEnableMaterials: newlyConvertedMaterials,
                enableHairSpecOnBaked: false);
        }

        public static int BakeHairUV7ForRenderers(
            IEnumerable<Renderer> renderers,
            bool skipAlreadyBaked = true,
            bool preserveExplicitCustomMode = true,
            HashSet<Material> forceEnableMaterials = null,
            bool enableHairSpecOnBaked = true)
        {
            if (renderers == null) return 0;
            int bakedCount = 0;
            var seen = new HashSet<Renderer>();
            foreach (var r in renderers)
            {
                if (r == null || !seen.Add(r)) continue;
                if (!NaToonStylePresets.IsHairRenderer(r)) continue;

                // When preserving explicit custom modes (e.g. re-running one-click convert after adding an unrelated accessory),
                // skip baking renderers whose existing NaToon hair materials explicitly opted out of UV7 hair specular.
                if (preserveExplicitCustomMode && !RendererHasMaterialEligibleForUV7Bake(r, forceEnableMaterials)) continue;

                Mesh mesh = NaToonHairNormalBaker.GetSharedMesh(r);
                if (mesh == null) continue;
                if (NaToonHairNormalBaker.HasUV7Conflict(r, mesh))
                {
                    // Auto would interpret unrelated UVs as normals. Only change fresh conversions.
                    if (forceEnableMaterials != null)
                        foreach (var m in r.sharedMaterials)
                            if (m != null && forceEnableMaterials.Contains(m) && m.HasProperty("_NaHairNormalSource")
                                && NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair)
                            {
                                m.SetFloat("_NaHairNormalSource", 2f);
                                EditorUtility.SetDirty(m);
                            }
                    Debug.LogWarning($"[NaToon] {r.name} 的 UV7 已被占用，跳过头发法线烘焙。", r);
                    continue;
                }
                if (skipAlreadyBaked && NaToonHairNormalBaker.HasBakedUV7SphericalNormals(mesh)) continue;

                string statusMsg;
                Mesh baked = NaToonHairNormalBaker.BakeRendererHairToUV7(
                    r,
                    NaHairBakeSourceMode.AutoHeadBoneSphere,
                    new Vector3(0f, 0.05f, 0f),
                    new Vector3(1.0f, 0.85f, 1.0f),
                    0.15f,
                    null,
                    null,
                    out statusMsg);
                if (baked != null)
                {
                    NaToonHairNormalBaker.ApplyBakedModeToHairMaterials(
                        r,
                        fallbackAllIfNoHairRole: false,
                        preserveExplicitCustomMode: preserveExplicitCustomMode,
                        forceEnableMaterials: forceEnableMaterials,
                        enableHairSpec: enableHairSpecOnBaked);
                    bakedCount++;
                }
            }
            return bakedCount;
        }

        private static bool RendererHasMaterialEligibleForUV7Bake(Renderer r, HashSet<Material> forceEnableMaterials)
        {
            if (r == null || r.sharedMaterials == null) return false;
            foreach (var m in r.sharedMaterials)
            {
                if (m == null || m.shader == null || !m.shader.name.Contains("NaToon")) continue;
                bool isHairMat = NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair
                              || (m.HasProperty("_NaUseHairSpec") && m.GetFloat("_NaUseHairSpec") > 0.5f);
                if (!isHairMat) continue;

                if (forceEnableMaterials != null && forceEnableMaterials.Contains(m)) return true;

                bool specOff = m.HasProperty("_NaUseHairSpec") && m.GetFloat("_NaUseHairSpec") <= 0.5f;
                bool nonUv7Src = m.HasProperty("_NaHairNormalSource") && m.GetFloat("_NaHairNormalSource") >= 1.5f;
                if (!specOff && !nonUv7Src) return true;
            }
            return false;
        }

        public static void EnsureAssetFolder(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath)) return;
            string[] parts = assetPath.Replace('\\', '/').Split('/');
            string current = parts[0];
            for (int i = 1; i < parts.Length; i++)
            {
                if (string.IsNullOrEmpty(parts[i])) continue;
                string next = current + "/" + parts[i];
                if (!AssetDatabase.IsValidFolder(next))
                {
                    AssetDatabase.CreateFolder(current, parts[i]);
                }
                current = next;
            }
        }

        public static string SanitizeAssetName(string raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return "Avatar";
            string cleaned = raw;
            foreach (char c in Path.GetInvalidFileNameChars())
            {
                cleaned = cleaned.Replace(c, '_');
            }
            cleaned = cleaned.Replace('/', '_').Replace('\\', '_').Trim();
            return string.IsNullOrEmpty(cleaned) ? "Avatar" : cleaned;
        }

        public static void VerifyNaToonShaders()
        {
            int errors, warnings;
            VerifyNaToonShaders(out errors, out warnings);
        }

        public static int VerifyNaToonShaders(out int errorCount, out int warnCount)
        {
            var shaderNames = new List<string>
            {
                "NaToon",
                "Hidden/NaToon/OpaqueOutline",
                "Hidden/NaToon/Cutout",
                "Hidden/NaToon/CutoutOutline",
                "Hidden/NaToon/Transparent",
                "Hidden/NaToon/TransparentOutline",
                "Hidden/NaToon/OnePassTransparent",
                "Hidden/NaToon/OnePassTransparentOutline",
                "Hidden/NaToon/TwoPassTransparent",
                "Hidden/NaToon/TwoPassTransparentOutline",
                "Hidden/ntpass_opaque",
                "Hidden/ntpass_cutout",
                "Hidden/ntpass_transparent"
            };

            // WorldGI shaders are optional for Avatar-only installs; verify them whenever WorldGI shaders are present.
            bool hasWorldGIShaders = AssetDatabase.FindAssets("NaGI_ProbeToSH t:Shader").Length > 0;
            if (hasWorldGIShaders)
            {
                shaderNames.Add("Hidden/NaToon/NaGI_ProbeToSH");
                shaderNames.Add("NaToon/World/NaGI ProbeToSH (CustomRenderTexture)");
                shaderNames.Add("NaToon/World/NaGI World Surface (Capsule AO + Bounce)");
            }

            errorCount = 0;
            warnCount = 0;
            foreach (string sName in shaderNames)
            {
                Shader s = Shader.Find(sName);
                if (s == null)
                {
                    Debug.LogError("[NaToon-Verify] MISSING SHADER: " + sName);
                    errorCount++;
                    continue;
                }
                var msgs = ShaderUtil.GetShaderMessages(s);
                int sErr = msgs.Count(m => m.severity == ShaderCompilerMessageSeverity.Error);
                int sWarn = msgs.Count(m => m.severity == ShaderCompilerMessageSeverity.Warning);
                warnCount += sWarn;
                if (sErr > 0 || sWarn > 0)
                {
                    errorCount += sErr;
                    foreach (var m in msgs)
                    {
                        Debug.Log($"[NaToon-Verify] {m.severity} in {sName} ({m.file}:{m.line}): {m.message} | {m.messageDetails}");
                    }
                }
                else
                {
                    Debug.Log($"[NaToon-Verify] OK: {sName} (warnings: {sWarn})");
                }
            }
            Debug.Log($"[NaToon-Verify] Summary: checked {shaderNames.Count} shaders, total errors = {errorCount}, total warnings = {warnCount}");
            return shaderNames.Count;
        }
    }
}
#endif
