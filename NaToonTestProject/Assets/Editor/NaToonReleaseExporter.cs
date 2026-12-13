#if UNITY_EDITOR
using System;
using System.IO;
using System.IO.Compression;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEngine;

namespace lilToon
{
    /// <summary>
    /// Dev-project-only clean release exporter for NaToon.
    /// Runs a pre-export hygiene scan on Assets/NaToon/ + shader compile verification,
    /// then exports BOTH Release/NaToon_v5.0.0.unitypackage AND Release/com.natoon.shader-5.0.0.zip (with root package.json!).
    /// </summary>
    public static class NaToonReleaseExporter
    {
        public const string ReleaseVersion = "5.0.0";

        private static readonly Regex ForbiddenDevPattern = new Regex(
            @"\b(Salt_v1|Amatousagi|First3D|Amayo|NaToon_SaltMaterials|NaToonBenchmarkScenes|Genshin|StarRail|Endfield|Wuthering|WuWa|miHoYo|HoYoverse|Hypergryph|DanbaidongRP|Bangboo)\b|测试用/|原神|星铁|崩铁|终末地|鸣潮|绝区零",
            RegexOptions.Compiled | RegexOptions.IgnoreCase);

        [MenuItem("NaToon/发布工具/导出干净的 NaToon_v5.0.0 发布包 (.unitypackage + VPM .zip)", false, 200)]
        public static void ExportCleanUnityPackageInteractive()
        {
            string outPkgPath, outZipPath;
            bool ok = ExportCleanReleaseArtifacts(out outPkgPath, out outZipPath);
            if (ok)
            {
                EditorUtility.DisplayDialog(
                    "NaToon 发布包导出成功",
                    $"已通过净度自检与 16/16 Shader 编译验证，并导出至：\n• {outPkgPath}\n• {outZipPath}（已校验根目录含 package.json）",
                    "打开目录");
                EditorUtility.RevealInFinder(outPkgPath);
            }
            else
            {
                EditorUtility.DisplayDialog(
                    "NaToon 发布包导出中止",
                    "发布前自检未通过，请查看 Unity Console 详情。",
                    "确定");
            }
        }

        public static void ExportCleanUnityPackageBatch()
        {
            string outPkgPath, outZipPath;
            bool ok = ExportCleanReleaseArtifacts(out outPkgPath, out outZipPath);
            if (!ok)
            {
                EditorApplication.Exit(1);
            }
        }

        public static bool ExportCleanUnityPackage(out string outPath)
        {
            string unusedZip;
            return ExportCleanReleaseArtifacts(out outPath, out unusedZip);
        }

        public static bool ExportCleanReleaseArtifacts(out string outPkgPath, out string outZipPath)
        {
            string projRoot = Directory.GetParent(Application.dataPath)?.FullName ?? Application.dataPath;
            string repoRoot = Directory.GetParent(projRoot)?.FullName ?? projRoot;
            string releaseDir = Path.Combine(repoRoot, "Release");
            Directory.CreateDirectory(releaseDir);
            outPkgPath = Path.Combine(releaseDir, $"NaToon_v{ReleaseVersion}.unitypackage");
            outZipPath = Path.Combine(releaseDir, $"com.natoon.shader-{ReleaseVersion}.zip");

            // 1. Hygiene scan on Assets/NaToon and Release/vpm/package.json
            string naToonAbs = Path.Combine(Application.dataPath, "NaToon");
            if (!Directory.Exists(naToonAbs))
            {
                Debug.LogError("[NaToon-Release] Assets/NaToon directory not found!");
                return false;
            }

            string vpmPackageJson = Path.Combine(releaseDir, "vpm", "package.json");
            if (!File.Exists(vpmPackageJson))
            {
                Debug.LogError($"[NaToon-Release] Missing required VPM manifest: {vpmPackageJson}");
                return false;
            }

            foreach (string file in Directory.GetFiles(naToonAbs, "*.*", SearchOption.AllDirectories))
            {
                string ext = Path.GetExtension(file).ToLowerInvariant();
                if (ext != ".cs" && ext != ".hlsl" && ext != ".cginc" && ext != ".lilblock" &&
                    ext != ".lilcontainer" && ext != ".shader" && ext != ".md" && ext != ".asmdef" && ext != ".json")
                {
                    continue;
                }
                string content = File.ReadAllText(file);
                Match m = ForbiddenDevPattern.Match(content);
                if (m.Success)
                {
                    Debug.LogError($"[NaToon-Release] Hygiene check FAILED: found forbidden dev token '{m.Value}' in {file}");
                    return false;
                }
            }

            {
                string vpmContent = File.ReadAllText(vpmPackageJson);
                if (!Regex.IsMatch(vpmContent, @"""version""\s*:\s*""" + Regex.Escape(ReleaseVersion) + @""""))
                {
                    Debug.LogError("[NaToon-Release] VPM version does not match exporter.");
                    return false;
                }
                Match m = ForbiddenDevPattern.Match(vpmContent);
                if (m.Success)
                {
                    Debug.LogError($"[NaToon-Release] Hygiene check FAILED in package.json: '{m.Value}'");
                    return false;
                }
            }

            // 2. Shader compilation check
            int errors, warnings;
            int total = NaToonAvatarTool.VerifyNaToonShaders(out errors, out warnings);
            if (total != 16 || errors > 0 || warnings > 0)
            {
                Debug.LogError($"[NaToon-Release] Shader check FAILED: {total} shaders checked, errors={errors}, warnings={warnings}");
                return false;
            }

            // 3. Export strictly Assets/NaToon -> .unitypackage
            AssetDatabase.ExportPackage(
                new[] { "Assets/NaToon" },
                outPkgPath,
                ExportPackageOptions.Recurse);

            long pkgBytes = File.Exists(outPkgPath) ? new FileInfo(outPkgPath).Length : 0;
            if (pkgBytes <= 0)
            {
                Debug.LogError($"[NaToon-Release] Failed to write non-empty .unitypackage at {outPkgPath}");
                return false;
            }

            // 4. Build valid VPM ZIP with root package.json + all Assets/NaToon files & .meta
            if (File.Exists(outZipPath)) File.Delete(outZipPath);
            int zipEntryCount = 0;
            using (var fs = new FileStream(outZipPath, FileMode.Create, FileAccess.ReadWrite, FileShare.None))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Create, leaveOpen: false))
            {
                AddFileToZip(archive, vpmPackageJson, "package.json");
                zipEntryCount++;

                string rootNorm = naToonAbs.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
                foreach (string file in Directory.GetFiles(naToonAbs, "*.*", SearchOption.AllDirectories))
                {
                    string fileName = Path.GetFileName(file);
                    if (string.Equals(fileName, ".DS_Store", StringComparison.OrdinalIgnoreCase) ||
                        string.Equals(fileName, "Thumbs.db", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    string rel = file.Substring(rootNorm.Length).Replace('\\', '/');
                    AddFileToZip(archive, file, rel);
                    zipEntryCount++;
                }
            }

            // 5. Read-back verification of VPM ZIP structure
            bool hasRootPackageJson = false;
            int verifiedEntries = 0;
            using (var fs = new FileStream(outZipPath, FileMode.Open, FileAccess.Read, FileShare.Read))
            using (var archive = new ZipArchive(fs, ZipArchiveMode.Read))
            {
                verifiedEntries = archive.Entries.Count;
                hasRootPackageJson = archive.GetEntry("package.json") != null;
            }

            long zipBytes = File.Exists(outZipPath) ? new FileInfo(outZipPath).Length : 0;
            if (!hasRootPackageJson || zipBytes <= 0 || verifiedEntries < 50)
            {
                Debug.LogError($"[NaToon-Release] VPM ZIP verification FAILED: hasRootPackageJson={hasRootPackageJson}, entries={verifiedEntries}, bytes={zipBytes}");
                return false;
            }

            Debug.Log($"[NaToon-Release] SUCCESS: Exported clean package ({pkgBytes / 1024.0:F1} KB) -> {outPkgPath}");
            Debug.Log($"[NaToon-Release] SUCCESS: Exported verified VPM ZIP ({zipBytes / 1024.0:F1} KB, {verifiedEntries} entries, root package.json=TRUE) -> {outZipPath}");
            return true;
        }

        private static void AddFileToZip(ZipArchive archive, string absFilePath, string entryPath)
        {
            var entry = archive.CreateEntry(entryPath, System.IO.Compression.CompressionLevel.Optimal);
            using (var src = File.OpenRead(absFilePath))
            using (var dst = entry.Open())
            {
                src.CopyTo(dst);
            }
        }
    }
}
#endif
