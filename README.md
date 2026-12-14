# Creality Monitor 1.6.0 — 开发交接源码

整理日期：2026-11-27。Windows x64 / .NET 10 / WPF。

## 先看这里

这是现有 v1.6.0 的完整开发源码与资源，不是只包含改动的 patch。应用源文件 src/ 保持本地 v1.6.0 发布工作树原样；交接整理仅涉及构建可迁移性、测试脱敏、文档与安装脚本。原项目及已发布 EXE 未修改。

- 打开 BambuBar.slnx。内部 BambuBar 命名空间保留上游沿革，产品输出为 CrealityMonitor.exe。
- 环境：Windows x64，.NET SDK 10.0.404（global.json 固定，允许同 feature band 新补丁）。如使用 Visual Studio，需支持 .NET 10 并安装 .NET 桌面开发；也可直接用 SDK，无需 IDE。
- 首次还原需访问 NuGet。摄像头运行需要 Microsoft Edge WebView2 Runtime。
- 包内已含官方机型图、图标、语言/主题、Camera.html、go2rtc.exe 和第三方许可证；不需要原电脑的 CP 资源路径。

## 快速构建

在本目录的 PowerShell 中执行：

    ./build.ps1
    ./test.ps1

应用输出：artifacts/publish/CrealityMonitor.exe。
若本机禁止执行 PowerShell 脚本，使用 Python 3.9+ 的等价入口：python build.py --tests；不需要修改 PowerShell 执行策略。可通过 --dotnet 指定 SDK 路径、--compatibility-compiler 指定 csc.exe 所在目录。

不使用脚本也可执行：

    dotnet publish src/BambuBar/BambuBar.csproj -t:Rebuild -c Release -r win-x64 -o artifacts/publish
    dotnet run --project tests/CrealityBar.Verification/CrealityBar.Verification.csproj -c Release -- tests/CrealityBar.Verification/Fixtures

直接 publish 只产生程序产物；对外发布还需复制 LICENSE、Licenses、安装说明，build.ps1 已包含这些步骤。

## 本机特殊编译器兼容方案

普通开发机器优先用 SDK 默认编译器。本次验证电脑曾遇到 CS2015 / CET 环境问题，已验证的备用路径是 Microsoft.Net.Compilers.Toolset 5.9.0 的 net472 编译器，而不是关闭终端防护。

    ./tools/Get-CompatibilityCompiler.ps1
    ./build.ps1 -CompatibilityCompiler
    ./test.ps1 -CompatibilityCompiler

下载脚本校验固定 SHA256；兼容编译器使用 Windows 的 .NET Framework 运行环境。不会把开发者电脑的运行时、缓存或安全软件配置带给接收者。

## 安装包

安装 Inno Setup 7.1.1，先运行 build.ps1，再执行：

    ISCC.exe packaging/CrealityMonitor.iss

输出：artifacts/installer/Creality-Monitor-1.6.0-Windows-x64-Setup.exe。
该配方是独立安装版，不是 CP 集成安装器。应用与安装包未配置代码签名。重建 EXE 不承诺与已发布 EXE 二进制哈希一致，源码/资源一致性见 docs/verification/source-integrity.json。

## 交接内容

- docs/开发交接说明.md：模块入口、协议与数据流、构建步骤。
- docs/版本范围与已知问题.md：v1.6.0 范围、UI 检阅遗留、实际兼容限制。
- docs/verification/：本次交接构建、回归和源码一致性检查；历史验证另有明确标识。
- tests/CrealityBar.Verification/Fixtures/：脱敏后的协议样本，默认测试不连接真实打印机。
- packaging/：独立安装脚本与安装说明。
- SHA256SUMS.txt：压缩包内全部交付文件的哈希清单（自身除外）。

## 重要边界

当前没有实现“CP 安装时可选 Monitor、最近手动打开 CP 自动选版本”的新集成方案，也没有 macOS UI/安装包。不要把后续需求当作本版已具备能力。

代码许可见 LICENSE；机型图片、Creality 字标和第三方组件分别见 Licenses，不能把上游 MIT 许可理解为所有素材均归项目所有。
