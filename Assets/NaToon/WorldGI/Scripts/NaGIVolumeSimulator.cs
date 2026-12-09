using System.Collections.Generic;
using UnityEngine;

namespace NaToon.WorldGI
{
    /// <summary>
    /// Authentic VRC Light Volumes v3 Wire-Format Simulator (Phase 1 / Local Preview & Bakery Bridge).
    /// Populates the exact _UdonLightVolume* and _UdonPointLightVolume* shader uniforms consumed by
    /// VRC Light Volumes v3 (LightVolumes.cginc) so NaToon's 3D spatially-layered GI & 128-light path
    /// can be previewed and verified live in Unity without needing to wait for an offline Bakery bake!
    /// When running inside a real VRChat World with REDSIM's LightVolumeManager, simply disable this simulator.
    /// </summary>
    [ExecuteAlways]
    public class NaGIVolumeSimulator : MonoBehaviour
    {
        [Header("Simulated 3D Room Volume Bounds")]
        public Vector3 volumeCenter = new Vector3(0f, 1.4f, 0f);
        public Vector3 volumeSize = new Vector3(6.0f, 3.2f, 6.0f);
        public int gridResolution = 12;

        [Header("Simulated Bakery 3D Bounce Palette (Linear Room Gradient)")]
        public Color leftWallBounce   = new Color(0.95f, 0.22f, 0.28f, 1f); // +X viewer-left red wall
        public Color rightWallBounce  = new Color(0.18f, 0.78f, 1.00f, 1f); // -X viewer-right cyan wall
        public Color floorBounce      = new Color(0.30f, 0.34f, 0.42f, 1f);
        public Color ceilingBounce    = new Color(0.70f, 0.74f, 0.85f, 1f);
        [Range(0f, 2.5f)] public float volumeIntensity = 0.70f;

        [Header("Simulated VRCLV v3 Virtual Dynamic Point Lights (Zero ForwardAdd Cost!)")]
        public List<Light> virtualPointLights = new List<Light>();

        private Texture3D _atlasTex3D;
        private bool _dirty = true;

        private readonly Matrix4x4[] _invMatrices = new Matrix4x4[32];
        private readonly Vector4[]   _rotations   = new Vector4[64];
        private readonly Vector4[]   _edgeSmooth  = new Vector4[32];
        private readonly Vector4[]   _uvwScales   = new Vector4[96];
        private readonly Vector4[]   _volColors   = new Vector4[32];

        private readonly Vector4[] _ptPos    = new Vector4[128];
        private readonly Vector4[] _ptColor  = new Vector4[128];
        private readonly Vector4[] _ptDir    = new Vector4[128];
        private readonly Vector4[] _ptExtra  = new Vector4[128];
        private readonly Vector4[] _ptCustom = new Vector4[128];

        private static bool IsEditorBusy()
        {
            #if UNITY_EDITOR
            return UnityEditor.EditorApplication.isCompiling || UnityEditor.EditorApplication.isUpdating;
            #else
            return false;
            #endif
        }

        private static TextureFormat SelectSupportedVolumeFormat()
        {
            if (SystemInfo.SupportsTextureFormat(TextureFormat.RGBAHalf)) return TextureFormat.RGBAHalf;
            if (SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat)) return TextureFormat.RGBAFloat;
            return TextureFormat.RGBA32;
        }

        private void OnEnable()
        {
            _dirty = true;
            if (!IsEditorBusy()) SyncNow();
        }

        private void OnValidate()
        {
            _dirty = true;
        }

        private void OnDisable()
        {
            ReleaseAtlasAndGlobals();
        }

        private void OnDestroy()
        {
            ReleaseAtlasAndGlobals();
        }

        private void ReleaseAtlasAndGlobals()
        {
            Shader.SetGlobalFloat("_UdonLightVolumeEnabled", 0f);
            Shader.SetGlobalFloat("_UdonPointLightVolumeCount", 0f);
            Shader.SetGlobalTexture("_UdonLightVolume", null);
            if (_atlasTex3D != null)
            {
                if (Application.isPlaying) Destroy(_atlasTex3D);
                else DestroyImmediate(_atlasTex3D);
                _atlasTex3D = null;
            }
        }

        private void Update()
        {
            if (!Application.isPlaying && IsEditorBusy()) return;
            SyncNow();
        }

        public void MarkDirty() => _dirty = true;

        public void SyncNow()
        {
            if (!Application.isPlaying && IsEditorBusy()) return;
            if (_dirty || _atlasTex3D == null)
            {
                Rebuild3DAtlas();
                _dirty = false;
            }
            if (_atlasTex3D == null) return;

            // Publish authentic VRC Light Volumes v3 uniforms (matches LightVolumes.cginc:118-245 verbatim!)
            Shader.SetGlobalFloat("_UdonLightVolumeEnabled", 1f);
            Shader.SetGlobalFloat("_UdonLightVolumeVersion", 3f);
            Shader.SetGlobalFloat("_UdonLightVolumeCount", 1f);
            Shader.SetGlobalFloat("_UdonLightVolumeAdditiveCount", 0f);
            Shader.SetGlobalFloat("_UdonLightVolumeAdditiveMaxOverdraw", 8f);
            Shader.SetGlobalFloat("_UdonLightVolumeProbesBlend", 0f);
            Shader.SetGlobalFloat("_UdonLightVolumeSharpBounds", 1f);
            Shader.SetGlobalFloat("_UdonClusteringEnabled", 0f);
            Shader.SetGlobalFloat("_UdonLightBrightnessCutoff", 0.005f);

            Vector3 safeSize = Vector3.Max(volumeSize, new Vector3(0.1f, 0.1f, 0.1f));
            Matrix4x4 worldToLocal = Matrix4x4.TRS(volumeCenter, Quaternion.identity, safeSize).inverse;
            _invMatrices[0] = worldToLocal;
            _rotations[0]   = new Vector4(1, 0, 0, 0);
            _rotations[1]   = new Vector4(0, 1, 0, 0);
            _edgeSmooth[0]  = new Vector4(10f, 10f, 10f, 0f);

            // 3 stacked bands along Z axis of Texture3D (tex0=[0..1/3], tex1=[1/3..2/3], tex2=[2/3..1])
            float oneThird = 1f / 3f;
            float res = Mathf.Clamp(gridResolution, 4, 24);
            float halfTexelZ = 0.5f / (res * 3f);
            float bandScaleZ = oneThird - 2f * halfTexelZ;
            _uvwScales[0] = new Vector4(0f, 0f, 0f * oneThird + halfTexelZ, 1f);
            _uvwScales[1] = new Vector4(0f, 0f, 1f * oneThird + halfTexelZ, 1f);
            _uvwScales[2] = new Vector4(0f, 0f, 2f * oneThird + halfTexelZ, bandScaleZ);
            _volColors[0] = new Vector4(volumeIntensity, volumeIntensity, volumeIntensity, 0f);

            Shader.SetGlobalMatrixArray("_UdonLightVolumeInvWorldMatrix", _invMatrices);
            Shader.SetGlobalVectorArray("_UdonLightVolumeRotation", _rotations);
            Shader.SetGlobalVectorArray("_UdonLightVolumeInvLocalEdgeSmooth", _edgeSmooth);
            Shader.SetGlobalVectorArray("_UdonLightVolumeUvwScale", _uvwScales);
            Shader.SetGlobalVectorArray("_UdonLightVolumeColor", _volColors);
            Shader.SetGlobalTexture("_UdonLightVolume", _atlasTex3D);

            // Upload active virtual VRCLV v3 Point Lights (zero Unity ForwardAdd pass overhead!)
            int count = 0;
            if (virtualPointLights != null)
            {
                for (int i = 0; i < virtualPointLights.Count && count < 128; i++)
                {
                    Light l = virtualPointLights[i];
                    if (l == null || !l.gameObject.activeInHierarchy) continue;
                    Vector3 p = l.transform.position;
                    float range = Mathf.Max(l.range, 0.5f);
                    float sqSize = 0.12f; // Soft finite-radius source size (squared)
                    Color cLin = l.color.linear * (l.intensity * 1.15f);

                    _ptPos[count]    = new Vector4(p.x, p.y, p.z, sqSize);
                    _ptColor[count]  = new Vector4(cLin.r, cLin.g, cLin.b, 0f);
                    _ptDir[count]    = new Vector4(0f, 0f, 0f, 1f);
                    _ptExtra[count]  = Vector4.zero;
                    // X=0 parametric, Y=0 no shadow map (10000 disables normal bias? No: Y=0 means no shadowId, normal shading active!), Z=range^2, W=0
                    _ptCustom[count] = new Vector4(0f, 0f, range * range, 0f);
                    count++;
                }
            }
            Shader.SetGlobalFloat("_UdonPointLightVolumeCount", count);
            Shader.SetGlobalFloat("_UdonPointLightVolumeCubeCount", 0f);
            Shader.SetGlobalFloat("_UdonPointLightVolumeShadowCubeCount", 0f);
            Shader.SetGlobalFloat("_UdonPointLightVolumeShadowCount", 0f);
            if (count > 0)
            {
                Shader.SetGlobalVectorArray("_UdonPointLightVolumePosition", _ptPos);
                Shader.SetGlobalVectorArray("_UdonPointLightVolumeColor", _ptColor);
                Shader.SetGlobalVectorArray("_UdonPointLightVolumeDirection", _ptDir);
                Shader.SetGlobalVectorArray("_UdonPointLightVolumeExtraData", _ptExtra);
                Shader.SetGlobalVectorArray("_UdonPointLightVolumeCustomID", _ptCustom);
            }
        }

        private void Rebuild3DAtlas()
        {
            int n = Mathf.Clamp(gridResolution, 4, 24);
            if (_atlasTex3D != null)
            {
                if (Application.isPlaying) Destroy(_atlasTex3D);
                else DestroyImmediate(_atlasTex3D);
            }

            // Pack 3 bands along Z (total depth = 3 * n) matching LightVolumes.cginc LV_SampleLightVolumeTex:
            //   tex0 = (L0.r, L0.g, L0.b, L1r.z)
            //   tex1 = (L1r.x, L1g.x, L1b.x, L1g.z)
            //   tex2 = (L1r.y, L1g.y, L1b.y, L1b.z)
            _atlasTex3D = new Texture3D(n, n, n * 3, SelectSupportedVolumeFormat(), false)
            {
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
                hideFlags = HideFlags.HideAndDontSave
            };

            Color[] pixels = new Color[n * n * n * 3];
            Color cLeft  = leftWallBounce.linear;
            Color cRight = rightWallBounce.linear;
            Color cFloor = floorBounce.linear;
            Color cCeil  = ceilingBounce.linear;

            for (int z = 0; z < n; z++)
            {
                float fz = (z + 0.5f) / n; // 0..1
                for (int y = 0; y < n; y++)
                {
                    float fy = (y + 0.5f) / n; // 0=floor, 1=ceiling
                    for (int x = 0; x < n; x++)
                    {
                        float fx = (x + 0.5f) / n; // 0=-X (right wall in viewer), 1=+X (left wall in viewer)

                        // Spatial proximity weights to each colored wall + vertical floor/ceiling gradient
                        float wLeft  = Mathf.Pow(fx, 1.6f);        // Strong near +X wall
                        float wRight = Mathf.Pow(1f - fx, 1.6f);   // Strong near -X wall
                        float wFloor = Mathf.Pow(1f - fy, 1.4f);   // Strong near floor
                        float wCeil  = Mathf.Pow(fy, 1.4f);        // Strong near ceiling

                        // Ambient L0 varies smoothly in 3D across the room (feet vs head, left vs right!)
                        Vector3 L0 = new Vector3(
                            cLeft.r * wLeft + cRight.r * wRight + cFloor.r * wFloor * 0.55f + cCeil.r * wCeil * 0.55f,
                            cLeft.g * wLeft + cRight.g * wRight + cFloor.g * wFloor * 0.55f + cCeil.g * wCeil * 0.55f,
                            cLeft.b * wLeft + cRight.b * wRight + cFloor.b * wFloor * 0.55f + cCeil.b * wCeil * 0.55f
                        ) * 0.72f;

                        // Directional L1 vectors point toward each colored wall (+X for leftWall, -X for rightWall, +Y ceil, -Y floor)
                        Vector3 L1r = new Vector3(cLeft.r * wLeft - cRight.r * wRight, cCeil.r * wCeil - cFloor.r * wFloor, (0.5f - fz) * 0.15f) * 0.95f;
                        Vector3 L1g = new Vector3(cLeft.g * wLeft - cRight.g * wRight, cCeil.g * wCeil - cFloor.g * wFloor, (0.5f - fz) * 0.15f) * 0.95f;
                        Vector3 L1b = new Vector3(cLeft.b * wLeft - cRight.b * wRight, cCeil.b * wCeil - cFloor.b * wFloor, (0.5f - fz) * 0.15f) * 0.95f;

                        int idx0 = x + y * n + (z + 0 * n) * n * n;
                        int idx1 = x + y * n + (z + 1 * n) * n * n;
                        int idx2 = x + y * n + (z + 2 * n) * n * n;

                        pixels[idx0] = new Color(L0.x,  L0.y,  L0.z,  L1r.z);
                        pixels[idx1] = new Color(L1r.x, L1g.x, L1b.x, L1g.z);
                        pixels[idx2] = new Color(L1r.y, L1g.y, L1b.y, L1b.z);
                    }
                }
            }

            _atlasTex3D.SetPixels(pixels);
            _atlasTex3D.Apply(false, false);
        }
    }
}
