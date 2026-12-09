# 02 · 世界端 GI、LTCGI 与 VRC Light Volumes 联动教程

这篇文档面向 VRChat 地图（World）作者。如果你只制作角色（Avatar），可以跳过本篇——NaToon 角色进图后会自动读取地图里的对应光源。

## 一、环境光与实时面光源适配

NaToon 角色 Shader 按以下层次自动读取地图光照，地图作者无需让玩家修改材质：

1. **VRC Light Volumes v3（推荐）**
   - `Assets/NaToon/Shader/VRC Light Volumes/` 已内嵌兼容头文件 `LightVolumes.cginc`。
   - 地图部署 REDSIM 的 VRC Light Volumes v3（Unity 烘焙或 Bakery 烘焙均可）后，角色自动逐像素读取 3D 体积光和最多 128 盏虚拟动态点光源，描边也会同步吃光。
2. **可选 `NaGI` 实时探针与双脚接触影**
   - 若地图有非烘焙实时反弹光（例如强光手电照墙、闪灯舞池）或希望地面显示玩家双脚接触软影，可挂载可选套件 `Assets/NaToon/WorldGI/`。
3. **普通地图 Unity `Light Probes`**
   - 没有 Light Volumes 或 Udon GI 的普通地图，会自动对 Unity 原生 SH9 光照探针做方向解码并控制过曝。
4. **内置 `LTCGI` 实时视频屏幕 / 面光源**
   - `Assets/NaToon/Shader/LTCGI/` 内嵌了 MIT 协议 `PiMaker/ltcgi` 的 Avatar Mode 精简头文件（通过 `na_ltcgi.hlsl` 复用 lilToon 采样器，不突破 D3D11 64 贴图上限）。
   - 地图部署 LTCGI 屏幕或面光源后，角色会自动接收漫反射和镜面高光（包括处于 `-1.0` 极致暗黑模式时，受光面仍被屏幕照亮）；普通无 LTCGI 地图则直接早退，无额外采样开销。
5. **地图阴影与混合光照（Mixed Lighting）**
   - 角色本体、高光与彩色/原版描边均支持接收地图实时平行光、点光、聚光阴影，以及 Unity 混合光照（`Shadowmask`、`Distance Shadowmask`、`Baked Indirect`、`Subtractive` 与 `LPPV` 遮蔽）。
   - 超出地图 `Shadow Distance` 后自动过渡到烘焙遮蔽，不产生多余暖边；使用 `Subtractive` 烘焙的静态场景物件同时保留实时 VRC Light Volumes 补光。

## 二、在地图工程接入 `NaGIWorldManager_Udon`（可选）

`Assets/NaToon/WorldGI/UdonSharp/NaGIWorldManager_Udon.cs` 使用 `#if UDONSHARP` 隔离：在纯角色工程中自动跳过不报错，在已安装 **VRChat Worlds SDK3 + UdonSharp 1.x** 的地图工程中可直接挂载。

### 搭建步骤

1. **创建 32×32 HDR 立方体贴图（Probe Cubemap）**
   - Project 右键 `Create → Render Texture`，命名为 `RT_NaGI_ProbeCube`；
   - 参数：`Dimension = Cube`，`Size = 32`，`Color Format = R16G16B16A16_SFLOAT (ARGBHalf)`，`Depth Buffer = 16 bit`，勾选 `Enable Mip Maps` 与 `Auto Generate Mips`。
2. **创建 4×1 双缓冲球谐积分贴图（SH Integrator CRT）**
   - 新建材质 `Mat_NaGI_SHIntegrator`，Shader 选 `NaToon/World/NaGI ProbeToSH (CustomRenderTexture)`，把 `RT_NaGI_ProbeCube` 拖进 `_ProbeCube`；
   - Project 右键 `Create → Custom Render Texture`，命名为 `CRT_NaGI_SH`；
   - 参数：`Size = 4 × 1`，`Color Format = R16G16B16A16_SFLOAT`，`Material = Mat_NaGI_SHIntegrator`，勾选 `Double Buffered`，`Update Mode = OnDemand`，`Filter Mode = Point`，`Wrap Mode = Clamp`。
3. **挂接探针相机与管理器**
   - 新建空物体 `NaGI_WorldManager`，挂载 `NaGIWorldManager_Udon`；
   - 在其下新建子相机 `NaGI_ProbeCamera`，**关闭 Camera 组件的勾选**（由脚本按需调用 `RenderToCubemap`），设 `Near = 0.30`、`Far = 18`、`Allow HDR = ON`、`Allow MSAA = OFF`，并在 `Culling Mask` 中排除本地玩家层（`PlayerLocal`）；
   - 将 `NaGI_ProbeCamera`、`RT_NaGI_ProbeCube`、`CRT_NaGI_SH` 拖进管理器对应槽位。
4. **地面双脚接触影（可选）**
   - 需要地板接收最多 8 名近距玩家的鞋底接触软影与柔和反弹色时，可将地板材质切为 `NaToon/World/NaGI World Surface (Capsule AO + Bounce)`，或在自定义地图 Shader 中 `#include` `Assets/NaToon/WorldGI/Shaders/NaGI_WorldInclude.hlsl`。

> `NaGIWorldManager_Udon` 与本地预览脚本 `NaGIRealtimeProbe` 已内置 RT 尺寸检查、格式回退以及销毁前解绑全局纹理保护。

## 三、Bakery 单张 L0 体积贴图提纯工具

Bakery 烘焙的单张 L0 体积贴图（`_Volume0`）偶尔会带高亮噪点或暗部偏灰，可用内置工具做一次无损处理：

1. 在 Project 中选中 Bakery 生成的**单张 L0 体积贴图**（如 `*_Volume0`），先勾选它的 `Read/Write Enabled`。
   - 不要对 VRC Light Volumes v3 多岛 3D Atlas 或包含负方向系数的 `_Volume1 / _Volume2` 执行该操作（工具也会先扫描负体素并在检测到时中止）。
2. 点击顶部菜单：`NaToon / 世界全局光 / 提纯 Bakery L0 体积贴图 (_Volume0)`。
3. 同目录会生成一份新的 `*_NaAnime.asset`，原贴图保持不变。

## 四、安装渠道提醒

UdonSharp 1.x 要求自定义 `.asmdef` 配套在 Worlds SDK 下生成的 `UdonSharpAssemblyDefinition`。因此地图工程要使用 `WorldGI/UdonSharp` 时，请通过 `NaToon_v4.3.0.unitypackage` 导入到 `Assets/`（归入默认 `Assembly-CSharp`）；VPM 压缩包 `com.natoon.shader-4.3.0.zip` 主要面向角色（Avatar）工程。
