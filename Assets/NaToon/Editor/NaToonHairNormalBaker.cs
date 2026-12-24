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
        private bool _lastStatusIsError = false;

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
                // Prioritize an actual Hair renderer under the selected object (so selecting an Avatar root never grabs Body/Cloth!)
                foreach (var child in Selection.activeGameObject.GetComponentsInChildren<Renderer>(true))
                {
                    if (NaToonStylePresets.IsHairRenderer(child))
                    {
                        _targetRenderer = child;
                        return;
                    }
                }
                // Only fall back to a Renderer directly on the explicitly selected GameObject
                var direct = Selection.activeGameObject.GetComponent<Renderer>();
                if (direct != null)
                {
                    _targetRenderer = direct;
                    return;
                }
            }
            if (_targetRenderer == null)
            {
                foreach (var smr in FindObjectsOfType<SkinnedMeshRenderer>(true))
                {
                    if (NaToonStylePresets.IsHairRenderer(smr) || smr.name.ToLowerInvariant().Contains("hair"))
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
                bool conflict = HasUV7Conflict(_targetRenderer, currentMesh);
                bool hasUV7 = !conflict && HasBakedUV7SphericalNormals(currentMesh);
                string status = conflict ? "UV7 已被占用，无法用于头发烘焙。" : hasUV7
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
                _lastStatusIsError = (baked == null);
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
                NaToonEditorUI.DrawCallout(_lastStatusMessage, _lastStatusIsError ? NaCalloutKind.Warning : NaCalloutKind.Success);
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
                Handles.DrawWireDisc(centerWS, Vector3.up, radius * Mathf.Max(_ellipsoidScale.x, _ellipsoidScale.z));
                Handles.DrawWireDisc(centerWS, Vector3.right, radius * Mathf.Max(_ellipsoidScale.y, _ellipsoidScale.z));
                Handles.DrawWireDisc(centerWS, Vector3.forward, radius * Mathf.Max(_ellipsoidScale.x, _ellipsoidScale.y));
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

        public static bool HasUV7Conflict(Renderer renderer, Mesh mesh)
        {
            if (renderer == null || mesh == null) return false;
            foreach (var m in renderer.sharedMaterials)
                if (m != null && m.HasProperty("_IDMaskFrom") && Mathf.RoundToInt(m.GetFloat("_IDMaskFrom")) == 7)
                    return true;
            if (!mesh.HasVertexAttribute(UnityEngine.Rendering.VertexAttribute.TexCoord7)) return false;
            // UV data alone cannot establish ownership (even arbitrary UVs can look like encoded normals).
            string path = AssetDatabase.GetAssetPath(mesh);
            return !path.StartsWith(BakedMeshFolder + "/", System.StringComparison.OrdinalIgnoreCase) ||
                   !path.EndsWith("_HairUV7.asset", System.StringComparison.OrdinalIgnoreCase) ||
                   !HasBakedUV7SphericalNormals(mesh);
        }

        public static bool HasBakedUV7SphericalNormals(Mesh mesh)
        {
            if (mesh == null) return false;
            if (Application.isPlaying && !mesh.isReadable) return false;
            var uv7 = new List<Vector2>();
            try
            {
                mesh.GetUVs(TargetUVChannel, uv7);
            }
            catch (UnityException)
            {
                return false;
            }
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
            if (HasUV7Conflict(renderer, srcMesh))
            {
                statusMessage = $"已跳过「{srcMesh.name}」。UV7 有其他数据或已供 ID 遮罩使用，请改用非 UV7 法线来源。";
                return null;
            }
            if (Application.isPlaying && !srcMesh.isReadable)
            {
                statusMessage = $"当前处于 Play Mode 且网格「{srcMesh.name}」未开启 Read/Write，请退出运行模式或勾选 FBX Read/Write 后再烘焙。";
                return null;
            }
            if (sourceMode == NaHairBakeSourceMode.ProxyMeshTransfer && proxyMesh != null && Application.isPlaying && !proxyMesh.isReadable)
            {
                statusMessage = $"代理网格「{proxyMesh.name}」在 Play Mode 下不可读，请退出运行模式或勾选 Read/Write 后再烘焙。";
                return null;
            }

            // Clone non-destructively (keeps BlendShapes, bone weights, bindposes, submeshes, UV0..UV6, Colors!)
            Mesh cloned = Instantiate(srcMesh);
            bool clonedPersisted = false;
            try
            {
            string assetPath = ResolveSafeBakeAssetPath(renderer, srcMesh, out bool canOverwriteInPlace);
            string safeAssetName = Path.GetFileNameWithoutExtension(assetPath);
            cloned.name = safeAssetName;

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
                PrepareProxyInTargetSpace(renderer, srcMesh, proxyMesh, proxyTransform, out proxyVertsLocal, out proxyNormalsLocal);
            }

            Vector3 invEllipsoid = new Vector3(
                1f / Mathf.Max(0.1f, ellipsoidScale.x),
                1f / Mathf.Max(0.1f, ellipsoidScale.y),
                1f / Mathf.Max(0.1f, ellipsoidScale.z));

            var uv7 = new List<Vector2>(verts.Length);
            float origBlend = Mathf.Clamp01(blendWithOriginal);
            ProxySpatialGrid proxyGrid = (sourceMode == NaHairBakeSourceMode.ProxyMeshTransfer && proxyVertsLocal != null && proxyVertsLocal.Length > 0)
                ? new ProxySpatialGrid(proxyVertsLocal)
                : null;
            bool showProgress = proxyGrid != null && verts.Length > 2048;

            try
            {
                for (int i = 0; i < verts.Length; i++)
                {
                    if (showProgress && (i & 1023) == 0 &&
                        EditorUtility.DisplayCancelableProgressBar("NaToon UV7 法线传递", $"正在传递顶点法线 ({i}/{verts.Length})...", (float)i / verts.Length))
                    {
                        if (!clonedPersisted && cloned != null) DestroyImmediate(cloned);
                        statusMessage = "已取消法线烘焙。";
                        return null;
                    }
                    Vector3 N = normals[i].sqrMagnitude > 1e-8f ? normals[i].normalized : Vector3.up;
                    Vector4 rawTan = (tangents != null && i < tangents.Length) ? tangents[i] : new Vector4(1f, 0f, 0f, 1f);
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
                    if (proxyGrid != null)
                    {
                        targetSmoothN = proxyGrid.FindNearestNormal(verts[i], proxyVertsLocal, proxyNormalsLocal, N);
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
            }
            finally
            {
                if (showProgress) EditorUtility.ClearProgressBar();
            }

            cloned.SetUVs(TargetUVChannel, uv7);

            // Save or update Mesh asset (in-place ONLY when re-baking an exclusive already-baked asset owned solely by this renderer;
            // baking from a shared source mesh allocates a dedicated asset path so sibling renderers are NEVER overwritten!)
            EnsureFolder(BakedMeshFolder);
            Mesh existing = canOverwriteInPlace ? AssetDatabase.LoadAssetAtPath<Mesh>(assetPath) : null;
            Mesh finalAsset;
            if (existing != null)
            {
                Undo.RecordObject(existing, "Overwrite NaToon Baked UV7 Hair Mesh");
                EditorUtility.CopySerialized(cloned, existing);
                DestroyImmediate(cloned);
                EditorUtility.SetDirty(existing);
                finalAsset = existing;
            }
            else
            {
                AssetDatabase.CreateAsset(cloned, assetPath);
                clonedPersisted = true;
                finalAsset = cloned;
                NaToonRestore.RecordSource(finalAsset, srcMesh);
            }
            AssetDatabase.SaveAssets();

            // Assign to renderer with Undo + Prefab instance override recording
            if (renderer is SkinnedMeshRenderer smr)
            {
                Undo.RecordObject(smr, "Assign NaToon UV7 Baked Hair Mesh");
                smr.sharedMesh = finalAsset;
                EditorUtility.SetDirty(smr);
                PrefabUtility.RecordPrefabInstancePropertyModifications(smr);
            }
            else
            {
                var mf = renderer.GetComponent<MeshFilter>();
                if (mf != null)
                {
                    Undo.RecordObject(mf, "Assign NaToon UV7 Baked Hair Mesh");
                    mf.sharedMesh = finalAsset;
                    EditorUtility.SetDirty(mf);
                    PrefabUtility.RecordPrefabInstancePropertyModifications(mf);
                }
            }

            statusMessage = $"烘焙成功！已写入 {verts.Length} 个顶点的切线空间球形法线到 UV7，资产保存至：{assetPath}";
            return finalAsset;
            }
            catch (System.Exception ex)
            {
                if (!clonedPersisted && cloned != null) DestroyImmediate(cloned);
                statusMessage = $"烘焙失败：{ex.Message}";
                Debug.LogError("[NaToon-HairBaker] " + ex);
                return null;
            }
        }

        private static string ResolveSafeBakeAssetPath(Renderer renderer, Mesh srcMesh, out bool canOverwriteInPlace)
        {
            string srcAssetPath = AssetDatabase.GetAssetPath(srcMesh);
            string normalizedSrcPath = !string.IsNullOrEmpty(srcAssetPath) ? srcAssetPath.Replace('\\', '/') : "";
            bool isRebakingExistingAsset = normalizedSrcPath.StartsWith(BakedMeshFolder + "/", System.StringComparison.OrdinalIgnoreCase)
                                        && normalizedSrcPath.EndsWith("_HairUV7.asset", System.StringComparison.OrdinalIgnoreCase);

            Animator parentAnim = renderer.GetComponentInParent<Animator>(true);
            Transform ownerRoot = parentAnim != null ? parentAnim.transform : renderer.transform.root;

            if (isRebakingExistingAsset && !IsMeshSharedWithOtherRenderer(renderer, ownerRoot, srcMesh)
                && !NaToonAvatarTool.HasSavedSceneOrPrefabReference(normalizedSrcPath))
            {
                canOverwriteInPlace = true;
                return normalizedSrcPath;
            }

            canOverwriteInPlace = false;
            string cleanSrcName = srcMesh.name.Replace("_HairUV7", "");
            string rootName = ownerRoot != null ? ownerRoot.name : "Avatar";
            string safeRoot = SanitizeFileName(rootName);
            string safeSrc = SanitizeFileName(cleanSrcName);
            string prefix = safeRoot + "_";
            while (safeSrc.StartsWith(prefix))
            {
                safeSrc = safeSrc.Substring(prefix.Length);
            }

            string srcKey = NaToonAvatarTool.ComputeSourceAssetKey(srcMesh);
            string shortTag = !string.IsNullOrEmpty(srcKey)
                ? NaToonAvatarTool.ComputeShortSourceTag(srcMesh, $"{srcKey}|{srcMesh.name}|{srcMesh.vertexCount}|{srcMesh.subMeshCount}")
                : NaToonAvatarTool.ComputeShortSourceTag(null, $"{srcMesh.name}|{srcMesh.vertexCount}|{srcMesh.subMeshCount}|{SanitizeFileName(renderer.name)}");

            string stem = $"{safeRoot}_{safeSrc}_{shortTag}";
            string candidate = $"{BakedMeshFolder}/{stem}_HairUV7.asset";
            int dedupe = 2;
            while (AssetDatabase.LoadMainAssetAtPath(candidate) != null)
            {
                candidate = $"{BakedMeshFolder}/{stem}_{dedupe}_HairUV7.asset";
                dedupe++;
            }
            return candidate;
        }

        private static bool IsMeshSharedWithOtherRenderer(Renderer targetRenderer, Transform ownerRoot, Mesh mesh)
        {
            if (mesh == null) return false;
            foreach (var r in UnityEngine.Object.FindObjectsOfType<Renderer>(true))
            {
                if (r == null || r == targetRenderer) continue;
                if (GetSharedMesh(r) == mesh) return true;
            }
            return false;
        }

        public static int ApplyBakedModeToHairMaterials(
            Renderer renderer,
            bool fallbackAllIfNoHairRole = false,
            bool preserveExplicitCustomMode = false,
            HashSet<Material> forceEnableMaterials = null,
            bool enableHairSpec = true)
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

                bool forceEnable = forceEnableMaterials != null && forceEnableMaterials.Contains(m);
                if (preserveExplicitCustomMode && !forceEnable)
                {
                    // Respect materials where the artist explicitly disabled hair spec or selected non-UV7 normal source (2/3)
                    bool specOff = m.HasProperty("_NaUseHairSpec") && m.GetFloat("_NaUseHairSpec") <= 0.5f;
                    bool nonUv7Src = m.HasProperty("_NaHairNormalSource") && m.GetFloat("_NaHairNormalSource") >= 1.5f;
                    if (specOff || nonUv7Src) continue;
                }

                Undo.RecordObject(m, enableHairSpec ? "Enable Baked UV7 Hair Specular" : "Set Baked UV7 Hair Normal Source");
                if (enableHairSpec && m.HasProperty("_NaUseHairSpec")) m.SetFloat("_NaUseHairSpec", 1f);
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
                    Undo.RecordObject(m, enableHairSpec ? "Enable Baked UV7 Hair Specular" : "Set Baked UV7 Hair Normal Source");
                    if (enableHairSpec && m.HasProperty("_NaUseHairSpec")) m.SetFloat("_NaUseHairSpec", 1f);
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
                        // Convert Head bone world position (+ slight cranium lift + rotation-only meter offset) into mesh bind-pose space
                        Vector3 headCraniumWS = headBone.position + headBone.up * 0.06f + headBone.TransformDirection(offset);
                        if (TryGetWorldToBindPoseMeshMatrix(renderer, mesh, headBone, out Matrix4x4 worldToMesh))
                        {
                            return worldToMesh.MultiplyPoint3x4(headCraniumWS);
                        }
                        return renderer.transform.InverseTransformPoint(headCraniumWS);
                    }
                }
            }

            // Bounds fallback: convert meter-space offset into bind-pose/mesh local space so scaled FBXs (0.01/100) match Scene gizmo 1:1!
            Bounds bnd = mesh.bounds;
            Vector3 worldOffset = renderer != null ? renderer.transform.TransformDirection(offset) : offset;
            Vector3 meshOffset = offset;
            if (renderer != null)
            {
                if (TryGetWorldToBindPoseMeshMatrix(renderer, mesh, null, out Matrix4x4 worldToMesh))
                    meshOffset = worldToMesh.MultiplyVector(worldOffset);
                else
                    meshOffset = renderer.transform.InverseTransformVector(worldOffset);
            }
            return bnd.center + meshOffset;
        }

        private static bool TryGetWorldToBindPoseMeshMatrix(Renderer renderer, Mesh mesh, Transform preferredBone, out Matrix4x4 worldToMesh)
        {
            worldToMesh = Matrix4x4.identity;
            if (!(renderer is SkinnedMeshRenderer smr) || smr.bones == null || mesh == null || mesh.bindposes == null)
                return false;

            int count = Mathf.Min(smr.bones.Length, mesh.bindposes.Length);
            if (count <= 0) return false;

            int bestIdx = -1;
            int childOfPreferredIdx = -1;
            int rootBoneIdx = -1;
            int firstValidIdx = -1;
            for (int b = 0; b < count; b++)
            {
                Transform bone = smr.bones[b];
                if (bone == null) continue;
                if (Mathf.Abs(mesh.bindposes[b].determinant) <= 1e-10f) continue;

                if (firstValidIdx < 0) firstValidIdx = b;
                if (preferredBone != null && bone == preferredBone)
                {
                    bestIdx = b;
                    break;
                }
                if (smr.rootBone != null && bone == smr.rootBone && rootBoneIdx < 0)
                {
                    rootBoneIdx = b;
                }
                if (preferredBone != null && childOfPreferredIdx < 0 && bone.IsChildOf(preferredBone))
                {
                    childOfPreferredIdx = b;
                }
            }

            int chosen = bestIdx >= 0 ? bestIdx : (childOfPreferredIdx >= 0 ? childOfPreferredIdx : (rootBoneIdx >= 0 ? rootBoneIdx : firstValidIdx));
            if (chosen < 0) return false;

            // bindpose maps bind-pose mesh-space -> bone-local space; its inverse maps bone-local -> bind-pose mesh-space!
            worldToMesh = mesh.bindposes[chosen].inverse * smr.bones[chosen].worldToLocalMatrix;
            return true;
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
                        centerWS = headBone.position + headBone.up * 0.06f + headBone.TransformDirection(offset);
                        radius = 0.14f;
                        return true;
                    }
                }
            }

            centerWS = renderer.bounds.center + renderer.transform.TransformDirection(offset);
            return true;
        }

        private static void PrepareProxyInTargetSpace(
            Renderer targetRenderer,
            Mesh targetMesh,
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
                Transform headBone = null;
                Animator anim = targetRenderer.GetComponentInParent<Animator>();
                if (anim != null && anim.isHuman) headBone = anim.GetBoneTransform(HumanBodyBones.Head);

                Matrix4x4 worldToTargetMesh = TryGetWorldToBindPoseMeshMatrix(targetRenderer, targetMesh, headBone, out Matrix4x4 bindWorldToMesh)
                    ? bindWorldToMesh
                    : targetRenderer.transform.worldToLocalMatrix;
                xform = worldToTargetMesh * proxyTransform.localToWorldMatrix;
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

        private sealed class ProxySpatialGrid
        {
            private readonly Dictionary<long, List<int>> _cells = new Dictionary<long, List<int>>();
            private readonly float _cellSize;
            private readonly float _invCellSize;

            public ProxySpatialGrid(Vector3[] verts)
            {
                Vector3 min = verts[0], max = verts[0];
                for (int i = 1; i < verts.Length; i++)
                {
                    min = Vector3.Min(min, verts[i]);
                    max = Vector3.Max(max, verts[i]);
                }
                Vector3 size = max - min;
                float maxExtent = Mathf.Max(size.x, Mathf.Max(size.y, size.z));
                float targetDivs = Mathf.Clamp(Mathf.Pow(verts.Length, 1f / 3f), 4f, 48f);
                _cellSize = Mathf.Max(maxExtent / targetDivs, 1e-4f);
                _invCellSize = 1f / _cellSize;

                for (int i = 0; i < verts.Length; i++)
                {
                    long key = PackCell(verts[i]);
                    if (!_cells.TryGetValue(key, out List<int> list))
                    {
                        list = new List<int>(4);
                        _cells[key] = list;
                    }
                    list.Add(i);
                }
            }

            private long PackCell(Vector3 p) => PackKey(
                Mathf.FloorToInt(p.x * _invCellSize),
                Mathf.FloorToInt(p.y * _invCellSize),
                Mathf.FloorToInt(p.z * _invCellSize));

            private static long PackKey(int x, int y, int z)
            {
                return (((long)(x & 0x1FFFFF)) << 42) | (((long)(y & 0x1FFFFF)) << 21) | ((long)(z & 0x1FFFFF));
            }

            public Vector3 FindNearestNormal(Vector3 pos, Vector3[] proxyVerts, Vector3[] proxyNorms, Vector3 fallback)
            {
                int cx = Mathf.FloorToInt(pos.x * _invCellSize);
                int cy = Mathf.FloorToInt(pos.y * _invCellSize);
                int cz = Mathf.FloorToInt(pos.z * _invCellSize);

                float bestDistSq = float.MaxValue;
                int bestIdx = -1;
                for (int radius = 0; radius <= 3; radius++)
                {
                    for (int dx = -radius; dx <= radius; dx++)
                    for (int dy = -radius; dy <= radius; dy++)
                    for (int dz = -radius; dz <= radius; dz++)
                    {
                        if (radius > 0 && Mathf.Abs(dx) < radius && Mathf.Abs(dy) < radius && Mathf.Abs(dz) < radius) continue;
                        if (!_cells.TryGetValue(PackKey(cx + dx, cy + dy, cz + dz), out List<int> list)) continue;
                        for (int j = 0; j < list.Count; j++)
                        {
                            int idx = list[j];
                            float dSq = (proxyVerts[idx] - pos).sqrMagnitude;
                            if (dSq < bestDistSq)
                            {
                                bestDistSq = dSq;
                                bestIdx = idx;
                            }
                        }
                    }
                    // Any unvisited shell beyond `radius` is strictly >= radius * _cellSize from the current cell
                    float safeBound = radius * _cellSize;
                    if (bestIdx >= 0 && radius > 0 && bestDistSq <= safeBound * safeBound)
                    {
                        return proxyNorms[bestIdx];
                    }
                }

                // Distant vertex fallback beyond 3-cell shell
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
