# NaToon 打包说明

## 自动化导出（开发环境）

在本地开发工程中执行菜单：
`NaToon / 发布工具 / 导出干净的 NaToon_v4.3.0 发布包 (.unitypackage + VPM .zip)`
（或批处理调用 `lilToon.NaToonReleaseExporter.ExportCleanUnityPackageBatch`）。

导出脚本会按顺序执行：
1. 扫描 `Assets/NaToon/` 与 `Release/vpm/package.json`，确认无开发测试词或本地路径残留；
2. 校验全部 16 个 NaToon Shader 编译通过（0 错误 0 警告）；
3. 导出 `Release/NaToon_v4.3.0.unitypackage`；
4. 以 `Release/vpm/package.json` 作为根目录描述文件，打包并回读校验 `Release/com.natoon.shader-4.3.0.zip`（声明依赖 `jp.lilxyzw.liltoon >= 2.4.1`）。

## 手动导出

- **`.unitypackage`**：仅导出 `Assets/NaToon/`，取消勾选 `Include dependencies`，不要把 `lilToon` 本体打入包内。
- **VPM `.zip`**：根目录放 `Release/vpm/package.json`，并包含 `Assets/NaToon/` 下全部源码与 `.meta`。
