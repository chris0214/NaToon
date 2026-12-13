using System;
using System.IO;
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
