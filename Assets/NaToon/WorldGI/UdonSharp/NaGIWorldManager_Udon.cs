//------------------------------------------------------------------------------------------------------------------------------
// NaGI VRChat UdonSharp Drop-In Companion (Ready-to-Use for VRChat Worlds SDK3 + UdonSharp via .unitypackage in Assets/)
// Placed intentionally outside WorldGI/Scripts/NaToon.WorldGI.asmdef (with no bare .asmdef, since UdonSharp 1.x requires
// an UdonSharpAssemblyDefinition .asset for custom assemblies) so .unitypackage installs into Assets/ compile directly
// in Assembly-CSharp with UdonSharp 1.x, while contributing zero compile errors in plain Avatar projects (#if UDONSHARP).
//
// Usage in your VRChat World:
//   1. Create a 32x32 ARGBHalf RenderTexture (Dimension = Cube, Generate Mips = ON) for the probe camera.
//   2. Create a 4x1 ARGBHalf CustomRenderTexture (DoubleBuffered = ON, Update Mode = OnDemand, Filter Mode = Point,
//      Wrap Mode = Clamp) with a Material using shader "NaToon/World/NaGI ProbeToSH (CustomRenderTexture)", and assign
//      the 32x32 Cube RT to its _ProbeCube slot.
//   3. Attach NaGIWorldManager_Udon to your World GI Manager GameObject and assign probeCamera, probeCubemap, shIntegratorCRT.
//------------------------------------------------------------------------------------------------------------------------------
#if !UDONSHARP && (UDON || COMPILER_UDONSHARP)
#define UDONSHARP
#endif
#if UDONSHARP
using UdonSharp;
using UnityEngine;
using VRC.SDKBase;

namespace NaToon.WorldGI
{
    [UdonBehaviourSyncMode(BehaviourSyncMode.None)]
    public class NaGIWorldManager_Udon : UdonSharpBehaviour
    {
        [Header("Real-Time Local Probe (Double-Buffered CRT SH Integrator)")]
        public Camera probeCamera;
        public RenderTexture probeCubemap;
        public CustomRenderTexture shIntegratorCRT;
        public float probeInfluenceRadius = 8.0f;
        public float probeBlend = 1.0f;
        public int probeUpdateEveryNFrames = 2;

        [Header("Avatar -> World Dual-Foot Contact AO & Wall Bounce")]
        public bool enableCapsuleAO = true;
        public float capsuleRadius = 0.20f;
        public float capsuleAOStrength = 0.78f;
        public float footShadowSoftness = 1.0f;
        public float wallBounceStrength = 0.30f;
        public float bounceReachMeters = 1.10f;
        public float shoeHalfWidth = 0.052f;
        public float shoeLength = 0.165f;
        public float shoeForwardOffset = -0.008f;
        public float shoeLateralOffset = 0.008f;
        public Color defaultAvatarBounceColor = new Color(0.85f, 0.90f, 1.0f, 0.35f);

        private int _frame;
        private bool _crtQueued;
        private bool _crtReady;
        private RenderTexture _queuedCube;
        private CustomRenderTexture _queuedIntegrator;
        private VRCPlayerApi[] _players = new VRCPlayerApi[32];
        private VRCPlayerApi[] _nearest = new VRCPlayerApi[8];
        private float[] _nearestDistSq = new float[8];

        private Vector4[] _capA = new Vector4[8];
        private Vector4[] _capB = new Vector4[8];
        private Vector4[] _capCol = new Vector4[8];
        private Vector4[] _footLH = new Vector4[8];
        private Vector4[] _footLT = new Vector4[8];
        private Vector4[] _footRH = new Vector4[8];
        private Vector4[] _footRT = new Vector4[8];

        private bool _idsInitialized;
        private int _idEnabled, _idUseTex, _idBlend, _idCenter, _idSHTex;
        private int _idCapCount, _idCapA, _idCapB, _idCapCol, _idCapAO, _idFootSoft;
        private int _idFootLH, _idFootLT, _idFootRH, _idFootRT;

        private void EnsurePropertyIds()
        {
            if (_idsInitialized) return;
            _idEnabled  = VRCShader.PropertyToID("_UdonNaGI_Enabled");
            _idUseTex   = VRCShader.PropertyToID("_UdonNaGI_UseTex");
            _idBlend    = VRCShader.PropertyToID("_UdonNaGI_ProbeBlend");
            _idCenter   = VRCShader.PropertyToID("_UdonNaGI_ProbeCenter");
            _idSHTex    = VRCShader.PropertyToID("_UdonNaGI_SH_Tex");
            _idCapCount = VRCShader.PropertyToID("_UdonNaGI_CapsuleCount");
            _idCapA     = VRCShader.PropertyToID("_UdonNaGI_CapsuleA");
            _idCapB     = VRCShader.PropertyToID("_UdonNaGI_CapsuleB");
            _idCapCol   = VRCShader.PropertyToID("_UdonNaGI_CapsuleColor");
            _idCapAO    = VRCShader.PropertyToID("_UdonNaGI_CapsuleAOStrength");
            _idFootSoft = VRCShader.PropertyToID("_UdonNaGI_FootSoftness");
            _idFootLH   = VRCShader.PropertyToID("_UdonNaGI_FootL_Heel");
            _idFootLT   = VRCShader.PropertyToID("_UdonNaGI_FootL_Toe");
            _idFootRH   = VRCShader.PropertyToID("_UdonNaGI_FootR_Heel");
            _idFootRT   = VRCShader.PropertyToID("_UdonNaGI_FootR_Toe");
            _idsInitialized = true;
        }

        private void ResetProbeState()
        {
            EnsurePropertyIds();
            _frame = 0;
            _crtQueued = false;
            _crtReady = false;
            VRCShader.SetGlobalFloat(_idEnabled, 0f);
            VRCShader.SetGlobalFloat(_idUseTex, 0f);
            VRCShader.SetGlobalTexture(_idSHTex, Texture2D.blackTexture);
        }

        void Start()
        {
            ResetProbeState();
        }

        void OnEnable()
        {
            // Keep probe disabled until the first cubemap capture + CRT update pass completes
            ResetProbeState();
        }

        void OnDisable()
        {
            ResetProbeState();
            VRCShader.SetGlobalFloat(_idCapCount, 0f);
        }

        void LateUpdate()
        {
            EnsurePropertyIds();
            VRCPlayerApi local = Networking.LocalPlayer;
            if (local == null || !local.IsValid())
            {
                ResetProbeState();
                VRCShader.SetGlobalFloat(_idCapCount, 0f);
                return;
            }

            // 1. Live Local Probe -> Double-Buffered GPU CRT SH Integrator (guarded against uninitialized/uncreated RTs)
            if (probeCamera != null && probeCubemap != null && shIntegratorCRT != null
                && probeCubemap.width > 0 && probeCubemap.height > 0
                && shIntegratorCRT.width > 0 && shIntegratorCRT.height > 0)
            {
                if (_queuedCube != probeCubemap || _queuedIntegrator != shIntegratorCRT ||
                    !probeCubemap.IsCreated() || !shIntegratorCRT.IsCreated())
                {
                    _crtQueued = false;
                    _crtReady = false;
                }
                if (!probeCubemap.IsCreated()) probeCubemap.Create();
                if (!shIntegratorCRT.IsCreated()) shIntegratorCRT.Create();
                if (!probeCubemap.IsCreated() || !shIntegratorCRT.IsCreated())
                {
                    _crtQueued = false;
                    _crtReady = false;
                    VRCShader.SetGlobalFloat(_idEnabled, 0f);
                    VRCShader.SetGlobalFloat(_idUseTex, 0f);
                }
                else
                {
                    Vector3 chest = local.GetBonePosition(HumanBodyBones.Chest);
                    if (chest == Vector3.zero) chest = local.GetPosition() + Vector3.up * 0.95f;

                    // CustomRenderTexture.Update(1) executes during the CRT update pass, so publish after 1 frame has completed!
                    if (_crtQueued && !_crtReady) _crtReady = true;

                    int interval = Mathf.Max(1, probeUpdateEveryNFrames);
                    if (!_crtQueued || (_frame % interval == 0))
                    {
                        probeCamera.transform.position = chest;
                        VRCShader.SetGlobalFloat(_idEnabled, 0f);
                        if (probeCamera.RenderToCubemap(probeCubemap, 63))
                        {
                            shIntegratorCRT.Update(1);
                            _queuedCube = probeCubemap;
                            _queuedIntegrator = shIntegratorCRT;
                            _crtQueued = true;
                        }
                        else
                        {
                            _crtQueued = false;
                            _crtReady = false;
                        }
                    }
                    _frame++;

                    if (_crtReady)
                    {
                        VRCShader.SetGlobalTexture(_idSHTex, shIntegratorCRT);
                        VRCShader.SetGlobalFloat(_idUseTex, 1f);
                        VRCShader.SetGlobalFloat(_idEnabled, 1f);
                        VRCShader.SetGlobalFloat(_idBlend, probeBlend);
                        VRCShader.SetGlobalVector(_idCenter, new Vector4(chest.x, chest.y, chest.z, 1f / Mathf.Max(probeInfluenceRadius, 0.5f)));
                    }
                    else
                    {
                        VRCShader.SetGlobalFloat(_idEnabled, 0f);
                        VRCShader.SetGlobalFloat(_idUseTex, 0f);
                    }
                }
            }
            else
            {
                _crtQueued = false;
                _crtReady = false;
                VRCShader.SetGlobalFloat(_idEnabled, 0f);
                VRCShader.SetGlobalFloat(_idUseTex, 0f);
            }

            // 2. Avatar -> World Dual-Foot Contact AO (always includes LocalPlayer at slot 0 + up to 7 nearest remote players!)
            if (enableCapsuleAO)
            {
                int total = VRCPlayerApi.GetPlayerCount();
                if (_players.Length < total) _players = new VRCPlayerApi[total];
                VRCPlayerApi.GetPlayers(_players);

                Vector3 localPos = local.GetPosition();
                int selectedCount = 0;
                _nearest[0] = local;
                _nearestDistSq[0] = 0f;
                selectedCount = 1;

                for (int i = 0; i < total; i++)
                {
                    VRCPlayerApi cand = _players[i];
                    if (cand == null || !cand.IsValid() || cand.isLocal) continue;

                    Vector3 diff = cand.GetPosition() - localPos;
                    float distSq = diff.x * diff.x + diff.z * diff.z;

                    if (selectedCount < 8)
                    {
                        _nearest[selectedCount] = cand;
                        _nearestDistSq[selectedCount] = distSq;
                        selectedCount++;
                    }
                    else
                    {
                        int farthestIdx = 1;
                        float maxDist = _nearestDistSq[1];
                        for (int k = 2; k < 8; k++)
                        {
                            if (_nearestDistSq[k] > maxDist)
                            {
                                maxDist = _nearestDistSq[k];
                                farthestIdx = k;
                            }
                        }
                        if (distSq < maxDist)
                        {
                            _nearest[farthestIdx] = cand;
                            _nearestDistSq[farthestIdx] = distSq;
                        }
                    }
                }

                float linR = Mathf.GammaToLinearSpace(defaultAvatarBounceColor.r);
                float linG = Mathf.GammaToLinearSpace(defaultAvatarBounceColor.g);
                float linB = Mathf.GammaToLinearSpace(defaultAvatarBounceColor.b);
                float bounceAlpha = defaultAvatarBounceColor.a * wallBounceStrength;
                float bounceReach = Mathf.Max(bounceReachMeters, 0.35f);
                float bodyRad = Mathf.Max(capsuleRadius, 0.08f);
                float backL = shoeLength * 0.24f;
                float frontL = shoeLength * 0.76f;
                float sw = Mathf.Max(shoeHalfWidth, 0.03f);

                int capCount = 0;
                for (int i = 0; i < selectedCount; i++)
                {
                    VRCPlayerApi p = _nearest[i];
                    if (p == null || !p.IsValid()) continue;

                    Vector3 baseP = p.GetPosition();
                    Vector3 hips = p.GetBonePosition(HumanBodyBones.Hips);
                    if (hips == Vector3.zero) hips = baseP + Vector3.up * 0.65f;
                    Vector3 head = p.GetBonePosition(HumanBodyBones.Head);
                    if (head == Vector3.zero) head = baseP + Vector3.up * 1.15f;

                    Vector3 fwd = p.GetRotation() * Vector3.forward;
                    fwd.y = 0f;
                    fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
                    Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

                    Vector3 lf = p.GetBonePosition(HumanBodyBones.LeftFoot);
                    Vector3 lt = p.GetBonePosition(HumanBodyBones.LeftToes);
                    Vector3 rf = p.GetBonePosition(HumanBodyBones.RightFoot);
                    Vector3 rt = p.GetBonePosition(HumanBodyBones.RightToes);
                    bool hasLF = lf != Vector3.zero;
                    bool hasRF = rf != Vector3.zero;
                    float standSpan = 0.09f + shoeLateralOffset;
                    if (!hasLF) lf = baseP - right * standSpan + Vector3.up * 0.08f;
                    if (!hasRF) rf = baseP + right * standSpan + Vector3.up * 0.08f;
                    Vector3 lDir = (hasLF && lt != Vector3.zero) ? (lt - lf) : fwd; lDir.y = 0f; lDir = lDir.sqrMagnitude > 1e-4f ? lDir.normalized : fwd;
                    Vector3 rDir = (hasRF && rt != Vector3.zero) ? (rt - rf) : fwd; rDir.y = 0f; rDir = rDir.sqrMagnitude > 1e-4f ? rDir.normalized : fwd;

                    float lRefY = (hasLF && lt != Vector3.zero) ? Mathf.Min(lf.y - 0.055f, lt.y - 0.020f) : (lf.y - 0.075f);
                    float rRefY = (hasRF && rt != Vector3.zero) ? Mathf.Min(rf.y - 0.055f, rt.y - 0.020f) : (rf.y - 0.075f);
                    float lY = Mathf.Max(lRefY, baseP.y + 0.005f);
                    float rY = Mathf.Max(rRefY, baseP.y + 0.005f);

                    Vector3 span = lf - rf; span.y = 0f;
                    Vector3 lOut = span.sqrMagnitude > 1e-5f ? span.normalized : -right;
                    Vector3 rOut = -lOut;

                    Vector3 lBase = new Vector3(lf.x, lY, lf.z) + lDir * shoeForwardOffset + lOut * (hasLF ? shoeLateralOffset : 0f);
                    Vector3 rBase = new Vector3(rf.x, rY, rf.z) + rDir * shoeForwardOffset + rOut * (hasRF ? shoeLateralOffset : 0f);

                    _capA[capCount]   = new Vector4(hips.x, hips.y, hips.z, bodyRad);
                    _capB[capCount]   = new Vector4(head.x, head.y, head.z, bounceReach);
                    _capCol[capCount] = new Vector4(linR, linG, linB, bounceAlpha);
                    _footLH[capCount] = new Vector4(lBase.x - lDir.x * backL,  lY, lBase.z - lDir.z * backL,  sw);
                    _footLT[capCount] = new Vector4(lBase.x + lDir.x * frontL, lY, lBase.z + lDir.z * frontL, sw);
                    _footRH[capCount] = new Vector4(rBase.x - rDir.x * backL,  rY, rBase.z - rDir.z * backL,  sw);
                    _footRT[capCount] = new Vector4(rBase.x + rDir.x * frontL, rY, rBase.z + rDir.z * frontL, sw);
                    capCount++;
                }

                VRCShader.SetGlobalFloat(_idCapCount, capCount);
                VRCShader.SetGlobalFloat(_idCapAO, capsuleAOStrength);
                VRCShader.SetGlobalFloat(_idFootSoft, Mathf.Max(footShadowSoftness, 0.25f));
                VRCShader.SetGlobalVectorArray(_idCapA, _capA);
                VRCShader.SetGlobalVectorArray(_idCapB, _capB);
                VRCShader.SetGlobalVectorArray(_idCapCol, _capCol);
                VRCShader.SetGlobalVectorArray(_idFootLH, _footLH);
                VRCShader.SetGlobalVectorArray(_idFootLT, _footLT);
                VRCShader.SetGlobalVectorArray(_idFootRH, _footRH);
                VRCShader.SetGlobalVectorArray(_idFootRT, _footRT);
            }
            else
            {
                VRCShader.SetGlobalFloat(_idCapCount, 0f);
            }
        }
    }
}
#endif
