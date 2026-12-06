# F渡栈 · 文件中转站

古树创意的 Windows 桌面文件中转工具。当前源码基线对应 **1.3.9 R21（2026-11-05）**。

长按空格约 0.5 秒唤出面板；将文件、图片、文件夹拖入，再拖到其他软件使用。支持最近文件夹、面板展开与缩放、文件恢复区及托盘入口。

## 环境与构建

Windows 10/11。源码构建需要 .NET 8 SDK；默认生成包含运行库的 Windows x64 版本：

```powershell
.\scripts\build.ps1
```

输出位于 `artifacts\win-x64`，运行 `FileTransferStation.exe`。从源码构建不会自动安装开机启动或注册系统字体，应用使用内嵌字体。需要临时启动空格监听时可以运行：

```powershell
& '.\artifacts\win-x64\FileTransferStation.exe' --watch-space
```

构建脚本也可指定 `-Runtime win-x86` 或 `win-arm64`；这两个架构未在本次开源整理中实机验证。已编译和存储测试的目标为 Windows x64 / .NET 8；原安装包包含 .NET 10 自带运行环境，不能据此宣称两个发行环境完全等同。

## 源码说明

现有可编辑工程早于 R21。为保留当前发行包中的文件夹记录和导入修复，本仓库从用户拥有的 R21 主程序集及其配套支持程序集恢复 C#，并整理为可独立编译的两个项目。资源从同一程序集恢复；不依赖作者电脑上的绝对路径或外置私有 DLL。

主程序源码在 `src/FileTransferStation`，最近文件夹与缩放支持源码在 `src/RecentResizeSupport`。恢复源码可能保留反编译变量名。构建元数据和工程引用已整理；未借此重新设计产品功能。

## 文件与隐私

默认中转目录为当前用户桌面的“文件中转站”，最近文件夹和配置位于当前用户应用数据目录。运行目录内若有用户主动配置的路径标记，则沿用其配置。导入、移除和恢复会读写用户选定的文件，请先用副本熟悉操作。恢复区用于保留可恢复数据，不应直接当作备份。

程序不需要联网授权，不上传文件或文件夹路径。仓库不包含作者的中转文件、目录历史、安装状态或用户数据。

## 测试

```powershell
dotnet build .\src\FileTransferStation\FileTransferStation.csproj -c Release
dotnet run --project .\tests\StorageProbe\StorageProbe.csproj -c Release -- .\artifacts\storage-tests
```

存储回归使用单独生成的测试目录，覆盖并发导入、取消清理、中断恢复、移入恢复区及最近文件列表上限。

## 开源许可

原创代码和界面图形采用 [MIT License](LICENSE)。内嵌源ノ角ゴシック / Source Han Sans 字体仍适用 [SIL Open Font License 1.1](licenses/SourceHanSans-OFL.txt)，详见 [第三方说明](THIRD-PARTY-NOTICES.md)。

