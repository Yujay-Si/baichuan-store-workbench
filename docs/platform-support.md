# 平台范围与安装包构建

## 技术栈边界

应用使用 .NET 8、WPF、WebView2 WPF 控件和 Windows 本地数据保护。WPF 只能在 Windows 运行，不能把当前 EXE 改扩展名后作为 macOS 或 Linux 安装包。

| 系统／架构 | 构建条件 | 当前验证和发布口径 |
| --- | --- | --- |
| Windows x64 | 原项目默认目标；自包含 .NET 8 与 WPF | 已发布，已有安装、启动和隔离功能验证 |
| Windows ARM64 | 显式 `win-arm64` RID 与 `PlatformTarget=ARM64`，配套 ARM64 .NET 和 WebView2 Loader | Windows 11 ARM64 原生 CI 已通过构建、安装、启动、8 组功能和卸载验证，正式提供安装包 |
| Windows x86 | 当前项目和发布脚本未配置或验证 | 不发布 |
| macOS Intel／Apple Silicon | 当前 WPF 和 WebView2 WPF 控件不可运行 | 不支持，不生成 DMG |
| Linux x64／ARM64 | 当前 WPF 和 WebView2 WPF 控件不可运行 | 不支持，不生成 AppImage 或 DEB |

安装器对 x64 的最低版本检查为 Windows 10 1809（build 17763）；ARM64 安装器限制为 Windows 11（build 22000）及以上。最低版本检查不等于已在每个 Windows 版本实测；原生运行器的实际版本与未测项目记录在每个验证报告中。

两个 Windows 包均包含匹配架构的 .NET 8/WPF 运行时，不要求额外安装 .NET。WebView2 Runtime 为共享外部依赖，缺失时运行微软签名的引导安装程序，需要网络；访问商家后台也需要网络。需要可写的当前用户安装目录，所需磁盘空间由安装向导检查。没有人为编造未测量的最低内存或 CPU 主频指标。

## 构建与验证

GitHub Actions 工作流：[windows-release.yml](../.github/workflows/windows-release.yml)。x64 使用 Windows x64 运行器，ARM64 使用 `windows-11-arm`；运行时检查宿主 OS 架构、应用 EXE 和 `coreclr.dll` 的 PE 架构，禁止把模拟运行当作原生验证。

1. 准备 .NET SDK 8.0.428 和 Inno Setup 6.7.4。
2. 调用 `scripts/build-release.ps1 -Runtime win-x64` 或 `-Runtime win-arm64`。`-SourceRoot` 可指定不可变的应用源码检出目录。
3. 在匹配架构的干净 Windows 用户环境运行 `scripts/test-windows-installer.ps1`。脚本检测到既有百川汇安装或运行进程时会拒绝覆盖，不适合直接对日常使用环境执行。
4. 检查安装、快捷方式、主窗口、八组隔离测试、正常退出、卸载和配置保留。测试使用实际安装的应用 DLL。
5. 仅在全部通过时上传 CI 安装包和结构化报告；每个 EXE 均带独立 `.sha256` 文件及目录级 `SHA256SUMS.txt`。

已有公开 `v0.1.0` Tag 保持指向 `06f9218a25040aa4371417844a790337d30ad788`。补充的构建流程位于 `main`；新增 v0.1.0 包从该 Tag 的应用源码构建，`build-result.json` 分别记录应用提交和构建定义提交。现有 x64 EXE 不替换，避免同名下载悄悄变成不同文件。

## 其他系统所需改造

- 将 WPF 窗口、XAML 样式、Win32 窗口行为和 Windows UI Automation 测试替换为跨平台 UI 及测试方案。
- 将 WebView2 WPF 控件、浏览器上下文隔离、网络图片读取和菜单实现封装为平台适配层，并为 macOS、Linux 选择可用的浏览器内核。
- 将 Windows 当前用户数据保护替换为各系统的密钥存储；重新验证会话保存、安全边界和跨版本数据迁移。
- 分别实现 macOS 签名／公证与 DMG、Linux AppImage／DEB 及依赖检查，再在 Intel、Apple Silicon、Linux x64、Linux ARM64 的对应环境实测安装、启动和浏览器基本功能。

这属于技术迁移项目，当前发布不包含以上平台。

技术依据：[微软 WPF 概述](https://learn.microsoft.com/en-us/dotnet/desktop/wpf/overview/)、[GitHub 原生 ARM64 运行器](https://github.blog/changelog/2025-08-07-arm64-hosted-runners-for-public-repositories-are-now-generally-available/)、[Inno Setup 架构检查](https://jrsoftware.org/inno-setup/documentation/topic_setup_architecturesallowed.htm)。

历史 v0.1.0 原生 CI：[运行 52347128245](https://github.com/Yujay-Si/baichuan-store-workbench/actions/runs/52347128245)。Windows x64（build 26100）和 Windows ARM64（build 26200）均通过；历史校验值见 [v0.1.0 发布说明](releases/v0.1.0.md)。

v0.2.0 沿用同一原生矩阵，对每架构安装包实际安装、启动主窗口、运行会话 write/read、店铺选择、标签关闭、备注分组、侧栏、头像、菜单、分隔线及更新退出保存测试，再卸载核对资料保留；另外执行 13 组更新检查/下载故障测试。仅全部通过的包可发布，逐包 `verification.json`、`updater-verification.json`、`build-result.json` 和合并校验清单随 [v0.2.0 Release](https://github.com/Yujay-Si/baichuan-store-workbench/releases/tag/v0.2.0) 提供。
