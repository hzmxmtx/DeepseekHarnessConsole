# DHC · DeepSeek Harness Console

DHC 是面向 Windows 的 DeepSeek Harness 桌面控制台。你可以在一个窗口中启动 DSH、切换配置、管理插件，并在启动异常时检查日志和还原配置。

[下载版本](https://github.com/hzmxmtx/DeepseekHarnessConsole/releases) · [使用说明](src/README.md) · [反馈问题](https://github.com/hzmxmtx/DeepseekHarnessConsole/issues)

![在 DHC 中切换 Profile 和管理插件](docs/plugins.png)

## 开始使用

1. 安装兼容的 DeepSeek Harness 桌面版和 [.NET 10 桌面运行时](https://dotnet.microsoft.com/download/dotnet/10.0)。DHC 不包含 DSH 本体。
2. 从 Releases 下载 `DHC.zip`，完整解压后运行 `DHC.exe`。也可以按下方步骤从源码构建。
3. 检查首页识别的安装目录和活动配置。切换配置、修复或修改插件前，请从托盘完全退出 DSH。

## 功能

| 模块 | 可执行的操作 |
| --- | --- |
| 启动与诊断 | 普通启动、安全启动、检查本地配置、查看最近启动事件 |
| Profile | 创建或切换桌面配置，按配置查看插件和恢复点 |
| 插件市场 | 搜索、筛选、随机排序、放大截图、收藏和检查更新 |
| 插件管理 | 启停、调整加载顺序、打开所在文件夹、导入导出插件整合包 |
| 修复 | 创建或还原恢复点、重建配置、停用第三方插件、重置桌面偏好 |

![DHC 的配置恢复、插件排查和本地修复](docs/repair.png)

截图使用模拟数据。恢复点只保存配置，不包含插件依赖文件。请仅安装来源可信的插件。

## 本地构建

在已安装 .NET 10 SDK 的 Windows 上，从仓库根目录执行以下命令。

```powershell
dotnet publish src/DHC.csproj -c Release -p:DebugType=None -o app/DHC
```

运行 `app/DHC/DHC.exe`。开发者可以参考[隔离测试说明](src/README.md#源码与验证)。推送 `v1.0.0` 这类版本标签时，GitHub Actions 会在 Windows 上编译、验证并将 `DHC.zip` 附加到对应的 Release。

## 署名

本项目由第三方独立开发，与 DeepSeek 官方无隶属关系。窗口和控件基于[龙腾猫跃](https://meloong.com/afd/a/LTCat)的 [PCL](https://github.com/Meloong-Git/PCL) 改编，保留[原许可与使用指南](src/LICENCE)。桌面适配与插件目录来源见[使用说明](src/README.md)。
