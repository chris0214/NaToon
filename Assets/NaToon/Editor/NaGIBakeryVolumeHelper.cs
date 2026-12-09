#if UNITY_EDITOR
using System.IO;
using UnityEditor;
using UnityEngine;

namespace lilToon
{
    /// <summary>
    /// NaToon World GI Companion Tool for Bakery GPU Lightmapper + VRC Light Volumes v3.
    /// Reflection-safe: works cleanly whether or not Bakery / VRCLV / VRChat SDK are installed in the current project.
    /// </summary>
    public static class NaGIBakeryVolumeHelper
    {
        [MenuItem("NaToon/世界全局光/检查 Bakery 与 VRCLV 环境", false, 60)]
        public static void CheckEcosystemStatus()
        {
            bool hasBakery = System.Type.GetType("ftRenderLightmap, Assembly-CSharp-Editor") != null
                          || AssetDatabase.FindAssets("ftRenderLightmap t:Script").Length > 0;
            bool hasVRCLV  = AssetDatabase.FindAssets("LightVolumeManager t:Script").Length > 0;
            bool hasUdon   = AssetDatabase.FindAssets("UdonSharpBehaviour t:Script").Length > 0;

            string msg =
                $"【NaToon 世界实时全局光联动环境检查】\n\n" +
                $"• Bakery GPU Lightmapper：{(hasBakery ? "已安装" : "未安装（可选，仅在制作烘焙世界时需要）")}\n" +
                $"• VRC Light Volumes v3：{(hasVRCLV ? "已安装" : "未安装（可选，可通过 VCC / GitHub 导入 REDSIM VRC Light Volumes v3）")}\n" +
                $"• VRChat Worlds SDK / UdonSharp：{(hasUdon ? "已安装" : "未安装（普通角色工程无需安装；在世界工程导入 SDK3 后即可启用 Udon 联动）")}\n\n" +
                $"提示：\n" +
                $"1. 在你自己的 VRChat 世界工程中安装 Bakery + VRC Light Volumes v3 后，NaToon 角色无需任何配置即可原生逐像素读取 3D 体积光与 128 动态多光源；\n" +
                $"2. 可选在世界工程中通过 .unitypackage 导入至 Assets/，并将 Assets/NaToon/WorldGI/UdonSharp/NaGIWorldManager_Udon.cs 挂进世界，搭配 Shader「NaToon/World/NaGI ProbeToSH (CustomRenderTexture)」驱动双缓冲 CRT，即可开启实时画面反弹 + 角色双脚接触软影。";

            EditorUtility.DisplayDialog("NaToon 世界全局光环境检查", msg, "知道了");
            Debug.Log("[NaGI-Check]\n" + msg);
        }

        [MenuItem("NaToon/世界全局光/提纯 Bakery L0 体积贴图 (_Volume0)", false, 61)]
        public static void PurifySelectedBakeryL0Texture3D()
        {
            Texture3D src = Selection.activeObject as Texture3D;
            if (src == null)
            {
                EditorUtility.DisplayDialog("NaGI Bakery 后处理", "请先在 Project 窗口选中一张原生 Bakery 生成的单通道 L0 体积贴图（如 _Volume0）。\n\n注意：不要对 VRC Light Volumes v3 多岛 3D Atlas 或含方向项的 _Volume1/_Volume2 执行本操作。", "确定");
                return;
            }

            string srcPath = AssetDatabase.GetAssetPath(src)?.Replace('\\', '/') ?? "";
            if (string.IsNullOrEmpty(srcPath) || !srcPath.StartsWith("Assets/", System.StringComparison.OrdinalIgnoreCase))
            {
                EditorUtility.DisplayDialog("NaGI Bakery 后处理已中止", "所选 Texture3D 不是位于 Assets/ 目录下的可写项目资产（可能是内置/内存贴图或只读 Packages 资产），请先将其复制到 Assets/ 内再重试。", "确定");
                return;
            }

            string errMsg;
            Texture3D dst = PurifySingleBandBakeryL0Texture3D(src, out errMsg);
            if (dst == null)
            {
                EditorUtility.DisplayDialog("NaGI Bakery 后处理已中止", errMsg, "确定");
                return;
            }

            string srcDir = Path.GetDirectoryName(srcPath)?.Replace('\\', '/');
            if (string.IsNullOrEmpty(srcDir)) srcDir = "Assets";
            string rawDstPath = $"{srcDir}/{Path.GetFileNameWithoutExtension(srcPath)}_NaAnime.asset";
            string dstPath = AssetDatabase.GenerateUniqueAssetPath(rawDstPath);
            AssetDatabase.CreateAsset(dst, dstPath);
            AssetDatabase.SaveAssets();
            Selection.activeObject = dst;
            Debug.Log("[NaGI-Bakery] Created anime-purified L0 Texture3D volume: " + dstPath);
        }

        /// <summary>
        /// Safely purifies a single-band raw Bakery L0 Texture3D (_Volume0).
        /// Strictly rejects any Texture3D containing negative voxel values (e.g. L1 directional SH bands or
        /// VRC Light Volumes v3 multi-island 3D atlases) so directional lighting data is never clamped or corrupted!
        /// </summary>
        public static Texture3D PurifySingleBandBakeryL0Texture3D(Texture3D src, out string errorMessage)
        {
            errorMessage = "";
            if (src == null)
            {
                errorMessage = "未提供有效的 Texture3D 资产。";
                return null;
            }
            if (!src.isReadable)
            {
                errorMessage = "该 Texture3D 未开启 Read/Write，请先在 Inspector 勾选 Read/Write Enabled 后重试。";
                return null;
            }

            string lowerName = src.name.ToLowerInvariant();
            if (lowerName.Contains("volume1") || lowerName.Contains("volume2") ||
                lowerName.Contains("volume3") || lowerName.Contains("atlas") || lowerName.Contains("vrclv"))
            {
                errorMessage = $"检测到文件名「{src.name}」疑似为方向性 L1 体积贴图或 VRC Light Volumes 多岛 3D Atlas。\n\n本工具仅适用于原生 Bakery 单张 L0 贴图（_Volume0），已自动中止以防破坏方向 SH 数据。";
                return null;
            }

            int w = src.width, h = src.height, d = src.depth;
            Color[] pixels;
            try
            {
                pixels = src.GetPixels();
            }
            catch (UnityException ex)
            {
                errorMessage = $"无法读取 Texture3D 像素（格式「{src.format}」可能为压缩格式不支持 GetPixels）：{ex.Message}";
                return null;
            }

            // Safety guard: scan ALL voxels before modifying. Genuine L0 irradiance is strictly non-negative;
            // negative RGB values indicate L1 SH coefficients or a packed VRCLV v3 multi-island atlas!
            const float negativeTolerance = -0.005f;
            for (int i = 0; i < pixels.Length; i++)
            {
                Color c = pixels[i];
                if (c.r < negativeTolerance || c.g < negativeTolerance || c.b < negativeTolerance)
                {
                    errorMessage = $"检测到体素存在负值 RGB（{c.r:F3}, {c.g:F3}, {c.b:F3}），说明该贴图包含方向性 L1 SH 系数或属于 VRC Light Volumes v3 多岛合并图集。\n\n为防止方向光信息被截断损坏，已安全中止！请仅对原生 Bakery 单张 L0 贴图（_Volume0）使用本工具。";
                    return null;
                }
            }

            for (int i = 0; i < pixels.Length; i++)
            {
                Color c = pixels[i];
                float r = Mathf.Max(c.r, 0f);
                float g = Mathf.Max(c.g, 0f);
                float b = Mathf.Max(c.b, 0f);
                // Soft-knee HDR firefly clamp + gentle pastel chroma lift on L0 irradiance
                r = r / (1f + r * 0.18f);
                g = g / (1f + g * 0.18f);
                b = b / (1f + b * 0.18f);
                float lum = r * 0.299f + g * 0.587f + b * 0.114f;
                const float satBoost = 1.16f;
                r = Mathf.Max(lum + (r - lum) * satBoost, 0f);
                g = Mathf.Max(lum + (g - lum) * satBoost, 0f);
                b = Mathf.Max(lum + (b - lum) * satBoost, 0f);
                pixels[i] = new Color(r, g, b, c.a);
            }

            TextureFormat outFmt = SystemInfo.SupportsTextureFormat(TextureFormat.RGBAHalf)
                ? TextureFormat.RGBAHalf
                : (SystemInfo.SupportsTextureFormat(TextureFormat.RGBAFloat) ? TextureFormat.RGBAFloat : TextureFormat.RGBA32);
            Texture3D dst = new Texture3D(w, h, d, outFmt, false)
            {
                wrapMode = src.wrapMode,
                filterMode = src.filterMode
            };
            dst.SetPixels(pixels);
            dst.Apply(false, false);
            return dst;
        }
    }
}
#endif
