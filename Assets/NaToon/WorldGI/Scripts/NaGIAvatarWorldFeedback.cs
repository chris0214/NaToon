using System.Collections.Generic;
using UnityEngine;

namespace NaToon.WorldGI
{
    /// <summary>
    /// NaGI Avatar -> World Reverse Interaction Feeder (v2.1 — Oriented Dual-Foot Contact AO).
    /// Publishes per-avatar Left & Right shoe sole segments (Heel -> Toe) plus soft torso capsule
    /// via VRChat Udon-legal _UdonNaGI_* global arrays so floors render natural sneaker-shaped contact
    /// shadows (lifting cleanly when a foot leaves the ground) with ZERO artificial round blob or halo ring!
    /// </summary>
    [ExecuteAlways]
    public class NaGIAvatarWorldFeedback : MonoBehaviour
    {
        [System.Serializable]
        public class TrackedAvatarEntry
        {
            public GameObject avatarRoot;
            public Color bounceColor = new Color(0.70f, 0.88f, 1.0f, 0.35f);
            [Range(0.02f, 0.14f)] public float shoeHalfWidth = 0.052f;
            [Range(0.08f, 0.32f)] public float shoeLength = 0.165f;
            [Range(-0.12f, 0.12f)] public float shoeForwardOffset = -0.008f;
            [Range(-0.06f, 0.06f)] public float shoeLateralOffset = 0.008f;
            [Range(0.10f, 0.50f)] public float bodyRadius = 0.20f;
        }

        public List<TrackedAvatarEntry> trackedAvatars = new List<TrackedAvatarEntry>();
        [Range(0f, 1.5f)] public float contactAOStrength = 0.78f;
        [Range(0.35f, 2.5f)] public float footShadowSoftness = 1.0f;
        [Range(0f, 1.0f)] public float wallBounceStrength = 0.30f;
        [Range(0.4f, 2.0f)] public float bounceReachMeters = 1.10f;

        private readonly Vector4[] _capA   = new Vector4[8];
        private readonly Vector4[] _capB   = new Vector4[8];
        private readonly Vector4[] _capCol = new Vector4[8];
        private readonly Vector4[] _footLH = new Vector4[8];
        private readonly Vector4[] _footLT = new Vector4[8];
        private readonly Vector4[] _footRH = new Vector4[8];
        private readonly Vector4[] _footRT = new Vector4[8];

        private static readonly int IdCapCount  = Shader.PropertyToID("_UdonNaGI_CapsuleCount");
        private static readonly int IdCapAO     = Shader.PropertyToID("_UdonNaGI_CapsuleAOStrength");
        private static readonly int IdFootSoft  = Shader.PropertyToID("_UdonNaGI_FootSoftness");
        private static readonly int IdCapA      = Shader.PropertyToID("_UdonNaGI_CapsuleA");
        private static readonly int IdCapB      = Shader.PropertyToID("_UdonNaGI_CapsuleB");
        private static readonly int IdCapColor  = Shader.PropertyToID("_UdonNaGI_CapsuleColor");
        private static readonly int IdFootLH    = Shader.PropertyToID("_UdonNaGI_FootL_Heel");
        private static readonly int IdFootLT    = Shader.PropertyToID("_UdonNaGI_FootL_Toe");
        private static readonly int IdFootRH    = Shader.PropertyToID("_UdonNaGI_FootR_Heel");
        private static readonly int IdFootRT    = Shader.PropertyToID("_UdonNaGI_FootR_Toe");

        private void OnEnable() => SyncNow();

        private void OnDisable()
        {
            Shader.SetGlobalFloat(IdCapCount, 0f);
        }

        private void LateUpdate() => SyncNow();

        public void SyncNow()
        {
            int count = 0;
            if (trackedAvatars != null)
            {
                for (int i = 0; i < trackedAvatars.Count && count < 8; i++)
                {
                    var entry = trackedAvatars[i];
                    if (entry == null || entry.avatarRoot == null || !entry.avatarRoot.activeInHierarchy) continue;

                    GetAvatarGeometry(entry.avatarRoot, entry.shoeLength, entry.shoeForwardOffset, entry.shoeLateralOffset,
                        out Vector3 hipsPos, out Vector3 headPos,
                        out Vector3 lh, out Vector3 lt,
                        out Vector3 rh, out Vector3 rt);

                    float sw = Mathf.Max(entry.shoeHalfWidth, 0.03f);
                    _capA[count]   = new Vector4(hipsPos.x, hipsPos.y, hipsPos.z, Mathf.Max(entry.bodyRadius, 0.08f));
                    _capB[count]   = new Vector4(headPos.x, headPos.y, headPos.z, Mathf.Max(bounceReachMeters, 0.35f));

                    Color lin = entry.bounceColor.linear;
                    _capCol[count] = new Vector4(lin.r, lin.g, lin.b, entry.bounceColor.a * wallBounceStrength);

                    _footLH[count] = new Vector4(lh.x, lh.y, lh.z, sw);
                    _footLT[count] = new Vector4(lt.x, lt.y, lt.z, sw);
                    _footRH[count] = new Vector4(rh.x, rh.y, rh.z, sw);
                    _footRT[count] = new Vector4(rt.x, rt.y, rt.z, sw);
                    count++;
                }
            }

            Shader.SetGlobalFloat(IdCapCount, count);
            Shader.SetGlobalFloat(IdCapAO, contactAOStrength);
            Shader.SetGlobalFloat(IdFootSoft, Mathf.Max(footShadowSoftness, 0.25f));
            if (count > 0)
            {
                Shader.SetGlobalVectorArray(IdCapA, _capA);
                Shader.SetGlobalVectorArray(IdCapB, _capB);
                Shader.SetGlobalVectorArray(IdCapColor, _capCol);
                Shader.SetGlobalVectorArray(IdFootLH, _footLH);
                Shader.SetGlobalVectorArray(IdFootLT, _footLT);
                Shader.SetGlobalVectorArray(IdFootRH, _footRH);
                Shader.SetGlobalVectorArray(IdFootRT, _footRT);
            }
        }

        private static void GetAvatarGeometry(
            GameObject root, float shoeLength, float forwardOffset, float lateralOffset,
            out Vector3 hipsPos, out Vector3 headPos,
            out Vector3 leftHeel, out Vector3 leftToe,
            out Vector3 rightHeel, out Vector3 rightToe)
        {
            Transform tr = root.transform;
            Vector3 basePos = tr.position;
            Vector3 fwd = new Vector3(tr.forward.x, 0f, tr.forward.z);
            fwd = fwd.sqrMagnitude > 1e-4f ? fwd.normalized : Vector3.forward;
            Vector3 right = Vector3.Cross(Vector3.up, fwd).normalized;

            hipsPos = basePos + Vector3.up * 0.65f;
            headPos = basePos + Vector3.up * 1.15f;

            // Default symmetric sneakers fallback
            float halfLen = shoeLength * 0.5f;
            float standSpan = 0.09f + lateralOffset;
            leftHeel  = basePos - right * standSpan + fwd * (-halfLen * 0.65f + forwardOffset) + Vector3.up * 0.008f;
            leftToe   = basePos - right * standSpan + fwd * ( halfLen * 1.15f + forwardOffset) + Vector3.up * 0.008f;
            rightHeel = basePos + right * standSpan + fwd * (-halfLen * 0.65f + forwardOffset) + Vector3.up * 0.008f;
            rightToe  = basePos + right * standSpan + fwd * ( halfLen * 1.15f + forwardOffset) + Vector3.up * 0.008f;

            Animator anim = root.GetComponentInChildren<Animator>(true);
            if (anim != null && anim.isHuman)
            {
                Transform hips = anim.GetBoneTransform(HumanBodyBones.Hips);
                Transform head = anim.GetBoneTransform(HumanBodyBones.Head);
                if (hips != null) hipsPos = hips.position;
                if (head != null) headPos = head.position;

                Transform lFoot = anim.GetBoneTransform(HumanBodyBones.LeftFoot);
                Transform rFoot = anim.GetBoneTransform(HumanBodyBones.RightFoot);
                Transform lToe  = anim.GetBoneTransform(HumanBodyBones.LeftToes);
                Transform rToe  = anim.GetBoneTransform(HumanBodyBones.RightToes);

                // Compute exact outward lateral direction directly from inter-foot axis (100% coordinate-handedness safe!)
                Vector3 lOut = -right;
                Vector3 rOut =  right;
                if (lFoot != null && rFoot != null)
                {
                    Vector3 span = lFoot.position - rFoot.position;
                    span.y = 0f;
                    if (span.sqrMagnitude > 1e-5f)
                    {
                        lOut = span.normalized;
                        rOut = -lOut;
                    }
                }

                ExtractShoeSegment(lFoot, lToe, fwd, lOut, basePos.y, shoeLength, forwardOffset, lateralOffset, ref leftHeel,  ref leftToe);
                ExtractShoeSegment(rFoot, rToe, fwd, rOut, basePos.y, shoeLength, forwardOffset, lateralOffset, ref rightHeel, ref rightToe);
            }
        }

        private static void ExtractShoeSegment(
            Transform footBone, Transform toeBone, Vector3 fallbackFwd, Vector3 outwardXZ,
            float floorY, float shoeLength, float forwardOffset, float lateralOffset,
            ref Vector3 heel, ref Vector3 toe)
        {
            if (footBone == null) return;
            Vector3 ankle = footBone.position;
            Vector3 dirXZ;
            if (toeBone != null)
            {
                Vector3 d = toeBone.position - ankle;
                d.y = 0f;
                dirXZ = d.sqrMagnitude > 1e-5f ? d.normalized : fallbackFwd;
            }
            else
            {
                dirXZ = fallbackFwd;
            }

            // Use toeBone + ankle height so standing sneaker sole rests right at floor contact (~5mm)
            // while lifting a foot off the ground smoothly raises soleY and fades the shadow!
            float boneRefY = toeBone != null
                ? Mathf.Min(ankle.y - 0.055f, toeBone.position.y - 0.020f)
                : (ankle.y - 0.075f);
            float soleY = Mathf.Max(boneRefY, floorY + 0.005f);
            Vector3 heelBase = new Vector3(ankle.x, soleY, ankle.z) + dirXZ * forwardOffset + outwardXZ * lateralOffset;
            heel = heelBase - dirXZ * (shoeLength * 0.24f);
            toe  = heelBase + dirXZ * (shoeLength * 0.76f);
        }
    }
}
