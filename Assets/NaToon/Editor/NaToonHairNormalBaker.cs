#if UNITY_EDITOR
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace lilToon
{
    public enum NaHairBakeSourceMode
    {
        AutoHeadBoneSphere = 0, // 自动定位头部骨骼球心（最适合 VRChat 人形模型）
        MeshBoundsSphere   = 1, // 头发网格包围盒球心（支持手动 XYZ 微调）
        ProxyMeshTransfer  = 2  // 参考代理网格法线传递（类 Blender Data Transfer）
    }

    /// <summary>
    /// Non-destructive Hair Spherical Normal Baker into dedicated UV7 (TEXCOORD7) slot.
    /// Encodes smooth spherical / proxy normals in Bind-Pose Tangent Space via Octahedral Packing (+2.0 sentinel),
    /// so baked normals automatically rotate with SkinnedMeshRenderer Head & PhysBones in VRChat while leaving
    /// original mesh normals, UV0..UV6, Vertex Colors, and BlendShapes 100% untouched!
    /// </summary>
    public class NaToonHairNormalBaker : EditorWindow
    {
        private const string BakedMeshFolder = "Assets/NaToon_BakedMeshes";
        private const int TargetUVChannel = 7; // UV7 -> TEXCOORD7 (input.uv7 in NaToon shader)

        private Renderer _targetRenderer;
        private NaHairBakeSourceMode _sourceMode = NaHairBakeSourceMode.AutoHeadBoneSphere;
        private Vector3 _centerOffsetOS = new Vector3(0f, 0.05f, 0f);
        private Vector3 _ellipsoidScale = new Vector3(1.0f, 0.85f, 1.0f);
        private float _blendWithOriginal = 0.15f;
        private Mesh _proxyMesh;
        private Transform _proxyTransform;
        private bool _showSceneGizmo = true;
        private string _lastStatusMessage = "";

        [MenuItem("NaToon/头发法线烘焙 (UV7)", false, 20)]
        public static void OpenWindow()
        {
            var win = GetWindow<NaToonHairNormalBaker>("NaToon 头发烘焙");
            win.minSize = new Vector2(360f, 410f);
            win.TryAutoSelectHair();
            win.Show();
        }

        private void OnEnable()
        {
            SceneView.duringSceneGui += OnSceneGUI;
            if (_targetRenderer == null) TryAutoSelectHair();
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUI;
        }

        private void TryAutoSelectHair()
        {
            if (Selection.activeGameObject != null)
            {
                var r = Selection.activeGameObject.GetComponentInChildren<Renderer>(true);
                if (r != null) _targetRenderer = r;
            }
            if (_targetRenderer == null)
            {
                foreach (var smr in FindObjectsOfType<SkinnedMeshRenderer>(true))
                {
                    if (smr.name.ToLowerInvariant().Contains("hair"))
                    {
                        _targetRenderer = smr;
                        break;
                    }
                }
            }
        }

        private void OnGUI()
        {
            EditorGUILayout.Space(4);
            NaToonEditorUI.DrawBrandBanner("头发球形法线烘焙", null, "UV7");

            EditorGUILayout.Space(4);
            NaToonEditorUI.BeginCard();
            NaToonEditorUI.DrawCallout(
                "将球形法线写入独立 UV7 槽位，保留全部 BlendShape 与蒙皮权重，不修改原 FBX。",
                NaCalloutKind.Info);

            EditorGUILayout.Space(4);
            _targetRenderer = (Renderer)EditorGUILayout.ObjectField("目标头发 Renderer", _targetRenderer, typeof(Renderer), true);

            Mesh currentMesh = GetSharedMesh(_targetRenderer);
            if (currentMesh != null)
            {
                bool hasUV7 = HasBakedUV7SphericalNormals(currentMesh);
                string status = hasUV7
                    ? $"已检测到有效的 UV7 烘焙球形法线（{currentMesh.name} · {currentMesh.vertexCount} 顶点）"
                    : $"尚未烘焙 UV7 球形法线（{currentMesh.name} · {currentMesh.vertexCount} 顶点）";
                NaToonEditorUI.DrawCallout(status, hasUV7 ? NaCalloutKind.Success : NaCalloutKind.Warning);
            }
            NaToonEditorUI.EndCard();

            NaToonEditorUI.BeginCard();
            NaToonEditorUI.DrawSubHeader("烘焙来源与头型参数", NaToonEditorUI.AccentHair);
            _sourceMode = (NaHairBakeSourceMode)EditorGUILayout.EnumPopup("法线来源模式", _sourceMode);

            if (_sourceMode != NaHairBakeSourceMode.ProxyMeshTransfer)
            {
                _centerOffsetOS = EditorGUILayout.Vector3Field("球心微调偏移 (米)", _centerOffsetOS);
                _ellipsoidScale = EditorGUILayout.Vector3Field("椭球压扁比例 (Y 略小更贴合头型)", _ellipsoidScale);
                _ellipsoidScale.x = Mathf.Max(0.1f, _ellipsoidScale.x);
                _ellipsoidScale.y = Mathf.Max(0.1f, _ellipsoidScale.y);
                _ellipsoidScale.z = Mathf.Max(0.1f, _ellipsoidScale.z);
            }
            else
            {
                _proxyMesh = (Mesh)EditorGUILayout.ObjectField("参考平滑网格 (Proxy Mesh)", _proxyMesh, typeof(Mesh), false);
                _proxyTransform = (Transform)EditorGUILayout.ObjectField("参考网格 Transform (可选)", _proxyTransform, typeof(Transform), true);
            }

            _blendWithOriginal = EditorGUILayout.Slider("混入原始法线比例 (0=纯球面)", _blendWithOriginal, 0f, 0.8f);
            _showSceneGizmo = EditorGUILayout.Toggle("在 Scene 视图显示球心预览框", _showSceneGizmo);

            EditorGUILayout.Space(8);
            GUI.enabled = currentMesh != null && (_sourceMode != NaHairBakeSourceMode.ProxyMeshTransfer || _proxyMesh != null);
            if (NaToonEditorUI.DrawAccentButton("无损烘焙球形法线至 UV7 并应用到头发", NaToonEditorUI.AccentHair, 32f))
            {
                string msg;
                Mesh baked = BakeRendererHairToUV7(
                    _targetRenderer,
                    _sourceMode,
                    _centerOffsetOS,
                    _ellipsoidScale,
                    _blendWithOriginal,
                    _proxyMesh,
                    _proxyTransform,
                    out msg);
                _lastStatusMessage = msg;
                if (baked != null)
                {
                    ApplyBakedModeToHairMaterials(_targetRenderer, fallbackAllIfNoHairRole: true);
                    SceneView.RepaintAll();
                }
            }
            GUI.enabled = true;

            if (!string.IsNullOrEmpty(_lastStatusMessage))
            {
                EditorGUILayout.Space(4);
                NaToonEditorUI.DrawCallout(_lastStatusMessage, NaCalloutKind.Success);
            }
            NaToonEditorUI.EndCard();
        }

        private void OnSceneGUI(SceneView sv)
        {
            if (!_showSceneGizmo || _targetRenderer == null || _sourceMode == NaHairBakeSourceMode.ProxyMeshTransfer) return;

            Vector3 centerWS;
            float radius;
            if (TryComputePreviewSphereWS(_targetRenderer, _sourceMode, _centerOffsetOS, out centerWS, out radius))
            {
                Handles.color = new Color(0.25f, 0.90f, 1.0f, 0.75f);
                Handles.DrawWireDisc(centerWS, Vector3.up, radius);
                Handles.DrawWireDisc(centerWS, Vector3.right, radius * _ellipsoidScale.y);
                Handles.DrawWireDisc(centerWS, Vector3.forward, radius * _ellipsoidScale.y);
                Handles.color = Color.yellow;
                Handles.SphereHandleCap(0, centerWS, Quaternion.identity, 0.018f, EventType.Repaint);
            }
        }

        public static Mesh GetSharedMesh(Renderer renderer)
        {
            if (renderer is SkinnedMeshRenderer smr) return smr.sharedMesh;
            if (renderer != null)
            {
                var mf = renderer.GetComponent<MeshFilter>();
                if (mf != null) return mf.sharedMesh;
            }
            return null;
        }

        public static bool HasBakedUV7SphericalNormals(Mesh mesh)
        {
            if (mesh == null) return false;
            var uv7 = new List<Vector2>();
            mesh.GetUVs(TargetUVChannel, uv7);
            if (uv7.Count == 0 || uv7.Count != mesh.vertexCount) return false;
            int validCount = 0;
            int step = Mathf.Max(1, uv7.Count / 64);
            int sampled = 0;
            for (int i = 0; i < uv7.Count; i += step)
            {
                sampled++;
                Vector2 v = uv7[i];
                if (v.x > 0.5f && v.y > 0.5f && v.x < 3.5f && v.y < 3.5f) validCount++;
            }
            return sampled > 0 && validCount >= sampled * 0.8f;
        }

        /// <summary>
        /// Public one-click bake API callable from both the Baker window and NaToon Studio.
        /// </summary>
        public static Mesh BakeRendererHairToUV7(
            Renderer renderer,
            NaHairBakeSourceMode sourceMode,
            Vector3 centerOffsetOS,
            Vector3 ellipsoidScale,
            float blendWithOriginal,
            Mesh proxyMesh,
            Transform proxyTransform,
            out string statusMessage)
        {
            statusMessage = "";
            if (renderer == null)
            {
                statusMessage = "未选择有效的头发 Renderer。";
                return null;
            }

            Mesh srcMesh = GetSharedMesh(renderer);
            if (srcMesh == null)
            {
                statusMessage = "目标 Renderer 上没有 Mesh。";
                return null;
            }

            // Clone non-destructively (keeps BlendShapes, bone weights, bindposes, submeshes, UV0..UV6, Colors!)
            Mesh cloned = Instantiate(srcMesh);
            string srcAssetPath = AssetDatabase.GetAssetPath(srcMesh);
            string normalizedSrcPath = !string.IsNullOrEmpty(srcAssetPath) ? srcAssetPath.Replace('\\', '/') : "";
            bool isRebakingExistingAsset = normalizedSrcPath.StartsWith(BakedMeshFolder + "/", System.StringComparison.OrdinalIgnoreCase)
                                        && normalizedSrcPath.EndsWith("_HairUV7.asset", System.StringComparison.OrdinalIgnoreCase);

            string assetPath;
            string safeAssetName;
            if (isRebakingExistingAsset)
            {
                assetPath = normalizedSrcPath;
                safeAssetName = Path.GetFileNameWithoutExtension(normalizedSrcPath);
                cloned.name = safeAssetName;
            }
            else
            {
                string cleanSrcName = srcMesh.name.Replace("_HairUV7", "");
                Animator parentAnim = renderer.GetComponentInParent<Animator>();
                Transform ownerRoot = parentAnim != null ? parentAnim.transform : renderer.transform.root;
                string rootName = ownerRoot != null ? ownerRoot.name : "Avatar";
                string safeRoot = SanitizeFileName(rootName);
                string safeSrc = SanitizeFileName(cleanSrcName);
                string prefix = safeRoot + "_";
                while (safeSrc.StartsWith(prefix))
                {
                    safeSrc = safeSrc.Substring(prefix.Length);
                }
                // Deterministic short hash from source mesh asset GUID (or vertex/submesh fingerprint) prevents
                // two different avatars sharing a parent organizer folder from ever colliding on same mesh names (e.g. "Hair")!
                string srcGuid = !string.IsNullOrEmpty(srcAssetPath) ? AssetDatabase.AssetPathToGUID(srcAssetPath) : "";
                string shortTag;
                if (!string.IsNullOrEmpty(srcGuid) && srcGuid.Length >= 6)
                {
                    shortTag = srcGuid.Substring(0, 6);
                }
                else
                {
                    int fp = (srcMesh.vertexCount * 397) ^ (srcMesh.subMeshCount * 17) ^ SanitizeFileName(renderer.name).GetHashCode();
                    shortTag = (fp & 0xFFFFFF).ToString("x6");
                }
                // Strip any previous trailing _xxxxxx hash if re-baking an already-baked mesh
                if (safeSrc.Length > 7 && safeSrc[safeSrc.Length - 7] == '_')
                {
                    string tail = safeSrc.Substring(safeSrc.Length - 6);
                    bool allHex = true;
                    for (int k = 0; k < 6; k++)
                    {
                        char ch = tail[k];
                        bool hex = (ch >= '0' && ch <= '9') || (ch >= 'a' && ch <= 'f') || (ch >= 'A' && ch <= 'F');
                        if (!hex) { allHex = false; break; }
                    }
                    if (allHex) safeSrc = safeSrc.Substring(0, safeSrc.Length - 7);
                }
                safeAssetName = $"{safeRoot}_{safeSrc}_{shortTag}_HairUV7";
                cloned.name = safeAssetName;
                assetPath = $"{BakedMeshFolder}/{safeAssetName}.asset";
            }

            Vector3[] verts = cloned.vertices;
            Vector3[] normals = cloned.normals;
            if (normals == null || normals.Length != verts.Length)
            {
                cloned.RecalculateNormals();
                normals = cloned.normals;
            }
            Vector4[] tangents = cloned.tangents;
            if (tangents == null || tangents.Length != verts.Length)
            {
                cloned.RecalculateTangents();
                tangents = cloned.tangents;
            }

            // Compute Bind-Pose mesh-local sphere center (or prepare proxy transfer data)
            Vector3 centerMeshSpace = ComputeSphereCenterInMeshSpace(renderer, srcMesh, sourceMode, centerOffsetOS);

            Vector3[] proxyVertsLocal = null;
            Vector3[] proxyNormalsLocal = null;
            if (sourceMode == NaHairBakeSourceMode.ProxyMeshTransfer && proxyMesh != null)
            {
                PrepareProxyInTargetSpace(renderer, proxyMesh, proxyTransform, out proxyVertsLocal, out proxyNormalsLocal);
            }

            Vector3 invEllipsoid = new Vector3(
                1f / Mathf.Max(0.1f, ellipsoidScale.x),
                1f / Mathf.Max(0.1f, ellipsoidScale.y),
                1f / Mathf.Max(0.1f, ellipsoidScale.z));

            var uv7 = new List<Vector2>(verts.Length);
            float origBlend = Mathf.Clamp01(blendWithOriginal);

            for (int i = 0; i < verts.Length; i++)
            {
                Vector3 N = normals[i].sqrMagnitude > 1e-8f ? normals[i].normalized : Vector3.up;
                Vector4 rawTan = tangents[i];
                Vector3 T = new Vector3(rawTan.x, rawTan.y, rawTan.z);
                // Gram-Schmidt orthonormalize T against N (matches GPU TBN!)
                T = T - N * Vector3.Dot(T, N);
                if (T.sqrMagnitude < 1e-8f)
                {
                    Vector3 up = Mathf.Abs(N.y) < 0.9f ? Vector3.up : Vector3.right;
                    T = Vector3.Cross(up, N);
                }
                T.Normalize();
                float tanSign = (rawTan.w < 0f) ? -1f : 1f;
                // Matches lil_common_functions.hlsl:258 -> cross(N, T) * tangent.w!
                Vector3 B = Vector3.Cross(N, T) * tanSign;

                Vector3 targetSmoothN;
                if (sourceMode == NaHairBakeSourceMode.ProxyMeshTransfer && proxyVertsLocal != null && proxyVertsLocal.Length > 0)
                {
                    targetSmoothN = FindNearestProxyNormal(verts[i], proxyVertsLocal, proxyNormalsLocal, N);
                }
                else
                {
                    Vector3 delta = verts[i] - centerMeshSpace;
                    delta = Vector3.Scale(delta, invEllipsoid);
                    targetSmoothN = delta.sqrMagnitude > 1e-8f ? delta.normalized : N;
                }

                Vector3 finalN = Vector3.Lerp(targetSmoothN, N, origBlend);
                finalN = finalN.sqrMagnitude > 1e-8f ? finalN.normalized : N;

                // Project into Bind-Pose Tangent Space so SkinnedMeshRenderer animation rotates it accurately!
                Vector3 nTS = new Vector3(
                    Vector3.Dot(finalN, T),
                    Vector3.Dot(finalN, B),
                    Vector3.Dot(finalN, N));
                if (nTS.sqrMagnitude > 1e-8f) nTS.Normalize();
                else nTS = Vector3.forward;

                uv7.Add(OctEncodeWithSentinel(nTS));
            }

            cloned.SetUVs(TargetUVChannel, uv7);

            // Save or update Mesh asset in-place (preserves GUIDs on repeated bakes!)
            EnsureFolder(BakedMeshFolder);
            Mesh existing = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            Mesh finalAsset;
            if (existing != null)
            {
                EditorUtility.CopySerialized(cloned, existing);
                DestroyImmediate(cloned);
                EditorUtility.SetDirty(existing);
                finalAsset = existing;
            }
            else
            {
                AssetDatabase.CreateAsset(cloned, assetPath);
                finalAsset = cloned;
            }
            AssetDatabase.SaveAssets();

            // Assign to renderer with Undo
            if (renderer is SkinnedMeshRenderer smr)
            {
                Undo.RecordObject(smr, "Assign NaToon UV7 Baked Hair Mesh");
                smr.sharedMesh = finalAsset;
                EditorUtility.SetDirty(smr);
            }
            else
            {
                var mf = renderer.GetComponent<MeshFilter>();
                if (mf != null)
                {
                    Undo.RecordObject(mf, "Assign NaToon UV7 Baked Hair Mesh");
                    mf.sharedMesh = finalAsset;
                    EditorUtility.SetDirty(mf);
                }
            }

            statusMessage = $"烘焙成功！已写入 {verts.Length} 个顶点的切线空间球形法线到 UV7，资产保存至：{assetPath}";
            return finalAsset;
        }

        public static int ApplyBakedModeToHairMaterials(Renderer renderer, bool fallbackAllIfNoHairRole = false)
        {
            if (renderer == null) return 0;
            int updated = 0;
            var naToonMats = new List<Material>();
            foreach (var m in renderer.sharedMaterials)
            {
                if (m == null || m.shader == null || !m.shader.name.Contains("NaToon")) continue;
                naToonMats.Add(m);

                // On merged Face+Hair / Body+Hair meshes, ONLY enable Hair Specular on Hair-role materials
                // (or materials where the user already explicitly enabled _NaUseHairSpec)!
                bool isHairMat = NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair
                              || (m.HasProperty("_NaUseHairSpec") && m.GetFloat("_NaUseHairSpec") > 0.5f);
                if (!isHairMat) continue;

                Undo.RecordObject(m, "Enable Baked UV7 Hair Specular");
                if (m.HasProperty("_NaUseHairSpec")) m.SetFloat("_NaUseHairSpec", 1f);
                if (m.HasProperty("_NaHairNormalSource")) m.SetFloat("_NaHairNormalSource", 0f); // Auto (uses UV7!)
                EditorUtility.SetDirty(m);
                updated++;
            }

            // In the manual Baker window, if a user explicitly bakes a custom-named single-material mesh with no Hair role tag,
            // allow non-Face/non-Skin/non-Eye/non-Effect materials to receive baked mode without ever touching Face/Eye/Effect!
            if (updated == 0 && fallbackAllIfNoHairRole)
            {
                foreach (var m in naToonMats)
                {
                    NaToonMaterialRole role = NaToonStylePresets.DetectRole(m);
                    if (role == NaToonMaterialRole.Face || role == NaToonMaterialRole.Skin ||
                        role == NaToonMaterialRole.Eye || role == NaToonMaterialRole.Effect)
                    {
                        continue;
                    }
                    Undo.RecordObject(m, "Enable Baked UV7 Hair Specular");
                    if (m.HasProperty("_NaUseHairSpec")) m.SetFloat("_NaUseHairSpec", 1f);
                    if (m.HasProperty("_NaHairNormalSource")) m.SetFloat("_NaHairNormalSource", 0f);
                    EditorUtility.SetDirty(m);
                    updated++;
                }
            }

            return updated;
        }

        private static Vector2 OctEncodeWithSentinel(Vector3 n)
        {
            float invL1 = 1f / Mathf.Max(Mathf.Abs(n.x) + Mathf.Abs(n.y) + Mathf.Abs(n.z), 1e-6f);
            Vector2 p = new Vector2(n.x * invL1, n.y * invL1);
            if (n.z < 0f)
            {
                float ox = p.x;
                float oy = p.y;
                p.x = (1f - Mathf.Abs(oy)) * (ox >= 0f ? 1f : -1f);
                p.y = (1f - Mathf.Abs(ox)) * (oy >= 0f ? 1f : -1f);
            }
            // +2.0 sentinel -> [1.0, 3.0], cleanly distinct from unbaked default (0, 0)!
            return new Vector2(p.x + 2.0f, p.y + 2.0f);
        }

        private static Vector3 ComputeSphereCenterInMeshSpace(Renderer renderer, Mesh mesh, NaHairBakeSourceMode mode, Vector3 offset)
        {
            if (mode == NaHairBakeSourceMode.AutoHeadBoneSphere)
            {
                Animator anim = renderer.GetComponentInParent<Animator>();
                if (anim != null && anim.isHuman)
                {
                    Transform headBone = anim.GetBoneTransform(HumanBodyBones.Head);
                    if (headBone != null)
                    {
                        // Convert Head bone world position (+ slight cranium lift + head-local offset) into mesh bind-pose space
                        Vector3 headCraniumWS = headBone.position + headBone.up * 0.06f + headBone.TransformVector(offset);
                        if (renderer is SkinnedMeshRenderer smr && smr.bones != null && mesh.bindposes != null)
                        {
                            for (int b = 0; b < smr.bones.Length && b < mesh.bindposes.Length; b++)
                            {
                                if (smr.bones[b] == headBone)
                                {
                                    // bindpose maps mesh-space -> bone-local space; its inverse maps bone-local -> mesh-space!
                                    Matrix4x4 boneToMesh = mesh.bindposes[b].inverse;
                                    Vector3 localCranium = headBone.InverseTransformPoint(headCraniumWS);
                                    return boneToMesh.MultiplyPoint3x4(localCranium);
                                }
                            }
                        }
                        return renderer.transform.InverseTransformPoint(headCraniumWS);
                    }
                }
            }

            // Bounds fallback (works on both SkinnedMeshRenderer and static MeshFilter)
            Bounds bnd = mesh.bounds;
            return bnd.center + offset;
        }

        private static bool TryComputePreviewSphereWS(Renderer renderer, NaHairBakeSourceMode mode, Vector3 offset, out Vector3 centerWS, out float radius)
        {
            centerWS = renderer.bounds.center;
            radius = Mathf.Max(0.08f, renderer.bounds.extents.magnitude * 0.55f);

            if (mode == NaHairBakeSourceMode.AutoHeadBoneSphere)
            {
                Animator anim = renderer.GetComponentInParent<Animator>();
                if (anim != null && anim.isHuman)
                {
                    Transform headBone = anim.GetBoneTransform(HumanBodyBones.Head);
                    if (headBone != null)
                    {
                        centerWS = headBone.position + headBone.up * 0.06f + headBone.TransformVector(offset);
                        radius = 0.14f;
                        return true;
                    }
                }
            }

            centerWS = renderer.bounds.center + renderer.transform.TransformVector(offset);
            return true;
        }

        private static void PrepareProxyInTargetSpace(
            Renderer targetRenderer,
            Mesh proxyMesh,
            Transform proxyTransform,
            out Vector3[] proxyVertsLocal,
            out Vector3[] proxyNormalsLocal)
        {
            Vector3[] pVerts = proxyMesh.vertices;
            Vector3[] pNorms = proxyMesh.normals;
            if (pNorms == null || pNorms.Length != pVerts.Length)
            {
                // Clone temporary copy so input proxyMesh asset is NEVER mutated in-place!
                Mesh tempProxy = Instantiate(proxyMesh);
                tempProxy.RecalculateNormals();
                pNorms = tempProxy.normals;
                DestroyImmediate(tempProxy);
            }

            proxyVertsLocal = new Vector3[pVerts.Length];
            proxyNormalsLocal = new Vector3[pNorms.Length];

            Matrix4x4 xform = Matrix4x4.identity;
            Matrix4x4 normalXform = Matrix4x4.identity;
            if (proxyTransform != null && targetRenderer != null)
            {
                xform = targetRenderer.transform.worldToLocalMatrix * proxyTransform.localToWorldMatrix;
                // Surface normals transform by inverse-transpose of the linear transform (handles non-uniform scaling accurately!)
                normalXform = Mathf.Abs(xform.determinant) > 1e-8f ? xform.inverse.transpose : xform;
            }

            for (int i = 0; i < pVerts.Length; i++)
            {
                proxyVertsLocal[i] = xform.MultiplyPoint3x4(pVerts[i]);
                Vector3 tn = normalXform.MultiplyVector(pNorms[i]);
                proxyNormalsLocal[i] = tn.sqrMagnitude > 1e-8f ? tn.normalized : Vector3.up;
            }
        }

        private static Vector3 FindNearestProxyNormal(Vector3 pos, Vector3[] proxyVerts, Vector3[] proxyNorms, Vector3 fallback)
        {
            float bestDistSq = float.MaxValue;
            int bestIdx = -1;
            for (int i = 0; i < proxyVerts.Length; i++)
            {
                float dSq = (proxyVerts[i] - pos).sqrMagnitude;
                if (dSq < bestDistSq)
                {
                    bestDistSq = dSq;
                    bestIdx = i;
                }
            }
            return bestIdx >= 0 ? proxyNorms[bestIdx] : fallback;
        }

        private static void EnsureFolder(string folderPath)
        {
            if (AssetDatabase.IsValidFolder(folderPath)) return;
            string parent = Path.GetDirectoryName(folderPath)?.Replace('\\', '/');
            string leaf = Path.GetFileName(folderPath);
            if (!string.IsNullOrEmpty(parent) && !AssetDatabase.IsValidFolder(parent))
            {
                EnsureFolder(parent);
            }
            AssetDatabase.CreateFolder(parent, leaf);
        }

        private static string SanitizeFileName(string name)
        {
            foreach (char c in Path.GetInvalidFileNameChars())
                name = name.Replace(c, '_');
            return name.Replace(' ', '_');
        }
    }
}
#endif
