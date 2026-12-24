#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;

namespace lilToon
{
    /// <summary>
    /// Flat, single-level Avatar parameter window for NaToon (matches native lilToon ergonomics):
    ///   - Zero nested tabs, zero Simple/Expert walls, zero dense matrices, zero dev-test leftovers.
    ///   - All shader parameters directly exposed in 1-level collapsible sections syncing the whole avatar by role.
    ///   - Includes 1-click lilToon -> NaToon conversion, 4 neutral presets, and 7-point VRChat Pre-Upload Check.
    /// </summary>
    public class NaToonAcceptanceWindow : EditorWindow
    {
        private GameObject _targetAvatar;
        private string _boundScenePath;
        private int _boundSceneHandle;
        private Vector2 _scrollPos;
        private Vector2 _scopeScrollPos;
        private Texture2D _rampPreviewTex;
        private readonly HashSet<Material> _selectedScopeMats = new HashSet<Material>();
        private GameObject _scanRoot;
        private List<Material> _candidates;
        private Vector2 _candidateScroll;
        private readonly HashSet<Material> _checkedSources = new HashSet<Material>();
        private readonly HashSet<Material> _restoredSources = new HashSet<Material>();

        // Flat 1-level foldouts
        private bool _foldHealth = false;
        private bool _foldMultiLightGI = true;
        private bool _foldRamp = false;
        private bool _foldShadow = false;
        private bool _foldSSRim = false;
        private bool _foldOutline = false;
        private bool _foldHairSpec = false;
        private bool _foldHairShadow = false;
        private bool _foldGGX = false;
        private bool _foldFabricStockings = false;
        private bool _foldMetalGT = false;
        private bool _foldMatList = false;
        private bool _foldWorldGI = false;

        private string _statusNotice = "";

        // Cached Health Check & Optional WorldGI scene refs (avoid scanning every AnimationClip & scene object on every OnGUI event!)
        private AvatarHealthCheckReport _cachedHealthReport;
        private GameObject _cachedHealthAvatar;
        private double _cachedHealthTime = -100.0;
        private bool _healthCacheDirty = true;

        private static bool s_WorldGITypesResolved;
        private static Type s_ProbeType, s_VolSimType, s_WorldFbType;
        private static MethodInfo s_ProbeForceCapture, s_VolSimSyncNow, s_WorldFbSyncNow;
        private Behaviour _cachedProbe, _cachedVolSim, _cachedWorldFb;
        private double _cachedWorldGITime = -100.0;
        private bool _worldGICacheDirty = true;

        private static readonly string[] RampModeLabels =
        {
            "关闭 (原版 lilToon 阴影)",
            "程序化阴影色带 (零贴图)",
            "自定义 1D Ramp 贴图"
        };

        private static readonly string[] SoftShadowModeLabels =
        {
            "关闭 (Off)",
            "省电档 (Vogel PCF)",
            "高画质档 (Lite PCSS)"
        };

        private static readonly string[] HairNormalSourceLabels =
        {
            "自动 (优先 UV7 烘焙，无则平滑)",
            "强制 UV7 球形法线",
            "纯零烘焙平滑发丝流向",
            "模型原法线 (法线传递)"
        };

        private static readonly string[] HairZigzagModeLabels =
        {
            "细梳丝滑发缕 (推荐)",
            "球面工整锯齿 (M/W 折线)",
            "UV 发束锯齿",
            "自定义 Shift 灰度图"
        };

        [MenuItem("NaToon/NaToon", false, 0)]
        public static void OpenWindow()
        {
            var win = GetWindow<NaToonAcceptanceWindow>("NaToon");
            win.minSize = new Vector2(300f, 420f);
            win.AutoBindAvatar();
            win.Show();
        }

        private void OnEnable()
        {
            titleContent = new GUIContent("NaToon");
            if (_targetAvatar == null) _targetAvatar = null;
            AutoBindAvatar();
            EnsureSceneViewDepthTexture();
            SceneView.duringSceneGui += OnSceneGUIHook;
            EditorSceneManager.sceneOpened += OnSceneOpened;
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
            Undo.undoRedoPerformed += OnUndoRedoPerformed;
            InvalidateCaches();
        }

        private void OnDisable()
        {
            SceneView.duringSceneGui -= OnSceneGUIHook;
            EditorSceneManager.sceneOpened -= OnSceneOpened;
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
            Undo.undoRedoPerformed -= OnUndoRedoPerformed;
            if (_rampPreviewTex != null)
            {
                DestroyImmediate(_rampPreviewTex);
                _rampPreviewTex = null;
            }
        }

        private void OnSceneOpened(Scene scene, OpenSceneMode mode)
        {
            _targetAvatar = null;
            _statusNotice = "";
            InvalidateCaches();
            AutoBindAvatar();
            Repaint();
        }

        private void OnHierarchyChanged()
        {
            _worldGICacheDirty = true;
            _healthCacheDirty = true;
        }

        private void OnUndoRedoPerformed()
        {
            _healthCacheDirty = true;
        }

        private void InvalidateCaches()
        {
            _healthCacheDirty = true;
            _worldGICacheDirty = true;
        }

        private static void OnSceneGUIHook(SceneView sv)
        {
            if (sv != null && sv.camera != null && (sv.camera.depthTextureMode & DepthTextureMode.Depth) == 0)
                sv.camera.depthTextureMode |= DepthTextureMode.Depth;
        }

        private static void EnsureSceneViewDepthTexture()
        {
            foreach (SceneView sv in SceneView.sceneViews)
            {
                if (sv != null && sv.camera != null && (sv.camera.depthTextureMode & DepthTextureMode.Depth) == 0)
                    sv.camera.depthTextureMode |= DepthTextureMode.Depth;
            }
        }

        private void AutoBindAvatar(bool preferSelection = false)
        {
            Scene activeScene = SceneManager.GetActiveScene();
            _boundScenePath = activeScene.path;
            _boundSceneHandle = activeScene.handle;
            if (_targetAvatar == null) _targetAvatar = null;
            if (preferSelection && Selection.activeGameObject != null)
            {
                _targetAvatar = ResolveAvatarRoot(Selection.activeGameObject);
                return;
            }
            if (_targetAvatar != null) return;

            var animators = FindObjectsOfType<Animator>(false);
            foreach (var anim in animators)
            {
                if (anim != null && anim.gameObject.activeInHierarchy && HasShaderPrefix(anim.gameObject, "NaToon"))
                {
                    _targetAvatar = anim.gameObject;
                    return;
                }
            }
            foreach (var anim in animators)
            {
                if (anim != null && anim.gameObject.activeInHierarchy && HasShaderPrefix(anim.gameObject, "lilToon"))
                {
                    _targetAvatar = anim.gameObject;
                    return;
                }
            }
            foreach (var r in FindObjectsOfType<Renderer>(false))
            {
                if (r != null && r.gameObject.activeInHierarchy &&
                    r.sharedMaterials.Any(m => m != null && m.shader != null && m.shader.name.Contains("NaToon")))
                {
                    _targetAvatar = ResolveAvatarRoot(r.gameObject);
                    return;
                }
            }
        }

        private static GameObject ResolveAvatarRoot(GameObject go)
        {
            if (go == null) return null;
            var anim = go.GetComponentInParent<Animator>();
            return anim != null ? anim.gameObject : go;
        }

        private static bool HasShaderPrefix(GameObject root, string token)
        {
            if (root == null) return false;
            return root.GetComponentsInChildren<Renderer>(true)
                .SelectMany(r => r.sharedMaterials)
                .Any(m => m != null && m.shader != null && m.shader.name.Contains(token));
        }

        private List<Material> GetAvatarNaToonMaterials()
        {
            if (_targetAvatar == null) return new List<Material>();
            return _targetAvatar.GetComponentsInChildren<Renderer>(true)
                .SelectMany(r => r.sharedMaterials)
                .Where(m => m != null && m.shader != null && m.shader.name.Contains("NaToon"))
                .Distinct()
                .ToList();
        }

        private List<Renderer> FindHairRenderers()
        {
            var result = new List<Renderer>();
            if (_targetAvatar == null) return result;
            foreach (var r in _targetAvatar.GetComponentsInChildren<Renderer>(true))
            {
                if (r == null || r.sharedMaterials == null) continue;
                if (r.sharedMaterials.Any(m => m != null && m.shader != null && m.shader.name.Contains("NaToon") &&
                    (NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair || GetF(m, "_NaUseHairSpec", 0f) > 0.5f)))
                {
                    result.Add(r);
                }
            }
            return result;
        }

        private static Material PickBodyRef(List<Material> mats)
        {
            return mats.FirstOrDefault(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Cloth)
                ?? mats.FirstOrDefault(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.MetalHard)
                ?? mats.FirstOrDefault(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair)
                ?? mats.FirstOrDefault(m =>
                {
                    var role = NaToonStylePresets.DetectRole(m);
                    return role != NaToonMaterialRole.Face && role != NaToonMaterialRole.Skin && role != NaToonMaterialRole.Eye;
                })
                ?? (mats.Count > 0 ? mats[0] : null);
        }

        private void OnGUI()
        {
            Scene activeScene = SceneManager.GetActiveScene();
            bool sceneChanged = _boundScenePath != activeScene.path || _boundSceneHandle != activeScene.handle;
            bool targetDestroyed = !ReferenceEquals(_targetAvatar, null) && _targetAvatar == null;
            if (sceneChanged || targetDestroyed)
            {
                _targetAvatar = null;
                _selectedScopeMats.Clear();
                if (sceneChanged) _statusNotice = "";
                AutoBindAvatar();
            }

            EnsureSceneViewDepthTexture();
            EditorGUIUtility.labelWidth = Mathf.Clamp(position.width * 0.50f, 128f, 210f);

            var allMats = GetAvatarNaToonMaterials();
            var activeMats = allMats.Where(m => NaToonStylePresets.DetectRole(m) != NaToonMaterialRole.Effect).ToList();
            if (activeMats.Count == 0) activeMats = allMats;

            // Prune stale/foreign material selections if avatar or materials changed
            if (_selectedScopeMats.Count > 0)
            {
                _selectedScopeMats.RemoveWhere(m => m == null || !allMats.Contains(m));
            }

            bool isCustomScope = _selectedScopeMats.Count > 0;
            var targetMats = isCustomScope ? allMats.Where(m => _selectedScopeMats.Contains(m)).ToList() : activeMats;
            var allHairMats = activeMats.Where(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair || GetF(m, "_NaUseHairSpec", 0f) > 0.5f).ToList();
            var allFaceMats = activeMats.Where(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Face).ToList();
            var targetHairMats = targetMats.Where(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Hair || GetF(m, "_NaUseHairSpec", 0f) > 0.5f).ToList();
            var targetFaceMats = targetMats.Where(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Face).ToList();
            var targetSkinMats = targetMats.Where(m => NaToonStylePresets.DetectRole(m) == NaToonMaterialRole.Skin).ToList();
            var targetBodyRef = isCustomScope
                ? (targetMats.Count > 0 ? targetMats[0] : PickBodyRef(activeMats))
                : PickBodyRef(activeMats);

            string noticeThisFrame = _statusNotice;
            bool showHealthThisFrame = _foldHealth;

            // Fixed non-scrolling top header (Avatar + Presets + Material Target Scope bar stay reachable at all scroll depths!)
            EditorGUILayout.Space(3);
            DrawCompactTopBar(allMats, targetMats, targetHairMats, isCustomScope);

            _scrollPos = EditorGUILayout.BeginScrollView(_scrollPos);
            EditorGUILayout.Space(2);

            if (!string.IsNullOrEmpty(noticeThisFrame))
            {
                NaToonEditorUI.DrawCallout(noticeThisFrame, noticeThisFrame.StartsWith("已部分还原") ? NaCalloutKind.Warning : NaCalloutKind.Success);
            }

            if (allMats.Count > 0 && targetBodyRef != null)
            {
                if (showHealthThisFrame) DrawHealthCheckCard(allMats, allHairMats, allFaceMats, isCustomScope);

                // Flat 1-level parameter sections (automatically scoped to either whole avatar or user-selected material chips!)
                DrawMultiLightAndGISection(targetMats, targetFaceMats, targetBodyRef, isCustomScope);
                DrawRampSection(targetMats, targetFaceMats, targetSkinMats, targetBodyRef);
                DrawSoftShadowAndSSCSSection(targetMats, targetFaceMats, targetBodyRef, isCustomScope);
                DrawSSRimSection(targetMats, targetFaceMats, targetBodyRef);
                DrawColoredOutlineSection(targetMats, targetBodyRef);
                DrawHairSpecSection(targetHairMats, targetMats, isCustomScope);
                DrawHairShadowSection(targetHairMats, targetFaceMats, allHairMats, allFaceMats, isCustomScope);
                DrawGGXSection(targetMats);
                DrawFabricAndStockingsSection(targetMats);
                DrawMetalAndGTSection(targetMats, targetBodyRef);
                DrawMaterialListSection(allMats, isCustomScope);
            }

            DrawOptionalWorldGISection();

            EditorGUILayout.Space(8);
            EditorGUILayout.EndScrollView();
        }

        //======================================================================================================================
        // Compact Fixed Top Toolbar + Active Material Scope Selector (Zero right-edge clipping!)
        //======================================================================================================================
        private void DrawConversionActions(List<Material> allMats, List<Material> targetMats, bool isCustomScope)
        {
            if (_scanRoot != _targetAvatar)
            {
                _candidates = null;
                _restoredSources.Clear();
                _scanRoot = _targetAvatar;
            }
            if (_targetAvatar == null) return;
            if (EditorUtility.IsPersistent(_targetAvatar) || EditorApplication.isPlayingOrWillChangePlaymode)
            {
                EditorGUILayout.HelpBox("请退出播放模式，在场景中选择角色后再转换或还原。", MessageType.Info);
                return;
            }
            if (allMats.Count == 0 && HasShaderPrefix(_targetAvatar, "lilToon") &&
                NaToonEditorUI.DrawAccentButton("一键无损转为 NaToon + 烘焙头发 UV7", NaToonEditorUI.AccentBrand, 26f))
            {
                NaToonAvatarTool.ConvertWithDialog(_targetAvatar);
                _statusNotice = "";
                _restoredSources.Clear();
                _candidates = null;
                GUIUtility.ExitGUI();
            }

            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("转换新增材质", EditorStyles.miniButtonLeft))
            {
                _candidates = NaToonAvatarTool.ScanConvertibleMaterials(_targetAvatar);
                _checkedSources.Clear();
                foreach (var mat in _candidates)
                    if (!_restoredSources.Contains(mat)) _checkedSources.Add(mat);
                _candidateScroll = Vector2.zero;
            }
            using (new EditorGUI.DisabledScope(!isCustomScope && allMats.Count != 1))
            {
                if (GUILayout.Button(new GUIContent("还原选中材质", "先在材质栏单选或多选。仅还原材质槽。"), EditorStyles.miniButtonMid))
                    RestoreBindings(targetMats);
            }
            if (GUILayout.Button("还原整个角色", EditorStyles.miniButtonRight)) RestoreBindings(null);
            EditorGUILayout.EndHorizontal();
            if (_candidates == null) return;

            _candidates.RemoveAll(m => m == null);
            _checkedSources.RemoveWhere(m => m == null);
            EditorGUILayout.LabelField($"待转换 lilToon · 已选 {_checkedSources.Count}/{_candidates.Count}（含换装动画）", NaToonEditorUI.MiniMutedStyle);
            if (_candidates.Count > 0)
            {
                _candidateScroll = EditorGUILayout.BeginScrollView(_candidateScroll, GUILayout.Height(Mathf.Min(110, 22 * _candidates.Count + 4)));
                foreach (var mat in _candidates)
                {
                    EditorGUILayout.BeginHorizontal();
                    bool check = EditorGUILayout.Toggle(_checkedSources.Contains(mat), GUILayout.Width(18));
                    if (check) _checkedSources.Add(mat); else _checkedSources.Remove(mat);
                    string label = mat.isVariant ? $"[变体] {mat.name}" : mat.name;
                    if (GUILayout.Button(new GUIContent(label, AssetDatabase.GetAssetPath(mat)), EditorStyles.objectField))
                        EditorGUIUtility.PingObject(mat);
                    EditorGUILayout.EndHorizontal();
                }
                EditorGUILayout.EndScrollView();
            }
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(_checkedSources.Count == 0))
            {
                if (GUILayout.Button("转换勾选项"))
                {
                    var selected = new HashSet<Material>(_checkedSources);
                    selected.IntersectWith(NaToonAvatarTool.ScanConvertibleMaterials(_targetAvatar));
                    if (selected.Count > 0) NaToonAvatarTool.ConvertWithDialog(_targetAvatar, selected);
                    _statusNotice = "";
                    _restoredSources.ExceptWith(selected);
                    _candidates = null;
                    GUIUtility.ExitGUI();
                }
            }
            if (GUILayout.Button("收起")) _candidates = null;
            EditorGUILayout.EndHorizontal();
        }

        private void RestoreBindings(List<Material> selected)
        {
            var plan = new NaToonRestore(_targetAvatar, selected);
            if (!plan.Confirm()) return;
            _restoredSources.UnionWith(plan.RestoredSources);
            _candidates = null;
            _statusNotice = (plan.Skipped == 0 ? "还原完成。" : "已部分还原。") + plan.Summary;
            _selectedScopeMats.Clear();
            GUIUtility.ExitGUI();
        }

        private void DrawCompactTopBar(List<Material> allMats, List<Material> targetMats, List<Material> targetHairMats, bool isCustomScope)
        {
            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentBrand);

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.LabelField("角色", GUILayout.Width(30f));
            EditorGUI.BeginChangeCheck();
            GameObject picked = (GameObject)EditorGUILayout.ObjectField(_targetAvatar, typeof(GameObject), true, GUILayout.MinWidth(80f), GUILayout.ExpandWidth(true));
            if (EditorGUI.EndChangeCheck())
            {
                _targetAvatar = ResolveAvatarRoot(picked);
                _selectedScopeMats.Clear();
                _statusNotice = "";
            }
            if (GUILayout.Button("选中", EditorStyles.miniButtonLeft, GUILayout.Width(38f))) { _selectedScopeMats.Clear(); AutoBindAvatar(true); _statusNotice = ""; }
            if (GUILayout.Button("自动", EditorStyles.miniButtonRight, GUILayout.Width(38f))) { _targetAvatar = null; _selectedScopeMats.Clear(); AutoBindAvatar(false); _statusNotice = ""; }
            EditorGUILayout.EndHorizontal();

            DrawConversionActions(allMats, targetMats, isCustomScope);
            if (allMats.Count == 0)
            {
                if (_targetAvatar == null)
                    EditorGUILayout.LabelField("请拖入角色，或选中角色后点「选中」。", NaToonEditorUI.MiniMutedStyle);
                NaToonEditorUI.EndCard();
                return;
            }

            EditorGUILayout.Space(3);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("自然均衡", EditorStyles.miniButtonLeft, GUILayout.Height(21f))) ApplyStylePresetToAvatar(targetMats, NaToonStylePresetId.Balanced, isCustomScope);
            if (GUILayout.Button("暖调柔透", EditorStyles.miniButtonMid, GUILayout.Height(21f))) ApplyStylePresetToAvatar(targetMats, NaToonStylePresetId.WarmSoft, isCustomScope);
            if (GUILayout.Button("清透高亮", EditorStyles.miniButtonMid, GUILayout.Height(21f))) ApplyStylePresetToAvatar(targetMats, NaToonStylePresetId.BrightCrisp, isCustomScope);
            if (GUILayout.Button("冷峻锐利", EditorStyles.miniButtonRight, GUILayout.Height(21f))) ApplyStylePresetToAvatar(targetMats, NaToonStylePresetId.CoolSharp, isCustomScope);
            EditorGUILayout.EndHorizontal();

            EditorGUILayout.Space(2);
            EditorGUILayout.BeginHorizontal();
            if (GUILayout.Button("高画质", EditorStyles.miniButtonLeft, GUILayout.Height(20f))) ApplyCoreTier(targetMats, targetHairMats, 2, true, isCustomScope);
            if (GUILayout.Button("省电档", EditorStyles.miniButtonMid, GUILayout.Height(20f))) ApplyCoreTier(targetMats, targetHairMats, 1, true, isCustomScope);
            if (GUILayout.Button("全关", EditorStyles.miniButtonMid, GUILayout.Height(20f))) DisableAllAvatarNaToon(targetMats, isCustomScope);
            if (GUILayout.Button("UV7烘焙", EditorStyles.miniButtonMid, GUILayout.Height(20f))) NaToonHairNormalBaker.OpenWindow();
            if (GUILayout.Button(_foldHealth ? "收起体检" : "上传体检", EditorStyles.miniButtonRight, GUILayout.Height(20f)))
            {
                _foldHealth = !_foldHealth;
                _statusNotice = "";
            }
            EditorGUILayout.EndHorizontal();

            if (GUILayout.Button(new GUIContent("保护眼睛高光（仅眼睛和脸部）", "眼睛关闭压亮和附加阴影，脸部保留原高光层。有源材质时恢复作者开启的边缘光。可撤销。")))
            {
                int count = targetMats.Count(NaToonStylePresets.ProtectEyeHighlights);
                _statusNotice = count > 0 ? $"已保护 {count} 个眼睛或脸部材质的高光。" : "请先将对应材质的部位设为眼睛或脸部。";
                SceneView.RepaintAll();
            }
            DrawMaterialTargetScopeBar(allMats, targetMats, isCustomScope);
            NaToonEditorUI.EndCard();
        }

        private void DrawMaterialTargetScopeBar(List<Material> allMats, List<Material> targetMats, bool isCustomScope)
        {
            if (allMats == null || allMats.Count <= 1) return;

            EditorGUILayout.Space(4);
            Rect sep = EditorGUILayout.GetControlRect(false, 1f);
            EditorGUI.DrawRect(sep, new Color(0.5f, 0.5f, 0.5f, 0.22f));
            EditorGUILayout.Space(2);

            bool useMiniScroll = allMats.Count > 8;
            if (useMiniScroll)
            {
                _scopeScrollPos = EditorGUILayout.BeginScrollView(_scopeScrollPos, GUILayout.MaxHeight(54f));
            }

            float maxRowW = Mathf.Max(position.width - (useMiniScroll ? 54f : 38f), 200f);
            float curW = 0f;
            EditorGUILayout.BeginHorizontal();

            // First chip: [全部 (N)]
            string allLabel = $"全部({allMats.Count})";
            float allW = Mathf.Clamp(EditorStyles.miniButton.CalcSize(new GUIContent(allLabel)).x + 8f, 50f, maxRowW * 0.45f);
            Color prevBg = GUI.backgroundColor;
            GUI.backgroundColor = !isCustomScope ? NaToonEditorUI.AccentBrand : Color.white;
            if (GUILayout.Button(new GUIContent(allLabel, "同步修改角色全部材质（默认模式）"), EditorStyles.miniButton, GUILayout.Width(allW), GUILayout.Height(19f)))
            {
                _selectedScopeMats.Clear();
            }
            GUI.backgroundColor = prevBg;
            curW += allW + 3f;

            // Per-material scope chips (Click = solo toggle; Shift/Ctrl + Click = multi-select!)
            for (int i = 0; i < allMats.Count; i++)
            {
                var m = allMats[i];
                bool selected = _selectedScopeMats.Contains(m);
                string shortName = ShortMatLabel(m);
                string roleName = NaToonStylePresets.RoleShortNames[(int)NaToonStylePresets.DetectRole(m)];
                string chipText = (selected ? "● " : "") + shortName;
                float chipW = Mathf.Clamp(EditorStyles.miniButton.CalcSize(new GUIContent(chipText)).x + 6f, 44f, maxRowW * 0.62f);

                if (curW > 0f && curW + chipW > maxRowW)
                {
                    GUILayout.FlexibleSpace();
                    EditorGUILayout.EndHorizontal();
                    EditorGUILayout.BeginHorizontal();
                    curW = 0f;
                }

                prevBg = GUI.backgroundColor;
                GUI.backgroundColor = selected ? NaToonEditorUI.AccentSpec : Color.white;
                var tip = new GUIContent(chipText, $"材质：{m.name}（{roleName}）\n单击：只调此材质（再点切回全部）\nShift / Ctrl + 单击：多选多个材质");
                if (GUILayout.Button(tip, EditorStyles.miniButton, GUILayout.Width(chipW), GUILayout.Height(19f)))
                {
                    bool multi = Event.current != null && (Event.current.shift || Event.current.control || Event.current.command);
                    if (multi)
                    {
                        if (selected) _selectedScopeMats.Remove(m);
                        else _selectedScopeMats.Add(m);
                    }
                    else
                    {
                        if (selected && _selectedScopeMats.Count == 1) _selectedScopeMats.Clear();
                        else
                        {
                            _selectedScopeMats.Clear();
                            _selectedScopeMats.Add(m);
                        }
                    }
                }
                GUI.backgroundColor = prevBg;
                curW += chipW + 3f;
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();

            if (useMiniScroll)
            {
                EditorGUILayout.EndScrollView();
            }

            if (isCustomScope && targetMats.Count > 0)
            {
                EditorGUILayout.Space(2);
                Rect bannerRect = EditorGUILayout.BeginHorizontal(GUILayout.Height(19f));
                if (Event.current.type == EventType.Repaint)
                {
                    EditorGUI.DrawRect(bannerRect, new Color(NaToonEditorUI.AccentSpec.r, NaToonEditorUI.AccentSpec.g, NaToonEditorUI.AccentSpec.b, 0.16f));
                }
                string fullNames = string.Join(", ", targetMats.Select(ShortMatLabel));
                string summary = targetMats.Count == 1
                    ? $"仅调：{ShortMatLabel(targetMats[0])}"
                    : $"仅调 {targetMats.Count} 项：{ShortMatLabel(targetMats[0])} 等";
                EditorGUILayout.LabelField(new GUIContent(summary, $"当前作用材质：{fullNames}"), NaToonEditorUI.MiniMutedStyle, GUILayout.MinWidth(60f), GUILayout.ExpandWidth(true));
                if (GUILayout.Button(new GUIContent("定位", "在 Project 窗口定位当前选中材质"), EditorStyles.miniButtonLeft, GUILayout.Width(36f), GUILayout.Height(17f)))
                {
                    EditorGUIUtility.PingObject(targetMats[0]);
                    Selection.activeObject = targetMats[0];
                }
                if (GUILayout.Button(new GUIContent("全部", "恢复全身所有材质同步调节"), EditorStyles.miniButtonRight, GUILayout.Width(36f), GUILayout.Height(17f)))
                {
                    _selectedScopeMats.Clear();
                }
                EditorGUILayout.EndHorizontal();
            }
        }

        private static string ShortMatLabel(Material m)
        {
            if (m == null) return "(空)";
            return m.name.EndsWith("_NaToon") ? m.name.Substring(0, m.name.Length - "_NaToon".Length) : m.name;
        }

        //======================================================================================================================
        // 1. Multi-Light & Real-Time GI (ALL parameters exposed)
        //======================================================================================================================
        private void DrawMultiLightAndGISection(List<Material> activeMats, List<Material> faceMats, Material bodyRef, bool isCustomScope)
        {
            bool mlAnyOn = activeMats.Any(m => GetF(m, "_NaUseMultiLight", 0f) > 0.5f);
            bool giAnyOn = activeMats.Any(m => GetF(m, "_NaUseRealtimeGI", 0f) > 0.5f);
            string badge = mlAnyOn ? (GetF(bodyRef, "_NaAddLightMode", 0f) > 0.5f ? "无影通透" : "实体受影") : (giAnyOn ? "仅GI" : "已关闭");
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldMultiLightGI, "多光源 & 环境光 GI", NaToonEditorUI.AccentLight, mlAnyOn || giAnyOn, badge))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentLight);

            var mlEnabledMats = activeMats.Where(m => m.shader != null && !m.shader.name.Contains("OnePassTransparent") && GetF(m, "_NaUseMultiLight", 0f) > 0.5f).ToList();
            bool mlSynced = mlEnabledMats.All(m =>
                GetF(m, "_BlendOpFA", 0f) < 0.5f &&
                (!m.shader.name.Contains("Outline") || GetF(m, "_OutlineBlendOpFA", 0f) < 0.5f));
            bool mlOn = mlAnyOn && mlSynced;
            EditorGUI.BeginChangeCheck();
            mlOn = EditorGUILayout.Toggle("开启实时多光源 (Add 柔叠加)", mlOn);
            if (EditorGUI.EndChangeCheck())
            {
                foreach (var m in activeMats) NaToonStylePresets.ApplyMultiLightBlendMode(m, mlOn, recordUndo: true);
                _healthCacheDirty = true;
                SceneView.RepaintAll();
            }
            if (mlAnyOn && !mlSynced)
            {
                if (NaToonEditorUI.DrawAccentButton("修复：同步已启用材质的多光源 Add 混合", NaToonEditorUI.AccentWarn, 20f))
                {
                    foreach (var m in mlEnabledMats) NaToonStylePresets.ApplyMultiLightBlendMode(m, true, recordUndo: true);
                    _healthCacheDirty = true;
                    SceneView.RepaintAll();
                }
            }

            if (mlAnyOn)
            {
                int curMode = GetF(bodyRef, "_NaAddLightMode", 0f) > 0.5f ? 1 : 0;
                int nextMode = NaToonEditorUI.DrawSegmentedTabs(curMode, new[] { "实体受影模式", "无影立体通透" }, NaToonEditorUI.AccentLight, 22f);
                if (nextMode != curMode)
                {
                    foreach (var m in activeMats)
                    {
                        Undo.RecordObject(m, "Switch Multi-Light Mode");
                        SetF(m, "_NaAddLightMode", nextMode);
                        EditorUtility.SetDirty(m);
                    }
                    SceneView.RepaintAll();
                }

                bool isTrans = (curMode == 1);
                if (isTrans)
                    DrawSyncedSlider("逆光次表面透射光晕", bodyRef, activeMats, "_NaAddLightThru", 0f, 1f, 0.42f, "Edit AddLight Thru");
                DrawSyncedSlider("点光/聚光响应强度", bodyRef, activeMats, "_NaAddLightStrength", 0f, 2.5f, 1.0f, "Edit AddLight Strength");
                DrawSyncedSlider("受光柔和度 (0动漫/1柔光)", bodyRef, activeMats, "_NaAddLightSoftness", 0f, 1f, 0.35f, "Edit AddLight Softness");
                DrawSyncedSlider("点光轮廓彩边强度", bodyRef, activeMats, "_NaAddLightRim", 0f, 2f, 0.55f, "Edit AddLight Rim");
                DrawSyncedSlider("彩边风格 (0菲涅尔/1等宽)", bodyRef, activeMats, "_NaAddLightRimDepthMix", 0f, 1f, 0.72f, "Edit AddLight RimMix");
                DrawSyncedSlider("深度等宽彩边宽度 (px)", bodyRef, activeMats, "_NaAddLightRimWidth", 0f, 8f, 2.5f, "Edit AddLight RimWidth");
                DrawSyncedSlider("距离衰减聚焦度", bodyRef, activeMats, "_NaAddLightFalloff", 0f, 1f, 0.35f, "Edit AddLight Falloff");
                bool perPxVL = DrawSyncedToggle("4 盏副点光逐像素方向化", bodyRef, activeMats, "_NaAddLightVertexPerPixel", true, "Toggle 4VL PerPixel");
                DrawSyncedSlider(perPxVL ? "4 盏副点光强度" : "原版顶点点光补光", bodyRef, activeMats, "_VertexLightStrength", 0f, 1.5f, 1.0f, "Edit VertexLight Strength");
                DrawSyncedSlider("多灯防爆白上限", bodyRef, activeMats, "_NaAddLightLimit", 0.2f, 3.0f, 1.45f, "Edit AddLight Limit");
                if (faceMats.Count > 0)
                    DrawSyncedSlider("脸部点光防颊纹柔化", faceMats[0], faceMats, "_NaAddLightFaceSoft", 0f, 1f, 0.75f, "Edit Face AddLight Soft");
                var solidMats = mlEnabledMats.Where(m => GetF(m, "_NaAddLightMode", 0f) <= 0.5f).ToList();
                var solidNonFace = solidMats.Where(m => !faceMats.Contains(m)).ToList();
                var solidFace = solidMats.Where(faceMats.Contains).ToList();
                if (solidNonFace.Count > 0)
                    DrawSyncedSlider("身体/服装局部光投影强度", solidNonFace[0], solidNonFace, "_NaAddLightShadowStr", 0f, 1f, 0.92f, "Edit Body AddLight ShadowStr");
                if (solidFace.Count > 0)
                    DrawSyncedSlider("脸部局部光投影强度", solidFace[0], solidFace, "_NaAddLightShadowStr", 0f, 1f, 0.60f, "Edit Face AddLight ShadowStr");

                var organicMats = activeMats.Where(m =>
                {
                    var r = NaToonStylePresets.DetectRole(m);
                    return r == NaToonMaterialRole.Face || r == NaToonMaterialRole.Skin;
                }).ToList();
                var sssTargets = organicMats.Count > 0 ? organicMats : activeMats;
                bool showAddLightSSSCol = GetF(sssTargets[0], "_NaAddLightSSS", 0f) > 0.001f;
                DrawSyncedSlider("局部光皮肤 SSS 散射", sssTargets[0], sssTargets, "_NaAddLightSSS", 0f, 1.5f, 0.35f, "Edit AddLight SSS");
                if (showAddLightSSSCol)
                    DrawSyncedColor("局部光 SSS 色调", sssTargets[0], sssTargets, "_NaAddLightSSSColor", new Color(1f, 0.34f, 0.22f, 1f), false, "Edit AddLight SSS Color");
                DrawSyncedSlider("局部光 GGX 高光增益", bodyRef, activeMats, "_NaAddLightSpecScale", 0f, 2f, 1.0f, "Edit AddLight SpecScale");
            }

            EditorGUILayout.Space(4);
            bool giOn = DrawSyncedToggle("开启实时 GI & 烘焙探针解码", bodyRef, activeMats, "_NaUseRealtimeGI", true, "Toggle Realtime GI");
            if (giOn)
            {
                bool giLive;
                string giInfo = NaToonStylePresets.DescribeLiveGISource(out giLive);
                EditorGUILayout.LabelField(giInfo, NaToonEditorUI.MiniMutedStyle);
                EditorGUILayout.BeginHorizontal();
                for (int t = 0; t < NaToonStylePresets.AtmosphereDisplayNames.Length; t++)
                {
                    if (GUILayout.Button(NaToonStylePresets.AtmosphereDisplayNames[t], GUILayout.Height(20f)))
                    {
                        var eligible = activeMats.Where(m => NaToonStylePresets.DetectRole(m) != NaToonMaterialRole.Effect).ToList();
                        if (eligible.Count == 0)
                        {
                            _statusNotice = "当前选中材质为「忽略/特效」角色，未套用光照氛围（请先在材质列表中改角色或切回全部）。";
                        }
                        else
                        {
                            var tier = (NaToonLightingAtmosphereId)t;
                            foreach (var m in eligible) NaToonStylePresets.ApplyLightingAtmosphere(m, tier, recordUndo: true);
                            _statusNotice = isCustomScope
                                ? $"已对 {eligible.Count} 个选中材质切换光照氛围：{NaToonStylePresets.AtmosphereDisplayNames[t]}"
                                : $"已切换光照氛围：{NaToonStylePresets.AtmosphereDisplayNames[t]}";
                            SceneView.RepaintAll();
                        }
                    }
                }
                EditorGUILayout.EndHorizontal();
                DrawSyncedSlider("环境光照融入度", bodyRef, activeMats, "_NaWorldLightMatch", 0f, 1f, 0.78f, "Edit WorldLightMatch");
                DrawSyncedSlider("烘焙探针方向互动", bodyRef, activeMats, "_NaBakedProbeBounce", 0f, 2f, 0.75f, "Edit BakedProbe Bounce");
                DrawSyncedSlider("3D 体积光 / 探针反弹强度", bodyRef, activeMats, "_NaGIStrength", 0f, 2f, 0.90f, "Edit GI Strength");
                DrawSyncedSlider("暗部吃场景反色比例", bodyRef, activeMats, "_NaGIShadowBounce", 0f, 1.5f, 0.72f, "Edit GI ShadowBounce");
                if (faceMats.Count > 0)
                    DrawSyncedSlider("脸部纯净防发灰保护", faceMats[0], faceMats, "_NaGIFaceCleanliness", 0f, 1f, 0.75f, "Edit GI FaceClean");
                DrawSyncedSlider("边缘光跟随环境染色", bodyRef, activeMats, "_NaGIRimCoupling", 0f, 1.5f, 0.75f, "Edit GI RimCoupling");
                DrawSyncedSlider("刘海阴影跟随强光方向", bodyRef, activeMats, "_NaGIHairShadowCoupling", 0f, 1f, 0.65f, "Edit GI HairShadowCoupling");
                DrawSyncedSlider("Ramp 冷暖随环境偏移", bodyRef, activeMats, "_NaRampGICoupling", 0f, 1f, 0.60f, "Edit Ramp GI Coupling");
            }

            EditorGUILayout.Space(4);
            DrawSyncedSlider("暗部控制 (也影响局部灯光和反射)", bodyRef, activeMats, "_NaDarkShadowLift", -1f, 1f, 0.38f, "Edit DarkShadowLift");
            bool ltcgiOn = DrawSyncedToggle("开启 LTCGI 实时屏幕", bodyRef, activeMats, "_NaUseLTCGI", true, "Toggle LTCGI");
            if (ltcgiOn)
            {
                DrawSyncedSlider("LTCGI 屏幕漫反射强度", bodyRef, activeMats, "_NaLTCGIDiffuseStr", 0f, 2f, 0.85f, "Edit LTCGI Diff");
                DrawSyncedSlider("LTCGI 屏幕高光反射强度", bodyRef, activeMats, "_NaLTCGISpecStr", 0f, 2f, 0.65f, "Edit LTCGI Spec");
                DrawSyncedSlider("LTCGI 屏幕高光粗糙度", bodyRef, activeMats, "_NaLTCGIRoughness", 0.04f, 0.98f, 0.38f, "Edit LTCGI Rough");
                DrawSyncedSlider("LTCGI 跟随贴图粗糙/金属", bodyRef, activeMats, "_NaLTCGIUseMaps", 0f, 1f, 0f, "Edit LTCGI UseMaps");
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 2. Shadow Ramp, Height Gradient & Skin Soft Blush
        //======================================================================================================================
        private void DrawRampSection(List<Material> activeMats, List<Material> faceMats, List<Material> skinMats, Material bodyRef)
        {
            var rampTargets = activeMats.Where(m => GetF(m, "_NaRampMode", 0f) > 0.5f).ToList();
            if (rampTargets.Count == 0) rampTargets = activeMats.Where(m => !faceMats.Contains(m) && !skinMats.Contains(m)).ToList();
            if (rampTargets.Count == 0) rampTargets = activeMats;
            Material rRef = rampTargets[0];

            bool anyOn = GetF(rRef, "_NaRampMode", 0f) > 0.5f;
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldRamp, "阴影色带 (Ramp) & 渐变", NaToonEditorUI.AccentRamp, anyOn))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentRamp);
            int mode = DrawSyncedPopup("Shadow Ramp 模式", rRef, rampTargets, "_NaRampMode", RampModeLabels, 1, "Edit Ramp Mode");
            if (mode > 0)
            {
                if (mode == 1)
                {
                    NaToonStylePresets.UpdateRampPreviewTexture(
                        ref _rampPreviewTex,
                        GetF(rRef, "_NaRampShift", 0f),
                        GetF(rRef, "_NaRampSoftness", 0.09f),
                        GetF(rRef, "_NaRampContrast", 0.72f),
                        GetC(rRef, "_NaRampShadowTint", new Color(0.68f, 0.68f, 0.86f, 1f)),
                        GetC(rRef, "_NaRampTermColor", new Color(1f, 0.62f, 0.48f, 1f)),
                        GetF(rRef, "_NaRampTermWidth", 0.14f),
                        GetF(rRef, "_NaRampTermStrength", 0.35f),
                        GetF(rRef, "_NaRampFaceProtect", 0f));
                    Rect pr = GUILayoutUtility.GetRect(10f, 22f, GUILayout.ExpandWidth(true));
                    EditorGUI.DrawPreviewTexture(pr, _rampPreviewTex, null, ScaleMode.StretchToFill);
                }
                else if (mode == 2 && rRef.HasProperty("_NaRampTex"))
                {
                    DrawSyncedTexture("自定义 1D Ramp 贴图", rRef, rampTargets, "_NaRampTex", "Edit Ramp Tex");
                }

                DrawSyncedSlider("Ramp 混合权重", rRef, rampTargets, "_NaRampBlend", 0f, 1f, 0.90f, "Edit Ramp Blend");
                DrawSyncedSlider("明暗对比 / 暗部压深", rRef, rampTargets, "_NaRampContrast", 0f, 1.5f, 0.72f, "Edit Ramp Contrast");
                DrawSyncedSlider("明暗分界偏移", rRef, rampTargets, "_NaRampShift", -0.5f, 0.5f, 0f, "Edit Ramp Shift");
                DrawSyncedSlider("交界软硬 (小硬/大柔)", rRef, rampTargets, "_NaRampSoftness", 0.01f, 0.5f, 0.09f, "Edit Ramp Softness");
                DrawSyncedSlider("暗部饱和度提纯", rRef, rampTargets, "_NaRampShadowSat", 0f, 1.5f, 0.55f, "Edit Ramp ShadowSat");
                DrawSyncedColor("暗部冷暖色调", rRef, rampTargets, "_NaRampShadowTint", new Color(0.68f, 0.68f, 0.86f, 1f), false, "Edit Ramp Tint");
                if (mode == 1)
                {
                    DrawSyncedColor("交界线暖边色", rRef, rampTargets, "_NaRampTermColor", new Color(1f, 0.62f, 0.48f, 1f), false, "Edit Ramp TermColor");
                    DrawSyncedSlider("交界线宽度", rRef, rampTargets, "_NaRampTermWidth", 0.02f, 0.4f, 0.14f, "Edit Ramp TermWidth");
                    DrawSyncedSlider("交界线强度", rRef, rampTargets, "_NaRampTermStrength", 0f, 1.5f, 0.35f, "Edit Ramp TermStrength");
                }
                if (faceMats.Count > 0)
                    DrawSyncedSlider("脸部洁净保护", faceMats[0], faceMats, "_NaRampFaceProtect", 0f, 1f, 0.82f, "Edit Ramp FaceProtect");
            }

            EditorGUILayout.Space(3);
            if (DrawSyncedToggle("开启角色上下三段视觉渐变", bodyRef, activeMats, "_NaUseHeightGrad", true, "Toggle HeightGrad"))
            {
                if (GUILayout.Button("自动校准脚底~头顶高度", EditorStyles.miniButton)) CalibrateHeightRange(activeMats);
                DrawSyncedSlider("渐变强度", bodyRef, activeMats, "_NaHeightGradStrength", 0f, 1f, 0.38f, "Edit HeightGrad Str");
                DrawSyncedSlider("脚底高度 Y (米)", bodyRef, activeMats, "_NaHeightGradBottom", -0.5f, 1.5f, 0f, "Edit HeightGrad Bottom");
                DrawSyncedSlider("头顶高度 Y (米)", bodyRef, activeMats, "_NaHeightGradTop", 0.2f, 3.0f, 1.45f, "Edit HeightGrad Top");
                DrawSyncedColor("下部压沉色调", bodyRef, activeMats, "_NaHeightGradBottomColor", new Color(0.76f, 0.78f, 0.88f, 1f), false, "Edit HeightGrad BotCol");
                DrawSyncedColor("上部提亮色调", bodyRef, activeMats, "_NaHeightGradTopColor", new Color(1.03f, 1.02f, 1.01f, 1f), false, "Edit HeightGrad TopCol");
            }

            EditorGUILayout.Space(3);
            var organic = faceMats.Concat(skinMats).Distinct().ToList();
            if (organic.Count == 0) organic = activeMats;
            if (DrawSyncedToggle("开启皮肤 1-NoV 边缘柔透红", organic[0], organic, "_NaUseSkinRimSSS", true, "Toggle Skin Blush"))
            {
                DrawSyncedColor("透红血色色调", organic[0], organic, "_NaSkinRimSSSColor", new Color(1f, 0.62f, 0.58f, 1f), false, "Edit Skin Blush Color");
                DrawSyncedSlider("透红强度", organic[0], organic, "_NaSkinRimSSSStrength", 0f, 1f, 0.28f, "Edit Skin Blush Str");
                DrawSyncedSlider("边缘收窄锐度 (Power)", organic[0], organic, "_NaSkinRimSSSPower", 0.5f, 8f, 3.0f, "Edit Skin Blush Power");
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 3. Soft Shadow, Cast Shadow Layering & SSCS (ALL parameters exposed)
        //======================================================================================================================
        private void DrawSoftShadowAndSSCSSection(List<Material> activeMats, List<Material> faceMats, Material bodyRef, bool isCustomScope)
        {
            int curShMode = Mathf.RoundToInt(GetF(bodyRef, "_NaSoftShadowMode", 0f));
            int sscsCount = activeMats.Count(m => GetF(m, "_NaUseSSCS", 0f) > 0.5f);
            bool sscsOn = sscsCount > 0;
            string badge = curShMode == 2 ? "高画质" : (curShMode == 1 ? "省电" : (sscsOn ? "仅SSCS" : "已关闭"));
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldShadow, "软阴影 & 接触阴影 (SSCS)", NaToonEditorUI.AccentShadow, curShMode > 0 || sscsOn, badge))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentShadow);

            if (_targetAvatar != null)
            {
                var scopeSet = isCustomScope ? new HashSet<Material>(activeMats) : null;
                var rends = _targetAvatar.GetComponentsInChildren<Renderer>(true)
                    .Where(r => r != null && !r.name.ToLowerInvariant().Contains("fakeshadow") &&
                                (!isCustomScope || r.sharedMaterials.Any(sm => sm != null && scopeSet.Contains(sm))))
                    .ToList();
                if (rends.Count > 0)
                {
                    bool anyCast = rends.Any(r => r.shadowCastingMode != ShadowCastingMode.Off);
                    string castLabel = isCustomScope ? "已选网格向场景投射阴影" : "角色向地面/场景投射阴影";
                    EditorGUI.BeginChangeCheck();
                    bool nextCast = EditorGUILayout.Toggle(castLabel, anyCast);
                    if (EditorGUI.EndChangeCheck())
                    {
                        foreach (var r in rends)
                        {
                            Undo.RecordObject(r, "Toggle Avatar Cast Shadows");
                            r.shadowCastingMode = nextCast ? ShadowCastingMode.On : ShadowCastingMode.Off;
                            EditorUtility.SetDirty(r);
                        }
                        SceneView.RepaintAll();
                    }
                }
            }

            int mode = DrawSyncedPopup("软阴影档位", bodyRef, activeMats, "_NaSoftShadowMode", SoftShadowModeLabels, 2, "Edit SoftShadow Mode");
            if (mode > 0)
            {
                DrawSyncedSlider("软化半径 (Radius)", bodyRef, activeMats, "_NaSoftShadowRadius", 0f, 8f, 2.8f, "Edit SoftShadow Radius");
                if (mode == 2)
                {
                    DrawSyncedSlider("PCSS 近实远虚半影", bodyRef, activeMats, "_NaSoftShadowPenumbra", 0f, 2f, 0.72f, "Edit SoftShadow Penumbra");
                    DrawSyncedSlider("遮挡深度偏移 (Bias)", bodyRef, activeMats, "_NaSoftShadowBias", 0.0005f, 0.02f, 0.004f, "Edit SoftShadow Bias");
                }
            }

            var nonFace = activeMats.Where(m => !faceMats.Contains(m)).ToList();
            if (nonFace.Count > 0)
                DrawSyncedSlider("身体/服装投影接收强度", nonFace[0], nonFace, "_NaCastShadowRecv", 0f, 1.5f, 0.85f, "Edit Body CastShadow Recv");
            if (faceMats.Count > 0)
            {
                DrawSyncedSlider("脸部主光投影接收 (自然融景 0.60)", faceMats[0], faceMats, "_NaCastShadowRecv", 0f, 1.5f, 0.60f, "Edit Face CastShadow Recv");
                DrawSyncedSlider("脸部防丑鼻影保护 (柔边/抑红边)", faceMats[0], faceMats, "_NaCastShadowFaceSoft", 0f, 1f, 0.75f, "Edit Face NoseProtect");
                DrawSyncedSlider("脸部主光投影暖色保护 (防发灰)", faceMats[0], faceMats, "_NaCastShadowFaceWarmth", 0f, 1f, 0.45f, "Edit Face CastShadow Warmth");
                if (GUILayout.Button("应用脸部自然融景推荐值 (仅更新脸部阴影 5 项)"))
                {
                    Undo.IncrementCurrentGroup();
                    int undoGroup = Undo.GetCurrentGroup();
                    foreach (var mat in faceMats)
                        NaToonStylePresets.ApplyFaceNaturalShadowDefaults(mat, recordUndo: true);
                    Undo.CollapseUndoOperations(undoGroup);
                    SceneView.RepaintAll();
                }
            }
            DrawSyncedColor("投射阴影染色色调", bodyRef, activeMats, "_NaCastShadowTint", new Color(0.58f, 0.59f, 0.68f, 1f), false, "Edit CastShadow Tint");
            DrawSyncedSlider("投射阴影清晰度 (0柔/1清晰)", bodyRef, activeMats, "_NaCastShadowSharpness", 0f, 1f, 0.42f, "Edit CastShadow Sharpness");
            bool showCastEdgeCol = GetF(bodyRef, "_NaCastShadowEdgeSSS", 0f) > 0.001f;
            DrawSyncedSlider("投射阴影边缘暖边散射", bodyRef, activeMats, "_NaCastShadowEdgeSSS", 0f, 1.5f, 0.45f, "Edit CastShadow EdgeSSS");
            if (showCastEdgeCol)
                DrawSyncedColor("投射阴影暖边色调", bodyRef, activeMats, "_NaCastShadowEdgeColor", new Color(1f, 0.42f, 0.28f, 1f), false, "Edit CastShadow EdgeColor");
            DrawSyncedSlider("投射阴影暗部提纯 (防发灰)", bodyRef, activeMats, "_NaCastShadowSatPurify", 0f, 1.2f, 0.48f, "Edit CastShadow SatPurify");

            EditorGUILayout.Space(3);
            bool mixedSSCS = sscsOn && sscsCount < activeMats.Count;
            string scope = isCustomScope ? "已选材质" : "全身";
            EditorGUILayout.LabelField($"{scope} · {sscsCount}/{activeMats.Count} 个材质开启接触阴影", NaToonEditorUI.MiniMutedStyle);
            bool previousMixed = EditorGUI.showMixedValue;
            EditorGUI.showMixedValue = mixedSSCS;
            // In a mixed selection, clicking the toggle turns off the enabled subset first.
            var sscsRef = mixedSSCS ? activeMats.First(m => GetF(m, "_NaUseSSCS", 0f) > 0.5f) : bodyRef;
            bool showSSCS = DrawSyncedToggle("开启微距接触自阴影 (SSCS)", sscsRef, activeMats, "_NaUseSSCS", false, "Toggle SSCS");
            EditorGUI.showMixedValue = previousMixed;
            if (showSSCS)
            {
                DrawSyncedSlider("微距自阴影强度", sscsRef, activeMats, "_NaSSCSStrength", 0f, 1f, 0.65f, "Edit SSCS Strength");
                DrawSyncedSlider("偏顶视角混合 (无太阳也出影)", sscsRef, activeMats, "_NaSSCSViewBias", 0f, 1f, 0.40f, "Edit SSCS ViewBias");
                DrawSyncedColor("微距自阴影色调", sscsRef, activeMats, "_NaSSCSColor", new Color(0.48f, 0.46f, 0.68f, 1f), false, "Edit SSCS Color");
                DrawSyncedSlider("探测距离 (米)", sscsRef, activeMats, "_NaSSCSLength", 0.01f, 0.2f, 0.06f, "Edit SSCS Length");
                DrawSyncedSlider("深度厚度窗口 (米)", sscsRef, activeMats, "_NaSSCSThickness", 0.005f, 0.08f, 0.025f, "Edit SSCS Thickness");
                DrawSyncedSlider("防自遮挡偏移 (Bias)", sscsRef, activeMats, "_NaSSCSBias", 0.0005f, 0.02f, 0.003f, "Edit SSCS Bias");
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 4. Screen-Space Equal-Width Rim Light (ALL parameters exposed)
        //======================================================================================================================
        private void DrawSSRimSection(List<Material> activeMats, List<Material> faceMats, Material bodyRef)
        {
            bool rimOn = GetF(bodyRef, "_NaUseSSRim", 0f) > 0.5f;
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldSSRim, "屏幕空间边缘光 (SS Rim)", NaToonEditorUI.AccentShadow, rimOn))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentShadow);
            if (DrawSyncedToggle("开启屏幕空间等宽边缘光", bodyRef, activeMats, "_NaUseSSRim", true, "Toggle SS Rim"))
            {
                var bodyOnly = activeMats.Where(m => !faceMats.Contains(m)).ToList();
                if (bodyOnly.Count > 0)
                {
                    DrawSyncedColor("全身边缘光色调 (HDR)", bodyOnly[0], bodyOnly, "_NaSSRimColor", new Color(1f, 0.98f, 0.95f, 0.78f), true, "Edit Body Rim Color");
                    DrawSyncedSlider("全身边缘光宽度 (px)", bodyOnly[0], bodyOnly, "_NaSSRimWidth", 0f, 8f, 2.4f, "Edit Body Rim Width");
                }
                if (faceMats.Count > 0)
                {
                    DrawSyncedColor("脸部边缘光色调 (HDR)", faceMats[0], faceMats, "_NaSSRimColor", new Color(1f, 0.98f, 0.95f, 0.78f), true, "Edit Face Rim Color");
                    DrawSyncedSlider("脸部边缘光宽度 (px)", faceMats[0], faceMats, "_NaSSRimWidth", 0f, 6f, 1.8f, "Edit Face Rim Width");
                }
                DrawSyncedSlider("深度跳变阈值 (米)", bodyRef, activeMats, "_NaSSRimThreshold", 0.005f, 0.25f, 0.05f, "Edit Rim Threshold");
                DrawSyncedSlider("边缘柔和度", bodyRef, activeMats, "_NaSSRimSoftness", 0.002f, 0.25f, 0.08f, "Edit Rim Softness");
                DrawSyncedSlider("主光方向亮度权重", bodyRef, activeMats, "_NaSSRimLightDirWeight", 0f, 1f, 0.85f, "Edit Rim LightDir");
                DrawSyncedSlider("平面防误触", bodyRef, activeMats, "_NaSSRimFresnelMask", 0f, 1f, 0.45f, "Edit Rim FresnelMask");
                DrawSyncedSlider("暗部遮罩比例", bodyRef, activeMats, "_NaSSRimShadowMask", 0f, 1f, 0.35f, "Edit Rim ShadowMask");
                DrawSyncedSlider("受环境主光染色", bodyRef, activeMats, "_NaSSRimEnableLighting", 0f, 1f, 0.75f, "Edit Rim EnableLighting");
                DrawSyncedToggle("无深度图时自动回退菲涅耳", bodyRef, activeMats, "_NaSSRimFallbackFresnel", true, "Toggle Rim Fallback");
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 5. Colored Dynamic Outline (ALL parameters exposed)
        //======================================================================================================================
        private void DrawColoredOutlineSection(List<Material> activeMats, Material bodyRef)
        {
            var olTargets = activeMats.Where(m => NaToonStylePresets.DetectRole(m) != NaToonMaterialRole.Eye).ToList();
            if (olTargets.Count == 0) olTargets = activeMats;
            Material oRef = olTargets.Contains(bodyRef) ? bodyRef : olTargets[0];
            bool olOn = olTargets.Any(m => GetF(m, "_NaUseColoredOutline", 0f) > 0.5f);
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldOutline, "彩色描边", NaToonEditorUI.AccentRamp, olOn))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentRamp);
            if (DrawSyncedToggle("开启受光彩色动态描边", oRef, olTargets, "_NaUseColoredOutline", true, "Toggle Colored Outline"))
            {
                var noOutline = olTargets.Where(m => GetF(m, "_NaUseColoredOutline", 0f) > 0.5f && m.shader != null && !m.shader.name.Contains("Outline")).ToList();
                if (noOutline.Count > 0)
                {
                    if (NaToonEditorUI.DrawAccentButton($"一键切为带描边 Shader ({noOutline.Count} 个材质)", NaToonEditorUI.AccentWarn, 20f))
                    {
                        foreach (var m in noOutline) NaToonStylePresets.SwitchToOutlineShader(m, recordUndo: true);
                        SceneView.RepaintAll();
                    }
                }
                DrawSyncedSlider("原图底色自动染色比例", oRef, olTargets, "_NaOutlineAlbedoTint", 0f, 1f, 0.86f, "Edit Outline AlbedoTint");
                DrawSyncedSlider("线条压暗系数", oRef, olTargets, "_NaOutlineDarken", 0.05f, 1f, 0.38f, "Edit Outline Darken");
                DrawSyncedSlider("线条饱和度提纯", oRef, olTargets, "_NaOutlineSatBoost", 0f, 1.5f, 0.60f, "Edit Outline SatBoost");
                DrawSyncedSlider("受光响应强度", oRef, olTargets, "_NaOutlineLightResponse", 0f, 1f, 0.68f, "Edit Outline LightResp");
                DrawSyncedColor("受光侧提亮暖调", oRef, olTargets, "_NaOutlineLitColor", new Color(1.16f, 1.06f, 0.98f, 1f), false, "Edit Outline LitCol");
                DrawSyncedColor("背光侧压深冷调", oRef, olTargets, "_NaOutlineShadowColor", new Color(0.56f, 0.54f, 0.72f, 1f), false, "Edit Outline ShadowCol");
                DrawSyncedSlider("远距防糊黑块柔化", oRef, olTargets, "_NaOutlineDistFade", 0f, 1f, 0.50f, "Edit Outline DistFade");
                DrawSyncedSlider("多光源迎光点亮描边", oRef, olTargets, "_NaOutlineMultiLight", 0f, 1.5f, 0.75f, "Edit Outline MultiLight");
                DrawSyncedSlider("多光源描边触发范围", oRef, olTargets, "_NaOutlineMultiLightOffset", -0.5f, 0.8f, 0.15f, "Edit Outline ML Offset");
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 6. Hair Kajiya-Kay Angel Ring (ALL parameters exposed, auto-scoped to Hair materials!)
        //======================================================================================================================
        private void DrawHairSpecSection(List<Material> hairMats, List<Material> scopeMats, bool isCustomScope)
        {
            bool hairOn = hairMats.Any(m => GetF(m, "_NaUseHairSpec", 0f) > 0.5f);
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldHairSpec, "头发高光 (Kajiya-Kay)", NaToonEditorUI.AccentHair, hairOn))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentHair);
            if (hairMats.Count == 0)
            {
                if (isCustomScope && scopeMats.Count > 0)
                {
                    EditorGUILayout.LabelField("当前已选材质未开启头发高光。", NaToonEditorUI.MiniMutedStyle);
                    if (GUILayout.Button("为当前选中材质启用头发高光", EditorStyles.miniButton))
                    {
                        foreach (var m in scopeMats)
                        {
                            Undo.RecordObject(m, "Enable Hair Spec On Selected");
                            SetF(m, "_NaUseHairSpec", 1f);
                            EditorUtility.SetDirty(m);
                        }
                        SceneView.RepaintAll();
                    }
                }
                else
                {
                    EditorGUILayout.LabelField("未识别到头发材质，请在底部「材质列表」中将头发部位设为「头发」。", NaToonEditorUI.MiniMutedStyle);
                }
                NaToonEditorUI.EndCard();
                return;
            }

            Material hm = hairMats[0];
            if (DrawSyncedToggle("开启头发 Kajiya-Kay 双层天使环", hm, hairMats, "_NaUseHairSpec", true, "Toggle Hair Spec"))
            {
                DrawSyncedPopup("法线来源槽位", hm, hairMats, "_NaHairNormalSource", HairNormalSourceLabels, 0, "Edit Hair NormalSource");
                if (GUILayout.Button("打开头发球形法线烘焙窗 (UV7)", EditorStyles.miniButton)) NaToonHairNormalBaker.OpenWindow();

                DrawSyncedSlider("主光方向跟随 (0=视角锁定)", hm, hairMats, "_NaHairLightFollow", 0f, 1f, 0f, "Edit Hair LightFollow");
                DrawSyncedSlider("球面流向平滑度", hm, hairMats, "_NaHairNormalSmooth", 0f, 1f, 0.94f, "Edit Hair NormalSmooth");
                DrawSyncedSlider("锯齿环相位微调 (度)", hm, hairMats, "_NaHairTangentRotate", -180f, 180f, 0f, "Edit Hair Rotate");
                DrawSyncedColor("主天使环颜色 (HDR)", hm, hairMats, "_NaHairSpec1Color", new Color(1f, 0.96f, 0.95f, 1f), true, "Edit Hair Spec1 Color");
                DrawSyncedSlider("主天使环强度", hm, hairMats, "_NaHairSpec1Strength", 0f, 3f, 0.88f, "Edit Hair Spec1 Str");
                DrawSyncedSlider("主天使环上下偏移", hm, hairMats, "_NaHairSpec1Shift", -1f, 1f, 0.04f, "Edit Hair Spec1 Shift");
                DrawSyncedSlider("主天使环带宽", hm, hairMats, "_NaHairSpec1Width", 0.02f, 0.6f, 0.14f, "Edit Hair Spec1 Width");
                DrawSyncedSlider("发环上沿硬切锐度", hm, hairMats, "_NaHairUpperCut", 0f, 1f, 0.64f, "Edit Hair UpperCut");
                DrawSyncedSlider("上沿硬切位置", hm, hairMats, "_NaHairUpperCutOffset", -0.6f, 0.6f, 0.06f, "Edit Hair UpperCutOff");
                DrawSyncedSlider("边缘锐度 (0丝滑/1赛璐璐)", hm, hairMats, "_NaHairCelSharpness", 0f, 1f, 0.48f, "Edit Hair CelSharp");
                DrawSyncedColor("次级柔光带颜色 (HDR)", hm, hairMats, "_NaHairSpec2Color", new Color(0.68f, 0.78f, 1f, 1f), true, "Edit Hair Spec2 Color");
                DrawSyncedSlider("次级柔光带强度", hm, hairMats, "_NaHairSpec2Strength", 0f, 2.5f, 0.42f, "Edit Hair Spec2 Str");
                DrawSyncedSlider("次级柔光带偏移", hm, hairMats, "_NaHairSpec2Shift", -1f, 1f, -0.14f, "Edit Hair Spec2 Shift");
                DrawSyncedSlider("次级柔光带宽", hm, hairMats, "_NaHairSpec2Width", 0.05f, 0.85f, 0.28f, "Edit Hair Spec2 Width");

                int zMode = Mathf.Clamp(Mathf.RoundToInt(GetF(hm, "_NaHairZigzagMode", 0f)), 0, 3);
                if (GetF(hm, "_NaHairUseShiftTex", 0f) > 0.5f) zMode = 3;
                EditorGUI.BeginChangeCheck();
                int nextZ = EditorGUILayout.Popup("天使环形态模式", zMode, HairZigzagModeLabels);
                if (EditorGUI.EndChangeCheck())
                {
                    foreach (var m in hairMats)
                    {
                        Undo.RecordObject(m, "Edit Hair Pattern Mode");
                        SetF(m, "_NaHairZigzagMode", nextZ);
                        SetF(m, "_NaHairUseShiftTex", nextZ == 3 ? 1f : 0f);
                        EditorUtility.SetDirty(m);
                    }
                    SceneView.RepaintAll();
                    Repaint();
                }
                if (zMode == 3)
                {
                    DrawSyncedTexture("自定义 Shift 噪波图", hm, hairMats, "_NaHairShiftTex", "Edit Hair ShiftTex");
                    if (hm.HasProperty("_NaHairShiftTex")) NaToonStylePresets.DrawShiftTexLinearWarning(hm.GetTexture("_NaHairShiftTex"));
                }
                else
                {
                    DrawSyncedSlider("发束/锯齿疏密度", hm, hairMats, "_NaHairShiftScale", 4f, 64f, 22f, "Edit Hair ShiftScale");
                }
                DrawSyncedSlider("发束起伏幅度", hm, hairMats, "_NaHairShiftAmp", 0f, 0.8f, 0.28f, "Edit Hair ShiftAmp");
                DrawSyncedSlider("头顶柔光补光", hm, hairMats, "_NaHairUpLight", 0f, 1f, 0.14f, "Edit Hair UpLight");
                DrawSyncedSlider("暗部天使环保留度", hm, hairMats, "_NaHairShadowClamp", 0f, 1f, 0.62f, "Edit Hair ShadowClamp");
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 7. Hair Cast Shadow (Stencil 86 · ALL parameters exposed)
        //======================================================================================================================
        private void DrawHairShadowSection(List<Material> hairMats, List<Material> faceMats, List<Material> allHairMats, List<Material> allFaceMats, bool isCustomScope)
        {
            bool hsOn = hairMats.Any(m => GetF(m, "_NaUseHairShadow", 0f) > 0.5f);
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldHairShadow, "刘海阴影 (Stencil 86)", NaToonEditorUI.AccentHair, hsOn))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentHair);
            int expectedRef = NaToonAvatarHealthCheck.ResolveExpectedHairStencilRef(allFaceMats, allHairMats);
            bool IsFaceStencilBad(Material f) =>
                NaToonAvatarHealthCheck.IsStencilHairShadowFaceCandidate(f, expectedRef) && (
                    Mathf.RoundToInt(GetF(f, "_StencilRef", 0f)) != expectedRef ||
                    Mathf.RoundToInt(GetF(f, "_StencilComp", 0f)) != (int)CompareFunction.Always ||
                    Mathf.RoundToInt(GetF(f, "_StencilPass", 0f)) != (int)StencilOp.Replace);
            if (hairMats.Count == 0)
            {
                if (isCustomScope && faceMats.Count > 0 && allHairMats.Count > 0)
                {
                    bool faceBad = faceMats.Any(IsFaceStencilBad);
                    string hint = faceBad
                        ? $"当前仅选中脸部且 Stencil {expectedRef} 未完整配置，请切回「全部」或同时选头发+脸部以一键配对。"
                        : $"当前仅选中脸部（Stencil {expectedRef} 已就绪）；如需调刘海阴影偏移请选头发材质或切回「全部」。";
                    EditorGUILayout.LabelField(hint, NaToonEditorUI.MiniMutedStyle);
                }
                else
                {
                    EditorGUILayout.LabelField(isCustomScope ? "当前选中材质不含头发材质。" : "未识别到头发材质。", NaToonEditorUI.MiniMutedStyle);
                }
                NaToonEditorUI.EndCard();
                return;
            }

            Material hm = hairMats[0];
            bool anyFaceMismatch = faceMats.Any(IsFaceStencilBad);
            bool anyHairMismatch = hairMats.Any(h => GetF(h, "_NaUseHairShadow", 0f) > 0.5f && Mathf.RoundToInt(GetF(h, "_NaHairShadowStencilRef", expectedRef)) != expectedRef);
            bool globalFaceMismatch = allFaceMats.Any(IsFaceStencilBad);

            if (faceMats.Count > 0 && (anyFaceMismatch || anyHairMismatch))
            {
                if (NaToonEditorUI.DrawAccentButton($"一键配对脸部 Stencil {expectedRef} + 刘海投影", NaToonEditorUI.AccentWarn, 20f))
                {
                    foreach (var fm in faceMats)
                    {
                        if (!NaToonAvatarHealthCheck.IsStencilHairShadowFaceCandidate(fm, expectedRef)) continue;
                        Undo.RecordObject(fm, "Set Face Hair Shadow Stencil");
                        SetF(fm, "_StencilRef", expectedRef);
                        SetF(fm, "_StencilComp", (float)CompareFunction.Always);
                        SetF(fm, "_StencilPass", (float)StencilOp.Replace);
                        SetF(fm, "_NaUseHairShadow", 0f);
                        EditorUtility.SetDirty(fm);
                    }
                    foreach (var h in hairMats)
                    {
                        Undo.RecordObject(h, "Set Hair Shadow Stencil");
                        SetF(h, "_NaHairShadowStencilRef", expectedRef);
                        SetF(h, "_NaUseHairShadow", 1f);
                        EditorUtility.SetDirty(h);
                    }
                    _healthCacheDirty = true;
                    SceneView.RepaintAll();
                }
            }
            else if (isCustomScope && faceMats.Count == 0 && (anyHairMismatch || globalFaceMismatch))
            {
                EditorGUILayout.LabelField("检测到脸部/刘海 Stencil 未配对，请点「全部」或同时勾选脸部后一键配对。", NaToonEditorUI.MiniMutedStyle);
            }

            if (DrawSyncedToggle("开启刘海偏移阴影", hm, hairMats, "_NaUseHairShadow", true, "Toggle Hair Shadow"))
            {
                Vector4 defOff = new Vector4(0.011f, 0.013f, 0f, 0f);
                DrawSyncedColor("投影颜色与浓度", hm, hairMats, "_NaHairShadowColor", new Color(0.76f, 0.60f, 0.64f, 0.66f), false, "Edit HairShadow Color");
                DrawSyncedVec4Comp("手动 X 轴偏移", hm, hairMats, "_NaHairShadowOffset", 2, -0.04f, 0.04f, defOff, "Edit HairShadow OffX");
                DrawSyncedVec4Comp("手动 Y 轴偏移", hm, hairMats, "_NaHairShadowOffset", 3, -0.04f, 0.04f, defOff, "Edit HairShadow OffY");
                DrawSyncedVec4Comp("随主光水平幅度", hm, hairMats, "_NaHairShadowOffset", 0, 0f, 0.04f, defOff, "Edit HairShadow DynX");
                DrawSyncedVec4Comp("随主光竖直幅度", hm, hairMats, "_NaHairShadowOffset", 1, 0f, 0.04f, defOff, "Edit HairShadow DynY");
                DrawSyncedSlider("跟随主光方向比例", hm, hairMats, "_NaHairShadowLightFollow", 0f, 1f, 0.88f, "Edit HairShadow Follow");
                DrawSyncedSlider("仰俯拍防漂移收紧", hm, hairMats, "_NaHairShadowUpClamp", 0f, 1f, 0.65f, "Edit HairShadow UpClamp");
                DrawSyncedSlider("防穿模深度保护", hm, hairMats, "_NaHairShadowDepthBias", 0f, 0.025f, 0.006f, "Edit HairShadow Bias");
                DrawSyncedSlider("发丝透明裁剪阈值", hm, hairMats, "_NaHairShadowCutoff", 0.001f, 0.8f, 0.05f, "Edit HairShadow Cutoff");
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 8. Stylized GGX Dispersion Specular & Restrained Scene IBL Reflection (ALL parameters exposed)
        //======================================================================================================================
        private void DrawGGXSection(List<Material> activeMats)
        {
            var targets = activeMats.Where(m => GetF(m, "_NaUseGGXSpec", 0f) > 0.5f).ToList();
            var iblTargets = activeMats.Where(m => GetF(m, "_NaUseIBL", 0f) > 0.5f).ToList();
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldGGX, "GGX 高光 & 场景环境微反射 (IBL)", NaToonEditorUI.AccentSpec, targets.Count > 0 || iblTargets.Count > 0))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentSpec);
            DrawMaterialChipBar("点选开启 GGX 高光的材质：", activeMats, "_NaUseGGXSpec", (m, on) =>
            {
                Undo.RecordObject(m, "Toggle GGX Spec");
                SetF(m, "_NaUseGGXSpec", on ? 1f : 0f);
                if (on && GetF(m, "_NaGGXStrength", 0f) < 0.05f) SetF(m, "_NaGGXStrength", 0.90f);
                EditorUtility.SetDirty(m);
            });
            if (targets.Count > 0)
            {
                Material gRef = targets[0];
                DrawSyncedSlider("高光总强度", gRef, targets, "_NaGGXStrength", 0f, 3f, 0.85f, "Edit GGX Str");
                DrawSyncedSlider("粗糙度 (小金属/大丝缎)", gRef, targets, "_NaGGXRoughness", 0.04f, 0.95f, 0.28f, "Edit GGX Rough");
                DrawSyncedSlider("高光缩放", gRef, targets, "_NaGGXScale", 0.1f, 3f, 1.0f, "Edit GGX Scale");
                DrawSyncedSlider("边缘锐化幂次", gRef, targets, "_NaGGXFalloff", 0.3f, 4f, 1.35f, "Edit GGX Falloff");
                DrawSyncedColor("高光核心色 (HDR)", gRef, targets, "_NaGGXCoreColor", new Color(1f, 0.99f, 0.97f, 1f), true, "Edit GGX CoreCol");
                DrawSyncedSlider("油膜边缘色散强度", gRef, targets, "_NaGGXDispersion", 0f, 1.5f, 0.55f, "Edit GGX Disp");
                DrawSyncedSlider("油膜色相偏移", gRef, targets, "_NaGGXHueShift", 0f, 1f, 0.12f, "Edit GGX Hue");
                DrawSyncedSlider("原图底色染色比例", gRef, targets, "_NaGGXAlbedoTint", 0f, 1f, 0.30f, "Edit GGX AlbedoTint");
                DrawSyncedSlider("暗部高光上限 (防脏)", gRef, targets, "_NaGGXShadowClamp", 0f, 1f, 0.05f, "Edit GGX ShadowClamp");
                DrawSyncedSlider("叠加 Smoothness 贴图", gRef, targets, "_NaGGXUseSmoothMap", 0f, 1f, 0f, "Edit GGX SmoothMap");
            }

            EditorGUILayout.Space(4);
            DrawMaterialChipBar("点选开启场景 IBL 环境微反射的材质：", activeMats, "_NaUseIBL", (m, on) =>
            {
                Undo.RecordObject(m, "Toggle Scene IBL");
                SetF(m, "_NaUseIBL", on ? 1f : 0f);
                if (on && GetF(m, "_NaIBLStrength", 0f) < 0.05f) SetF(m, "_NaIBLStrength", 0.35f);
                EditorUtility.SetDirty(m);
            });
            if (iblTargets.Count > 0)
            {
                Material iRef = iblTargets[0];
                DrawSyncedSlider("环境反射强度", iRef, iblTargets, "_NaIBLStrength", 0f, 2f, 0.35f, "Edit IBL Str");
                DrawSyncedSlider("反射粗糙度", iRef, iblTargets, "_NaIBLRoughness", 0.04f, 0.98f, 0.42f, "Edit IBL Rough");
                DrawSyncedSlider("金属度 (0布料/1金属)", iRef, iblTargets, "_NaIBLMetallic", 0f, 1f, 0.08f, "Edit IBL Metallic");
                DrawSyncedSlider("联动原版金属/光滑贴图", iRef, iblTargets, "_NaIBLUseLilMaps", 0f, 1f, 0f, "Edit IBL Maps");
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 9. Fabric Charlie Sheen & Stockings (ALL parameters exposed)
        //======================================================================================================================
        private void DrawFabricAndStockingsSection(List<Material> activeMats)
        {
            var shTargets = activeMats.Where(m => GetF(m, "_NaUseFabricSheen", 0f) > 0.5f).ToList();
            var stTargets = activeMats.Where(m => GetF(m, "_NaUseStockings", 0f) > 0.5f).ToList();
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldFabricStockings, "布料微绒 & 丝袜轻纱", NaToonEditorUI.AccentSpec, shTargets.Count > 0 || stTargets.Count > 0))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentSpec);
            DrawMaterialChipBar("布料/毛衣/兽耳微绒柔光 (点选材质)：", activeMats, "_NaUseFabricSheen", null);
            if (shTargets.Count > 0)
            {
                Material r = shTargets[0];
                DrawSyncedSlider("微绒柔光强度", r, shTargets, "_NaSheenStrength", 0f, 2f, 0.38f, "Edit Sheen Str");
                DrawSyncedSlider("绒毛蓬松度 / 粗糙度", r, shTargets, "_NaSheenRoughness", 0.2f, 0.95f, 0.58f, "Edit Sheen Rough");
                DrawSyncedColor("微绒高光色调 (HDR)", r, shTargets, "_NaSheenColor", new Color(0.96f, 0.97f, 1.02f, 1f), true, "Edit Sheen Color");
            }

            EditorGUILayout.Space(5);
            DrawMaterialChipBar("丝袜 / 轻纱专项模块 (点选材质)：", activeMats, "_NaUseStockings", null);
            if (stTargets.Count > 0)
            {
                Material r = stTargets[0];
                DrawSyncedSlider("丝袜透肉混合比例", r, stTargets, "_NaStockingsBlend", 0f, 1f, 0.85f, "Edit Stockings Blend");
                DrawSyncedSlider("丹尼数 / 厚度指数", r, stTargets, "_NaStockingsPower", 0.2f, 5f, 1.65f, "Edit Stockings Power");
                DrawSyncedColor("正面透肉肤色", r, stTargets, "_NaStockingsInsideColor", new Color(0.96f, 0.80f, 0.74f, 1f), false, "Edit Stockings InCol");
                DrawSyncedColor("边缘厚丝袜色", r, stTargets, "_NaStockingsOutsideColor", new Color(0.10f, 0.09f, 0.14f, 1f), false, "Edit Stockings OutCol");
                DrawSyncedSlider("织物绒毛柔散射高光", r, stTargets, "_NaStockingsSpecStr", 0f, 2f, 0.45f, "Edit Stockings SpecStr");
                DrawSyncedSlider("织物高光粗糙度", r, stTargets, "_NaStockingsRoughness", 0.15f, 0.9f, 0.42f, "Edit Stockings Rough");
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 10. Dual-Color Metal MatCap & GT Tonemap (ALL parameters exposed)
        //======================================================================================================================
        private static readonly string[] TonemapModeLabels = { "关闭", "防爆护色", "电影 GT" };

        private void DrawMetalAndGTSection(List<Material> activeMats, Material bodyRef)
        {
            var mtTargets = activeMats.Where(m => GetF(m, "_NaUseMetalMatCap", 0f) > 0.5f).ToList();
            const string modeProperty = "_NaUseGTTonemap";
            var gtTargets = activeMats.Where(m => m != null && m.HasProperty(modeProperty)).ToList();
            bool gtOn = gtTargets.Any(m => GetF(m, modeProperty, 1f) > 0.5f);
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldMetalGT, "金属 MatCap & 高光防爆", NaToonEditorUI.AccentOk, mtTargets.Count > 0 || gtOn))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentOk);
            DrawMaterialChipBar("金属双色 MatCap (点选金属/扣件材质)：", activeMats, "_NaUseMetalMatCap", null);
            if (mtTargets.Count > 0)
            {
                Material r = mtTargets[0];
                DrawSyncedSlider("金属质感总强度", r, mtTargets, "_NaMetalStrength", 0f, 1f, 0.85f, "Edit Metal Str");
                DrawSyncedSlider("绑定 Metallic 贴图遮罩", r, mtTargets, "_NaMetalUseMask", 0f, 1f, 0f, "Edit Metal Mask");
                if (DrawSyncedToggle("使用自定义 MatCap 贴图", r, mtTargets, "_NaMetalUseTex", false, "Toggle Metal Tex"))
                    DrawSyncedTexture("自定义金属 MatCap 图", r, mtTargets, "_NaMetalMatCapTex", "Edit Metal Tex");
                DrawSyncedSlider("水平拉伸比例", r, mtTargets, "_NaMetalScale", 0.25f, 2.5f, 1f, "Edit Metal Scale");
                DrawSyncedColor("金属亮部反射色 (HDR)", r, mtTargets, "_NaMetalLightColor", new Color(1.18f, 1.15f, 1.08f, 1f), true, "Edit Metal LightCol");
                DrawSyncedColor("金属暗部环境色", r, mtTargets, "_NaMetalDarkColor", new Color(0.22f, 0.25f, 0.35f, 1f), false, "Edit Metal DarkCol");
                DrawSyncedColor("阴影区金属压暗色", r, mtTargets, "_NaMetalShadowColor", new Color(0.55f, 0.58f, 0.74f, 1f), false, "Edit Metal ShadowCol");
                DrawSyncedSlider("金属高光强度", r, mtTargets, "_NaMetalSpecMul", 0f, 3f, 0.95f, "Edit Metal SpecMul");
                DrawSyncedSlider("金属高光锐度", r, mtTargets, "_NaMetalSpecPow", 2f, 64f, 18f, "Edit Metal SpecPow");
                DrawSyncedSlider("顶层硬切阈值", r, mtTargets, "_NaMetalTopRange", 0.05f, 0.95f, 0.55f, "Edit Metal TopRange");
                DrawSyncedColor("顶层硬切高光色 (HDR)", r, mtTargets, "_NaMetalTopColor", new Color(1.15f, 1.12f, 1.05f, 1f), true, "Edit Metal TopCol");
            }

            if (gtTargets.Count > 0)
            {
                EditorGUILayout.Space(5);
                Material gtRef = gtTargets.Contains(bodyRef) ? bodyRef : gtTargets[0];
                int referenceMode = Mathf.Clamp(Mathf.RoundToInt(GetF(gtRef, modeProperty, 1f)), 0, 2);
                bool mixed = gtTargets.Any(m => Mathf.Clamp(Mathf.RoundToInt(GetF(m, modeProperty, 1f)), 0, 2) != referenceMode);
                bool prevMixed = EditorGUI.showMixedValue;
                EditorGUI.showMixedValue = mixed;
                int mode = DrawSyncedPopup("高光处理模式", gtRef, gtTargets, modeProperty, TonemapModeLabels, 1, "Edit Anti-Blowout Mode");
                EditorGUI.showMixedValue = prevMixed;
                if (!mixed && mode > 0)
                {
                    DrawSyncedSlider("防爆高光上限", gtRef, gtTargets, "_NaBloomGuardLimit", 0.55f, 2.0f, 0.88f, "Edit Bloom Guard Limit");
                    DrawSyncedSlider("动漫高光色度保真", gtRef, gtTargets, "_NaGTSatProtect", 0f, 1f, 0.62f, "Edit GT SatProtect");
                    if (mode == 2)
                    {
                        DrawSyncedSlider("护色混合强度", gtRef, gtTargets, "_NaGTStrength", 0f, 1f, 0.75f, "Edit GT Strength");
                        DrawSyncedSlider("压顶起点 (线性上限)", gtRef, gtTargets, "_NaGTLinearStart", 0.15f, 0.65f, 0.32f, "Edit GT LinearStart");
                        DrawSyncedSlider("中灰微对比度", gtRef, gtTargets, "_NaGTContrast", 0.70f, 1.45f, 1.0f, "Edit GT Contrast");
                    }
                }
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // 11. Material Role List & Optional World GI & VRChat Health Check
        //======================================================================================================================
        private void DrawMaterialListSection(List<Material> allMats, bool isCustomScope)
        {
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldMatList, "材质列表", NaToonEditorUI.AccentBrand, true, $"{allMats.Count}项"))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentBrand);
            for (int i = 0; i < allMats.Count; i++)
            {
                var m = allMats[i];
                bool inScope = !isCustomScope || _selectedScopeMats.Contains(m);
                Rect row = EditorGUILayout.BeginHorizontal(GUILayout.Height(20f));
                if (Event.current.type == EventType.Repaint && (i & 1) == 1)
                    EditorGUI.DrawRect(row, NaToonEditorUI.ZebraAltBg);

                string disp = ShortMatLabel(m);
                if (GUILayout.Button(new GUIContent(disp, $"选中材质 {m.name}"), NaToonEditorUI.LinkStyle, GUILayout.MinWidth(60f), GUILayout.ExpandWidth(true)))
                {
                    EditorGUIUtility.PingObject(m);
                    Selection.activeObject = m;
                }

                bool isSolo = _selectedScopeMats.Count == 1 && _selectedScopeMats.Contains(m);
                Color prevBg = GUI.backgroundColor;
                GUI.backgroundColor = isSolo ? NaToonEditorUI.AccentSpec : Color.white;
                if (GUILayout.Button(new GUIContent(isSolo ? "调中" : "独调", "在顶部切换为仅调节此材质"), EditorStyles.miniButton, GUILayout.Width(36f)))
                {
                    if (isSolo) _selectedScopeMats.Clear();
                    else
                    {
                        _selectedScopeMats.Clear();
                        _selectedScopeMats.Add(m);
                    }
                }
                GUI.backgroundColor = prevBg;

                using (new EditorGUI.DisabledScope(!inScope))
                {
                    int curRole = (int)NaToonStylePresets.DetectRole(m);
                    EditorGUI.BeginChangeCheck();
                    int nextRole = EditorGUILayout.Popup(curRole, NaToonStylePresets.RoleShortNames, EditorStyles.miniPullDown, GUILayout.Width(54f));
                    if (EditorGUI.EndChangeCheck())
                        NaToonStylePresets.SetRoleOverride(m, (NaToonMaterialRole)nextRole, recordUndo: true);
                }
                EditorGUILayout.EndHorizontal();
            }
            NaToonEditorUI.EndCard();
        }

        private static void EnsureWorldGITypesResolved()
        {
            if (s_WorldGITypesResolved) return;
            s_WorldGITypesResolved = true;
            s_ProbeType = Type.GetType("NaToon.WorldGI.NaGIRealtimeProbe, NaToon.WorldGI");
            s_VolSimType = Type.GetType("NaToon.WorldGI.NaGIVolumeSimulator, NaToon.WorldGI");
            s_WorldFbType = Type.GetType("NaToon.WorldGI.NaGIAvatarWorldFeedback, NaToon.WorldGI");
            if (s_ProbeType != null) s_ProbeForceCapture = s_ProbeType.GetMethod("ForceCaptureNow", BindingFlags.Public | BindingFlags.Instance);
            if (s_VolSimType != null) s_VolSimSyncNow = s_VolSimType.GetMethod("SyncNow", BindingFlags.Public | BindingFlags.Instance);
            if (s_WorldFbType != null) s_WorldFbSyncNow = s_WorldFbType.GetMethod("SyncNow", BindingFlags.Public | BindingFlags.Instance);
        }

        private void RefreshWorldGICacheIfNeeded()
        {
            EnsureWorldGITypesResolved();
            if (s_ProbeType == null && s_VolSimType == null && s_WorldFbType == null)
            {
                _cachedProbe = null;
                _cachedVolSim = null;
                _cachedWorldFb = null;
                return;
            }

            double now = EditorApplication.timeSinceStartup;
            if (!_worldGICacheDirty && (now - _cachedWorldGITime) < 1.5) return;
            if (Event.current != null && Event.current.type != EventType.Layout && _cachedWorldGITime > 0) return;

            _cachedProbe = s_ProbeType != null ? FindObjectOfType(s_ProbeType, true) as Behaviour : null;
            _cachedVolSim = s_VolSimType != null ? FindObjectOfType(s_VolSimType, true) as Behaviour : null;
            _cachedWorldFb = s_WorldFbType != null ? FindObjectOfType(s_WorldFbType, true) as Behaviour : null;
            _cachedWorldGITime = now;
            _worldGICacheDirty = false;
        }

        private void DrawOptionalWorldGISection()
        {
            RefreshWorldGICacheIfNeeded();
            var probe = _cachedProbe;
            var volSim = _cachedVolSim;
            var worldFb = _cachedWorldFb;
            if (probe == null && volSim == null && worldFb == null) return;

            bool anyOn = (probe != null && probe.enabled) || (volSim != null && volSim.enabled) || (worldFb != null && worldFb.enabled);
            if (!NaToonEditorUI.DrawSectionHeader(ref _foldWorldGI, "世界端 GI", NaToonEditorUI.AccentOk, anyOn))
                return;

            NaToonEditorUI.BeginCard(NaToonEditorUI.AccentOk);
            if (probe != null)
            {
                EditorGUI.BeginChangeCheck();
                bool next = EditorGUILayout.Toggle("实时环境探针 (NaGI)", probe.enabled);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(probe, "Toggle NaGI Probe");
                    probe.enabled = next;
                    if (next && s_ProbeForceCapture != null) s_ProbeForceCapture.Invoke(probe, new object[] { true });
                    SceneView.RepaintAll();
                }
            }
            if (volSim != null)
            {
                EditorGUI.BeginChangeCheck();
                bool next = EditorGUILayout.Toggle("3D 体积光模拟器", volSim.enabled);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(volSim, "Toggle NaGI Volume Sim");
                    volSim.enabled = next;
                    if (next && s_VolSimSyncNow != null) s_VolSimSyncNow.Invoke(volSim, null);
                    SceneView.RepaintAll();
                }
            }
            if (worldFb != null)
            {
                EditorGUI.BeginChangeCheck();
                bool next = EditorGUILayout.Toggle("角色双脚接触软影", worldFb.enabled);
                if (EditorGUI.EndChangeCheck())
                {
                    Undo.RecordObject(worldFb, "Toggle NaGI World Feedback");
                    worldFb.enabled = next;
                    if (next && s_WorldFbSyncNow != null) s_WorldFbSyncNow.Invoke(worldFb, null);
                    SceneView.RepaintAll();
                }
            }
            NaToonEditorUI.EndCard();
        }

        public static AvatarHealthCheckReport RunAvatarHealthCheck(
            GameObject avatarRoot,
            List<Material> allMats,
            List<Material> hairMats,
            List<Material> faceMats)
            => NaToonAvatarHealthCheck.RunAvatarHealthCheck(avatarRoot, allMats, hairMats, faceMats);

        private void DrawHealthCheckCard(List<Material> allMats, List<Material> hairMats, List<Material> faceMats, bool isCustomScope)
        {
            double now = EditorApplication.timeSinceStartup;
            bool shouldRefresh = _cachedHealthReport == null || _healthCacheDirty || _cachedHealthAvatar != _targetAvatar || (now - _cachedHealthTime) > 1.5;
            if (shouldRefresh && (Event.current == null || Event.current.type == EventType.Layout || _cachedHealthReport == null))
            {
                _cachedHealthReport = NaToonAvatarHealthCheck.RunAvatarHealthCheck(_targetAvatar, allMats, hairMats, faceMats);
                _cachedHealthAvatar = _targetAvatar;
                _cachedHealthTime = now;
                _healthCacheDirty = false;
            }
            AvatarHealthCheckReport rpt = _cachedHealthReport;
            int fixable = rpt.FixableIssueCategoryCount;
            int manualWarnings = rpt.ManualWarningCategoryCount;

            NaToonEditorUI.BeginCard((fixable == 0 && manualWarnings == 0) ? NaToonEditorUI.AccentOk : NaToonEditorUI.AccentWarn);
            if (isCustomScope)
            {
                EditorGUILayout.LabelField("提示：上传体检与一键修复面向整个角色所有材质。", NaToonEditorUI.MiniMutedStyle);
            }
            if (fixable == 0 && manualWarnings == 0)
            {
                NaToonEditorUI.DrawCallout("当前未发现 NaToon 配置问题。上传前仍请在游戏中确认效果。", NaCalloutKind.Success);
            }
            else
            {
                int expRef = rpt.ExpectedHairStencilRef > 0 ? rpt.ExpectedHairStencilRef : 86;
                var lines = new List<string>();
                if (rpt.MultiLightDesyncMats.Count > 0) lines.Add($"• 多光源未同步 Add（{rpt.MultiLightDesyncMats.Count} 个）");
                if (rpt.OutlineMismatchMats.Count > 0) lines.Add($"• 描边未切带描边 Shader（{rpt.OutlineMismatchMats.Count} 个）");
                if (rpt.BadFaceStencilMats.Count > 0 || rpt.BadHairStencilMats.Count > 0 || rpt.BadHairShadowQueueMats.Count > 0)
                {
                    var parts = new List<string>();
                    if (rpt.BadFaceStencilMats.Count > 0 && rpt.BadHairStencilMats.Count > 0)
                        parts.Add($"脸部与头发 Stencil {expRef} 均未配对");
                    else if (rpt.BadFaceStencilMats.Count > 0)
                        parts.Add($"脸部 Stencil {expRef} 未配对");
                    else if (rpt.BadHairStencilMats.Count > 0)
                        parts.Add($"头发刘海影 Stencil Ref 非 {expRef}（{rpt.BadHairStencilMats.Count} 个）");
                    if (rpt.BadHairShadowQueueMats.Count > 0)
                        parts.Add($"头发渲染队列早于或等于脸部（{rpt.BadHairShadowQueueMats.Count} 个，同队列无法保证刘海影稳定显示）");
                    lines.Add("• " + string.Join("；", parts));
                }
                if (rpt.HairShadowDepthQueueConflictMats.Count > 0)
                {
                    lines.Add($"• [需手动处理] 脸部队列（{rpt.MaxFaceStencilQueue}）≥ 2500 而头发队列 ≤ 2500（{rpt.HairShadowDepthQueueConflictMats.Count} 个）：自动拉高头发会使其从相机深度纹理消失，建议先将脸部队列改回 ≤ 2499");
                }
                if (rpt.MissingFaceReceiver) lines.Add($"• 刘海投影缺少可写入模板 {expRef} 的脸部，请检查部位、写入遮罩和自定义模板。");
                if (rpt.OccupiedUV7.Count > 0) lines.Add($"• {rpt.OccupiedUV7.Count} 个网格的 UV7 已占用，请改用非 UV7 法线来源。");
                if (rpt.ActiveFakeShadows.Count > 0) lines.Add($"• 残留旧版 FakeShadow（{rpt.ActiveFakeShadows.Count} 个）");
                if (rpt.UnbakedHairRenderers.Count > 0) lines.Add($"• 头发尚未烘焙 UV7（{rpt.UnbakedHairRenderers.Count} 个）");
                if (rpt.SrgbShiftImporters.Count > 0) lines.Add($"• [需手动确认] Shift 贴图开启 sRGB，共享贴图请先复制（{string.Join("、", rpt.SrgbShiftTexNames)}）");
                if (rpt.RevertingSwapClips.Count > 0) lines.Add($"• 换装动画仍引用原版 lilToon 材质（{rpt.RevertingSwapClips.Count} 个剪辑）");

                NaToonEditorUI.DrawCallout(string.Join("\n", lines), NaCalloutKind.Warning);
                EditorGUILayout.Space(2);
                EditorGUILayout.BeginHorizontal();
                if (fixable > 0 && NaToonEditorUI.DrawAccentButton($"一键自动修复全部 {fixable} 项", NaToonEditorUI.AccentWarn, 23f))
                {
                    NaToonAvatarHealthCheck.ApplyAllAutoFixes(_targetAvatar, rpt, hairMats);
                    _healthCacheDirty = true;
                    SceneView.RepaintAll();
                    var after = NaToonAvatarHealthCheck.RunAvatarHealthCheck(_targetAvatar, allMats, hairMats, faceMats);
                    _statusNotice = $"修复后复查，剩余 {after.FixableIssueCategoryCount} 类配置问题，{after.ManualWarningCategoryCount} 类需手动确认。";
                }
                if (GUILayout.Button("重新检测", GUILayout.Width(68f), GUILayout.Height(23f)))
                {
                    _healthCacheDirty = true;
                }
                EditorGUILayout.EndHorizontal();
            }
            NaToonEditorUI.EndCard();
        }

        //======================================================================================================================
        // Synced Control Helpers & Batch Actions (All wrapping safely inside window width!)
        //======================================================================================================================
        private void DrawMaterialChipBar(string header, List<Material> mats, string prop, System.Action<Material, bool> customToggle)
        {
            EditorGUILayout.LabelField(header, NaToonEditorUI.MiniMutedStyle);
            float maxRowW = Mathf.Max(position.width - 38f, 200f);
            float curW = 0f;
            EditorGUILayout.BeginHorizontal();
            for (int i = 0; i < mats.Count; i++)
            {
                var m = mats[i];
                bool isOn = GetF(m, prop, 0f) > 0.5f;
                string shortName = m.name.EndsWith("_NaToon") ? m.name.Substring(0, m.name.Length - "_NaToon".Length) : m.name;
                string label = (isOn ? "✓ " : "") + shortName;
                float chipW = Mathf.Clamp(EditorStyles.miniButton.CalcSize(new GUIContent(label)).x + 6f, 44f, maxRowW * 0.65f);
                if (curW > 0f && curW + chipW > maxRowW)
                {
                    GUILayout.FlexibleSpace();
                    EditorGUILayout.EndHorizontal();
                    EditorGUILayout.BeginHorizontal();
                    curW = 0f;
                }
                Color prevBg = GUI.backgroundColor;
                GUI.backgroundColor = isOn ? NaToonEditorUI.AccentBrand : Color.white;
                if (GUILayout.Button(label, EditorStyles.miniButton, GUILayout.Width(chipW), GUILayout.Height(19f)))
                {
                    if (customToggle != null) customToggle(m, !isOn);
                    else
                    {
                        Undo.RecordObject(m, "Toggle " + prop);
                        SetF(m, prop, isOn ? 0f : 1f);
                        EditorUtility.SetDirty(m);
                    }
                    SceneView.RepaintAll();
                    Repaint();
                }
                GUI.backgroundColor = prevBg;
                curW += chipW + 2f;
            }
            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private static void DrawSyncedSlider(string label, Material refMat, List<Material> targets, string prop, float min, float max, float fallback, string undo)
        {
            float cur = GetF(refMat, prop, fallback);
            EditorGUI.BeginChangeCheck();
            float next = EditorGUILayout.Slider(label, cur, min, max);
            if (EditorGUI.EndChangeCheck())
            {
                foreach (var m in targets)
                {
                    if (m == null || !m.HasProperty(prop)) continue;
                    Undo.RecordObject(m, undo);
                    m.SetFloat(prop, next);
                    EditorUtility.SetDirty(m);
                }
                SceneView.RepaintAll();
            }
        }

        private static void DrawSyncedColor(string label, Material refMat, List<Material> targets, string prop, Color fallback, bool hdr, string undo)
        {
            Color cur = GetC(refMat, prop, fallback);
            EditorGUI.BeginChangeCheck();
            Color next = EditorGUILayout.ColorField(new GUIContent(label), cur, true, true, hdr);
            if (EditorGUI.EndChangeCheck())
            {
                foreach (var m in targets)
                {
                    if (m == null || !m.HasProperty(prop)) continue;
                    Undo.RecordObject(m, undo);
                    m.SetColor(prop, next);
                    EditorUtility.SetDirty(m);
                }
                SceneView.RepaintAll();
            }
        }

        private static bool DrawSyncedToggle(string label, Material refMat, List<Material> targets, string prop, bool fallback, string undo)
        {
            bool cur = GetF(refMat, prop, fallback ? 1f : 0f) > 0.5f;
            EditorGUI.BeginChangeCheck();
            bool next = EditorGUILayout.Toggle(label, cur);
            if (EditorGUI.EndChangeCheck())
            {
                foreach (var m in targets)
                {
                    if (m == null || !m.HasProperty(prop)) continue;
                    Undo.RecordObject(m, undo);
                    m.SetFloat(prop, next ? 1f : 0f);
                    EditorUtility.SetDirty(m);
                }
                SceneView.RepaintAll();
            }
            return cur;
        }

        private static int DrawSyncedPopup(string label, Material refMat, List<Material> targets, string prop, string[] options, int fallback, string undo)
        {
            int cur = Mathf.Clamp(Mathf.RoundToInt(GetF(refMat, prop, fallback)), 0, options.Length - 1);
            EditorGUI.BeginChangeCheck();
            int next = EditorGUILayout.Popup(label, EditorGUI.showMixedValue ? -1 : cur, options);
            if (EditorGUI.EndChangeCheck() && next >= 0)
            {
                foreach (var m in targets)
                {
                    if (m == null || !m.HasProperty(prop)) continue;
                    Undo.RecordObject(m, undo);
                    m.SetFloat(prop, next);
                    EditorUtility.SetDirty(m);
                }
                SceneView.RepaintAll();
            }
            return cur;
        }

        private static void DrawSyncedVec4Comp(string label, Material refMat, List<Material> targets, string prop, int comp, float min, float max, Vector4 fallback, string undo)
        {
            Vector4 cur = (refMat != null && refMat.HasProperty(prop)) ? refMat.GetVector(prop) : fallback;
            EditorGUI.BeginChangeCheck();
            float next = EditorGUILayout.Slider(label, cur[comp], min, max);
            if (EditorGUI.EndChangeCheck())
            {
                foreach (var m in targets)
                {
                    if (m == null || !m.HasProperty(prop)) continue;
                    Undo.RecordObject(m, undo);
                    Vector4 v = m.GetVector(prop);
                    v[comp] = next;
                    m.SetVector(prop, v);
                    EditorUtility.SetDirty(m);
                }
                SceneView.RepaintAll();
            }
        }

        private static void DrawSyncedTexture(string label, Material refMat, List<Material> targets, string prop, string undo)
        {
            if (refMat == null || !refMat.HasProperty(prop)) return;
            Texture cur = refMat.GetTexture(prop);
            EditorGUI.BeginChangeCheck();
            Texture next = (Texture)EditorGUILayout.ObjectField(label, cur, typeof(Texture2D), false);
            if (EditorGUI.EndChangeCheck())
            {
                foreach (var m in targets)
                {
                    if (m == null || !m.HasProperty(prop)) continue;
                    Undo.RecordObject(m, undo);
                    m.SetTexture(prop, next);
                    EditorUtility.SetDirty(m);
                }
                SceneView.RepaintAll();
            }
        }

        public static void ApplyStylePresetPreservingModes(List<Material> activeMats, NaToonStylePresetId preset, bool recordUndo = true)
        {
            if (activeMats == null) return;
            foreach (var m in activeMats)
            {
                NaToonStylePresets.ApplyStylePresetPreservingUserModes(m, preset, recordUndo);
            }
        }

        private void ApplyStylePresetToAvatar(List<Material> activeMats, NaToonStylePresetId preset, bool isCustomScope = false)
        {
            var eligible = activeMats.Where(m => NaToonStylePresets.DetectRole(m) != NaToonMaterialRole.Effect).ToList();
            if (eligible.Count == 0)
            {
                _statusNotice = "当前选中材质均为「忽略/特效」角色，未套用风格预设（请先在材质列表中修改角色或切回全部）。";
                return;
            }
            ApplyStylePresetPreservingModes(eligible, preset, recordUndo: true);
            CalibrateHeightRange(eligible);
            SceneView.RepaintAll();
            string scopeTag = isCustomScope ? $"已对 {eligible.Count} 个选中材质套用" : "已套用";
            _statusNotice = $"{scopeTag}「{NaToonStylePresets.PresetDisplayNames[(int)preset]}」。";
        }

        private void ApplyCoreTier(List<Material> activeMats, List<Material> hairMats, int shadowMode, bool enableAll, bool isCustomScope = false)
        {
            foreach (var m in activeMats)
            {
                NaToonStylePresets.ApplyQualityTier(m, shadowMode, enableAll);
            }
            foreach (var hm in hairMats)
            {
                Undo.RecordObject(hm, "NaToon Hair Shadow Tier");
                SetF(hm, "_NaUseHairShadow", enableAll ? 1f : 0f);
                EditorUtility.SetDirty(hm);
            }
            SceneView.RepaintAll();
            string scopeTag = isCustomScope ? $"已对 {activeMats.Count} 个选中材质切换为" : "已切换为";
            _statusNotice = shadowMode == 2 ? $"{scopeTag}高画质光影。" : $"{scopeTag}省电光影。";
        }

        private void DisableAllAvatarNaToon(List<Material> activeMats, bool isCustomScope = false)
        {
            foreach (var m in activeMats)
            {
                NaToonStylePresets.DisableAllNaToonFeatures(m, recordUndo: true);
            }
            SceneView.RepaintAll();
            _statusNotice = isCustomScope
                ? $"已关闭 {activeMats.Count} 个选中材质的 NaToon 特效。"
                : "已关闭 NaToon 特效。原材质的模板、边缘光等设置请在源材质上对照。";
        }

        public static int CalibrateHeightRangeForAvatar(GameObject avatarRoot, IEnumerable<Material> mats)
            => NaToonAvatarHealthCheck.CalibrateHeightRangeForAvatar(avatarRoot, mats);

        private void CalibrateHeightRange(List<Material> mats)
        {
            int mixedCount = CalibrateHeightRangeForAvatar(_targetAvatar, mats);
            if (mixedCount > 0)
            {
                _statusNotice = $"已完成高度渐变校准（提示：{mixedCount} 个材质被不同原点高度的子网格共用，已按主网格原点对齐）。";
            }
        }

        private static float GetF(Material m, string prop, float fallback)
            => (m != null && m.HasProperty(prop)) ? m.GetFloat(prop) : fallback;

        private static Color GetC(Material m, string prop, Color fallback)
            => (m != null && m.HasProperty(prop)) ? m.GetColor(prop) : fallback;

        private static void SetF(Material m, string prop, float val)
        {
            if (m != null && m.HasProperty(prop)) m.SetFloat(prop, val);
        }
    }
}
#endif
