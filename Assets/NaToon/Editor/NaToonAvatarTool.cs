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
        public int PreservedExistingNaToonCount;
        public int DisabledFakeShadowCount;
        public readonly List<string> SkippedSpecialMaterials = new List<string>();
        public readonly Dictionary<Material, Material> MaterialMap = new Dictionary<Material, Material>();
        public readonly List<AnimationClip> AffectedAnimationClips = new List<AnimationClip>();
        public int AffectedClipKeyframeCount;
        public int RemappedAnimationClipCount;
        public int RemappedControllerCount;
        public string OutputFolder;
        public string ClonedAnimationFolder;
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

            string targetFolder = BuildAvatarMaterialFolder(go);
            NaToonConversionReport report = ConvertAvatarHierarchyToNaToonWithReport(
                go, targetFolder, highQuality: true, cloneMaterials: true, autoRemapAnimations: false);
            int bakedHairCount = BakeHairUV7ForAvatar(go);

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
            string skippedLine = report.SkippedSpecialMaterials.Count > 0
                ? $"• 已保留未转换的特殊 lilToon 材质（Fur/Gem/Refraction/Multi/Tessellation/Overlay/OutlineOnly）：{report.SkippedSpecialMaterials.Count} 个（{string.Join("、", report.SkippedSpecialMaterials.Take(4))}{(report.SkippedSpecialMaterials.Count > 4 ? "…" : "")}）\n"
                : "";
            string animLine = report.RemappedAnimationClipCount > 0
                ? $"• 已无损重映射换装动画：{report.RemappedAnimationClipCount} 个剪辑（输出至 {report.ClonedAnimationFolder}）\n"
                : (report.AffectedAnimationClips.Count > 0
                    ? $"• 注意：有 {report.AffectedAnimationClips.Count} 个换装动画仍引用原版材质（可稍后在 NaToon 面板「上传体检」中一键无损重映射）\n"
                    : "");

            Debug.Log($"[NaToon] 已完成一键转换：{go.name}（目录 {targetFolder}，新转 {report.ConvertedMaterialCount} 个，保留已有 NaToon {report.PreservedExistingNaToonCount} 个，跳过特殊材质 {report.SkippedSpecialMaterials.Count} 个，烘焙头发 UV7：{bakedHairCount} 个，受影响动画：{report.AffectedAnimationClips.Count} 个，已重映射：{report.RemappedAnimationClipCount} 个）");
            EditorUtility.DisplayDialog(
                "NaToon 一键转换完成",
                $"角色「{go.name}」已完成转换（原版 lilToon 材质、原动画与原控制器均未修改）：\n\n" +
                $"• 新材质目录：{targetFolder}\n" +
                $"• 本次新转换 NaToon 材质：{report.ConvertedMaterialCount} 个\n" +
                preservedLine +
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
                   lower.Contains("outlineonly");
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
            bool autoRemapAnimations = false)
        {
            var report = new NaToonConversionReport { OutputFolder = matSaveFolder };
            if (root == null) return report;
            if (cloneMaterials) EnsureAssetFolder(matSaveFolder);

            var matCache = report.MaterialMap;
            var usedAssetPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var skippedSet = new HashSet<Material>();
            var preservedSet = new HashSet<Material>();
            var renderers = root.GetComponentsInChildren<Renderer>(true);
            const int faceStencilRef = 86;

            foreach (var r in renderers)
            {
                var mats = r.sharedMaterials;
                bool changed = false;

                for (int i = 0; i < mats.Length; i++)
                {
                    Material srcMat = mats[i];
                    if (srcMat == null || srcMat.shader == null) continue;

                    // Preserve already-converted NaToon materials untouched so adding a new stock lilToon accessory
                    // and re-running one-click conversion NEVER resets the user's previously tuned materials!
                    if (srcMat.shader.name.Contains("NaToon"))
                    {
                        string existingPath = AssetDatabase.GetAssetPath(srcMat)?.Replace('\\', '/');
                        if (!string.IsNullOrEmpty(existingPath)) usedAssetPaths.Add(existingPath);
                        matCache[srcMat] = srcMat;
                        if (preservedSet.Add(srcMat)) report.PreservedExistingNaToonCount++;
                        continue;
                    }

                    Material converted = ConvertSingleMaterialIfSupported(
                        srcMat, matSaveFolder, highQuality, cloneMaterials, faceStencilRef,
                        matCache, usedAssetPaths, skippedSet, report);
                    if (converted != null && converted != srcMat)
                    {
                        mats[i] = converted;
                        changed = true;
                    }
                }

                if (changed)
                {
                    Undo.RecordObject(r, "Assign NaToon Materials");
                    r.sharedMaterials = mats;
                    EditorUtility.SetDirty(r);
                }
            }

            // Scan Animator / VRCAvatarDescriptor AnimationClips for material-swap curves
            NaToonAnimationRemapper.ScanAnimationMaterialReferences(
                root, matSaveFolder, highQuality, cloneMaterials, faceStencilRef,
                matCache, usedAssetPaths, skippedSet, report);

            if (autoRemapAnimations && report.AffectedAnimationClips.Count > 0 && cloneMaterials)
            {
                NaToonAnimationRemapper.RemapAvatarAnimationsNonDestructive(root, matCache, matSaveFolder + "/Animations", report);
            }

            return report;
        }

        internal static string ComputeShortSourceTag(UnityEngine.Object asset, string fallbackKey)
        {
            string assetPath = asset != null ? AssetDatabase.GetAssetPath(asset) : "";
            string guid = !string.IsNullOrEmpty(assetPath) ? AssetDatabase.AssetPathToGUID(assetPath) : "";
            if (!string.IsNullOrEmpty(guid) && guid.Length >= 8)
            {
                return guid.Substring(0, 8);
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
            HashSet<string> usedAssetPaths)
        {
            string normFolder = matSaveFolder.Replace('\\', '/').TrimEnd('/');
            string srcPath = AssetDatabase.GetAssetPath(srcMat)?.Replace('\\', '/') ?? "";
            if (!string.IsNullOrEmpty(srcPath) &&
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
            string candidate = $"{normFolder}/{baseName}_{tag}{suffix}.mat";
            int dedupe = 2;
            while (usedAssetPaths.Contains(candidate))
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

            string matLower = srcMat.name.ToLowerInvariant();
            string shaderName = srcMat.shader.name;

            // Already NaToon -> preserve untouched!
            if (shaderName.Contains("NaToon"))
            {
                matCache[srcMat] = srcMat;
                return srcMat;
            }

            // Disable legacy lilToon FakeShadow material on NaToon side so built-in Stencil Hair Shadow shines cleanly
            if (shaderName.Contains("FakeShadow") || matLower.Contains("fakeshadow"))
            {
                return CreateDisabledFakeShadowClone(srcMat, matSaveFolder, cloneMaterials, matCache, usedAssetPaths, report);
            }

            // Preserve special lilToon shaders (Fur, Gem, Refraction, Multi, Tessellation, Overlay, OutlineOnly) untouched!
            if (IsUnsupportedSpecialLilToonShader(srcMat.shader))
            {
                if (skippedSet.Add(srcMat))
                {
                    string entry = $"{srcMat.name} ({shaderName})";
                    report.SkippedSpecialMaterials.Add(entry);
                    Debug.LogWarning($"[NaToon] 跳过特殊 lilToon 材质以避免特征丢失：{entry}");
                }
                return null;
            }

            if (!shaderName.Contains("lilToon")) return null;

            Material dstMat = CloneOrReuseTargetMaterial(srcMat, matSaveFolder, cloneMaterials, usedAssetPaths);
            int savedQueue = srcMat.renderQueue;
            dstMat.shader = MapToNaToonShader(srcMat.shader);
            dstMat.renderQueue = savedQueue;

            ApplyInitialNaToonMaterialDefaults(dstMat, highQuality, faceStencilRef);

            string origSrcPath = AssetDatabase.GetAssetPath(srcMat);
            string origSrcGuid = !string.IsNullOrEmpty(origSrcPath) ? AssetDatabase.AssetPathToGUID(origSrcPath) : "";
            if (!string.IsNullOrEmpty(origSrcGuid))
            {
                dstMat.SetOverrideTag(SourceGuidTagKey, origSrcGuid);
                dstMat.SetOverrideTag(SourceNameTagKey, srcMat.name);
            }

            EditorUtility.SetDirty(dstMat);
            matCache[srcMat] = dstMat;
            report.ConvertedMaterialCount++;
            return dstMat;
        }

        private static Material CreateDisabledFakeShadowClone(
            Material srcMat,
            string matSaveFolder,
            bool cloneMaterials,
            Dictionary<Material, Material> matCache,
            HashSet<string> usedAssetPaths,
            NaToonConversionReport report)
        {
            Material hiddenMat = new Material(srcMat) { name = srcMat.name + "_DisabledForNaToon" };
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

            if (cloneMaterials)
            {
                string path = ResolveUniqueMaterialOutputPath(matSaveFolder, srcMat, "_DisabledForNaToon", usedAssetPaths);
                Material existingHidden = AssetDatabase.LoadAssetAtPath<Material>(path);
                if (existingHidden != null)
                {
                    string keptName = existingHidden.name;
                    EditorUtility.CopySerialized(hiddenMat, existingHidden);
                    existingHidden.name = keptName;
                    UnityEngine.Object.DestroyImmediate(hiddenMat);
                    hiddenMat = existingHidden;
                }
                else
                {
                    AssetDatabase.CreateAsset(hiddenMat, path);
                    hiddenMat = AssetDatabase.LoadAssetAtPath<Material>(path);
                }
            }

            EditorUtility.SetDirty(hiddenMat);
            matCache[srcMat] = hiddenMat;
            report.DisabledFakeShadowCount++;
            return hiddenMat;
        }

        private static Material CloneOrReuseTargetMaterial(
            Material srcMat,
            string matSaveFolder,
            bool cloneMaterials,
            HashSet<string> usedAssetPaths)
        {
            if (!cloneMaterials) return srcMat;

            string path = ResolveUniqueMaterialOutputPath(matSaveFolder, srcMat, "_NaToon", usedAssetPaths);
            Material existingMat = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (existingMat != null)
            {
                string keptName = existingMat.name;
                if (existingMat != srcMat)
                {
                    EditorUtility.CopySerialized(srcMat, existingMat);
                    existingMat.name = keptName;
                }
                return existingMat;
            }

            Material dstMat = new Material(srcMat) { name = Path.GetFileNameWithoutExtension(path) };
            AssetDatabase.CreateAsset(dstMat, path);
            return AssetDatabase.LoadAssetAtPath<Material>(path);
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
            }
            else
            {
                NaToonStylePresets.ApplyStylePreset(dstMat, NaToonStylePresetId.Balanced, role, recordUndo: false, enableGTTonemapOverride: false);
            }

            // 1. Dual-tier Soft Shadow (Eco=1, High=2)
            dstMat.SetFloat("_NaSoftShadowMode", (isFaceEffect || isEye) ? 0f : (highQuality ? 2f : 1f));
            dstMat.SetFloat("_NaSoftShadowRadius", highQuality ? 3.2f : 2.4f);
            dstMat.SetFloat("_NaSoftShadowPenumbra", 0.75f);
            dstMat.SetFloat("_NaSoftShadowBias", 0.004f);

            // 2. Screen-Space Contact Shadows (SSCS)
            dstMat.SetFloat("_NaUseSSCS", (isFaceEffect || isEye) ? 0f : 1f);
            dstMat.SetFloat("_NaSSCSLength", isFace ? 0.045f : 0.07f);
            dstMat.SetFloat("_NaSSCSThickness", 0.028f);
            dstMat.SetFloat("_NaSSCSStrength", isFace ? 0.50f : 0.72f);
            dstMat.SetFloat("_NaSSCSBias", 0.0028f);

            // 3. Screen-Space Equal-Width Rim Light
            dstMat.SetFloat("_NaUseSSRim", (isFaceEffect || isEye) ? 0f : 1f);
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
                dstMat.SetFloat("_StencilRef", faceStencilRef);
                dstMat.SetFloat("_StencilComp", (float)CompareFunction.Always);
                dstMat.SetFloat("_StencilPass", (float)StencilOp.Replace);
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
            dstMat.SetFloat("_NaWorldLightMatch", isFaceEffect ? 0f : 0.72f);
            dstMat.SetFloat("_NaDarkShadowLift", isFaceEffect ? 0f : 0.55f);
            dstMat.SetFloat("_NaGIStrength", 0.85f);
            dstMat.SetFloat("_NaGIShadowBounce", 0.70f);
            dstMat.SetFloat("_NaGIFaceCleanliness", isFace ? 0.76f : (isSkin ? 0.42f : 0.18f));
            dstMat.SetFloat("_NaGIRimCoupling", 0.80f);
            dstMat.SetFloat("_NaGIHairShadowCoupling", 0.60f);
            dstMat.SetFloat("_NaUseLTCGI", isFaceEffect ? 0f : 1f);
            dstMat.SetFloat("_NaLTCGIDiffuseStr", 0.85f);
            dstMat.SetFloat("_NaLTCGISpecStr", isFace ? 0.35f : 0.65f);
            dstMat.SetFloat("_NaLTCGIRoughness", 0.38f);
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
        public static int BakeHairUV7ForAvatar(GameObject root)
        {
            if (root == null) return 0;
            int bakedCount = 0;
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r.name.ToLowerInvariant().Contains("tail")) continue;
                bool hasHairRole = r.sharedMaterials.Any(m => m != null && (
                    NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair ||
                    (m.HasProperty("_NaUseHairSpec") && m.GetFloat("_NaUseHairSpec") > 0.5f)));
                if (!hasHairRole) continue;

                Mesh mesh = NaToonHairNormalBaker.GetSharedMesh(r);
                if (mesh == null) continue;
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
                    NaToonHairNormalBaker.ApplyBakedModeToHairMaterials(r);
                    bakedCount++;
                }
            }
            return bakedCount;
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
            string[] shaderNames =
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
                "Hidden/ntpass_transparent",
                "Hidden/NaToon/NaGI_ProbeToSH",
                "NaToon/World/NaGI ProbeToSH (CustomRenderTexture)",
                "NaToon/World/NaGI World Surface (Capsule AO + Bounce)"
            };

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
            Debug.Log($"[NaToon-Verify] Summary: checked {shaderNames.Length} shaders, total errors = {errorCount}, total warnings = {warnCount}");
            return shaderNames.Length;
        }
    }
}
#endif
