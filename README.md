# NaToon

基于 `lilToon` 自定义着色器扩展机制编写的 VRChat 卡通渲染扩展（Unity `2022.3.22f1` · Built-in Render Pipeline）。

NaToon 作为独立扩展存放于 `Assets/NaToon/`，不改动原版 `lilToon`，兼容通过 VCC（`Packages/jp.lilxyzw.liltoon`）或 `.unitypackage`（`Assets/lilToon`）安装的 `lilToon`。

使用了Fable5.2协助进行Debug.

## 主要功能

- **实时多光源与地图受影**：支持「实体受影」与「无影立体通透（含逆光透射）」两种模式，内置 4 盏非重要点光源逐像素补光与防过曝限制；支持接收地图实时主光/点光/聚光阴影，以及 Unity 混合光照（`Shadowmask`、`Distance Shadowmask`、`Baked Indirect`、`Subtractive` 与 `LPPV`），彩色与原版描边同步受影。
- **环境光与暗部控制**：自动适配普通地图 `Light Probes`、内嵌 `VRC Light Volumes v3` 以及可选 `NaGI` 实时探针；提供双向暗部控制，可拉至纯黑暗房，也能保留烘焙探针的暗部细节。
- **内置 LTCGI 实时屏幕光**：支持 LTCGI 的视频屏与面光源，无需额外安装组件；支持通过「联动光滑度/金属度贴图」区分哑光布料与金属件的屏幕反光。
- **动漫细节与材质项**：程序化 Shadow Ramp、软阴影与接触阴影（SSCS）、屏幕空间边缘光（SS Rim）、头发 Kajiya-Kay 双层天使环与独立 `UV7` 球形法线烘焙、世界空间 `Stencil 86` 刘海投影、彩色动态描边、布料微绒（Charlie Sheen）、丝袜轻纱、金属 MatCap 与场景 IBL 微反射。
- **批量调参工具**：`NaToon` 面板支持整身同步或顶部点选单个/多个材质单独调参（`Shift`/`Ctrl` 多选），并内置 VRChat 上传前 7 项检查与自动修复。

## 环境要求

- Unity `2022.3.22f1`（VRChat SDK3 · Built-in RP，建议使用 Direct3D 11）
- 已安装 `lilToon >= 2.4.1`（只测了这个版本，只能说100%支持这个版本，其他版本未知）
- 纯角色（Avatar）工程无需安装 VRChat Worlds SDK、UdonSharp 或 Bakery

## 快速开始

1. 从 [Releases](https://github.com/chris0214/NaToon/releases) 下载：
   - **普通安装**：`NaToon_v4.5.0.unitypackage`（双击导入 Unity）
   - **VCC / VPM**：`com.natoon.shader-4.5.0.zip`（面向角色端；若要在地图工程中使用 `WorldGI/UdonSharp`，请改用 `.unitypackage` 导入至 `Assets/`）
2. 在 Hierarchy 中选中角色根节点，执行顶部菜单 `NaToon / 一键转换选中角色`。工具会把材质克隆到 `Assets/NaToon_Materials/<角色名>/`，不修改原材质与原模型。
3. 打开菜单 `NaToon / NaToon` 调整参数；顶部「调参目标材质」栏可直接点选单个材质独调，或按住 `Shift`/`Ctrl` 多选。
4. 上传前展开「上传体检」，确认 7 项检查全部通过后保存场景即可。

## 使用教程

- [01 · 快速上手与角色改模教程](Docs/01_快速上手与角色改模教程.md)
- [02 · 世界端 GI、LTCGI 与 VRC Light Volumes 联动教程](Docs/02_世界端GI与VRC_Light_Volumes联动教程.md)
- [03 · 源码结构与打包发布说明](Docs/03_源码结构与Release发布打包指南.md)

## 仓库目录

| 路径 | 说明 |
| :--- | :--- |
| `Assets/NaToon/` | NaToon 全部源码（Shader、Editor 工具、可选 WorldGI） |
| `Docs/` | 中文使用教程与开发说明 |
| `Release/` | VPM `package.json` 与发版说明（成品包见 GitHub Releases） |

## 许可与致谢

本项目采用 [MIT License](LICENSE) 开源。

本项目基于 [lilToon](https://github.com/lilxyzw/lilToon)（MIT License）的自定义扩展机制构建，并内嵌 MIT 协议的 [VRC Light Volumes](https://github.com/REDSIM/VRCLightVolumes) 与 [LTCGI](https://github.com/PiMaker/ltcgi) 着色器头文件。完整第三方声明与参考论文见 [`Assets/NaToon/THIRD_PARTY_NOTICES.md`](Assets/NaToon/THIRD_PARTY_NOTICES.md)。
