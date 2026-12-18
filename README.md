# Creality Monitor 1.6.0 — 开发交接源码

整理日期：2026-11-27。Windows x64 / .NET 10 / WPF。

## 先看这里

这是现有 v1.6.0 的完整开发源码与资源，不是只包含改动的 patch。应用源文件 src/ 保持本地 v1.6.0 发布工作树原样；交接整理仅涉及构建可迁移性、测试脱敏、文档与安装脚本。原项目及已发布 EXE 未修改。

- 打开 BambuBar.slnx。内部 BambuBar 命名空间保留上游沿革，产品输出为 CrealityMonitor.exe。
- 环境：Windows x64，.NET SDK 10.0.404（global.json 固定，允许同 feature band 新补丁）。如使用 Visual Studio，需支持 .NET 10 并安装 .NET 桌面开发；也可直接用 SDK，无需 IDE。
- 首次还原需访问 NuGet。摄像头运行需要 Microsoft Edge WebView2 Runtime。
- 包内已含官方机型图、图标、语言/主题、Camera.html、go2rtc.exe 和第三方许可证；不需要原电脑的 CP 资源路径。

## 局域网 WS 与 WSS

本工作树在 v1.6.0 交接版本上增加了 WSS 连接。打开“添加打印机”，选择 Creality Print 中标有“WSS · 加密连接”的设备，或直接输入打印机 IPv4 地址。也可以输入 `wss://<IPv4>` 强制使用加密连接。已保存的普通 WS 设备沿用原设置，默认使用端口 9999 和可选的 Moonraker 7125，支持 `ws://<主机>:<端口>`。

- 对未知 IPv4 地址，Monitor 优先请求 `https://<IPv4>:443/info`。无法建立 HTTPS 连接或连接超时时可尝试普通 WS。已识别的 WSS 设备、证书校验失败或设备身份不符时均禁止自动降级。如果未保存的旧设备在 443 端口也提供 HTTPS，且确认为普通 WS 设备，请明确输入 `ws://<IPv4>:9999`。
- WSS 每次连接都重新读取设备端口，核对型号和 MAC。设备证书通常不含动态分配的 IP 地址，Monitor 使用内置的 Creality CA 验证证书链和有效期，要求同一轮 HTTPS 与 WSS 的设备证书一致。此验证仅用于打印机连接，不向 Windows 安装证书，不做在线吊销查询。内置公开证书 `src/BambuBar.Core/Resources/creality-lan-ca.crt` 来自 Creality Print 源码的 `resources/cert/ca.crt`。
- WSS 通过打印机原生消息读取状态、喷嘴和耗材数据，不使用明文 Moonraker。点击“查看摄像头”时，Monitor 通过当前 WSS 会话申请视频令牌，使用设备声明的 HTTPS 视频端口完成 WebRTC 协商。WebView2 只接收视频，不采集电脑摄像头或麦克风。最小化暂停播放，关闭后断开。设备需支持加密信令和 H.264 视频。
- 打印任务进行中，Monitor 优先匹配任务文件的缩略图。未找到时请求设备的当前任务图片。两条 HTTPS 路径均校验当前设备证书，视频令牌和文件索引不会写入状态缓存。旧 WS 设备的摄像头仍使用 go2rtc，缩略图仍使用 Moonraker 和 G-code 文件头。
- WSS 设备的 HTTPS 媒体请求失败时不会改用明文。摄像头不可用时可检查打印机的局域网视频权限后点击“重新连接”。

默认回归测试使用本地样本。如需验证已在 Creality Print 中保存的 WSS 打印机，可设置环境变量 `CREALITY_TEST_WSS_HOST` 为设备的局域网 IPv4 地址，然后运行下列只读测试。K3 用例需要四个喷嘴和已连接的 CFS。此测试使用内存配置，不发送打印控制命令。

    dotnet run --project tests/CrealityBar.Verification -c Release -- tests/CrealityBar.Verification/Fixtures --wss-live

可选的 `--wss-thumbnail-live` 测试使用同一个环境变量，读取设备的文件索引并验证已有任务的 HTTPS 缩略图。此项要求设备上至少存在一个有缩略图的任务，不输出任务名称或保存图片。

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
