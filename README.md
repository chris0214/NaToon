# NaToon 5.1.0

基于 `lilToon` 自定义着色器扩展机制编写的 VRChat 卡通渲染扩展（Unity `2022.3.22f1` · Built-in Render Pipeline）。

NaToon 作为独立扩展存放于 `Assets/NaToon/`，不改动原版 `lilToon`，兼容通过 VCC（`Packages/jp.lilxyzw.liltoon`）或 `.unitypackage`（`Assets/lilToon`）安装的 `lilToon`。

使用了ChatGPT 6.3 Astra协助进行Debug.

## 主要功能

- **实时多光源与地图受影**：支持「实体受影」与「无影立体通透（含逆光透射）」两种模式，内置 4 盏非重要点光源逐像素补光与防过曝限制；支持接收地图实时主光/点光/聚光阴影，以及 Unity 混合光照（`Shadowmask`、`Distance Shadowmask`、`Baked Indirect`、`Subtractive` 与 `LPPV`），彩色与原版描边同步受影。
- **环境光与暗部控制**：自动适配普通地图 `Light Probes`、内嵌 `VRC Light Volumes v3` 以及可选 `NaGI` 实时探针；提供双向暗部控制，可拉至纯黑暗房，也能保留烘焙探针的暗部细节。
- **内置 LTCGI 实时屏幕光**：支持 LTCGI 的视频屏与面光源，无需额外安装组件；支持通过「联动光滑度/金属度贴图」区分哑光布料与金属件的屏幕反光。
- **动漫细节与材质项**：程序化 Shadow Ramp、软阴影与接触阴影（SSCS）、屏幕空间边缘光（SS Rim）、头发 Kajiya-Kay 双层天使环与独立 `UV7` 球形法线烘焙、世界空间 `Stencil 86` 刘海投影、彩色动态描边、布料微绒（Charlie Sheen）、丝袜轻纱、金属 MatCap 与场景 IBL 微反射。
- **批量调参工具**：`NaToon` 面板支持整身同步或顶部点选单个/多个材质单独调参（`Shift`/`Ctrl` 多选），并内置 VRChat 上传前检查与自动修复。

## 环境要求

- Unity `2022.3.22f1`（VRChat SDK3 · Built-in RP，建议使用 Direct3D 11）
- 已安装 `lilToon >= 2.4.1`（只测了这个版本，只能说100%支持这个版本，其他版本未知）
- 纯角色（Avatar）工程无需安装 VRChat Worlds SDK、UdonSharp 或 Bakery

## 快速开始

1. 本地安装包位于 `Release/`。已发布版本也可从 [Releases](https://github.com/chris0214/NaToon/releases) 下载。
   - **普通安装**：`NaToon_v5.1.0.unitypackage`（双击导入 Unity）
   - **VCC / VPM**：`com.natoon.shader-5.1.0.zip`（面向角色端；若要在地图工程中使用 `WorldGI/UdonSharp`，请改用 `.unitypackage` 导入至 `Assets/`）
2. 在 Hierarchy 中选中角色根节点，执行顶部菜单 `NaToon / 一键转换选中角色`。工具会把材质克隆到 `Assets/NaToon_Materials/<角色名>/`，不修改原材质与原模型。
3. 打开菜单 `NaToon / NaToon` 调整参数；顶部「调参目标材质」栏可直接点选单个材质独调，或按住 `Shift`/`Ctrl` 多选。
4. 上传前展开「上传体检」，确认换装动画、刘海投影和网格通道的检查结果，保存场景后在游戏里验证。

## 5.1 换装与还原

选中场景中的角色根节点，打开 `NaToon / NaToon`。

- 加了衣服或头发，点「转换新增材质」，核对清单后点「转换勾选项」。已有 NaToon 材质保留手调参数。
- 支持带父材质的 lilToon 变体。旧版转换后仍显示 lilToon 的衣服，可在「转换新增材质」勾选对应变体重新转换。只解除新副本的继承关系，原件和旧副本保留。
- 想换回某件衣服的原材质，在顶部点选它，再点「还原选中材质」。使用同一材质的部位会一起换回。换装动画仍可能切回 NaToon。
- 想整身换回原版，点「还原整个角色」。确认窗口会列出可还原的材质槽、头发网格和动画控制器，以及找不到原件的项目。还原支持撤销，副本会保留。

旧版头发网格和控制器可能缺少来源记录，工具会保留无法确认的副本。[查看还原范围和旧版注意事项](Assets/NaToon/README.md)

## 5.0 升级提示

新转换的面部和皮肤默认关闭接触阴影（SSCS）。已有材质保留原设置。要单独调整，请在面板顶部选中对应材质，再到「软阴影 & 接触阴影 (SSCS)」切换开关。切换高画质或省电档会保留面部和皮肤的开关状态。

独立眼睛默认保留原有亮点，脸部与身体继续使用防过曝。旧角色无需重新转换。确认材质部位后点击「保护眼睛高光」，眼睛和脸共用材质时请选择脸部。详细操作和旧版 GT 动画迁移见[安装包说明](Assets/NaToon/README.md)。

## 使用教程

- [快速上手、升级与常见问题](Assets/NaToon/README.md)
- [源码测试与打包](Release/BUILD_RELEASE.md)

## 仓库目录

| 路径 | 说明 |
| :--- | :--- |
| `Assets/NaToon/` | NaToon 全部源码（Shader、Editor 工具、可选 WorldGI） |
| `Release/` | VPM `package.json` 与发版说明（成品包见 GitHub Releases） |

## 许可与致谢

本项目采用 [MIT License](LICENSE) 开源。

本项目基于 [lilToon](https://github.com/lilxyzw/lilToon)（MIT License）的自定义扩展机制构建，并内嵌 MIT 协议的 [VRC Light Volumes](https://github.com/REDSIM/VRCLightVolumes) 与 [LTCGI](https://github.com/PiMaker/ltcgi) 着色器头文件。完整第三方声明与参考论文见 [`Assets/NaToon/THIRD_PARTY_NOTICES.md`](Assets/NaToon/THIRD_PARTY_NOTICES.md)。
