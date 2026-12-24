using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using UnityEditor.Animations;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace lilToon
{
    public static class NaToonV5RegressionTests
    {
        public static void RunBatch()
        {
            foreach (var path in Directory.GetFiles("Assets/NaToon/Shader", "*.lilcontainer", SearchOption.AllDirectories))
                AssetDatabase.ImportAsset(path.Replace((char)92, '/'), ImportAssetOptions.ForceUpdate);
            CheckContactShadows();
            CheckMaterialVariants();
            CheckRestore();
            CheckConversion();
            var args = Environment.GetCommandLineArgs();
            int sampleArg = Array.IndexOf(args, "-naToonSamples");
            if (sampleArg > 0 && sampleArg + 1 < args.Length)
                foreach (var path in args[sampleArg + 1].Split('|')) CheckSample(path);
            CheckTransparentMatCap();
            CheckHairShadow();
            Debug.Log("[NaToon-V5] PASS");
        }

        private static void Require(bool ok, string description)
        {
            if (!ok) throw new InvalidOperationException(description);
        }

        // Optional local fixtures. Import only a temporary copy, never the vendor's .meta.
        private static void CheckSample(string path)
        {
            Require(Path.GetExtension(path) == ".mat" && File.Exists(path), "Missing .mat fixture");
            string folder = "Assets/NaToonV5_" + Guid.NewGuid().ToString("N");
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            try
            {
                string target = folder + "/" + Path.GetFileName(path);
                File.Copy(path, target);
                AssetDatabase.ImportAsset(target, ImportAssetOptions.ForceSynchronousImport);
                var src = AssetDatabase.LoadAssetAtPath<Material>(target);
                Require(src != null && src.shader.name.Contains("lilToon"), "Missing sample shader");
                var renderer = quad.GetComponent<Renderer>();
                renderer.sharedMaterial = src;
                var report = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(quad, folder + "/Out", true, true);
                var dst = renderer.sharedMaterial;
                Require(report.ConvertedMaterialCount == 1 && dst != src, "Sample not cloned");
                Require(dst.GetFloat("_NaUseSSCS") == 0, "Eye or face sample has contact shadows: " + src.name);
                int count = 0, maps = 0;
                for (int i = 0; i < src.shader.GetPropertyCount(); ++i)
                {
                    string prop = src.shader.GetPropertyName(i);
                    if (!prop.Contains("Emission")) continue;
                    Require(dst.HasProperty(prop), "Lost property " + prop);
                    switch (src.shader.GetPropertyType(i))
                    {
                        case ShaderPropertyType.Texture:
                            Require(src.GetTexture(prop) == dst.GetTexture(prop) &&
                                src.GetTextureScale(prop) == dst.GetTextureScale(prop) &&
                                src.GetTextureOffset(prop) == dst.GetTextureOffset(prop), "Changed map " + prop);
                            if (src.GetTexture(prop) != null) maps++;
                            break;
                        case ShaderPropertyType.Color:
                        case ShaderPropertyType.Vector:
                            Require(src.GetVector(prop) == dst.GetVector(prop), "Changed color/vector " + prop);
                            break;
                        default:
                            Require(src.GetFloat(prop) == dst.GetFloat(prop), "Changed float " + prop);
                            break;
                    }
                    count++;
                }
                Require(count > 0 && dst.GetFloat("_NaProtectHighlights") == 1, "Unprotected eyes");
                Debug.Log($"[NaToon-V5] {src.name} emission fields={count} assigned maps={maps} guard={dst.GetFloat("_NaUseGTTonemap")}");
            }
            finally
            {
                Object.DestroyImmediate(quad);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        public static void CheckMaterialVariants()
        {
            string folder = "Assets/NaVariant_" + Guid.NewGuid().ToString("N");
            string output = folder + "/Out";
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            var avatar = new GameObject("Shinano");
            try
            {
                var renderer = avatar.AddComponent<SkinnedMeshRenderer>();
                var parent = new Material(Shader.Find("lilToon")) { name = "Main_5", renderQueue = 2117 };
                var tex = new Texture2D(2, 2);
                AssetDatabase.CreateAsset(tex, folder + "/Pattern.asset");
                parent.SetTexture("_MainTex", tex);
                parent.SetTextureScale("_MainTex", new Vector2(2, 3));
                parent.SetFloat("_Cutoff", 0.37f);
                AssetDatabase.CreateAsset(parent, folder + "/Main_5.mat");
                Material Child(Material source, string name, Color tint)
                {
                    var m = new Material(source.shader) { name = name, parent = source };
                    m.RevertAllPropertyOverrides();
                    m.SetColor("_Color", tint);
                    AssetDatabase.CreateAsset(m, folder + "/" + name + ".mat");
                    return m;
                }
                var dress = Child(parent, "Main_1", Color.cyan);
                var skirt = Child(parent, "Skirt", Color.red);
                var offset = new Vector2(0.25f, 0.5f);
                skirt.SetTextureOffset("_MainTex", offset);
                EditorUtility.SetDirty(skirt);
                var swap = Child(skirt, "SkirtSwap", Color.green);
                var animator = avatar.AddComponent<Animator>();
                var clip = new AnimationClip();
                AssetDatabase.CreateAsset(clip, folder + "/Swap.anim");
                var binding = EditorCurveBinding.PPtrCurve("", typeof(SkinnedMeshRenderer), "m_Materials.Array.data[0]");
                AnimationUtility.SetObjectReferenceCurve(clip, binding, new[] {
                    new ObjectReferenceKeyframe { time = 0, value = swap },
                    new ObjectReferenceKeyframe { time = 1, value = dress } });
                var ctrl = AnimatorController.CreateAnimatorControllerAtPathWithClip(folder + "/FX.controller", clip);
                animator.runtimeAnimatorController = ctrl;
                renderer.sharedMaterials = new[] { dress, skirt, dress };
                AssetDatabase.SaveAssets();
                var inputs = new[] { parent, dress, skirt, swap };
                Require(dress.GetTexture("_MainTex") == tex && Mathf.Approximately(dress.GetFloat("_Cutoff"), 0.37f) &&
                    dress.renderQueue == parent.renderQueue && swap.GetTextureOffset("_MainTex") == offset, "Invalid inheritance fixture");
                var before = inputs.ToDictionary(m => m, m => File.ReadAllBytes(AssetDatabase.GetAssetPath(m)));
                var report = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, output, true, true, true,
                    new HashSet<Material> { dress, swap });
                var copy = renderer.sharedMaterial;
                Require(copy != dress && !copy.isVariant && copy.shader == Shader.Find("NaToon"),
                    "Variant copy is still parented or uses the wrong shader: " + copy.shader.name);
                Require(report.ConvertedMaterialCount == 2 && report.ConvertedVariantCount == 2 &&
                    report.ConversionFailures.Count == 0 && report.RemappedAnimationClipCount == 1 &&
                    renderer.sharedMaterials[1] == skirt && renderer.sharedMaterials[2] == copy, "Variant selection");
                var keys = AnimationUtility.GetObjectReferenceCurve(animator.runtimeAnimatorController.animationClips[0], binding);
                var animated = (Material)keys[0].value;
                Require(animated != swap && !animated.isVariant && animated.shader == copy.shader &&
                    animated.GetColor("_Color") == Color.green && animated.GetTextureOffset("_MainTex") == offset &&
                    keys[1].value == copy, "Nested or animation-only variant");
                AssetDatabase.SaveAssets();
                AssetDatabase.ImportAsset(AssetDatabase.GetAssetPath(copy), ImportAssetOptions.ForceSynchronousImport | ImportAssetOptions.ForceUpdate);
                Require(!copy.isVariant && copy.shader == Shader.Find("NaToon") && copy.GetColor("_Color") == Color.cyan &&
                    copy.GetTexture("_MainTex") == tex && copy.GetTextureScale("_MainTex") == new Vector2(2, 3) &&
                    Mathf.Approximately(copy.GetFloat("_Cutoff"), 0.37f),
                    $"Variant lost tint, inherited texture or cutoff: {copy.GetColor("_Color")}, {copy.GetTexture("_MainTex")}, {copy.GetTextureScale("_MainTex")}, {copy.GetFloat("_Cutoff")}");
                Require(copy.renderQueue == dress.renderQueue, $"Changed queue: {copy.renderQueue} expected {dress.renderQueue}");
                copy.SetFloat("_NaUseSSCS", 0);
                EditorUtility.SetDirty(copy);
                var again = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, output, true, true);
                Require(again.ConvertedMaterialCount == 1 && renderer.sharedMaterials[1] != copy &&
                    renderer.sharedMaterials[1].GetColor("_Color") == Color.red && copy.GetFloat("_NaUseSSCS") == 0,
                    "Sibling variants merged or previous settings reset");
                new NaToonRestore(avatar).Apply();
                Require(renderer.sharedMaterials.SequenceEqual(new[] { dress, skirt, dress }) &&
                    animator.runtimeAnimatorController == ctrl, "Did not restore exact variant references");

                // V5.0 could report success while leaving a renamed lilToon variant attached.
                Material FailedCopy(Material m, string suffix)
                {
                    string key = AssetDatabase.AssetPathToGUID(AssetDatabase.GetAssetPath(m));
                    string stem = m.name.Replace("_NaToon", "") + "_" + key.Substring(0, 8) + suffix + "_NaToon";
                    var failed = new Material(m) { name = stem };
                    failed.SetOverrideTag("NaToonSourceGuid", key);
                    failed.SetOverrideTag("NaToonSourceName", m.name);
                    AssetDatabase.CreateAsset(failed, folder + "/" + stem + ".mat");
                    return failed;
                }
                var earlier = FailedCopy(dress, "");
                var broken = FailedCopy(earlier, "_2");
                broken.SetColor("_Color", Color.magenta);
                EditorUtility.SetDirty(broken);
                AssetDatabase.SaveAssets();
                renderer.sharedMaterials = new[] { broken };
                string repair = folder + "/Repair";
                var fixedReport = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, repair, true, true);
                var repaired = renderer.sharedMaterial;
                Require(fixedReport.ConvertedMaterialCount == 1 && repaired.shader == Shader.Find("NaToon") &&
                    !repaired.isVariant && repaired.GetColor("_Color") == Color.magenta && broken.parent == parent &&
                    broken.shader == parent.shader, "Legacy copy repair lost edits or mutated old file");
                var repeat = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, repair, true, true);
                Require(repeat.ConvertedMaterialCount == 0 && renderer.sharedMaterial == repaired &&
                    AssetDatabase.FindAssets("t:Material", new[] { repair }).Length == 1, "Repeated variant conversion duplicated files");
                new NaToonRestore(avatar, new[] { repaired }).Apply();
                Require(renderer.sharedMaterial == dress, "Restored failed copy instead of real source");
                NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, repair, true, true);
                Require(renderer.sharedMaterial == repaired, "Lost repaired copy on reconversion");
                renderer.sharedMaterials = new[] { broken, earlier };
                var multi = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, repair, true, true);
                Require(multi.ConvertedVariantCount == 1 && renderer.sharedMaterial == repaired &&
                    renderer.sharedMaterials[1] != repaired && renderer.sharedMaterials[1].GetColor("_Color") == Color.cyan,
                    "Separate failed copies lost independent edits");
                renderer.sharedMaterials = new[] { dress };
                var direct = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, null, true, false);
                Require(direct.ConvertedMaterialCount == 0 && direct.ConversionFailures.Count == 1 &&
                    renderer.sharedMaterial == dress && dress.parent == parent,
                    "In-place conversion must never detach a source variant");
                AssetDatabase.SaveAssets();
                foreach (var pair in before)
                    Require(pair.Value.SequenceEqual(File.ReadAllBytes(AssetDatabase.GetAssetPath(pair.Key))), "Source changed: " + pair.Key.name);
                Debug.Log("[NaToon-V5.1] PASS variants, inherited maps/queue, overrides, animation, reimport, legacy repair, reuse and restore");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        public static void CheckRestore()
        {
            string id = "NaToonRestore_" + Guid.NewGuid().ToString("N");
            var avatar = GameObject.CreatePrimitive(PrimitiveType.Quad);
            avatar.name = id;
            string folder = "Assets/" + id;
            string output = NaToonAvatarTool.BuildAvatarMaterialFolder(avatar);
            string bakePath = null;
            AssetDatabase.CreateFolder("Assets", id);
            try
            {
                Material Stock(string name)
                {
                    var m = new Material(Shader.Find("lilToon")) { name = name };
                    AssetDatabase.CreateAsset(m, folder + "/" + name + ".mat");
                    return m;
                }
                var face = Stock("Face");
                var hair = Stock("Hair");
                var coat = Stock("Coat");
                var swap = Stock("Swap");
                var r = avatar.GetComponent<Renderer>();
                r.sharedMaterials = new[] { face, hair, face };
                var filter = avatar.GetComponent<MeshFilter>();
                var mesh = Object.Instantiate(filter.sharedMesh);
                mesh.name = "Hair";
                AssetDatabase.CreateAsset(mesh, folder + "/Hair.asset");
                filter.sharedMesh = mesh;
                var first = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, output, true, true);
                var faceCopy = first.MaterialMap[face];
                var hairCopy = first.MaterialMap[hair];
                faceCopy.SetFloat("_NaUseSSCS", 1);
                EditorUtility.SetDirty(faceCopy);
                var baked = NaToonHairNormalBaker.BakeRendererHairToUV7(r, NaHairBakeSourceMode.MeshBoundsSphere,
                    Vector3.zero, Vector3.one, .15f, null, null, out string reason);
                Require(baked != null && baked != mesh, "Hair bake: " + reason);
                bakePath = AssetDatabase.GetAssetPath(baked);
                var extra = GameObject.CreatePrimitive(PrimitiveType.Quad);
                extra.transform.SetParent(avatar.transform);
                extra.SetActive(false);
                var other = extra.GetComponent<Renderer>();
                other.sharedMaterial = coat;
                var animator = avatar.AddComponent<Animator>();
                var clip = new AnimationClip { name = "Outfit" };
                AssetDatabase.CreateAsset(clip, folder + "/Swap.anim");
                var binding = EditorCurveBinding.PPtrCurve("", typeof(MeshRenderer), "m_Materials.Array.data[0]");
                AnimationUtility.SetObjectReferenceCurve(clip, binding, new[] {
                    new ObjectReferenceKeyframe { time = 0, value = swap },
                    new ObjectReferenceKeyframe { time = 1, value = face } });
                var controller = AnimatorController.CreateAnimatorControllerAtPathWithClip(folder + "/FX.controller", clip);
                animator.runtimeAnimatorController = controller;
                AssetDatabase.SaveAssets();
                var partial = new NaToonRestore(avatar, new[] { faceCopy });
                Require(partial.MaterialSlots == 2 && partial.Meshes == 0 && partial.ControllerSlots == 0, "Partial preview");
                partial.Apply();
                Require(r.sharedMaterials[0] == face && r.sharedMaterials[2] == face &&
                    r.sharedMaterials[1] == hairCopy && filter.sharedMesh == baked, "Partial scope or shared slot");
                var scan = NaToonAvatarTool.ScanConvertibleMaterials(avatar);
                Require(scan.Count == 3 && scan.Contains(face) && scan.Contains(swap) && scan.Contains(coat), "Scan missed inactive or animated material");
                var incremental = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, output, true, true, true,
                    new HashSet<Material> { coat, swap });
                Require(other.sharedMaterial != coat && r.sharedMaterial == face && faceCopy.GetFloat("_NaUseSSCS") == 1,
                    "Incremental converted an unchecked item or reset tuning");
                var remapped = animator.runtimeAnimatorController;
                Require(remapped != controller && incremental.RemappedAnimationClipCount == 1, "Controller not remapped");
                Require(incremental.RemainingSwapClipCount == 0, "Unselected animation material reported as a failure");
                var keys = AnimationUtility.GetObjectReferenceCurve(remapped.animationClips[0], binding);
                Require(keys[0].value != swap && keys[1].value == face, "Animation did not respect selection");
                var meshLabels = AssetDatabase.GetLabels(baked);
                var controllerLabels = AssetDatabase.GetLabels(remapped);
                AssetDatabase.SetLabels(baked, meshLabels.Where(l => !l.StartsWith("NaToonOrigin51_")).ToArray());
                AssetDatabase.SetLabels(remapped, controllerLabels.Where(l => !l.StartsWith("NaToonOrigin51_")).ToArray());
                var legacy = new NaToonRestore(avatar);
                Require(legacy.Skipped == 2 && legacy.Meshes == 0 && legacy.ControllerSlots == 0 && legacy.MaterialSlots == 2,
                    "Legacy assets without provenance: " + legacy.Summary);
                AssetDatabase.SetLabels(baked, meshLabels);
                AssetDatabase.SetLabels(remapped, controllerLabels);
                var all = new NaToonRestore(avatar);
                Require(all.Meshes == 1 && all.MaterialSlots == 2 && all.ControllerSlots == 1 && all.Skipped == 0, all.Summary);
                all.Apply();
                Require(filter.sharedMesh == mesh && r.sharedMaterials[1] == hair && other.sharedMaterial == coat &&
                    animator.runtimeAnimatorController == controller, "Full restore lost bindings");
                Require(!new NaToonRestore(avatar).HasChanges, "Second restore should be empty");
                Undo.PerformUndo();
                Require(filter.sharedMesh == baked && r.sharedMaterials[1] == hairCopy && other.sharedMaterial != coat &&
                    animator.runtimeAnimatorController == remapped, "Restore not atomic on Undo");
                Undo.PerformRedo();
                Require(filter.sharedMesh == mesh && animator.runtimeAnimatorController == controller, "Restore redo");
                Require(NaToonAvatarTool.BuildAvatarMaterialFolder(avatar) == output, "Lost tuned folder");
                var sameName = new GameObject(id);
                try { Require(NaToonAvatarTool.BuildAvatarMaterialFolder(sameName) != output, "Reused unrelated folder"); }
                finally { Object.DestroyImmediate(sameName); }
                NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, null, true, true);
                Require(r.sharedMaterial == faceCopy && faceCopy.GetFloat("_NaUseSSCS") == 1, "Tuned clone not reused");
                AssetDatabase.DeleteAsset(folder + "/Face.mat");
                var missing = new NaToonRestore(avatar, new[] { faceCopy });
                Require(missing.Skipped == 1 && !missing.HasChanges && r.sharedMaterial == faceCopy, "Missing origin was guessed");
                Debug.Log("[NaToon-V5.1] PASS scan, selected restore, inactive clothing, animation selection, mesh, Undo/Redo, clone reuse, missing origin");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                if (!string.IsNullOrEmpty(bakePath) && bakePath.StartsWith("Assets/NaToon_BakedMeshes/" + id))
                    AssetDatabase.DeleteAsset(bakePath);
                AssetDatabase.DeleteAsset(output);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        public static void CheckContactShadows()
        {
            string folder = "Assets/NaToonV5_" + Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            var avatar = GameObject.CreatePrimitive(PrimitiveType.Quad);
            try
            {
                var renderer = avatar.GetComponent<Renderer>();
                var names = new[] { "Face", "Body", "Skin", "Eye", "Face_Effect", "Hair", "Cloth", "Stockings", "Metal" };
                var disabled = new HashSet<string> { "Face", "Body", "Skin", "Eye", "Face_Effect" };
                var sources = new Material[names.Length];
                for (int i = 0; i < names.Length; ++i)
                {
                    sources[i] = new Material(Shader.Find("lilToon")) { name = names[i] };
                    AssetDatabase.CreateAsset(sources[i], folder + "/" + names[i] + ".mat");
                }
                foreach (bool high in new[] { true, false })
                {
                    renderer.sharedMaterials = sources;
                    string output = folder + (high ? "/High" : "/Eco");
                    var report = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, output, high, true);
                    var mats = renderer.sharedMaterials;
                    Require(report.ConvertedMaterialCount == names.Length, "SSCS fixtures not converted");
                    for (int i = 0; i < mats.Length; ++i)
                        Require(mats[i].GetFloat("_NaUseSSCS") == (disabled.Contains(names[i]) ? 0f : 1f), "SSCS default: " + names[i]);
                    Require(mats[0].GetFloat("_NaSoftShadowMode") == (high ? 2 : 1) &&
                        mats[1].GetFloat("_NaSoftShadowMode") == (high ? 2 : 1), "Skin soft shadow mode changed");

                    mats[0].SetFloat("_NaUseSSCS", 1f);
                    mats[6].SetFloat("_NaUseSSCS", 0f);
                    foreach (var mat in mats)
                    {
                        NaToonStylePresets.ApplyStylePresetPreservingUserModes(mat, NaToonStylePresetId.Balanced);
                        NaToonStylePresets.ApplyQualityTier(mat, high ? 1 : 2, true);
                    }
                    NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, output, high, true);
                    var again = renderer.sharedMaterials;
                    Require(again[0].GetFloat("_NaUseSSCS") == 1 && again[1].GetFloat("_NaUseSSCS") == 0 &&
                        again[5].GetFloat("_NaUseSSCS") == 1 && again[6].GetFloat("_NaUseSSCS") == 0,
                        "Preset, tier or reconversion reset a material's SSCS choice");
                }
                Debug.Log("[NaToon-V5] PASS SSCS defaults and overrides (High/Eco)");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        private static void CheckConversion()
        {
            string folder = "Assets/NaToonV5_" + Guid.NewGuid().ToString("N");
            var avatar = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var renderer = avatar.GetComponent<Renderer>();
            var mesh = Object.Instantiate(avatar.GetComponent<MeshFilter>().sharedMesh);
            avatar.GetComponent<MeshFilter>().sharedMesh = mesh;
            AssetDatabase.CreateFolder("Assets", Path.GetFileName(folder));
            try
            {
                Material Original(string name)
                {
                    var m = new Material(Shader.Find("lilToon")) { name = name };
                    m.SetFloat("_UseRim", 1);
                    m.SetFloat("_RimBlendMode", 1);
                    m.SetFloat("_UseEmission", 1);
                    m.SetColor("_EmissionColor", new Color(2, 3, 4, 1));
                    AssetDatabase.CreateAsset(m, folder + "/" + name + ".mat");
                    return m;
                }

                var eye = Original("Hitomi");
                var face = Original("Face");
                var hair = Original("Hair");
                var fake = Original("Hair_FakeShadow");
                var rimMask = new Texture2D(2, 2);
                AssetDatabase.CreateAsset(rimMask, folder + "/Mask.asset");
                hair.SetTexture("_RimColorTex", rimMask);
                AssetDatabase.SaveAssets();
                renderer.sharedMaterials = new[] { eye, face, hair, fake };
                var report = NaToonAvatarTool.ConvertAvatarHierarchyToNaToonWithReport(avatar, folder + "/Out", true, true);
                var mats = renderer.sharedMaterials;
                var iris = mats[0];
                Require(report.ConvertedMaterialCount == 3 && iris != eye && eye.shader.name == "lilToon", "Original changed");
                Require(iris.GetFloat("_NaUseGTTonemap") == 0 && iris.GetFloat("_UseRim") == 1 &&
                    iris.GetColor("_EmissionColor") == eye.GetColor("_EmissionColor"), "Eye appearance changed");
                Require(mats[1].GetFloat("_NaProtectHighlights") == 1 && mats[1].GetFloat("_NaUseGTTonemap") == 1 &&
                    mats[1].GetFloat("_UseRim") == 1, "Shared face/eye material unprotected");
                Debug.Log($"[NaToon-V5] hair original={hair.GetTexture("_RimColorTex")} clone={mats[2].GetTexture("_RimColorTex")} rim={mats[2].GetFloat("_UseRim")} ssrim={mats[2].GetFloat("_NaUseSSRim")} height={mats[2].GetFloat("_NaUseHeightGrad")}");
                Require(mats[2].GetTexture("_RimColorTex") == rimMask && mats[2].GetFloat("_UseRim") == 1 && mats[2].GetFloat("_NaUseSSRim") == 0 &&
                    mats[2].GetFloat("_NaUseHeightGrad") == 1, "Masked hair rim or height gradient lost");
                Require(mats[3] == fake && fake.GetFloat("_Invisible") == 0, "FakeShadow hidden before safe queue order");

                iris.SetFloat("_NaUseGTTonemap", 2);
                iris.SetFloat("_UseRim", 0);
                iris.SetFloat("_NaIBLUseLilMaps", 1);
                NaToonStylePresets.ApplyStylePresetPreservingUserModes(iris, NaToonStylePresetId.Balanced);
                NaToonStylePresets.ApplyQualityTier(iris, 2, true);
                Require(iris.GetFloat("_NaUseGTTonemap") == 2 && iris.GetFloat("_NaIBLUseLilMaps") == 1 &&
                    iris.GetFloat("_NaUseSSCS") == 0 && iris.GetFloat("_NaUseSSRim") == 0, "Tier/preset reset eye modes");
                Require(NaToonStylePresets.ProtectEyeHighlights(iris) && iris.GetFloat("_UseRim") == 1 &&
                    iris.GetFloat("_NaUseGTTonemap") == 0, "Explicit upgrade did not restore authored rim");
                mats[1].SetFloat("_StencilWriteMask", 0);
                var check = NaToonAvatarHealthCheck.RunAvatarHealthCheck(null, new List<Material>(mats),
                    new List<Material> { mats[2] }, new List<Material> { mats[1] });
                Require(check.MissingFaceReceiver && !check.CanReplaceFakeShadow, "Invalid stencil receiver accepted");
                mesh.SetUVs(7, new List<Vector2> { Vector2.zero, Vector2.zero, Vector2.one, Vector2.one });
                Require(NaToonHairNormalBaker.HasUV7Conflict(renderer, mesh), "Foreign UV7 missed");
                var baked = NaToonHairNormalBaker.BakeRendererHairToUV7(renderer, NaHairBakeSourceMode.MeshBoundsSphere,
                    Vector3.zero, Vector3.one, 0f, null, null, out _);
                Require(baked == null && avatar.GetComponent<MeshFilter>().sharedMesh == mesh, "Foreign UV7 was replaced");

                var animator = avatar.AddComponent<Animator>();
                var clip = new AnimationClip { name = "EyeSwap" };
                AssetDatabase.CreateAsset(clip, folder + "/Swap.anim");
                var binding = EditorCurveBinding.PPtrCurve("", typeof(MeshRenderer), "m_Materials.Array.data[0]");
                AnimationUtility.SetObjectReferenceCurve(clip, binding, new[] { new ObjectReferenceKeyframe { time = 0, value = eye } });
                var source = AnimatorController.CreateAnimatorControllerAtPathWithClip(folder + "/Source.controller", clip);
                animator.runtimeAnimatorController = source;
                AssetDatabase.SaveAssets();
                var mapped = NaToonAnimationRemapper.RemapRevertingSwapAnimationsOnly(avatar, folder + "/Out");
                Require(mapped.RemappedAnimationClipCount == 1 && mapped.RemainingSwapClipCount == 0, "Clip not bound");
                var first = animator.runtimeAnimatorController;
                var firstClip = first.animationClips[0];
                AssetDatabase.SaveAssets();
                animator.runtimeAnimatorController = source;
                NaToonAnimationRemapper.RemapRevertingSwapAnimationsOnly(avatar, folder + "/Out");
                Require(animator.runtimeAnimatorController == first && first.animationClips[0] == firstClip,
                    "Identical remap must preserve GUIDs");
                firstClip.frameRate = 17;
                ((AnimatorController)first).AddParameter("ArtistEdit", AnimatorControllerParameterType.Bool);
                AssetDatabase.SaveAssets();
                animator.runtimeAnimatorController = source;
                var second = NaToonAnimationRemapper.RemapRevertingSwapAnimationsOnly(avatar, folder + "/Out");
                Require(second.RemainingSwapClipCount == 0 && animator.runtimeAnimatorController != first &&
                    animator.runtimeAnimatorController.animationClips[0] != firstClip && firstClip.frameRate == 17 &&
                    ((AnimatorController)first).parameters.Length == 1, "Rebinding stock controller destroyed edits");
                Debug.Log("[NaToon-V5] PASS conversion, explicit upgrade, stencil, UV7, animation collisions");
            }
            finally
            {
                Object.DestroyImmediate(avatar);
                Object.DestroyImmediate(mesh);
                AssetDatabase.DeleteAsset(folder);
            }
        }

        private static void CheckHairShadow()
        {
            var face = new Material(Shader.Find("NaToon"));
            var hair = new Material(Shader.Find("Hidden/NaToon/Cutout"));
            var head = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var bangs = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var camera = new GameObject("Hair camera").AddComponent<Camera>();
            var rt = RenderTexture.GetTemporary(64, 64, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;
            try
            {
                camera.enabled = false;
                camera.transform.position = new Vector3(0, 0, -2.5f);
                camera.targetTexture = rt;
                camera.cullingMask = 1 << 30;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                head.layer = bangs.layer = 30;
                head.GetComponent<Renderer>().sharedMaterial = face;
                head.transform.localScale = Vector3.one * 3;
                bangs.GetComponent<Renderer>().sharedMaterial = hair;
                bangs.transform.position = new Vector3(0, 1.2f, -0.05f);
                face.SetFloat("_AsUnlit", 1);
                face.SetFloat("_StencilRef", 86);
                face.SetFloat("_StencilComp", (float)CompareFunction.Always);
                face.SetFloat("_StencilPass", (float)StencilOp.Replace);
                face.renderQueue = 2000;
                hair.renderQueue = 2450;
                hair.SetFloat("_NaUseHairShadow", 1);
                hair.SetFloat("_NaHairShadowStencilRef", 86);
                hair.SetColor("_NaHairShadowColor", Color.black);
                hair.SetFloat("_NaHairShadowLightFollow", 0);
                hair.SetVector("_NaHairShadowOffset", new Vector4(0, 0, 0, -1.2f));
                float Sample()
                {
                    camera.Render();
                    RenderTexture.active = rt;
                    pixel.ReadPixels(new Rect(32, 32, 1, 1), 0, 0);
                    return pixel.GetPixel(0, 0).r;
                }
                float visible = Sample();
                bangs.SetActive(false);
                float off = Sample();
                bangs.SetActive(true);
                Require(off - visible > 0.35f, $"No visible control shadow {visible} / {off}");
                hair.SetFloat("_UDIMDiscardCompile", 1);
                hair.SetFloat("_UDIMDiscardMode", 1);
                hair.SetFloat("_UDIMDiscardRow0_0", 1);
                Require(Mathf.Abs(Sample() - off) < .01f, "UDIM hidden hair still casts");
                hair.SetFloat("_UDIMDiscardCompile", 0);
                hair.SetFloat("_IDMaskFrom", 8);
                hair.SetFloat("_IDMaskIndex1", 0);
                hair.SetFloat("_IDMaskIndex2", 10);
                hair.SetFloat("_IDMask1", 1);
                Require(Mathf.Abs(Sample() - off) < .01f, "ID hidden hair still casts");
                hair.SetFloat("_IDMaskControlsDissolve", 1);
                hair.SetFloat("_IDMaskPrior1", 1);
                hair.SetFloat("_IDMask1", 0);
                hair.SetVector("_DissolveParams", new Vector4(1, 0, -1, 0));
                Require(Mathf.Abs(Sample() - off) < .01f, "Inverted dissolve still casts");
                hair.SetVector("_DissolveParams", new Vector4(1, 0, 2, 0));
                Require(Mathf.Abs(Sample() - visible) < .01f, "Inverted dissolve never reappeared");
                Debug.Log("[NaToon-V5] PASS hair shadow, UDIM, ID, inverted dissolve");
            }
            finally
            {
                RenderTexture.active = previous;
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(rt);
                foreach (var item in new Object[] { pixel, camera.gameObject, head, bangs, face, hair })
                    Object.DestroyImmediate(item);
            }
        }

        private static void CheckTransparentMatCap()
        {
            var mat = new Material(Shader.Find("Hidden/NaToon/Transparent"));
            var quad = GameObject.CreatePrimitive(PrimitiveType.Quad);
            var camera = new GameObject("V5 Camera").AddComponent<Camera>();
            var rt = RenderTexture.GetTemporary(32, 32, 24, RenderTextureFormat.ARGBFloat, RenderTextureReadWrite.Linear);
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            var previous = RenderTexture.active;
            try
            {
                camera.enabled = false;
                camera.transform.position = new Vector3(0, 0, -2);
                camera.orthographic = true;
                camera.orthographicSize = 0.45f;
                camera.clearFlags = CameraClearFlags.SolidColor;
                camera.backgroundColor = Color.black;
                camera.cullingMask = 1 << (quad.layer = 30);
                camera.targetTexture = rt;
                quad.GetComponent<Renderer>().sharedMaterial = mat;
                NaToonStylePresets.DisableAllNaToonFeatures(mat, false);
                mat.SetFloat("_Cull", 0);
                mat.SetFloat("_Cutoff", 0.001f);
                mat.SetFloat("_AsUnlit", 1);
                mat.SetColor("_Color", new Color(0, 0, 0, 0.10f));
                mat.SetFloat("_UseMatCap", 1);
                mat.SetTexture("_MatCapTex", Texture2D.whiteTexture);
                mat.SetColor("_MatCapColor", Color.white);
                mat.SetFloat("_MatCapBlendMode", 1);
                mat.SetFloat("_MatCapEnableLighting", 0);
                mat.SetFloat("_MatCapShadowMask", 0);
                float Read(int mode, int followAlpha)
                {
                    mat.SetFloat("_NaUseGTTonemap", mode);
                    mat.SetFloat("_MatCapApplyTransparency", followAlpha);
                    camera.Render();
                    RenderTexture.active = rt;
                    pixel.ReadPixels(new Rect(16, 16, 1, 1), 0, 0);
                    return pixel.GetPixel(0, 0).r;
                }
                float unguarded = Read(0, 0), guarded = Read(1, 0), filmic = Read(2, 0), masked = Read(1, 1);
                Debug.Log($"[NaToon-V5] MatCap alpha=.10 off={unguarded} guard={guarded} GT={filmic} followAlpha={masked}");
                Require(unguarded > 0.9f && Mathf.Abs(unguarded - guarded) < .005f && Mathf.Abs(unguarded - filmic) < .005f,
                    "Independent MatCap lost brightness");
                Require(masked > .05f && masked < .095f, "Alpha-following MatCap must still be guarded");
            }
            finally
            {
                RenderTexture.active = previous;
                camera.targetTexture = null;
                RenderTexture.ReleaseTemporary(rt);
                Object.DestroyImmediate(pixel);
                Object.DestroyImmediate(camera.gameObject);
                Object.DestroyImmediate(quad);
                Object.DestroyImmediate(mat);
            }
        }
    }
}
