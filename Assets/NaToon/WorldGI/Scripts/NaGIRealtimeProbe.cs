using UnityEngine;
using UnityEngine.Rendering;

namespace NaToon.WorldGI
{
    /// <summary>
    /// NaGI Real-Time Local GI Probe (Phase 2).
    /// Captures a live 32x32 HDR cubemap around the avatar (real walls, animated video screens,
    /// dynamic lights bouncing off colored walls, glowing avatars) and integrates it entirely on the GPU
    /// into a 4x1 RGBAHalf Spherical Harmonics texture (zero CPU ReadPixels stall!), publishing
    /// VRChat Udon-legal _UdonNaGI_* global uniforms for NaToon.
    /// </summary>
    [ExecuteAlways]
    public class NaGIRealtimeProbe : MonoBehaviour
    {
        [Header("Follow Target")]
        public Transform followTarget;
        public Vector3 probeOffset = new Vector3(0f, 0.92f, 0f);

        [Header("Capture Settings")]
        [Tooltip("Low-res cubemap resolution (32 is ultra-fast and naturally pre-blurred for GI).")]
        public int cubemapResolution = 32;
        [Range(0.15f, 1.0f)] public float nearClip = 0.30f;
        [Range(3.0f, 60.0f)] public float farClip = 18.0f;
        public LayerMask captureMask = ~0;
        public bool useSkyboxClear = false;
        public Color probeBackgroundColor = new Color(0.16f, 0.18f, 0.24f, 1f);

        [Header("GI Output & Smoothing")]
        [Range(0f, 2.5f)] public float probeGain = 1.25f;
        [Range(0f, 1.0f)] public float probeBlend = 1.0f;
        [Range(0.5f, 30.0f)] public float influenceRadius = 8.0f;
        [Range(0.02f, 1.0f)] public float temporalSmoothing = 0.28f;
        [Range(1, 8)] public int updateEveryNFrames = 2;

        [Header("Optional Hidden Target During Capture")]
        [Tooltip("Temporarily moves the avatar layer or relies on nearClip=0.30m to avoid self-capture.")]
        public GameObject hideDuringCapture;

        private Camera _probeCam;
        private GameObject _ownedProbeCamObj;
        private RenderTexture _probeCube;
        private RenderTexture _shRT0;
        private RenderTexture _shRT1;
        private bool _pingPong;
        private bool _captureValid;
        private Material _integratorMat;
        private int _frameCounter;
        private int _lastEditModeStateHash;
        private GameObject _cachedHideTarget;
        private Renderer[] _cachedHideRenderers;
        private bool[] _cachedPrevEnabled;

        private static readonly int IdEnabled     = Shader.PropertyToID("_UdonNaGI_Enabled");
        private static readonly int IdUseTex      = Shader.PropertyToID("_UdonNaGI_UseTex");
        private static readonly int IdProbeBlend  = Shader.PropertyToID("_UdonNaGI_ProbeBlend");
        private static readonly int IdProbeCenter = Shader.PropertyToID("_UdonNaGI_ProbeCenter");
        private static readonly int IdSHTex       = Shader.PropertyToID("_UdonNaGI_SH_Tex");

        private static bool s_AppQuitting;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void ResetQuitFlag() => s_AppQuitting = false;

        static NaGIRealtimeProbe()
        {
            Application.quitting += () => s_AppQuitting = true;
            #if UNITY_EDITOR
            UnityEditor.EditorApplication.quitting += () => s_AppQuitting = true;
            #endif
        }

        private void OnEnable()
        {
            _lastEditModeStateHash = 0;
            if (!IsEditorBusy())
            {
                EnsureResources();
                ForceCaptureNow(instant: true);
            }
            #if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall -= OnDelayedEditorInit;
            UnityEditor.EditorApplication.delayCall += OnDelayedEditorInit;
            #endif
        }

        private void OnDisable()
        {
            #if UNITY_EDITOR
            UnityEditor.EditorApplication.delayCall -= OnDelayedEditorInit;
            #endif
            ClearGlobalBindings();
            ReleaseResources();
        }

        #if UNITY_EDITOR
        private void OnDelayedEditorInit()
        {
            if (this == null || !isActiveAndEnabled) return;
            if (IsEditorBusy()) return;
            ForceCaptureNow(instant: true);
            UnityEditor.SceneView.RepaintAll();
        }
        #endif

        private static bool IsEditorBusy()
        {
            #if UNITY_EDITOR
            return UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating;
            #else
            return false;
            #endif
        }

        private static void ClearGlobalBindings()
        {
            Shader.SetGlobalFloat(IdEnabled, 0f);
            Shader.SetGlobalFloat(IdUseTex, 0f);
            // Bind Unity's built-in black texture before freeing RTs so D3D12 never sees a dangling/NULL SRV
            Shader.SetGlobalTexture(IdSHTex, Texture2D.blackTexture);
        }

        private static RenderTextureFormat SelectSupportedHDRFormat()
        {
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBHalf)) return RenderTextureFormat.ARGBHalf;
            if (SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.ARGBFloat)) return RenderTextureFormat.ARGBFloat;
            return RenderTextureFormat.ARGB32;
        }

        private void OnDestroy()
        {
            ClearGlobalBindings();
            ReleaseResources();
        }

        private void LateUpdate()
        {
            if (!Application.isPlaying)
            {
                if (IsEditorBusy()) return;
                // In Edit Mode, ONLY re-capture cubemap when probe/avatar/lights/emissive state actually changed
                // (or if GPU lost RenderTexture surface). Pure SceneView camera orbiting does ZERO redundant re-captures!
                RenderTexture curRT = _pingPong ? _shRT1 : _shRT0;
                int stateHash = ComputeEditModeSceneHash();
                if (curRT == null || !curRT.IsCreated() || _probeCube == null || !_probeCube.IsCreated() || stateHash != _lastEditModeStateHash)
                {
                    _lastEditModeStateHash = stateHash;
                    ForceCaptureNow(instant: true);
                }
                else
                {
                    PushGlobalsOnly();
                }
                return;
            }

            _frameCounter++;
            int interval = Mathf.Max(1, updateEveryNFrames);
            if (_frameCounter % interval == 0)
            {
                ForceCaptureNow(instant: false);
            }
            else
            {
                PushGlobalsOnly();
            }
        }

        private static readonly int IdEmissionColor = Shader.PropertyToID("_EmissionColor");
        private static readonly int IdBaseColor     = Shader.PropertyToID("_Color");

        private int ComputeEditModeSceneHash()
        {
            unchecked
            {
                Vector3 probePos = GetProbeWorldPosition();
                int h = 17;
                h = h * 31 + probePos.GetHashCode();
                h = h * 31 + probeGain.GetHashCode();
                h = h * 31 + probeBlend.GetHashCode();
                h = h * 31 + influenceRadius.GetHashCode();
                h = h * 31 + cubemapResolution;
                h = h * 31 + captureMask.value;
                h = h * 31 + nearClip.GetHashCode();
                h = h * 31 + farClip.GetHashCode();
                h = h * 31 + (followTarget != null ? followTarget.GetInstanceID() : 0);
                h = h * 31 + (hideDuringCapture != null ? hideDuringCapture.GetInstanceID() : 0);
                h = h * 31 + useSkyboxClear.GetHashCode();
                h = h * 31 + probeBackgroundColor.GetHashCode();

                Light[] lights = FindObjectsOfType<Light>(false);
                for (int i = 0; i < lights.Length; i++)
                {
                    Light l = lights[i];
                    if (l == null || !l.enabled) continue;
                    h = h * 31 + l.transform.position.GetHashCode();
                    h = h * 31 + l.transform.rotation.GetHashCode();
                    h = h * 31 + l.intensity.GetHashCode();
                    h = h * 31 + l.color.GetHashCode();
                    h = h * 31 + l.range.GetHashCode();
                }

                // Track nearby visible environment / emissive renderer edits in Edit Mode (bounded scan so SceneView stays snappy)
                float maxRangeSq = Mathf.Max(farClip, 4f) * Mathf.Max(farClip, 4f);
                Renderer[] renderers = FindObjectsOfType<Renderer>(false);
                int hashedCount = 0;
                for (int i = 0; i < renderers.Length && hashedCount < 96; i++)
                {
                    Renderer r = renderers[i];
                    if (r == null || !r.enabled) continue;
                    if (((1 << r.gameObject.layer) & captureMask.value) == 0) continue;
                    if (hideDuringCapture != null && r.transform.IsChildOf(hideDuringCapture.transform)) continue;
                    if ((r.bounds.center - probePos).sqrMagnitude > maxRangeSq) continue;

                    Material[] mats = r.sharedMaterials;
                    if (mats == null) continue;
                    bool hasRelevantMat = false;
                    for (int mIdx = 0; mIdx < mats.Length; mIdx++)
                    {
                        Material mat = mats[mIdx];
                        if (mat == null) continue;
                        if (mat.HasProperty(IdEmissionColor))
                        {
                            Color em = mat.GetColor(IdEmissionColor);
                            if (em.r > 0.001f || em.g > 0.001f || em.b > 0.001f)
                            {
                                h = h * 31 + em.GetHashCode();
                                hasRelevantMat = true;
                            }
                        }
                        if (mat.HasProperty(IdBaseColor))
                        {
                            h = h * 31 + mat.GetColor(IdBaseColor).GetHashCode();
                            hasRelevantMat = true;
                        }
                    }
                    if (hasRelevantMat)
                    {
                        h = h * 31 + r.transform.position.GetHashCode();
                        h = h * 31 + r.transform.rotation.GetHashCode();
                        h = h * 31 + r.transform.lossyScale.GetHashCode();
                        hashedCount++;
                    }
                }
                return h;
            }
        }

        [ContextMenu("立即重新采集探针 (Force Capture Now)")]
        private void ContextForceCaptureNow()
        {
            _lastEditModeStateHash = 0;
            ForceCaptureNow(instant: true);
            #if UNITY_EDITOR
            UnityEditor.SceneView.RepaintAll();
            #endif
        }

        public Vector3 GetProbeWorldPosition()
        {
            if (followTarget != null)
            {
                return followTarget.position + probeOffset;
            }
            return transform.position + probeOffset;
        }

        /// <summary>
        /// Immediately captures the live 360-degree environment and integrates L0+L1 SH on the GPU.
        /// Safe to call from Editor scripts, GUI acceptance buttons, or batchmode verification!
        /// </summary>
        public void ForceCaptureNow(bool instant = true)
        {
            if (!Application.isPlaying && IsEditorBusy()) return;
            bool resetHistory = !_captureValid || _probeCube == null || !_probeCube.IsCreated() ||
                _shRT0 == null || !_shRT0.IsCreated() || _shRT1 == null || !_shRT1.IsCreated();
            _captureValid = false;
            Shader.SetGlobalFloat(IdEnabled, 0f);
            Shader.SetGlobalFloat(IdUseTex, 0f);
            var previousCube = _probeCube;
            EnsureResources();
            instant |= resetHistory || previousCube != _probeCube;
            if (_probeCam == null || _integratorMat == null) return;
            if (_probeCube == null || !_probeCube.IsCreated() || _probeCube.width <= 0 || _probeCube.height <= 0) return;
            if (_shRT0 == null || !_shRT0.IsCreated() || _shRT1 == null || !_shRT1.IsCreated()) return;

            Vector3 p = GetProbeWorldPosition();
            _probeCam.transform.position = p;
            _probeCam.transform.rotation = Quaternion.identity;
            _probeCam.nearClipPlane = Mathf.Max(0.05f, nearClip);
            _probeCam.farClipPlane = Mathf.Max(_probeCam.nearClipPlane + 0.5f, farClip);
            _probeCam.cullingMask = captureMask;
            _probeCam.clearFlags = useSkyboxClear ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
            _probeCam.backgroundColor = probeBackgroundColor;

            // Temporarily disable self-feedback on the avatar during probe capture so we sample pure surrounding world bounce!
            // Cache renderer list to avoid per-capture managed array GC allocations during Play Mode.
            if (hideDuringCapture != _cachedHideTarget)
            {
                _cachedHideTarget = hideDuringCapture;
                _cachedHideRenderers = hideDuringCapture != null ? hideDuringCapture.GetComponentsInChildren<Renderer>(false) : null;
                _cachedPrevEnabled = _cachedHideRenderers != null ? new bool[_cachedHideRenderers.Length] : null;
            }
            if (_cachedHideRenderers != null)
            {
                for (int i = 0; i < _cachedHideRenderers.Length; i++)
                {
                    Renderer r = _cachedHideRenderers[i];
                    if (r == null) continue;
                    _cachedPrevEnabled[i] = r.enabled;
                    r.enabled = false;
                }
            }

            try
            {
                // Prevent probe capture from recursively reading its own previous GI frame
                if (!_probeCam.RenderToCubemap(_probeCube, 63)) return;
            }
            finally
            {
                if (_cachedHideRenderers != null)
                {
                    for (int i = 0; i < _cachedHideRenderers.Length; i++)
                    {
                        Renderer r = _cachedHideRenderers[i];
                        if (r != null) r.enabled = _cachedPrevEnabled[i];
                    }
                }
            }

            RenderTexture prevRT = _pingPong ? _shRT1 : _shRT0;
            RenderTexture nextRT = _pingPong ? _shRT0 : _shRT1;

            _integratorMat.SetTexture("_ProbeCube", _probeCube);
            _integratorMat.SetTexture("_PrevSH", prevRT);
            _integratorMat.SetFloat("_TemporalLerp", instant ? 1.0f : temporalSmoothing);
            _integratorMat.SetFloat("_Gain", probeGain);

            RenderTexture activeBefore = RenderTexture.active;
            try { Graphics.Blit(null, nextRT, _integratorMat, 0); }
            finally { RenderTexture.active = activeBefore; }
            _pingPong = !_pingPong;
            _captureValid = true;

            PushGlobals(p, nextRT);
        }

        private void PushGlobalsOnly()
        {
            RenderTexture curRT = _pingPong ? _shRT1 : _shRT0;
            if (!_captureValid || curRT == null || !curRT.IsCreated() || _probeCube == null || !_probeCube.IsCreated())
            {
                ForceCaptureNow(instant: true);
                return;
            }
            PushGlobals(GetProbeWorldPosition(), curRT);
        }

        private void PushGlobals(Vector3 pos, RenderTexture shTex)
        {
            Shader.SetGlobalFloat(IdEnabled, 1f);
            Shader.SetGlobalFloat(IdUseTex, 1f);
            Shader.SetGlobalFloat(IdProbeBlend, probeBlend);
            float invRadius = influenceRadius > 0.01f ? (1f / influenceRadius) : 0f;
            Shader.SetGlobalVector(IdProbeCenter, new Vector4(pos.x, pos.y, pos.z, invRadius));
            Shader.SetGlobalTexture(IdSHTex, shTex);
        }

        private void EnsureResources()
        {
            if (_integratorMat == null)
            {
                Shader s = Shader.Find("Hidden/NaToon/NaGI_ProbeToSH");
                if (s != null)
                {
                    _integratorMat = new Material(s) { hideFlags = HideFlags.HideAndDontSave };
                }
            }

            int res = Mathf.NextPowerOfTwo(Mathf.Clamp(cubemapResolution, 16, 128));
            RenderTextureFormat fmt = SelectSupportedHDRFormat();
            if (_probeCube == null || !_probeCube.IsCreated() || _probeCube.width != res)
            {
                if (_probeCube != null) { _probeCube.Release(); DestroySafe(_probeCube); _probeCube = null; }
                var cube = new RenderTexture(res, res, 16, fmt)
                {
                    dimension = TextureDimension.Cube,
                    useMipMap = true,
                    autoGenerateMips = true,
                    filterMode = FilterMode.Trilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                if (cube.Create())
                {
                    _probeCube = cube;
                }
                else
                {
                    cube.Release();
                    DestroySafe(cube);
                }
            }

            if (_shRT0 == null || !_shRT0.IsCreated())
            {
                if (_shRT0 != null) { _shRT0.Release(); DestroySafe(_shRT0); _shRT0 = null; }
                _shRT0 = CreateSHRT(fmt);
            }
            if (_shRT1 == null || !_shRT1.IsCreated())
            {
                if (_shRT1 != null) { _shRT1.Release(); DestroySafe(_shRT1); _shRT1 = null; }
                _shRT1 = CreateSHRT(fmt);
            }

            if (_probeCam == null)
            {
                // Always create an exclusively owned hidden camera object instead of hijacking any author-created child by name!
                GameObject camObj = new GameObject("__NaGI_ProbeCam_Internal");
                camObj.hideFlags = HideFlags.HideAndDontSave;
                camObj.transform.SetParent(transform, false);
                _ownedProbeCamObj = camObj;
                _probeCam = camObj.AddComponent<Camera>();
                _probeCam.enabled = false;
                _probeCam.allowHDR = true;
                _probeCam.allowMSAA = false;
                _probeCam.clearFlags = useSkyboxClear ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                _probeCam.backgroundColor = probeBackgroundColor;
                _probeCam.renderingPath = RenderingPath.Forward;
            }
        }

        private static RenderTexture CreateSHRT(RenderTextureFormat fmt)
        {
            var rt = new RenderTexture(4, 1, 0, fmt)
            {
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                useMipMap = false,
                hideFlags = HideFlags.HideAndDontSave
            };
            if (!rt.Create() || !rt.IsCreated())
            {
                rt.Release();
                DestroySafe(rt);
                return null;
            }
            // Zero-initialize FP16/FP32 VRAM immediately so uninitialized NaN bit patterns can never poison temporal lerp!
            RenderTexture prev = RenderTexture.active;
            RenderTexture.active = rt;
            GL.Clear(false, true, Color.clear);
            RenderTexture.active = prev;
            return rt;
        }

        private void ReleaseResources()
        {
            _captureValid = false;
            if (!s_AppQuitting) ClearGlobalBindings();
            if (_probeCube != null) { _probeCube.Release(); DestroySafe(_probeCube); _probeCube = null; }
            if (_shRT0 != null)     { _shRT0.Release();     DestroySafe(_shRT0);     _shRT0 = null; }
            if (_shRT1 != null)     { _shRT1.Release();     DestroySafe(_shRT1);     _shRT1 = null; }
            if (_integratorMat != null) { DestroySafe(_integratorMat); _integratorMat = null; }
            if (!s_AppQuitting && _ownedProbeCamObj != null) { DestroySafe(_ownedProbeCamObj); }
            _ownedProbeCamObj = null;
            _probeCam = null;
            _cachedHideTarget = null;
            _cachedHideRenderers = null;
            _cachedPrevEnabled = null;
        }

        private static void DestroySafe(Object obj)
        {
            if (obj == null) return;
            if (Application.isPlaying) Destroy(obj);
            else DestroyImmediate(obj);
        }
    }
}
