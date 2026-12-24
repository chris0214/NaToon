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
                            if (refMat == null || refMat.shader == null || !report.Includes(refMat)) continue;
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
            => FindMaterialSwapClipsRevertingToStock(root, null);

        private static List<AnimationClip> FindMaterialSwapClipsRevertingToStock(GameObject root, HashSet<Material> selected)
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
                            if (k.value is Material m && (selected == null || selected.Contains(m)) && IsConvertibleStockLilToonMaterial(m))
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
            if (report != null)
            {
                report.RemappedControllerCount = report.RemappedAnimationClipCount = 0;
                report.RemainingSwapClipCount = FindMaterialSwapClipsRevertingToStock(root, report.SelectedSources).Count;
            }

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
                                if (k.value is Material refMat && report.Includes(refMat) && !matMap.ContainsKey(refMat) && IsConvertibleStockLilToonMaterial(refMat))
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
                    replacementCtrl = CloneControllerWithRemappedClips(root, slot.Controller, remappedClipCache, normAnimFolder, usedCtrlPaths);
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

            // A generated file is not a successful remap until it is reachable from the avatar.
            var bound = new HashSet<RuntimeAnimatorController>(CollectAvatarControllerSlots(root)
                .Select(s => s.Controller).Where(c => c != null));
            var boundClips = new HashSet<AnimationClip>(bound.SelectMany(c => c.animationClips));
            int applied = remappedClipCache.Values.Count(c => boundClips.Contains(c));
            int remaining = FindMaterialSwapClipsRevertingToStock(root, report?.SelectedSources).Count;
            if (report != null)
            {
                report.RemappedAnimationClipCount = applied;
                report.RemappedControllerCount = remappedControllerCache.Values.Count(c => bound.Contains(c));
                report.RemainingSwapClipCount = remaining;
            }
            if (remaining > 0) Debug.LogWarning($"[NaToon] 仍有 {remaining} 个换装动画引用原材质，请检查绑定的控制器。");
            return applied;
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
                    // Reuse only a byte-identical generated copy for the same source and mapping.
                    string clipTag = NaToonAvatarTool.ComputeShortSourceTag(srcClip, srcClip.name);
                    string safeClip = NaToonAvatarTool.SanitizeAssetName(srcClip.name);
                    var referenced = new HashSet<Material>(matBindings
                        .SelectMany(b => AnimationUtility.GetObjectReferenceCurve(srcClip, b) ?? Array.Empty<ObjectReferenceKeyframe>())
                        .Select(k => k.value).OfType<Material>());
                    string stamp = RemapStamp(srcClip, matMap.Where(p => referenced.Contains(p.Key)));
                    string clipPath = ReserveOutputPath($"{normClipsFolder}/{safeClip}_{clipTag}", "anim", usedClipPaths,
                        stamp, out AnimationClip reusable);
                    if (reusable != null)
                    {
                        remappedClipCache[srcClip] = reusable;
                        continue;
                    }
                    var dstClip = UnityEngine.Object.Instantiate(srcClip);
                    dstClip.name = Path.GetFileNameWithoutExtension(clipPath);
                    AssetDatabase.CreateAsset(dstClip, clipPath);
                    if (AssetDatabase.LoadAssetAtPath<AnimationClip>(clipPath) != dstClip) continue;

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
                    StampOutput(dstClip, stamp);
                    remappedClipCache[srcClip] = dstClip;
                }
            }

            return remappedClipCache;
        }

        private static RuntimeAnimatorController CloneControllerWithRemappedClips(
            GameObject avatarRoot,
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
            string stamp = null;
            if (srcCtrl is AnimatorController &&
                AssetDatabase.GetLabels(baseAC).Contains(GeneratedControllerLabel) &&
                !NaToonAvatarTool.HasSavedSceneOrPrefabReference(normSrcCtrlPath) &&
                !UnityEngine.Object.FindObjectsOfType<Animator>(true).Any(a =>
                    a.runtimeAnimatorController == baseAC && !a.transform.IsChildOf(avatarRoot.transform)) &&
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
                AssetDatabase.SaveAssetIfDirty(baseAC);
                var referenced = new HashSet<AnimationClip>(baseAC.animationClips);
                stamp = RemapStamp(srcCtrl, effectiveClipMap.Where(p => referenced.Contains(p.Key)));
                dstCtrlPath = ReserveOutputPath($"{normAnimFolder}/{safeCtrl}_{ctrlTag}", "controller", usedCtrlPaths,
                    stamp, out AnimatorController reusable);
                if (reusable != null)
                {
                    NaToonRestore.RecordSource(reusable, srcCtrl);
                    return reusable;
                }
                if (!OverwriteControllerPreservingGuid(srcCtrlPath, dstCtrlPath, normAnimFolder))
                {
                    Debug.LogError($"[NaToon] 无法安全复制控制器，已保留现有文件 {dstCtrlPath}");
                    return null;
                }
            }

            AnimatorController dstAC = AssetDatabase.LoadAssetAtPath<AnimatorController>(dstCtrlPath);
            if (dstAC == null) return null;
            if (dstAC != baseAC)
                AssetDatabase.SetLabels(dstAC, AssetDatabase.GetLabels(dstAC).Union(new[] { GeneratedControllerLabel }).ToArray());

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
            if (dstAC != baseAC)
            {
                NaToonRestore.RecordSource(dstAC, srcCtrl);
                StampOutput(dstAC, stamp);
            }
            return dstAC;
        }

        private const string GeneratedControllerLabel = "NaToonGeneratedControllerV5";

        private static string RemapStamp<T>(UnityEngine.Object source, IEnumerable<KeyValuePair<T, T>> mapping)
            where T : UnityEngine.Object
        {
            string path = AssetDatabase.GetAssetPath(source);
            if (string.IsNullOrEmpty(path) || EditorUtility.IsDirty(source)) return null;
            var entries = new List<string>();
            foreach (var pair in mapping)
            {
                string from = NaToonAvatarTool.ComputeSourceAssetKey(pair.Key);
                string to = NaToonAvatarTool.ComputeSourceAssetKey(pair.Value);
                if (string.IsNullOrEmpty(from) || string.IsNullOrEmpty(to)) return null;
                entries.Add(from + "=" + to);
            }
            entries.Sort(StringComparer.Ordinal);
            return "NaToonRemapV5_" + Hash128.Compute(NaToonAvatarTool.ComputeSourceAssetKey(source) + "|" +
                AssetDatabase.GetAssetDependencyHash(path) + "|" + string.Join("|", entries));
        }

        // Store the stamp in .meta (labels), outside the file whose contents it covers.
        private static string OutputLabel(string path, string stamp)
            => stamp + "_" + Hash128.Compute(File.ReadAllBytes(path));

        private static void StampOutput(UnityEngine.Object output, string stamp)
        {
            if (stamp == null) return;
            AssetDatabase.SaveAssetIfDirty(output);
            string label = OutputLabel(AssetDatabase.GetAssetPath(output), stamp);
            AssetDatabase.SetLabels(output, AssetDatabase.GetLabels(output).Where(l => !l.StartsWith("NaToonRemapV5_"))
                .Append(label).ToArray());
        }

        private static string ReserveOutputPath<T>(string stem, string extension, HashSet<string> reserved,
            string stamp, out T reusable) where T : UnityEngine.Object
        {
            reusable = null;
            for (int i = 1; ; i++)
            {
                string suffix = i == 1 ? "" : "_" + i;
                string path = $"{stem}{suffix}_NaToon.{extension}";
                if (!reserved.Add(path)) continue;
                var asset = AssetDatabase.LoadMainAssetAtPath(path);
                if (asset == null && !File.Exists(path) && !File.Exists(path + ".meta")) return path;
                if (stamp != null && asset is T candidate && File.Exists(path) &&
                    !AssetDatabase.LoadAllAssetsAtPath(path).Any(a => a != null && EditorUtility.IsDirty(a)) &&
                    AssetDatabase.GetLabels(candidate).Contains(OutputLabel(path, stamp)))
                {
                    reusable = candidate;
                    return path;
                }
            }
        }

        // Legacy entry point. A file name alone never proves ownership. Keep the old GUID
        // and all edits by refusing an occupied destination, including an orphaned .meta.
        internal static bool OverwriteControllerPreservingGuid(string srcCtrlPath, string dstCtrlPath, string normAnimFolder)
        {
            if (!dstCtrlPath.StartsWith(normAnimFolder + "/", StringComparison.OrdinalIgnoreCase) ||
                File.Exists(dstCtrlPath) || File.Exists(dstCtrlPath + ".meta") ||
                AssetDatabase.LoadMainAssetAtPath(dstCtrlPath) != null) return false;
            return AssetDatabase.CopyAsset(srcCtrlPath, dstCtrlPath);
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

        internal static IEnumerable<Material> SwapMaterials(GameObject root)
        {
            return CollectAvatarControllerSlots(root).SelectMany(s => s.Controller.animationClips)
                .Where(c => c != null).Distinct()
                .SelectMany(c => EnumerateMaterialCurveBindings(c).SelectMany(b =>
                    AnimationUtility.GetObjectReferenceCurve(c, b) ?? Array.Empty<ObjectReferenceKeyframe>()))
                .Select(k => k.value).OfType<Material>().Distinct();
        }

        internal static void PlanControllerRestore(GameObject root, NaToonRestore plan)
        {
            foreach (var slot in CollectAvatarControllerSlots(root))
            {
                var ctrl = slot.Controller;
                if (!AssetDatabase.GetLabels(ctrl).Contains(GeneratedControllerLabel)) continue;
                var original = NaToonRestore.SourceOf<RuntimeAnimatorController>(ctrl);
                if (original == null) plan.Skip(ctrl);
                else plan.Controllers.Add(() => BindControllerToSlot(slot, original));
            }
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
