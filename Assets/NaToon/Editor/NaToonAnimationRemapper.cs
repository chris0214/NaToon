#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Animations;
using UnityEngine;

namespace lilToon
{
    /// <summary>
    /// Dedicated non-destructive Animation Material-Swap Scanner & Native AnimatorController Remapper.
    /// - Scans Animator & VRCAvatarDescriptor layers via SerializedObject (zero VRChat SDK hard dependency).
    /// - Clones affected AnimationClips AND deep-copies AnimatorControllers as genuine Unity AnimatorController assets
    ///   (100% compliant with VRChat Avatars SDK Playable Layers — never assigns AnimatorOverrideController to FX!).
    /// - Handles States, SubStateMachines, nested BlendTrees, and Synced-Layer override motions.
    /// - Deferred remap reuses the avatar's existing tuned NaToon materials without overwriting a single parameter or GUID.
    /// </summary>
    public static class NaToonAnimationRemapper
    {
        private struct ControllerSlot
        {
            public Animator AnimatorComp;
            public Component DescriptorComp;
            public string ArrayPropName;
            public string SinglePropName;
            public int LayerIndex;
            public RuntimeAnimatorController Controller;
        }

        private static List<ControllerSlot> CollectAvatarControllerSlots(GameObject root)
        {
            var slots = new List<ControllerSlot>();
            if (root == null) return slots;

            foreach (var anim in root.GetComponentsInChildren<Animator>(true))
            {
                if (anim != null && anim.runtimeAnimatorController != null)
                {
                    slots.Add(new ControllerSlot
                    {
                        AnimatorComp = anim,
                        Controller = anim.runtimeAnimatorController
                    });
                }
            }

            // Reflection / SerializedObject scan for VRCAvatarDescriptor layers & ModularAvatarMergeAnimator (zero SDK/MA hard dependency!)
            foreach (var comp in root.GetComponentsInChildren<Component>(true))
            {
                if (comp == null) continue;
                string typeName = comp.GetType().Name;

                if (string.Equals(typeName, "VRCAvatarDescriptor", StringComparison.Ordinal))
                {
                    var so = new SerializedObject(comp);
                    SerializedProperty customLayersProp = so.FindProperty("customizeAnimationLayers");
                    if (customLayersProp != null && customLayersProp.propertyType == SerializedPropertyType.Boolean && !customLayersProp.boolValue)
                    {
                        continue;
                    }
                    string[] layerProps = { "baseAnimationLayers", "specialAnimationLayers" };
                    foreach (string propName in layerProps)
                    {
                        SerializedProperty arr = so.FindProperty(propName);
                        if (arr == null || !arr.isArray) continue;
                        for (int idx = 0; idx < arr.arraySize; idx++)
                        {
                            SerializedProperty elem = arr.GetArrayElementAtIndex(idx);
                            SerializedProperty isDefProp = elem?.FindPropertyRelative("isDefault");
                            if (isDefProp != null && isDefProp.propertyType == SerializedPropertyType.Boolean && isDefProp.boolValue)
                            {
                                continue;
                            }
                            SerializedProperty ctrlProp = elem?.FindPropertyRelative("animatorController");
                            var ctrl = ctrlProp?.objectReferenceValue as RuntimeAnimatorController;
                            if (ctrl != null)
                            {
                                slots.Add(new ControllerSlot
                                {
                                    DescriptorComp = comp,
                                    ArrayPropName = propName,
                                    LayerIndex = idx,
                                    Controller = ctrl
                                });
                            }
                        }
                    }
                }
                else if (string.Equals(typeName, "ModularAvatarMergeAnimator", StringComparison.Ordinal))
                {
                    var so = new SerializedObject(comp);
                    SerializedProperty ctrlProp = so.FindProperty("animator");
                    var ctrl = ctrlProp?.objectReferenceValue as RuntimeAnimatorController;
                    if (ctrl != null)
                    {
                        slots.Add(new ControllerSlot
                        {
                            DescriptorComp = comp,
                            SinglePropName = "animator",
                            LayerIndex = -1,
                            Controller = ctrl
                        });
                    }
                }
            }

            return slots;
        }

        internal static void ScanAnimationMaterialReferences(
            GameObject root,
            string matSaveFolder,
            bool highQuality,
            bool cloneMaterials,
            int faceStencilRef,
            Dictionary<Material, Material> matCache,
            HashSet<string> usedAssetPaths,
            HashSet<Material> skippedSet,
            NaToonConversionReport report,
            bool convertUnmappedMaterials = true)
        {
            var slots = CollectAvatarControllerSlots(root);
            if (slots.Count == 0) return;

            var visitedClips = new HashSet<AnimationClip>();
            foreach (var slot in slots)
            {
                if (slot.Controller == null || slot.Controller.animationClips == null) continue;
                foreach (var clip in slot.Controller.animationClips)
                {
                    if (clip == null || !visitedClips.Add(clip)) continue;
                    int hitKeys = 0;
                    foreach (var b in EnumerateMaterialCurveBindings(clip))
                    {
                        var keys = AnimationUtility.GetObjectReferenceCurve(clip, b);
                        if (keys == null) continue;
                        foreach (var k in keys)
                        {
                            Material refMat = k.value as Material;
                            if (refMat == null || refMat.shader == null) continue;
                            if (!matCache.ContainsKey(refMat) &&
                                IsConvertibleStockLilToonMaterial(refMat))
                            {
                                if (convertUnmappedMaterials)
                                {
                                    NaToonAvatarTool.ConvertSingleMaterialIfSupported(
                                        refMat, matSaveFolder, highQuality, cloneMaterials, faceStencilRef,
                                        matCache, usedAssetPaths, skippedSet, report);
                                }
                                else
                                {
                                    hitKeys++;
                                    continue;
                                }
                            }
                            if (matCache.TryGetValue(refMat, out Material mapped) && mapped != null && mapped != refMat)
                            {
                                hitKeys++;
                            }
                        }
                    }

                    if (hitKeys > 0)
                    {
                        report.AffectedAnimationClips.Add(clip);
                        report.AffectedClipKeyframeCount += hitKeys;
                    }
                }
            }
        }

        /// <summary>
        /// Read-only diagnostic used by Health Check: returns AnimationClips on the avatar's Animator / VRCAvatarDescriptor
        /// whose m_Materials PPtr curves reference convertible stock lilToon materials (which would revert NaToon on playback).
        /// </summary>
        public static List<AnimationClip> FindMaterialSwapClipsRevertingToStock(GameObject root)
        {
            var result = new List<AnimationClip>();
            if (root == null) return result;
            var slots = CollectAvatarControllerSlots(root);
            var visited = new HashSet<AnimationClip>();

            foreach (var slot in slots)
            {
                if (slot.Controller == null || slot.Controller.animationClips == null) continue;
                foreach (var clip in slot.Controller.animationClips)
                {
                    if (clip == null || !visited.Add(clip)) continue;
                    bool reverts = false;
                    foreach (var b in EnumerateMaterialCurveBindings(clip))
                    {
                        var keys = AnimationUtility.GetObjectReferenceCurve(clip, b);
                        if (keys == null) continue;
                        foreach (var k in keys)
                        {
                            if (k.value is Material m && IsConvertibleStockLilToonMaterial(m))
                            {
                                reverts = true;
                                break;
                            }
                        }
                        if (reverts) break;
                    }
                    if (reverts) result.Add(clip);
                }
            }
            return result;
        }

        /// <summary>
        /// Deferred Health-Check safe animation remap:
        /// Reuses the avatar's EXISTING tuned NaToon materials (matched via NaToonSourceGuid tag, 8-char GUID suffix,
        /// or verified 8-hex source tag) WITHOUT modifying a single property or GUID on any already-converted material.
        /// Only stock lilToon materials referenced exclusively by animations (not yet converted) are newly converted.
        /// </summary>
        public static NaToonConversionReport RemapRevertingSwapAnimationsOnly(GameObject root, string targetFolder = null)
        {
            var report = new NaToonConversionReport();
            if (root == null) return report;

            string folder = !string.IsNullOrEmpty(targetFolder) ? targetFolder : NaToonAvatarTool.BuildAvatarMaterialFolder(root);
            folder = folder.Replace('\\', '/').TrimEnd('/');
            report.OutputFolder = folder;
            NaToonAvatarTool.EnsureAssetFolder(folder);

            var materialIndex = new NaToonMaterialIndex();
            materialIndex.IndexAvatarAndFolder(root, folder);

            var slots = CollectAvatarControllerSlots(root);
            var visitedClips = new HashSet<AnimationClip>();
            var skippedSet = new HashSet<Material>();
            var matMap = report.MaterialMap;

            foreach (var slot in slots)
            {
                if (slot.Controller == null || slot.Controller.animationClips == null) continue;
                foreach (var clip in slot.Controller.animationClips)
                {
                    if (clip == null || !visitedClips.Add(clip)) continue;
                    int hitKeys = 0;
                    foreach (var b in EnumerateMaterialCurveBindings(clip))
                    {
                        var keys = AnimationUtility.GetObjectReferenceCurve(clip, b);
                        if (keys == null) continue;

                        foreach (var k in keys)
                        {
                            if (!(k.value is Material stockMat) || !IsConvertibleStockLilToonMaterial(stockMat)) continue;

                            if (!matMap.TryGetValue(stockMat, out Material targetNaMat))
                            {
                                targetNaMat = MatchExistingOrConvertStockMaterial(
                                    stockMat, folder, materialIndex, matMap, skippedSet, report);
                                if (targetNaMat != null && targetNaMat != stockMat)
                                {
                                    matMap[stockMat] = targetNaMat;
                                    materialIndex.IndexMaterial(targetNaMat);
                                }
                            }

                            if (matMap.TryGetValue(stockMat, out Material mapped) && mapped != null && mapped != stockMat)
                            {
                                hitKeys++;
                            }
                        }
                    }

                    if (hitKeys > 0)
                    {
                        report.AffectedAnimationClips.Add(clip);
                        report.AffectedClipKeyframeCount += hitKeys;
                    }
                }
            }

            if (report.AffectedAnimationClips.Count > 0 && matMap.Count > 0)
            {
                RemapAvatarAnimationsNonDestructive(root, matMap, folder + "/Animations", report);
            }

            return report;
        }

        /// <summary>
        /// Non-destructively clones affected AnimationClips AND deep-copies affected AnimatorControllers as genuine
        /// Unity AnimatorController assets (compliant with VRChat Avatars SDK Playable Layers).
        /// Original .anim and .controller assets remain 100% untouched.
        /// </summary>
        public static int RemapAvatarAnimationsNonDestructive(
            GameObject root,
            Dictionary<Material, Material> matMap,
            string animSaveFolder,
            NaToonConversionReport report = null)
        {
            if (root == null || matMap == null) return 0;

            var slots = CollectAvatarControllerSlots(root);
            if (slots.Count == 0) return 0;

            // Convert any animation-only unmounted stock lilToon materials on-demand right when remap is approved,
            // indexing existing avatar/folder NaToon materials FIRST so tuned materials are reused instead of duplicated/overwritten!
            if (report != null && !string.IsNullOrEmpty(report.OutputFolder))
            {
                var materialIndex = new NaToonMaterialIndex();
                materialIndex.IndexAvatarAndFolder(root, report.OutputFolder);
                foreach (var kv in matMap)
                {
                    materialIndex.IndexMaterial(kv.Value);
                }
                var skippedSet = new HashSet<Material>();
                var visitedForConvert = new HashSet<AnimationClip>();
                NaToonAvatarTool.EnsureAssetFolder(report.OutputFolder);
                foreach (var slot in slots)
                {
                    if (slot.Controller == null || slot.Controller.animationClips == null) continue;
                    foreach (var clip in slot.Controller.animationClips)
                    {
                        if (clip == null || !visitedForConvert.Add(clip)) continue;
                        foreach (var b in EnumerateMaterialCurveBindings(clip))
                        {
                            var keys = AnimationUtility.GetObjectReferenceCurve(clip, b);
                            if (keys == null) continue;
                            foreach (var k in keys)
                            {
                                if (k.value is Material refMat && !matMap.ContainsKey(refMat) && IsConvertibleStockLilToonMaterial(refMat))
                                {
                                    Material resolved = MatchExistingOrConvertStockMaterial(
                                        refMat, report.OutputFolder, materialIndex, matMap, skippedSet, report);
                                    if (resolved != null && resolved != refMat)
                                    {
                                        matMap[refMat] = resolved;
                                        materialIndex.IndexMaterial(resolved);
                                    }
                                }
                            }
                        }
                    }
                }
            }

            if (matMap.Count == 0) return 0;

            // Snapshot current renderer materials before AssetDatabase.CopyAsset / AnimatorController reimport:
            // Unity's AssetDatabase.CopyAsset can flush & reimport a dirty AnimatorController still bound to an
            // active Prefab instance, causing Unity's Animator rebind to silently revert material-swap slots!
            var preRemapRendererMats = new List<(Renderer renderer, Material[] mats)>();
            foreach (var r in root.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null) continue;
                var cur = r.sharedMaterials;
                if (cur != null && cur.Length > 0)
                    preRemapRendererMats.Add((r, (Material[])cur.Clone()));
            }

            string normAnimFolder = animSaveFolder.Replace('\\', '/').TrimEnd('/');
            string clipsFolder = normAnimFolder + "/Clips";
            NaToonAvatarTool.EnsureAssetFolder(clipsFolder);
            if (report != null) report.ClonedAnimationFolder = normAnimFolder;

            var remappedClipCache = CloneAffectedAnimationClips(slots, matMap, clipsFolder);
            if (remappedClipCache.Count == 0) return 0;

            var remappedControllerCache = new Dictionary<RuntimeAnimatorController, RuntimeAnimatorController>();
            var usedCtrlPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var slot in slots)
            {
                if (slot.Controller == null) continue;
                bool ctrlHasAffected = slot.Controller.animationClips != null &&
                                       slot.Controller.animationClips.Any(c => c != null && remappedClipCache.ContainsKey(c));
                if (!ctrlHasAffected) continue;

                if (!remappedControllerCache.TryGetValue(slot.Controller, out RuntimeAnimatorController replacementCtrl))
                {
                    replacementCtrl = CloneControllerWithRemappedClips(slot.Controller, remappedClipCache, normAnimFolder, usedCtrlPaths);
                    if (replacementCtrl == null) continue;
                    remappedControllerCache[slot.Controller] = replacementCtrl;
                }

                BindControllerToSlot(slot, replacementCtrl);
            }

            // Restore any renderer material slot silently reverted by Unity's AnimatorController reimport during CopyAsset
            foreach (var entry in preRemapRendererMats)
            {
                if (entry.renderer == null) continue;
                var now = entry.renderer.sharedMaterials;
                if (now == null || now.Length != entry.mats.Length) continue;
                bool drifted = false;
                for (int i = 0; i < now.Length; i++)
                {
                    if (now[i] != entry.mats[i]) { drifted = true; break; }
                }
                if (drifted)
                {
                    entry.renderer.sharedMaterials = entry.mats;
                    EditorUtility.SetDirty(entry.renderer);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(entry.renderer);
                }
            }

            if (report != null)
            {
                report.RemappedAnimationClipCount = remappedClipCache.Count;
                report.RemappedControllerCount = remappedControllerCache.Count;
            }
            return remappedClipCache.Count;
        }

        //----------------------------------------------------------------------------------------------------------------------
        // Focused Internal Helpers
        //----------------------------------------------------------------------------------------------------------------------
        private static bool IsConvertibleStockLilToonMaterial(Material m)
            => NaToonMaterialOwnership.ClassifySourceMaterial(m) == NaToonMaterialEligibility.ConvertibleLilToon;

        private static IEnumerable<EditorCurveBinding> EnumerateMaterialCurveBindings(AnimationClip clip)
        {
            var bindings = AnimationUtility.GetObjectReferenceCurveBindings(clip);
            foreach (var b in bindings)
            {
                if (b.type != null && typeof(Renderer).IsAssignableFrom(b.type) &&
                    !string.IsNullOrEmpty(b.propertyName) &&
                    b.propertyName.StartsWith("m_Materials", StringComparison.Ordinal))
                {
                    yield return b;
                }
            }
        }

        private static Material MatchExistingOrConvertStockMaterial(
            Material stockMat,
            string folder,
            NaToonMaterialIndex materialIndex,
            Dictionary<Material, Material> matMap,
            HashSet<Material> skippedSet,
            NaToonConversionReport report)
        {
            NaToonMaterialEligibility eligibility = NaToonMaterialOwnership.ClassifySourceMaterial(stockMat);
            if (eligibility == NaToonMaterialEligibility.AlreadyNaToon) return stockMat;
            if (eligibility == NaToonMaterialEligibility.UnsupportedSpecial || eligibility == NaToonMaterialEligibility.NonLilToon)
                return null;

            if (eligibility == NaToonMaterialEligibility.ConvertibleLilToon &&
                materialIndex.TryFindProvenMatch(stockMat, out Material provenMatch) &&
                provenMatch != null)
            {
                return provenMatch;
            }

            // No proven existing clone (including untagged legacy same-name files) -> create a dedicated clone safely!
            return NaToonAvatarTool.ConvertSingleMaterialIfSupported(
                stockMat, folder, highQuality: true, cloneMaterials: true, faceStencilRef: 86,
                matMap, materialIndex.UsedAssetPaths, skippedSet, report);
        }

        private static Dictionary<AnimationClip, AnimationClip> CloneAffectedAnimationClips(
            List<ControllerSlot> slots,
            Dictionary<Material, Material> matMap,
            string clipsFolder)
        {
            var remappedClipCache = new Dictionary<AnimationClip, AnimationClip>();
            var usedClipPaths = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            foreach (var slot in slots)
            {
                if (slot.Controller == null || slot.Controller.animationClips == null) continue;
                foreach (var srcClip in slot.Controller.animationClips)
                {
                    if (srcClip == null || remappedClipCache.ContainsKey(srcClip)) continue;
                    var matBindings = EnumerateMaterialCurveBindings(srcClip).ToList();
                    bool needsRemap = matBindings.Any(b =>
                    {
                        var keys = AnimationUtility.GetObjectReferenceCurve(srcClip, b);
                        return keys != null && keys.Any(k => k.value is Material oldMat && matMap.TryGetValue(oldMat, out Material newMat) && newMat != null && newMat != oldMat);
                    });
                    if (!needsRemap) continue;

                    string normClipsFolder = clipsFolder.Replace('\\', '/').TrimEnd('/');
                    string normSrcClipPath = AssetDatabase.GetAssetPath(srcClip)?.Replace('\\', '/') ?? "";
                    string clipPath;
                    if (!string.IsNullOrEmpty(normSrcClipPath) &&
                        normSrcClipPath.StartsWith(normClipsFolder + "/", StringComparison.OrdinalIgnoreCase) &&
                        normSrcClipPath.EndsWith("_NaToon.anim", StringComparison.OrdinalIgnoreCase))
                    {
                        clipPath = normSrcClipPath;
                        usedClipPaths.Add(clipPath);
                    }
                    else
                    {
                        string clipTag = NaToonAvatarTool.ComputeShortSourceTag(srcClip, srcClip.name);
                        string safeClip = NaToonAvatarTool.SanitizeAssetName(srcClip.name);
                        clipPath = $"{normClipsFolder}/{safeClip}_{clipTag}_NaToon.anim";
                        int dedupe = 2;
                        while (usedClipPaths.Contains(clipPath))
                        {
                            clipPath = $"{normClipsFolder}/{safeClip}_{clipTag}_{dedupe}_NaToon.anim";
                            dedupe++;
                        }
                        usedClipPaths.Add(clipPath);
                    }

                    AnimationClip dstClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
                    if (dstClip != null)
                    {
                        Undo.RecordObject(dstClip, "Update Remapped NaToon AnimationClip");
                        if (dstClip != srcClip)
                        {
                            string keptName = dstClip.name;
                            EditorUtility.CopySerialized(srcClip, dstClip);
                            dstClip.name = keptName;
                        }
                    }
                    else
                    {
                        dstClip = UnityEngine.Object.Instantiate(srcClip);
                        dstClip.name = Path.GetFileNameWithoutExtension(clipPath);
                        AssetDatabase.CreateAsset(dstClip, clipPath);
                        dstClip = AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath);
                    }

                    foreach (var b in matBindings)
                    {
                        var keys = AnimationUtility.GetObjectReferenceCurve(dstClip, b);
                        if (keys == null) continue;
                        bool curveChanged = false;
                        for (int k = 0; k < keys.Length; k++)
                        {
                            if (keys[k].value is Material oldMat && matMap.TryGetValue(oldMat, out Material newMat) && newMat != null && newMat != oldMat)
                            {
                                keys[k].value = newMat;
                                curveChanged = true;
                            }
                        }
                        if (curveChanged) AnimationUtility.SetObjectReferenceCurve(dstClip, b, keys);
                    }

                    EditorUtility.SetDirty(dstClip);
                    remappedClipCache[srcClip] = dstClip;
                }
            }

            return remappedClipCache;
        }

        private static RuntimeAnimatorController CloneControllerWithRemappedClips(
            RuntimeAnimatorController srcCtrl,
            Dictionary<AnimationClip, AnimationClip> remappedClipCache,
            string normAnimFolder,
            HashSet<string> usedCtrlPaths)
        {
            AnimatorController baseAC = srcCtrl as AnimatorController;
            var effectiveClipMap = new Dictionary<AnimationClip, AnimationClip>(remappedClipCache);

            if (baseAC == null && srcCtrl is AnimatorOverrideController existingAoc && existingAoc.runtimeAnimatorController is AnimatorController wrappedAC)
            {
                baseAC = wrappedAC;
                var prevOverrides = new List<KeyValuePair<AnimationClip, AnimationClip>>();
                existingAoc.GetOverrides(prevOverrides);
                foreach (var kv in prevOverrides)
                {
                    AnimationClip keyClip = kv.Key;
                    AnimationClip valClip = kv.Value != null ? kv.Value : kv.Key;
                    if (valClip != null && remappedClipCache.TryGetValue(valClip, out AnimationClip mapped))
                        effectiveClipMap[keyClip] = mapped;
                    else if (kv.Value != null && kv.Value != keyClip)
                        effectiveClipMap[keyClip] = kv.Value;
                }
            }

            if (baseAC == null)
            {
                Debug.LogWarning($"[NaToon] 无法将控制器「{srcCtrl.name}」复制为原生 AnimatorController（类型：{srcCtrl.GetType().Name}），已跳过。");
                return null;
            }

            string srcCtrlPath = AssetDatabase.GetAssetPath(baseAC);
            if (string.IsNullOrEmpty(srcCtrlPath))
            {
                Debug.LogWarning($"[NaToon] 控制器「{baseAC.name}」不是项目资产文件，无法无损复制。");
                return null;
            }

            string normSrcCtrlPath = srcCtrlPath.Replace('\\', '/');
            string dstCtrlPath;
            if (srcCtrl is AnimatorController &&
                normSrcCtrlPath.StartsWith(normAnimFolder + "/", StringComparison.OrdinalIgnoreCase) &&
                normSrcCtrlPath.EndsWith("_NaToon.controller", StringComparison.OrdinalIgnoreCase))
            {
                // Re-remapping an already-cloned NaToon controller in place avoids double "_NaToon_<tag>_NaToon" names
                dstCtrlPath = normSrcCtrlPath;
                usedCtrlPaths.Add(dstCtrlPath);
            }
            else
            {
                string ctrlTag = NaToonAvatarTool.ComputeShortSourceTag(srcCtrl, srcCtrl.name);
                string safeCtrl = NaToonAvatarTool.SanitizeAssetName(srcCtrl.name);
                dstCtrlPath = $"{normAnimFolder}/{safeCtrl}_{ctrlTag}_NaToon.controller";
                int dedupe = 2;
                while (usedCtrlPaths.Contains(dstCtrlPath))
                {
                    dstCtrlPath = $"{normAnimFolder}/{safeCtrl}_{ctrlTag}_{dedupe}_NaToon.controller";
                    dedupe++;
                }
                usedCtrlPaths.Add(dstCtrlPath);
            }

            bool inPlaceRemappedCtrl = string.Equals(normSrcCtrlPath, dstCtrlPath.Replace('\\', '/'), StringComparison.OrdinalIgnoreCase);
            if (!inPlaceRemappedCtrl)
            {
                AssetDatabase.SaveAssetIfDirty(baseAC);
                if (AssetDatabase.LoadAssetAtPath<AnimatorController>(dstCtrlPath) != null)
                {
                    // Always preserve destination .meta / GUID (including when srcCtrlPath lives in Packages/ / Library/PackageCache!).
                    if (!OverwriteControllerPreservingGuid(srcCtrlPath, dstCtrlPath, normAnimFolder))
                    {
                        Debug.LogError($"[NaToon] 无损更新 AnimatorController 失败（已保留原目标资产）：{srcCtrlPath} -> {dstCtrlPath}");
                        return null;
                    }
                }
                else if (!AssetDatabase.CopyAsset(srcCtrlPath, dstCtrlPath))
                {
                    Debug.LogError($"[NaToon] 复制 AnimatorController 失败：{srcCtrlPath} -> {dstCtrlPath}");
                    return null;
                }
            }

            AnimatorController dstAC = AssetDatabase.LoadAssetAtPath<AnimatorController>(dstCtrlPath);
            if (dstAC == null) return null;

            string normDstCtrlPath = dstCtrlPath.Replace('\\', '/');
            var clonedBlendTrees = new Dictionary<BlendTree, BlendTree>();
            AnimatorControllerLayer[] layers = dstAC.layers;
            bool layersChanged = false;
            for (int lIdx = 0; lIdx < layers.Length; lIdx++)
            {
                AnimatorControllerLayer layer = layers[lIdx];
                if (layer == null) continue;
                if (layer.stateMachine != null)
                {
                    ReplaceClipsInStateMachine(layer.stateMachine, effectiveClipMap, dstAC, normDstCtrlPath, clonedBlendTrees);
                }
                // Also handle Synced-Layer override motions if configured
                if (layer.syncedLayerIndex >= 0 && layer.syncedLayerIndex < layers.Length && layers[layer.syncedLayerIndex]?.stateMachine != null)
                {
                    if (ReplaceSyncedLayerOverrides(layer, layers[layer.syncedLayerIndex].stateMachine, effectiveClipMap, dstAC, normDstCtrlPath, clonedBlendTrees))
                    {
                        layersChanged = true;
                    }
                }
            }
            if (layersChanged) dstAC.layers = layers;

            EditorUtility.SetDirty(dstAC);
            return dstAC;
        }

        internal static bool OverwriteControllerPreservingGuid(string srcCtrlPath, string dstCtrlPath, string normAnimFolder)
        {
            string dstAbs = Path.GetFullPath(dstCtrlPath);
            if (!File.Exists(dstAbs)) return false;

            // Copy via AssetDatabase.CopyAsset into a sibling staging asset so Unity natively resolves Packages/ (PackageCache),
            // embedded packages, and Assets/ paths, then swap raw bytes in place without EVER deleting dstCtrlPath or its .meta!
            string tempPath = AssetDatabase.GenerateUniqueAssetPath($"{normAnimFolder}/__NaToonStageCtrl.controller");
            if (!AssetDatabase.CopyAsset(srcCtrlPath, tempPath))
            {
                return false;
            }

            try
            {
                string tempAbs = Path.GetFullPath(tempPath);
                if (!File.Exists(tempAbs)) return false;

                FileAttributes dstAttr = File.GetAttributes(dstAbs);
                if ((dstAttr & FileAttributes.ReadOnly) != 0) File.SetAttributes(dstAbs, dstAttr & ~FileAttributes.ReadOnly);
                File.Copy(tempAbs, dstAbs, overwrite: true);
                FileAttributes copiedAttr = File.GetAttributes(dstAbs);
                if ((copiedAttr & FileAttributes.ReadOnly) != 0) File.SetAttributes(dstAbs, copiedAttr & ~FileAttributes.ReadOnly);
            }
            catch (Exception ex)
            {
                Debug.LogError($"[NaToon] 覆盖控制器文件字节失败：{ex.Message}");
                return false;
            }
            finally
            {
                if (!string.IsNullOrEmpty(tempPath) && AssetDatabase.LoadMainAssetAtPath(tempPath) != null)
                {
                    AssetDatabase.DeleteAsset(tempPath);
                }
            }

            AssetDatabase.ImportAsset(dstCtrlPath, ImportAssetOptions.ForceUpdate);
            return true;
        }

        private static void ReplaceClipsInStateMachine(
            AnimatorStateMachine sm,
            Dictionary<AnimationClip, AnimationClip> clipMap,
            AnimatorController dstAC,
            string normDstCtrlPath,
            Dictionary<BlendTree, BlendTree> clonedBlendTrees)
        {
            if (sm == null) return;
            foreach (var cs in sm.states)
            {
                AnimatorState st = cs.state;
                if (st == null || st.motion == null) continue;
                if (st.motion is AnimationClip clip && clipMap.TryGetValue(clip, out AnimationClip mapped))
                {
                    Undo.RecordObject(st, "Remap NaToon AnimatorState Clip");
                    st.motion = mapped;
                    EditorUtility.SetDirty(st);
                }
                else if (st.motion is BlendTree bt)
                {
                    BlendTree updated = ReplaceClipsInBlendTree(bt, clipMap, dstAC, normDstCtrlPath, clonedBlendTrees);
                    if (updated != bt)
                    {
                        Undo.RecordObject(st, "Remap NaToon AnimatorState BlendTree");
                        st.motion = updated;
                        EditorUtility.SetDirty(st);
                    }
                }
            }

            foreach (var sub in sm.stateMachines)
            {
                if (sub.stateMachine != null)
                {
                    ReplaceClipsInStateMachine(sub.stateMachine, clipMap, dstAC, normDstCtrlPath, clonedBlendTrees);
                }
            }
        }

        private static bool ReplaceSyncedLayerOverrides(
            AnimatorControllerLayer syncedLayer,
            AnimatorStateMachine sourceSm,
            Dictionary<AnimationClip, AnimationClip> clipMap,
            AnimatorController dstAC,
            string normDstCtrlPath,
            Dictionary<BlendTree, BlendTree> clonedBlendTrees)
        {
            bool changed = false;
            foreach (var cs in sourceSm.states)
            {
                AnimatorState st = cs.state;
                if (st == null) continue;
                Motion ov = syncedLayer.GetOverrideMotion(st);
                if (ov is AnimationClip clip && clipMap.TryGetValue(clip, out AnimationClip mapped))
                {
                    syncedLayer.SetOverrideMotion(st, mapped);
                    changed = true;
                }
                else if (ov is BlendTree bt)
                {
                    BlendTree updated = ReplaceClipsInBlendTree(bt, clipMap, dstAC, normDstCtrlPath, clonedBlendTrees);
                    if (updated != bt)
                    {
                        syncedLayer.SetOverrideMotion(st, updated);
                        changed = true;
                    }
                }
            }
            foreach (var sub in sourceSm.stateMachines)
            {
                if (sub.stateMachine != null && ReplaceSyncedLayerOverrides(syncedLayer, sub.stateMachine, clipMap, dstAC, normDstCtrlPath, clonedBlendTrees))
                {
                    changed = true;
                }
            }
            return changed;
        }

        private static bool BlendTreeContainsMappedClip(BlendTree bt, Dictionary<AnimationClip, AnimationClip> clipMap, HashSet<BlendTree> visited)
        {
            if (bt == null || !visited.Add(bt)) return false;
            foreach (var child in bt.children)
            {
                if (child.motion is AnimationClip c && clipMap.ContainsKey(c)) return true;
                if (child.motion is BlendTree sub && BlendTreeContainsMappedClip(sub, clipMap, visited)) return true;
            }
            return false;
        }

        private static BlendTree ReplaceClipsInBlendTree(
            BlendTree bt,
            Dictionary<AnimationClip, AnimationClip> clipMap,
            AnimatorController dstAC,
            string normDstCtrlPath,
            Dictionary<BlendTree, BlendTree> clonedBlendTrees)
        {
            if (bt == null) return null;
            if (clonedBlendTrees.TryGetValue(bt, out BlendTree alreadyProcessed)) return alreadyProcessed;

            // Protect standalone external .asset BlendTrees outside the cloned controller by cloning them as sub-assets of dstAC
            BlendTree working = bt;
            string btPath = AssetDatabase.GetAssetPath(bt)?.Replace('\\', '/') ?? "";
            bool isExternal = !string.IsNullOrEmpty(btPath) &&
                              !string.Equals(btPath, normDstCtrlPath, StringComparison.OrdinalIgnoreCase);
            if (isExternal)
            {
                if (!BlendTreeContainsMappedClip(bt, clipMap, new HashSet<BlendTree>()))
                {
                    clonedBlendTrees[bt] = bt;
                    return bt;
                }
                working = UnityEngine.Object.Instantiate(bt);
                working.name = bt.name + "_NaToon";
                AssetDatabase.AddObjectToAsset(working, dstAC);
            }

            clonedBlendTrees[bt] = working;
            if (working != bt) clonedBlendTrees[working] = working;

            ChildMotion[] children = working.children;
            bool changed = false;
            for (int i = 0; i < children.Length; i++)
            {
                Motion m = children[i].motion;
                if (m is AnimationClip clip && clipMap.TryGetValue(clip, out AnimationClip mapped))
                {
                    children[i].motion = mapped;
                    changed = true;
                }
                else if (m is BlendTree subBt)
                {
                    BlendTree updatedSub = ReplaceClipsInBlendTree(subBt, clipMap, dstAC, normDstCtrlPath, clonedBlendTrees);
                    if (updatedSub != subBt)
                    {
                        children[i].motion = updatedSub;
                        changed = true;
                    }
                }
            }
            if (changed)
            {
                Undo.RecordObject(working, "Remap NaToon BlendTree Clips");
                working.children = children;
                EditorUtility.SetDirty(working);
            }
            return working;
        }

        private static void BindControllerToSlot(ControllerSlot slot, RuntimeAnimatorController replacementCtrl)
        {
            if (slot.AnimatorComp != null)
            {
                Undo.RecordObject(slot.AnimatorComp, "Bind Remapped NaToon Animator");
                slot.AnimatorComp.runtimeAnimatorController = replacementCtrl;
                EditorUtility.SetDirty(slot.AnimatorComp);
                PrefabUtility.RecordPrefabInstancePropertyModifications(slot.AnimatorComp);
            }
            else if (slot.DescriptorComp != null && !string.IsNullOrEmpty(slot.SinglePropName))
            {
                var so = new SerializedObject(slot.DescriptorComp);
                SerializedProperty ctrlProp = so.FindProperty(slot.SinglePropName);
                if (ctrlProp != null)
                {
                    ctrlProp.objectReferenceValue = replacementCtrl;
                    so.ApplyModifiedProperties();
                    EditorUtility.SetDirty(slot.DescriptorComp);
                }
            }
            else if (slot.DescriptorComp != null && !string.IsNullOrEmpty(slot.ArrayPropName))
            {
                var so = new SerializedObject(slot.DescriptorComp);
                SerializedProperty arr = so.FindProperty(slot.ArrayPropName);
                if (arr != null && slot.LayerIndex >= 0 && slot.LayerIndex < arr.arraySize)
                {
                    SerializedProperty ctrlProp = arr.GetArrayElementAtIndex(slot.LayerIndex)?.FindPropertyRelative("animatorController");
                    if (ctrlProp != null)
                    {
                        ctrlProp.objectReferenceValue = replacementCtrl;
                        so.ApplyModifiedProperties();
                        EditorUtility.SetDirty(slot.DescriptorComp);
                    }
                }
            }
        }
    }
}
#endif
