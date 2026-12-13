# NaToon 打包说明

## 回归测试

使用 Unity 2022.3.22f1 打开本地测试工程，确认其 `Assets/NaToon` 和 `Assets/lilToon` 指向待测代码和对应的 lilToon 依赖。通过 `-batchmode -quit -force-d3d11 -executeMethod lilToon.NaToonV5RegressionTests.RunBatch` 运行转换与渲染回归。测试使用临时资源，结束后会清理。请勿使用 `-nographics`。

测试及导出脚本在 `NaToonTestProject/Assets/Editor/` 下，不随安装包分发。更新版本时请同时检查导出脚本的 `ReleaseVersion` 和 VPM 清单。

## 自动化导出（开发环境）

在本地开发工程中执行菜单：
`NaToon / 发布工具 / 导出干净的 NaToon_v5.0.0 发布包 (.unitypackage + VPM .zip)`
（或批处理调用 `lilToon.NaToonReleaseExporter.ExportCleanUnityPackageBatch`）。

导出脚本会按顺序执行：
1. 扫描 `Assets/NaToon/` 与 `Release/vpm/package.json`，确认无开发测试词或本地路径残留；
2. 校验全部 16 个 NaToon Shader 编译通过（0 错误 0 警告）；
3. 导出 `Release/NaToon_v5.0.0.unitypackage`；
4. 以 `Release/vpm/package.json` 作为根目录描述文件，打包并回读校验 `Release/com.natoon.shader-5.0.0.zip`（声明依赖 `jp.lilxyzw.liltoon >= 2.4.1`）。

## 手动导出

- **`.unitypackage`**：仅导出 `Assets/NaToon/`，取消勾选 `Include dependencies`，不要把 `lilToon` 本体打入包内。
- **VPM `.zip`**：根目录放 `Release/vpm/package.json`，并包含 `Assets/NaToon/` 下全部源码与 `.meta`。
