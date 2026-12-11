# NaToon v4.5.0

面向 VRChat（Unity `2022.3.22f1` · Built-in RP）的 `lilToon` 卡通渲染扩展。所有文件均位于 `Assets/NaToon/`，不改动原版 `lilToon`，兼容 `Assets/lilToon` 与 VCC 安装的 `Packages/jp.lilxyzw.liltoon`。

## 环境要求

- Unity `2022.3.22f1`（建议使用 Direct3D 11）
- 已安装 `lilToon >= 2.4.1`
- 纯角色工程无需安装 VRChat Worlds SDK、UdonSharp 或 Bakery

## 三步上手

1. **转换角色**
   - 在 Hierarchy 中选中角色根节点，点击菜单 `NaToon / 一键转换选中角色`。
   - 原材质会无损克隆到 `Assets/NaToon_Materials/<角色名>/`，自动识别中/日/英文部位名，配置 `Add` 多光源混合、`Stencil 86` 刘海投影，并为头发网格烘焙 `UV7` 球形法线。
2. **调整效果**
   - 打开菜单 `NaToon / NaToon`。
   - 顶部「调参目标材质」栏默认控制全身，单击任意材质可独调（再点退回全部），按住 `Shift`/`Ctrl` 可多选。
   - 预设提供「自然均衡 / 暖调柔透 / 清透高亮 / 冷峻锐利」4 套整体风格，以及「柔和二次元 / 自然均衡 / 暗调高反差 / 极致暗黑」4 档光照氛围。
   - 多光源支持「实体受影」与「无影立体通透」一键切换；LTCGI 支持通过「联动光滑度/金属度贴图」按贴图自动区分布料与金属反光。
   - 点击「材质列表」中的材质名，可直接在 Inspector 里逐项精调（11 个平铺折叠区）。
3. **上传前检查**
   - 展开面板顶部的「上传体检」，确认 7 项检查无误（含换装动画材质引用检查与自动修复），保存场景后即可上传。

## 常见问题

1. **衣服拖了「彩色描边」但没看到描边**
   - 原材质使用的是无描边 Shader。在「彩色描边」区或「上传体检」里点一次「一键切换为带描边 Shader」即可保留参数切换。
2. **`OnePassTransparent` 提示无 ForwardAdd**
   - `lilToon` 单 Pass 半透明本身不走 ForwardAdd。NaToon 已用 4 盏非重要点光源与 GI 为其补光；若需要局部点/聚光阴影，请将渲染模式改为 `Transparent`、`TwoPassTransparent` 或 `Cutout`。
3. **自定义头发 Shift 噪波图位置偏移**
   - 灰度噪波图需关闭贴图导入选项中的 `sRGB (Color Texture)`，可在 Inspector 或「上传体检」中一键修复。
4. **地图投射阴影、混合光照（Shadowmask）与原版 1/2/3 阶受影的区别**
   - NaToon 将主光实时投射阴影与自阴影（Shadow Ramp）拆开处理，以便单独控制投射阴影的边界清晰度与暖边。只要原版 `_ShadowReceive` / `_Shadow2ndReceive` / `_Shadow3rdReceive` 任一开启，主光投射阴影都会统一按 NaToon 的投射阴影参数着色；同时角色本体与描边均支持接收地图的 `Shadowmask`、`Distance Shadowmask`、`Baked Indirect`、`Subtractive` 及 `LPPV` 遮蔽，超出阴影距离后自动平滑过渡到烘焙遮蔽。

## 目录结构

```text
Assets/NaToon/
├── Editor/                 # NaToon 面板、材质 Inspector、一键转换、UV7 烘焙与诊断工具
├── Shader/                 # .lilcontainer / .lilblock / .hlsl 及内嵌 VRCLV / LTCGI 头文件
├── WorldGI/                # [可选] 地图端实时探针、双脚接触影与 UdonSharp 脚本
├── README.md               # 本说明
└── THIRD_PARTY_NOTICES.md  # 第三方开源许可与参考论文致谢
```
