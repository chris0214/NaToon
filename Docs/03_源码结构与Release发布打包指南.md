# 03 · 源码结构与打包发布说明

这篇文档说明 NaToon 的目录边界、模块划分和重新打包发布的方法，供二次开发或自行构建参考。

## 一、仓库结构

```text
NaToon/
├── Assets/
│   └── NaToon/           # NaToon 全部源码（对外发布范围）
├── Docs/                 # 中文使用与开发文档
├── Release/
│   ├── BUILD_RELEASE.md  # 打包说明
│   └── vpm/package.json  # VPM 包描述文件
├── LICENSE               # MIT License
└── README.md             # 仓库首页说明
```

设计边界：
- `Assets/NaToon/` 独立存放全部着色器、编辑器工具与可选 WorldGI，不包含商业模型、测试工程代码或 Bakery 硬依赖；
- 本仓库不附带 `lilToon` 本体，本地开发或使用时在 Unity 工程中正常安装 `lilToon >= 2.4.1` 即可；`NaToon.Editor.asmdef` 仅通过程序集名 `"lilToon.Editor"` 弱引用，同时兼容 `Assets/lilToon` 和 VCC 的 `Packages/jp.lilxyzw.liltoon`。

## 二、`Assets/NaToon/` 模块索引

### 1. Shader (`Assets/NaToon/Shader/`)

- **容器与注入入口**
  - `nts*.lilcontainer`（10 个）：Opaque / Cutout / Transparent / OnePass / TwoPass 的无描边与带描边变体，由 lilToon 自定义容器机制装配；
  - `ntpass_*.lilcontainer`（3 个）+ `NaHairShadowPass.lilblock` / `NaHairShadowUsePass.lilblock`：独立世界空间 `Stencil 86` 刘海投影 Pass；
  - `lilCustomShaderProperties.lilblock` / `lilCustomShaderDatas.lilblock` / `lilCustomShaderInsert.lilblock`：属性、结构与管线注入点；
  - `custom.hlsl` & `custom_insert.hlsl`：汇总所有独立模块并编排 `ForwardBase` / `ForwardAdd` / `Outline` 执行顺序（同时控制 D3D11 采样器与贴图槽位在 64 上限以内）。
- **独立 HLSL 模块**
  - `na_multilight.hlsl`：实时多光源双模式（实体受影 / 无影立体通透）、逆光次表面透射、4 盏非重要点光源逐像素补光、彩边与防过曝；
  - `na_fusion_ramp.hlsl`：程序化 Shadow Ramp、X-Toon 逆光空气透感、上下渐变与皮肤 `1-NoV` 边缘透红；
  - `na_soft_shadow.hlsl`：Eco（旋转 Vogel PCF）/ High（Lite PCSS）双档软阴影、点光软影与主光投射阴影分层重塑；
  - `na_sscs.hlsl`：屏幕空间微距接触阴影（SSCS）；
  - `na_ss_rim.hlsl`：屏幕空间等宽边缘光（含 VR 单通立体兼容与无深度图回退）；
  - `na_hair_specular.hlsl`：Kajiya-Kay 双层天使环与 `UV7` 八面体球形法线解码；
  - `na_colored_outline.hlsl`：受光彩色动态描边；
  - `na_ggx_specular.hlsl`：风格化 GGX 高光；
  - `na_ibl_reflection.hlsl`：场景 IBL 反射探针与无探针方向 SH 微反射；
  - `na_ltcgi.hlsl` & `LTCGI/`：MIT 协议 LTCGI 实时面光源接入（Avatar Mode、`_NaLTCGIUseMaps` 贴图联动、无 LTCGI 地图早退）；
  - `na_stockings.hlsl`：Charlie Sheen 布料微绒与丝袜轻纱；
  - `na_metal_matcap.hlsl`：程序化/自定义双色金属 MatCap；
  - `na_tonemap.hlsl`：角色侧 GT 护色防爆曲线；
  - `na_realtime_gi.hlsl` & `VRC Light Volumes/`：VRC Light Volumes v3、NaGI 实时探针与 SH9 烘焙探针汇聚，以及 `-1 ~ +1` 双向暗部控制；
  - `na_depth_utils.hlsl`：线性深度采样与立体 VR 深度安全检测。

### 2. Editor (`Assets/NaToon/Editor/`)

- `NaToon.Editor.asmdef`：Editor 程序集定义（仅依赖 `lilToon.Editor` 与 `NaToon.WorldGI`）；
- `NaToonEditorUI.cs`：原生风格 IMGUI 绘制辅助；
- `NaToonInspector.cs`：继承 `lilToonInspector` 的单材质精调面板（11 个平铺折叠区）；
- `NaToonAcceptanceWindow.cs`：`NaToon` 主调参窗口（含顶部固定目标材质作用域栏）；
- `NaToonAvatarHealthCheck.cs`：7 项 VRChat 上传体检、自动修复与高度校准；
- `NaToonStylePresets.cs`：4 套风格预设、4 档光照氛围、部位识别与 CPU 色带预览；
- `NaToonAvatarTool.cs`：一键无损转换、UV7 批量烘焙与 16 Shader 编译自检；
- `NaToonAnimationRemapper.cs`：换装动画材质引用扫描与 `AnimatorController` 副本重映射；
- `NaToonHairNormalBaker.cs`：独立 `UV7` 球形法线烘焙窗口；
- `NaGIBakeryVolumeHelper.cs`：Bakery / VRCLV 环境检测与 L0 体积贴图提纯工具。

### 3. 可选世界端 (`Assets/NaToon/WorldGI/`)

- `Scripts/NaGIRealtimeProbe.cs`、`NaGIVolumeSimulator.cs`、`NaGIAvatarWorldFeedback.cs`：本地预览与世界端辅助组件；
- `UdonSharp/NaGIWorldManager_Udon.cs`：`#if UDONSHARP` 保护的 VRChat Worlds 管理器；
- `Shaders/NaGI_*.shader / .hlsl`：GPU 球谐积分与地面接触影着色器。

## 三、构建与打包

如果你在本地 Unity 工程中修改了 `Assets/NaToon/` 并需要重新导出安装包：

1. 先运行菜单 `NaToon / 诊断 / 验证 Shader 编译`，确认全部 16 个 NaToon Shader 均为 0 错误 0 警告。
2. 使用菜单 `Assets → Export Package...` 仅勾选 `Assets/NaToon`（**取消勾选 `Include dependencies`**，避免把 `lilToon` 一起打进去）即可导出 `.unitypackage`。
3. 如需制作 VCC / VPM `.zip`，将 `Release/vpm/package.json` 置于压缩包根目录，再把 `Assets/NaToon/` 下的全部文件及 `.meta` 按相对路径打包即可（依赖项 `jp.lilxyzw.liltoon >= 2.4.1`）。
4. 开发环境下也可直接参考 [`Release/BUILD_RELEASE.md`](../Release/BUILD_RELEASE.md) 使用自动化导出脚本。
