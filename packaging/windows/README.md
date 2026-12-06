# Windows 安装包

在 Windows 上安装 .NET 10 SDK 和 Inno Setup 6.5 或更新版本，执行：

```powershell
dotnet run --project tests/GpuWatch.Tests/GpuWatch.Tests.csproj -c Release
./packaging/windows/build-installer.ps1
./packaging/windows/test-installer.ps1
```

输出位于 `dist`：带运行环境的 Setup.exe、便携 ZIP 和 SHA256SUMS。初次构建需要从微软 NuGet 源获取 Windows x64 运行环境。重新打包时使用全新的输出目录，防止混入旧版本文件。`-SkipPublish` 只用于已有完整自包含发布目录的打包。

安装默认使用当前用户的 `%LOCALAPPDATA%\Programs\GPU Watch`，不要求管理员权限。设置与记录使用独立的 `%LOCALAPPDATA%\GPUWatch`。卸载脚本不包含删除数据目录的指令，不注册开机启动。

安装包 AppId 保持不变，用于识别覆盖升级。应用运行时的互斥量防止安装时替换正在使用的文件。安装测试使用独立应用目录和开始菜单组，检查安装、覆盖安装、运行环境、快捷方式及卸载后保留记录目录。

GitHub Actions 在 main/PR 上验证构建与安装。在项目版本和发布说明一致后推送 `vX.Y.Z` 标签，会将通过验证的包发布到 GitHub Releases。

图标由项目代码绘制，延续应用的绿色 GPU/曲线标识。`Languages/ChineseSimplified.isl` 来自 Inno Setup 官方源码仓库，保留原作者信息，许可证见同目录 `Inno-Setup-License.txt`。安装包本身尚未代码签名。
