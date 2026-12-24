#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace lilToon
{
    internal enum NaToonMaterialEligibility
    {
        AlreadyNaToon,
        FakeShadow,
        UnsupportedSpecial,
        ConvertibleLilToon,
        NonLilToon
    }

    internal enum NaToonPathSlotStatus
    {
        Available,
        OwnedBySameSource,
        OccupiedByOther
    }

    /// <summary>
    /// Single source of truth for material conversion eligibility, disk-slot ownership,
    /// and proven source-to-clone indexing shared by NaToonAvatarTool and NaToonAnimationRemapper.
    /// Never guesses across untagged legacy filenames or overwrites unowned non-NaToon assets.
    /// </summary>
    internal static class NaToonMaterialOwnership
    {
        internal static NaToonMaterialEligibility ClassifySourceMaterial(Material mat)
        {
            if (mat == null || mat.shader == null) return NaToonMaterialEligibility.NonLilToon;
            string shaderName = mat.shader.name ?? "";
            if (shaderName.Contains("NaToon")) return NaToonMaterialEligibility.AlreadyNaToon;
            if (NaToonAvatarTool.IsLilToonFakeShadowMaterial(mat)) return NaToonMaterialEligibility.FakeShadow;
            if (NaToonAvatarTool.IsUnsupportedSpecialLilToonShader(mat.shader)) return NaToonMaterialEligibility.UnsupportedSpecial;
            if (shaderName.Contains("lilToon")) return NaToonMaterialEligibility.ConvertibleLilToon;
            return NaToonMaterialEligibility.NonLilToon;
        }

        internal static bool IsOwnedNaToonCloneForSource(Material diskMat, string srcKey, string expectedSuffix)
        {
            if (diskMat == null || diskMat.shader == null || string.IsNullOrEmpty(srcKey)) return false;

            string diskKey = diskMat.GetTag(NaToonAvatarTool.SourceGuidTagKey, false, "");
            if (string.IsNullOrEmpty(diskKey) || !string.Equals(diskKey, srcKey, StringComparison.OrdinalIgnoreCase))
                return false;

            if (string.Equals(expectedSuffix, "_DisabledForNaToon", StringComparison.OrdinalIgnoreCase))
                return NaToonAvatarTool.IsLilToonFakeShadowMaterial(diskMat);

            return diskMat.shader.name != null && diskMat.shader.name.Contains("NaToon");
        }

        // Old conversions could leave a lilToon variant bound to a chain of failed copies.
        // Follow only verified copy links, never the actual parent or a name-only match.
        internal static Material VariantOrigin(Material input)
        {
            if (!input.isVariant) return input;
            var current = input;
            var visited = new HashSet<Material>();
            while (current.name.EndsWith("_NaToon", StringComparison.OrdinalIgnoreCase))
            {
                if (!visited.Add(current)) return input;
                var source = NaToonAvatarTool.FindOriginalMaterial(current);
                if (source == null || !source.isVariant || source.parent != current.parent ||
                    ExtractTrailingHexTag(current.name) != NaToonAvatarTool.ComputeShortSourceTag(source, source.name))
                    break;
                current = source;
            }
            return current;
        }

        internal static NaToonPathSlotStatus InspectMaterialOutputSlot(
            string candidatePath,
            Material srcMat,
            string srcPath,
            string srcKey,
            string expectedSuffix,
            HashSet<string> usedAssetPaths)
        {
            if (string.IsNullOrEmpty(candidatePath)) return NaToonPathSlotStatus.OccupiedByOther;
            if (usedAssetPaths != null && usedAssetPaths.Contains(candidatePath))
                return NaToonPathSlotStatus.OccupiedByOther;
            if (!string.IsNullOrEmpty(srcPath) && string.Equals(candidatePath, srcPath, StringComparison.OrdinalIgnoreCase))
                return NaToonPathSlotStatus.OccupiedByOther;

            UnityEngine.Object existingObj = AssetDatabase.LoadMainAssetAtPath(candidatePath);
            if (existingObj == null) return NaToonPathSlotStatus.Available;

            Material diskMat = existingObj as Material;
            if (diskMat != null && diskMat != srcMat && IsOwnedNaToonCloneForSource(diskMat, srcKey, expectedSuffix))
                return NaToonPathSlotStatus.OwnedBySameSource;

            // Any other asset on disk (including a reverted stock lilToon material, another shader,
            // an untagged legacy clone, or a different source's clone) MUST be treated as occupied!
            return NaToonPathSlotStatus.OccupiedByOther;
        }

        internal static bool IsHexString(string s)
        {
            if (string.IsNullOrEmpty(s)) return false;
            for (int i = 0; i < s.Length; i++)
            {
                char c = s[i];
                bool hex = (c >= '0' && c <= '9') || (c >= 'a' && c <= 'f') || (c >= 'A' && c <= 'F');
                if (!hex) return false;
            }
            return true;
        }

        internal static string ExtractTrailingHexTag(string stemOrName)
        {
            if (string.IsNullOrEmpty(stemOrName)) return "";
            string stem = stemOrName.EndsWith("_NaToon", StringComparison.OrdinalIgnoreCase)
                ? stemOrName.Substring(0, stemOrName.Length - "_NaToon".Length)
                : stemOrName;

            int lastUs = stem.LastIndexOf('_');
            if (lastUs > 0 && lastUs < stem.Length - 1)
            {
                string afterUs = stem.Substring(lastUs + 1);
                if (afterUs.Length < 8 && int.TryParse(afterUs, out _)) stem = stem.Substring(0, lastUs);
            }

            if (stem.Length > 9 && stem[stem.Length - 9] == '_')
            {
                string maybeHex = stem.Substring(stem.Length - 8);
                if (IsHexString(maybeHex)) return maybeHex;
            }
            return "";
        }
    }

    /// <summary>
    /// Proven index of existing NaToon materials on an avatar hierarchy and its output folder.
    /// Matches ONLY by explicit NaToonSourceGuid tag or verified 8-hex source tag (zero clean-name guessing).
    /// </summary>
    internal sealed class NaToonMaterialIndex
    {
        public readonly Dictionary<string, Material> BySourceKey = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        public readonly Dictionary<string, Material> ByShortTag = new Dictionary<string, Material>(StringComparer.OrdinalIgnoreCase);
        public readonly HashSet<string> UsedAssetPaths;

        public NaToonMaterialIndex(HashSet<string> sharedUsedPaths = null)
        {
            UsedAssetPaths = sharedUsedPaths ?? new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        }

        public void IndexAvatarAndFolder(GameObject root, string folder)
        {
            if (root != null)
            {
                foreach (var r in root.GetComponentsInChildren<Renderer>(true))
                {
                    if (r == null) continue;
                    foreach (var sm in r.sharedMaterials) IndexMaterial(sm);
                }
            }

            if (!string.IsNullOrEmpty(folder) && AssetDatabase.IsValidFolder(folder))
            {
                foreach (string guid in AssetDatabase.FindAssets("t:Material", new[] { folder }))
                {
                    string mp = AssetDatabase.GUIDToAssetPath(guid);
                    if (!string.IsNullOrEmpty(mp)) IndexMaterial(AssetDatabase.LoadAssetAtPath<Material>(mp));
                }
            }
        }

        public void IndexMaterial(Material m)
        {
            if (m == null || m.shader == null || !m.shader.name.Contains("NaToon")) return;

            string p = AssetDatabase.GetAssetPath(m)?.Replace('\\', '/') ?? "";
            if (!string.IsNullOrEmpty(p)) UsedAssetPaths.Add(p);

            string taggedKey = m.GetTag(NaToonAvatarTool.SourceGuidTagKey, false, "");
            if (!string.IsNullOrEmpty(taggedKey) && !BySourceKey.ContainsKey(taggedKey))
            {
                BySourceKey[taggedKey] = m;
            }
            string repairInput = m.GetTag(NaToonAvatarTool.RepairInputTagKey, false, "");
            if (!string.IsNullOrEmpty(repairInput) && !BySourceKey.ContainsKey(repairInput))
                BySourceKey[repairInput] = m;

            string stem = !string.IsNullOrEmpty(p) ? Path.GetFileNameWithoutExtension(p) : m.name;
            if (!string.IsNullOrEmpty(stem) && stem.EndsWith("_NaToon", StringComparison.OrdinalIgnoreCase))
            {
                string hexTag = NaToonMaterialOwnership.ExtractTrailingHexTag(stem);
                if (!string.IsNullOrEmpty(hexTag) && !ByShortTag.ContainsKey(hexTag))
                {
                    ByShortTag[hexTag] = m;
                }
            }
        }

        public bool TryFindProvenMatch(Material stockMat, out Material match)
        {
            match = null;
            if (stockMat == null) return false;

            string sKey = NaToonAvatarTool.ComputeSourceAssetKey(stockMat);
            if (!string.IsNullOrEmpty(sKey) && BySourceKey.TryGetValue(sKey, out Material byKey) && byKey != null)
            {
                match = byKey;
                return true;
            }

            string sTag = NaToonAvatarTool.ComputeShortSourceTag(stockMat, stockMat.name);
            if (!string.IsNullOrEmpty(sTag) && ByShortTag.TryGetValue(sTag, out Material byTag) && byTag != null)
            {
                string candKey = byTag.GetTag(NaToonAvatarTool.SourceGuidTagKey, false, "");
                bool conflictsWithExplicitKey = !string.IsNullOrEmpty(candKey)
                                             && !string.IsNullOrEmpty(sKey)
                                             && !string.Equals(candKey, sKey, StringComparison.OrdinalIgnoreCase);
                if (!conflictsWithExplicitKey)
                {
                    match = byTag;
                    return true;
                }
            }

            return false;
        }
    }
}
#endif
