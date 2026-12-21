using System.Globalization;
using System.Text.RegularExpressions;
using BambuBar.Models;
using BambuBar.Services;

namespace BambuBar.UI;

/// <summary>Small, opt-in localization layer. The original English strings remain the source of truth.</summary>
public static class L10n
{
    private const string Key = "language";
    private static readonly Dictionary<string, string> PrinterStates = new(StringComparer.Ordinal)
    {
        [JobState.Idle.Title()] = "空闲",
        [JobState.Printing.Title()] = "正在打印",
        [JobState.Finished.Title()] = "打印完成",
        [JobState.Failed.Title()] = "打印失败",
        [JobState.Failed.Title(canceled: true)] = "打印终止",
        [JobState.Paused.Title()] = "打印已暂停",
        [JobState.Pausing.Title()] = "暂停中",
        [JobState.Stopping.Title()] = "停止中",
        [JobState.Restoring.Title()] = "恢复中",
        [JobState.Preparing.Title()] = "准备中",
        ["Offline"] = "离线",
    };

    private static readonly Dictionary<string, string> Chinese = new(StringComparer.Ordinal)
    {
        ["Four-spool rack"] = "四卷料架",
        ["Camera unavailable"] = "摄像头暂不可用",
        ["Live camera"] = "实时画面",
        ["Camera paused while minimized"] = "视频已随窗口最小化暂停",
        ["Camera pauses when minimized and disconnects when closed."] = "最小化时暂停视频，恢复后重新连接；关闭窗口后断开",
        ["Unpin window"] = "取消置顶",
        ["Preview palette"] = "展开主题预览",
        ["Desktop widgets keep a dark background. Accent colors follow your theme."] = "桌面组件固定使用深色背景，强调色跟随当前主题",
        ["Demo data · choose a size and state"] = "演示数据 · 选择尺寸与状态",
        ["Enter a printer IP to connect"] = "请填写打印机 IP",
        ["Enter the printer IP on the same network. Save after the connection check succeeds."] = "填写同一局域网内的打印机 IP，连接检查通过后保存",
        ["Advanced connection details"] = "高级连接说明",
        ["Color themes"] = "配色主题",
        ["Saved automatically"] = "自动保存",
        ["Choose a palette. The window, tray and widgets update immediately."] = "配色即时保存；桌面组件保留深色底，强调色跟随主题",
        ["Solar Atelier"] = "01 · 骄阳钴蓝",
        ["Paper & Matcha"] = "02 · 羊皮纸与抹茶",
        ["Blue Hour"] = "03 · 深雾蓝与月光",
        ["Carbon Signal"] = "04 · 冷纸与绯红",
        ["Botanical Pop"] = "05 · 草木与泡泡糖",
        ["Midnight Violet"] = "06 · 午夜紫罗兰",
        ["Sunset Studio"] = "07 · 落日丁香",
        ["Confident cobalt, a sunlit highlight and vermilion details."] = "钴蓝建立秩序，亮黄聚焦视线，朱砂点睛。",
        ["Warm paper, editorial black and a fresh matcha accent."] = "浅中性底色、书卷黑文字与抹茶绿重点",
        ["Quiet blue, crisp white and precise orange highlights."] = "深雾蓝沉稳克制，月白通透，朱橘强调重点。",
        ["Cool paper, carbon typography and a clear red accent."] = "冷纸留白，碳黑构建层次，绯红传达信号。",
        ["Fresh green with restrained lemon and pink highlights."] = "草木绿为主，柠檬黄与泡泡糖粉轻量点缀。",
        ["A deep black canvas, silver typography and electric violet."] = "午夜黑承托银白信息，电光紫带来静谧科技感。",
        ["Warm orange, lilac structure and soft blossom surfaces."] = "中性底色、丁香紫重点与橙粉辅助配色",
        ["Overview"] = "概览", ["All Printers"] = "全部打印机", ["Printer"] = "打印机", ["Printers"] = "打印机",
        ["Filament"] = "耗材", ["Widgets"] = "桌面组件", ["Settings"] = "设置", ["About"] = "关于",
        ["Camera"] = "摄像头",
["View camera"] = "查看摄像头",
["Keep on top"] = "窗口置顶",
["Reconnecting camera…"] = "正在重新连接…",
        ["Reconnect camera"] = "重新连接",
["Pinned above other windows"] = "已置顶",
["Camera connects only while this window is open."] = "仅在打开画面窗口时连接摄像头，关闭后自动断开。",
["Camera component unavailable"] = "摄像头组件不可用",
["Install Microsoft Edge WebView2 Runtime, then reopen the camera."] = "请安装 Microsoft Edge WebView2 运行时，然后重新打开摄像头。",
["Get WebView2 Runtime"] = "安装 WebView2 运行时",
["Loading preview…"] = "加载任务预览…",
["No task preview"] = "暂无任务缩略图",
["The print file has no available thumbnail."] = "此打印文件暂未提供可用的缩略图。",
["Current print preview"] = "当前打印任务缩略图",
        ["Original Windows project"] = "原 Windows 开源项目",
        ["Welcome to Creality Monitor"] = "欢迎使用 Creality Monitor", ["Add a Creality printer"] = "添加创想打印机",
        ["Print status, filament and desktop widgets — connected to Creality Print compatible printers."] = "查看打印状态、耗材和桌面组件，连接 Creality Print 兼容打印机。",
        ["Choose a printer"] = "选择打印机", ["Connection"] = "连接", ["Refresh list"] = "刷新列表",
        ["Import Creality settings…"] = "导入 Creality 设置…", ["Add Printer…"] = "添加打印机…",
        ["Add all saved printers"] = "添加全部已保存打印机", ["Printer IP"] = "打印机 IP",
        ["Display name"] = "显示名称", ["API key (optional)"] = "API Key（可选）", ["Connect"] = "连接",
        ["Connecting…"] = "连接中…", ["Cancel"] = "取消", ["Reconnect"] = "重新连接", ["Change…"] = "更改…",
        ["Save"] = "保存", ["Revert"] = "还原", ["Forget Printer…"] = "移除打印机…",
        ["Open Creality Print"] = "打开 Creality Print", ["No printer set up yet."] = "尚未设置打印机。",
        ["No cloud account is required."] = "无需云账号。", ["Checking the printer…"] = "正在检查打印机…",
        ["Connection failed: "] = "连接失败：", ["Connected. You can add another printer here."] = "已连接，可在此继续添加打印机。",
        ["Network"] = "网络", ["Live View"] = "实时画面", ["Firmware"] = "固件",
        ["Temperatures & cooling"] = "温度与散热", ["Temperatures & airflow"] = "温度与气流",
        ["Speed"] = "速度", ["Nozzle"] = "喷嘴", ["Door"] = "舱门", ["Light"] = "灯光",
        ["Part cooling"] = "部件冷却",
        ["Chamber"] = "腔体", ["Nozzles"] = "喷嘴", ["Bed"] = "热床", ["Fans"] = "风扇",
        ["Four-spool rack / CFS"] = "四卷料架 / CFS", ["Device-reported slots"] = "设备报告的料槽",
        ["One, up to"] = "单喷嘴，最高", ["Two, up to"] = "双喷嘴，最高", ["Updates"] = "更新",
        ["Check Now"] = "立即检查", ["Download"] = "下载", ["Checking…"] = "检查中…",
        ["Check for updates automatically"] = "自动检查更新", ["Tray icon"] = "托盘图标",
        ["Open at sign-in"] = "登录时启动", ["Show Widgets"] = "显示桌面组件",
        ["Print finished"] = "打印完成", ["Print failed, canceled or an error"] = "打印失败、打印终止或出错",
        ["Print paused (filament runout, user)"] = "打印已暂停（断料或用户操作）", ["Print started"] = "打印开始",
        ["Ask before stopping a print"] = "停止打印前询问", ["Desktop widgets"] = "桌面组件",
        ["Language"] = "语言", ["System default"] = "跟随系统", ["中文"] = "中文", ["English"] = "English",
        ["Current: Chinese"] = "当前：中文", ["Current: English"] = "当前：英文",
        ["No printer"] = "无打印机", ["Set up to begin"] = "完成设置后开始",
        ["Connected"] = "已连接", ["Unknown"] = "未知", ["Open Startup Apps"] = "打开启动应用",
        ["Automatic"] = "自动", ["Showing"] = "当前显示", ["Show"] = "显示",
        ["While printing, show"] = "打印时显示", ["Icon"] = "图标", ["Percent"] = "百分比",
        ["Remaining"] = "剩余量", ["Version"] = "版本", ["About this app"] = "关于此应用",
        ["Official Creality Print model image"] = "Creality Print 官方机型图片",
        ["Pause"] = "暂停",
        ["Resume"] = "继续",
        ["Stop"] = "停止",
        ["Stop…"] = "停止…",
        ["Refresh"] = "刷新",
        ["Name"] = "名称",
        ["Model"] = "机型",
        ["Serial number"] = "序列号",
        ["Status"] = "状态",
        ["IP address"] = "IP 地址",
        ["Notifications"] = "通知",
        ["Controls"] = "控制",
        ["Open"] = "开启",
        ["Closed"] = "关闭",
        ["Close"] = "关闭",
        ["Minimize"] = "最小化",
        ["Maximize"] = "最大化",
        ["Restore"] = "还原",
        ["On"] = "开启",
        ["Off"] = "关闭",
        ["Read only"] = "只读",
        ["No sensor"] = "无传感器",
        ["Part"] = "部件",
        ["Hotend"] = "热端",
        ["layers"] = "层",
        ["Left"] = "左侧",
        ["Right"] = "右侧",
        ["Getting ready"] = "准备中",
        ["Untitled print"] = "未命名打印任务",
        ["Needs attention"] = "需要处理",
        ["Clear the plate to print again"] = "清理打印平台后可再次打印",
        ["Estimating…"] = "估算中…",
        ["Heating"] = "加热中",
        ["Done"] = "完成",
        ["Empty"] = "空",
        ["Selected"] = "已选用",
        ["Feed needed"] = "需要进料",
        ["Empty slot"] = "空料槽",
        ["Remaining: unknown"] = "剩余量未知",
        ["Load a spool to see it here"] = "装入耗材后在此显示",
        ["External spool"] = "外置料架",
        ["No printer set up"] = "尚未设置打印机",
        ["Printer offline"] = "打印机离线",
        ["No material system reported"] = "设备未报告供料系统",
        ["CFS, four-spool rack and external-holder data appear when reported by this device."] = "设备报告后，将显示 CFS、四卷料架和外置料架信息。",
        ["Device-reported CFS, four-spool rack and external holder"] = "设备报告的 CFS、四卷料架和外置料架",
        ["Filament appears once Creality Monitor is connected."] = "连接打印机后显示耗材信息。",
        ["Set up your printer on the Printer page."] = "请在“打印机”页面设置设备。",
        ["The external holder can’t weigh the spool."] = "外置料架无法测量料卷重量。",
        ["This firmware does not provide a verified remaining percentage or spool weight."] = "当前固件未提供可靠的剩余百分比或料卷重量。",
        ["Open frame"] = "开放式机架",
        ["Enclosed"] = "封闭式腔体",
        ["Enclosed, with temperature sensor"] = "封闭式腔体，带温度传感器",
        ["Open Creality Monitor"] = "打开 Creality Monitor",
        ["Quit Creality Monitor"] = "退出 Creality Monitor",
        ["Quit"] = "退出",
        ["Widgets…"] = "桌面组件…",
        ["Settings…"] = "设置…",
        ["Turn Chamber Light Off"] = "关闭腔体灯",
        ["Turn Chamber Light On"] = "打开腔体灯",
        ["Turn the chamber light off"] = "关闭腔体灯",
        ["Turn the chamber light on"] = "打开腔体灯",
        ["Checking for Updates…"] = "正在检查更新…",
        ["Check for Updates…"] = "检查更新…",
        ["Show another printer"] = "切换打印机",
        ["Show one printer"] = "显示单台打印机",
        ["Show all printers"] = "显示全部打印机",
        ["Shown in the tray"] = "显示在托盘中",
        ["Printer in the tray"] = "托盘显示的打印机",
        ["Creality Monitor watches all of them at once."] = "Creality Monitor 会同时监测所有已添加的打印机。",
        ["Refresh the Creality Print device list after an IP change."] = "IP 变更后，请刷新 Creality Print 的设备列表。",
        ["Notifications appear in Windows' notification center; click one to show that printer. Focus assist and Do Not Disturb can hold them back."] = "通知显示在 Windows 通知中心，点击即可查看对应打印机。专注助手和勿扰模式可能会屏蔽通知。",
        ["Controls use the same LAN commands as Creality Print. A command is confirmed only after matching printer telemetry arrives."] = "控制采用与 Creality Print 相同的局域网命令，收到对应设备状态回报后才确认成功。",
        ["See what each widget size shows, put your printers on the desktop, and choose where they sit."] = "预览不同尺寸的桌面组件，将打印机状态放到桌面并自由摆放。",
        ["Automatic shows whichever printer is busy (paused first, then printing), otherwise the one you last looked at."] = "自动优先显示已暂停打印的设备，其次是正在打印的设备；没有任务时显示最近查看的设备。",
        ["The tray icon shows the printer, with the part rising inside it as it prints."] = "托盘图标以打印机示意图展示打印进度。",
        ["The tray icon shows the percentage, with a bar of the progress under it."] = "托盘图标显示百分比，下方附有进度条。",
        ["The tray icon shows the time left in hours or minutes, with a bar of the progress under it."] = "托盘图标显示剩余小时或分钟，下方附有进度条。",
        ["The tray icon shows the printer filling as it prints; hover it for the percentage and time left."] = "托盘图标展示打印进度，悬停可查看百分比和剩余时间。",
        ["Creality Monitor is turned off in Settings → Apps → Startup, so Windows won't start it."] = "Creality Monitor 已在“设置 → 应用 → 启动”中被禁用，Windows 不会自动启动它。",
        ["At sign-in Creality Monitor starts in the notification area only, without a window. Click the tray icon, or run Creality Monitor again, to see this window. If the icon is hidden, drag it out of the overflow (^) onto the taskbar, or turn it on in Settings → Personalization → Taskbar."] = "登录后程序仅在托盘启动。点击托盘图标或再次运行程序可打开窗口。若图标隐藏，请从托盘折叠菜单（^）拖到任务栏，或在“设置 → 个性化 → 任务栏”中启用。",
        ["Open Creality Monitor at sign-in"] = "登录时启动 Creality Monitor",
        ["1  Choose a printer"] = "1  选择打印机",
        ["2  Connection"] = "2  连接设置",
        ["Enter the printer IP, or pick a device saved in Creality Print. No cloud account is required."] = "输入打印机 IP，或选择 Creality Print 中已保存的设备。无需云账号。",
        ["Enter an IP for automatic detection. WSS uses HTTPS device information and a verified certificate. Standard WS uses port 9999 and optional Moonraker on port 7125."] = "输入 IP 可自动识别连接方式。WSS 通过 HTTPS 获取设备信息并验证证书。普通 WS 使用 9999 端口，可通过 7125 端口的 Moonraker 补充状态。",
        ["Printer IP, ws://host:port or wss://IP"] = "打印机 IP、ws://主机:端口 或 wss://IP",
        ["Choose Creality Print deviceInfo.json"] = "选择 Creality Print 的 deviceInfo.json",
        ["WSS · Encrypted"] = "WSS · 加密连接",
        ["WSS verifies the printer certificate and device identity before connecting."] = "连接前将验证打印机证书和设备身份，并通过 WSS 加密连接。",
        ["Cannot verify the HTTPS certificate. For a known WS-only printer, enter ws://IP:9999."] = "无法验证 HTTPS 证书。如果确认是仅支持普通 WS 的旧设备，请输入 ws://打印机IP:9999。",
        ["The printer certificate could not be verified."] = "无法验证打印机证书，请检查设备和系统时间。",
        ["The printer identity does not match the saved device."] = "打印机身份与已保存的设备不符，请确认 IP 地址。",
        ["A secure printer requires WSS."] = "此打印机需要通过 WSS 连接。",
        ["Invalid secure printer information."] = "设备返回的身份信息或加密端口无效。",
        ["Secure printer information unavailable."] = "无法获取打印机的加密连接信息。",
        ["Enter the printer's IPv4 address for WSS."] = "请使用打印机的 IPv4 地址建立 WSS 连接。",
        ["Some printers could not be verified. Select a printer to retry."] = "部分打印机未通过验证，请选择对应设备重试。",
        ["Certificate not trusted"] = "证书不受信任",
        ["Control connection unavailable. Check the printer LAN permissions and connection settings."] = "控制连接不可用，请检查打印机局域网权限和连接设置。",
        ["The control connection is unavailable. Check the printer IP and LAN permissions."] = "控制连接不可用，请检查打印机 IP 和局域网权限。",
        ["Creality Monitor disconnects and removes the access code from Windows Credential Manager. Print history stays."] = "将断开打印机并删除 Windows 凭据管理器中的访问密钥，打印历史仍会保留。",
        ["Send a job from Creality Print or the printer and it shows up here."] = "从 Creality Print 或打印机发起任务后，即可在此查看。",
        ["Resume the print"] = "继续打印",
        ["Pause the print"] = "暂停打印",
        ["Stop the print"] = "停止打印",
        ["Try Again"] = "重试",
        ["Creality Monitor keeps trying in the background."] = "Creality Monitor 会在后台持续尝试连接。",
        ["Connect your printer"] = "连接打印机",
        ["Reading Creality Print devices…"] = "正在读取 Creality Print 设备…",
        ["Set Up…"] = "设置…",
        ["Later"] = "稍后",
        ["Connecting"] = "连接中",
        ["Access code rejected"] = "访问密钥被拒绝",
        ["Can't verify the printer"] = "无法验证打印机",
        ["Ask the printer for a full status report"] = "请求打印机返回完整状态",
        ["Refreshing…"] = "刷新中…",
        ["Updated just now"] = "刚刚更新",
        ["Set up Creality Monitor"] = "设置 Creality Monitor",
        ["Open the app to connect your printer"] = "打开应用连接打印机",
        ["Enter the access code again in the app"] = "请在应用中重新输入访问密钥",
        ["Waiting for the printer"] = "等待打印机响应",
        ["Open the app"] = "打开应用",
        ["No connection"] = "未连接",
        ["Waiting"] = "等待中",
        ["left"] = "剩余",
        ["Starting soon"] = "即将开始",
        ["Print failed"] = "打印失败",
        ["Just now"] = "刚刚",
        ["Part fan"] = "部件风扇",
        ["Open Creality Monitor, pick your printer and enter its access code. Progress, temperatures and filament show up here."] = "打开 Creality Monitor，选择打印机并输入访问密钥，即可在此查看进度、温度和耗材。",
        ["Creality Monitor shows the printer here again as soon as it's back on the network."] = "打印机重新联网后，会在此恢复显示。",
        ["Your printers on the desktop, in three sizes."] = "将打印机状态放到桌面，支持三种尺寸。",
        ["Click a size below. The widget appears at the top right of your main screen."] = "点击下方尺寸，组件将显示在主屏幕右上角。",
        ["Drag it where you want it. It stays under your other windows, like a desktop widget, and comes back there next time."] = "拖动到合适位置；组件默认位于其他窗口下方，下次启动会恢复位置。",
        ["**Right-click** a widget to choose its printer, size, or to keep it above other windows. Add one widget per printer to watch them side by side; a widget left on **Follow the tray icon** shows the tray's printer."] = "**右键点击**组件可选择打印机、尺寸或置顶。可为每台打印机添加组件；选择**跟随托盘图标**时，将显示托盘当前设备。",
        ["**Right-click** a widget to change its size or keep it above other windows. Add more printers later and each widget can show a different one."] = "**右键点击**组件可更改尺寸或置顶。添加更多打印机后，可为不同设备分别设置组件。",
        ["One widget is on your desktop."] = "桌面上已有 1 个组件。",
        ["Add a widget"] = "添加桌面组件",
        ["Small"] = "小型",
        ["Medium"] = "中型",
        ["Large"] = "大型",
        ["Add Small"] = "添加小型组件",
        ["Add Medium"] = "添加中型组件",
        ["Add Large"] = "添加大型组件",
        ["Progress"] = "进度",
        ["Time left"] = "剩余时间",
        ["Finish time"] = "完成时间",
        ["Layers"] = "层数",
        ["Stage & pause reason"] = "阶段与暂停原因",
        ["Temperatures"] = "温度",
        ["Material slots"] = "耗材料槽",
        ["Live drawing"] = "机型展示",
        ["Errors"] = "错误",
        ["Last print"] = "上次打印",
        ["Follow the tray icon"] = "跟随托盘图标",
        ["Keep Above Other Windows"] = "置于其他窗口上方",
        ["Size"] = "尺寸",
        ["Remove Widget"] = "移除组件",
        ["The essentials at a glance: a progress ring with the percentage, time left and when it'll be done. Paused, it says why; finished, how long ago; idle, the temperatures and loaded spools."] = "快速查看百分比、剩余时间和预计完成时间。暂停时显示原因，完成后显示结束时间，空闲时显示温度和耗材。",
        ["The printer as it is: the part growing in the filament's colour, the job and its progress, finish time and layers, and nozzle, bed and chamber temperatures."] = "显示机型图片、任务、进度、完成时间、层数，以及喷嘴、热床和腔体温度。",
        ["Everything: progress and timing, temperature tiles, every reported spool with what's left, the newest error in plain words, and how the last print went."] = "完整展示进度、时间、温度、设备报告的耗材余量、最近错误，以及上次打印结果。",
        ["This copy"] = "当前版本",
        ["System"] = "系统",
        ["License"] = "许可证",
        ["MIT, free and open source"] = "MIT，免费开源",
        ["For bug reports"] = "反馈问题",
        ["Copy Version Info"] = "复制版本信息",
        ["Copied"] = "已复制",
        ["How it works"] = "工作方式",
        ["Privacy"] = "隐私",
        ["Links"] = "相关链接",
        ["Credits"] = "致谢",
        ["Project on GitHub"] = "GitHub 原项目",
        ["Release Notes"] = "原项目发行说明",
        ["Report an Issue"] = "反馈问题",
        ["The original macOS app"] = "macOS 原版应用",
        ["Your Creality printer, one click away in the notification area."] = "在系统托盘中一键查看创想打印机。",
        ["Creality Monitor uses the Creality Print LAN WebSocket protocol (9999) and optional Moonraker status (7125). Standard LAN traffic is unencrypted; use a trusted local network. WSS certificate verification is never bypassed."] = "Creality Monitor 使用 Creality Print 局域网 WebSocket 协议（9999），并可读取 Moonraker 状态（7125）。普通局域网通信未加密，请在可信网络使用；WSS 证书验证始终保留。",
        ["The printer streams its status about once a second. Creality Monitor shows it in the notification area, keeps a short history of your prints, and draws its desktop widgets from the same live data."] = "应用接收打印机实时状态，在托盘和桌面组件中展示，并保存近期打印记录。",
        ["No account, no cloud, no analytics. Creality Monitor talks to your printer on your network, and the access code is stored in Windows Credential Manager."] = "无需账号、云服务或分析跟踪。应用通过本地网络连接打印机，访问密钥保存在 Windows 凭据管理器中。",
        ["This local adaptation has no release feed."] = "此本地适配版暂无在线更新源",
        ["Based on Bambu Bar by rolottr and the Windows port by Precog29 (MIT). Creality adaptation retains their UI, widgets and notification design."] = "基于 rolottr 的 Bambu Bar 与 Precog29 的 Windows 移植版（MIT），保留其界面、桌面组件和通知设计。",
        ["Creality mappings were verified against installed Creality Print resources and read-only SPARKX i8 telemetry. Unknown measurements are not fabricated. Control commands were validated against a local simulator, not executed on your printer."] = "机型映射参考本地 Creality Print 资源，并通过 SPARKX i8 只读状态验证。未知数据保持未知；控制命令通过本地模拟器验证，未在实机上执行。",
        ["The inherited interactive 3D drawings are generic visual approximations, not accurate SPARKX i8 CAD."] = "机型封面来自本地 Creality Print 官方资源。可在设置中切换到保留的通用 3D 示意图；该示意图不是机型的精确 CAD。",
        ["Bambu Lab, Bambu Studio and P2S are trademarks of Bambu Lab. Creality Monitor is an independent local adaptation, not affiliated with or endorsed by Creality or Bambu Lab."] = "Bambu Lab、Bambu Studio 和 P2S 为拓竹商标。Creality Monitor 是独立本地适配版，与创想或拓竹无隶属或背书关系。",
        ["Up to date"] = "已是最新版本",
        ["Not checked yet"] = "尚未检查",
        ["Couldn’t check"] = "无法检查",
        ["Couldn’t check for updates"] = "无法检查更新",
        ["Creality Monitor is up to date"] = "Creality Monitor 已是最新版本",
        ["Model image unavailable"] = "暂无该机型官方封面",
        ["Rename this printer in Creality Monitor"] = "修改 Creality Monitor 中的打印机名称",
        ["Only in Creality Monitor, for the tray, window and widgets. The printer keeps its own name."] = "名称仅用于 Creality Monitor 的托盘、窗口和桌面组件，不修改打印机自身名称。",
        ["Aux"] = "辅助",
        ["Drying"] = "烘干中",
        ["Door open"] = "舱门已打开",
        ["Standard"] = "标准",
        ["Silent"] = "静音",
        ["Sport"] = "运动",
        ["Ludicrous"] = "极速",
        ["Printer icon"] = "打印机图标",
        ["Percentage"] = "百分比",
        ["Time remaining"] = "剩余时间",
        ["Stopping…"] = "正在停止…",
        ["Pausing…"] = "正在暂停…",
        ["Resuming…"] = "正在继续…",
        ["The print can't be resumed after it's stopped."] = "停止后无法继续当前打印任务。",
        ["The printer refused the command."] = "打印机拒绝了该命令。",
        ["The printer isn't reachable on the network."] = "无法通过网络连接打印机。",
        ["AMS A slot 4 filament has run out. Please insert a new filament."] = "演示：料槽 4 耗材已耗尽，请装入新耗材。",
        ["Demo: material slot 4 needs filament. Insert a spool to continue."] = "演示：料槽 4 需要耗材，装料后可继续。",
        ["The nozzle is clogged with filament. The print has been stopped."] = "喷嘴堵塞，打印已停止。",
        ["Skip This Version"] = "跳过此版本",
        ["Wi-Fi excellent"] = "Wi-Fi 信号极佳",
        ["Wi-Fi good"] = "Wi-Fi 信号良好",
        ["Wi-Fi fair"] = "Wi-Fi 信号一般",
        ["Wi-Fi weak"] = "Wi-Fi 信号较弱",
        ["Wi-Fi poor"] = "Wi-Fi 信号差",
        ["Ethernet"] = "以太网",
        ["Hardened steel"] = "硬化钢",
        ["Stainless steel"] = "不锈钢",
        ["Tungsten carbide"] = "碳化钨",
        ["yesterday"] = "昨天",
        ["Target"] = "目标",
        ["Temperature unavailable"] = "温度暂未上报",
    };

    public static int Version { get; private set; }

    public static bool IsChinese
    {
        get
        {
            var saved = AppArguments.Current.Value("--language") ?? SettingsStore.Shared.GetString(Key);
            if (saved == "zh") return true;
            if (saved == "en") return false;
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName.Equals("zh", StringComparison.OrdinalIgnoreCase);
        }
    }

    private static readonly Dictionary<string, string> ChineseIgnoreCase = BuildIgnoreCase();
    private static readonly Dictionary<string, string> TranslationCache = new(StringComparer.Ordinal);
    private static readonly Regex MaterialUnitRegex = new(@"^four-spool rack(?= |$)", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);
    private static readonly (Regex Pattern, string Replacement)[] UnitRegexes =
    [
        (new(@"(?<![A-Za-z0-9])([0-9]+)h(?=$| )", RegexOptions.Compiled | RegexOptions.CultureInvariant), "$1 小时"),
        (new(@"(?<![A-Za-z0-9])([0-9]+)m(?=$| )", RegexOptions.Compiled | RegexOptions.CultureInvariant), "$1 分钟"),
        (new(@"(?<![A-Za-z0-9])([0-9]+)d(?=$| )", RegexOptions.Compiled | RegexOptions.CultureInvariant), "$1 天"),
        (new(@"([0-9]+) hr[.] ago", RegexOptions.Compiled | RegexOptions.CultureInvariant), "$1 小时前"),
        (new(@"([0-9]+) min[.] ago", RegexOptions.Compiled | RegexOptions.CultureInvariant), "$1 分钟前"),
        (new(@"([0-9]+) sec[.] ago", RegexOptions.Compiled | RegexOptions.CultureInvariant), "$1 秒前"),
        (new(@"\btomorrow\b", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant), "明天"),
    ];

    private static Dictionary<string, string> BuildIgnoreCase()
    {
        var map = new Dictionary<string, string>(Chinese.Count, StringComparer.OrdinalIgnoreCase);
        foreach (var pair in Chinese) map.TryAdd(pair.Key, pair.Value);
        return map;
    }

    public static string MaterialUnit(string title)
    {
        if (!IsChinese) return title;
        return MaterialUnitRegex.Replace(title, "四卷料架");
    }

    public static string T(string text)
    {
        if (!IsChinese || string.IsNullOrEmpty(text)) return text;
        if (PrinterStates.TryGetValue(text, out var state)) return state;
        if (Chinese.TryGetValue(text, out var exact)) return exact;
        lock (TranslationCache)
            if (TranslationCache.TryGetValue(text, out var cached)) return cached;
        var translated = TranslateChinese(text);
        lock (TranslationCache)
        {
            if (TranslationCache.Count >= 4096) TranslationCache.Clear();
            TranslationCache[text] = translated;
        }
        return translated;
    }

    private static string TranslateChinese(string text)
    {
        if (ChineseIgnoreCase.TryGetValue(text, out var known)) return known;
        text = MaterialUnitRegex.Replace(text, "四卷料架");
        if (text.Contains(" · ")) return string.Join(" · ", text.Split(" · ").Select(T));
        var space = text.IndexOf(' ');
        if (space > 0 && int.TryParse(text.AsSpan(0, space), out var count) && PrinterStates.TryGetValue(text[(space + 1)..], out var state))
            return $"{count} 台{state}";
        foreach (var (regex, replacement) in CompiledPatterns)
            if (regex.IsMatch(text))
                return Units(regex.Replace(text, replacement));
        return Units(text);
    }

    private static string Units(string text)
    {
        var hasDigit = false;
        foreach (var ch in text)
        {
            if (ch is >= '0' and <= '9') { hasDigit = true; break; }
        }
        if (!hasDigit && !text.Contains("tomorrow", StringComparison.OrdinalIgnoreCase)) return text;
        foreach (var (regex, replacement) in UnitRegexes) text = regex.Replace(text, replacement);
        return text;
    }

    private static readonly (string Pattern, string Replacement)[] Patterns =
    [
        (@"^Stop “(.+)”[?]$", "停止“$1”？"),
        (@"^On (.+)[.] The print can't be resumed after it's stopped[.]$", "在 $1 上停止打印后，无法继续当前任务。"),
        (@"^Nozzle ([0-9]+)$", "喷嘴$1"),
        (@"^([0-9]+) nozzles$", "$1 个喷嘴"),
        (@"^Updated ([0-9]+)s ago$", "$1 秒前更新"), (@"^Updated (.+)$", "更新于 $1"),
        (@"^(.+) left$", "剩余 $1"), (@"^Done (.+)$", "预计 $1 完成"),
        (@"^Firmware (.+)$", "固件 $1"), (@"^At (.+)$", "目标 $1"),
        (@"^Heating to (.+)$", "加热至 $1"), (@"^Cooling to (.+)$", "冷却至 $1"),
        (@"^Version (.+) for Windows$", "Windows 版本 $1"), (@"^Version (.+)$", "版本 $1"),
        (@"^Add all ([0-9]+) saved printers$", "添加全部 $1 台已保存打印机"),
        (@"^Imported ([0-9]+) device entries\.$", "已导入 $1 台设备。"),
        (@"^([0-9]+) printers$", "$1 台打印机"),
        (@"^([0-9]+) spools? loaded$", "已装入 $1 卷耗材"), (@"^([0-9]+) loaded$", "已装入 $1 卷耗材"),
        (@"^selected (.+)$", "已选择 $1"), (@"^(.+) of filament on hand$", "可用耗材 $1"),
        (@"^([0-9]+)% humidity$", "湿度 $1%"), (@"^Humidity ([0-9]+)(?: of |/)5$", "湿度 $1/5"),
        (@"^([0-9]+) widgets are on your desktop\.$", "桌面上已有 $1 个组件。"),
        (@"^One, up to (.+)$", "单喷嘴，最高 $1"), (@"^Two, up to (.+)$", "双喷嘴，最高 $1"),
        (@"^Up to (.+)$", "最高 $1"), (@"^Heated, up to (.+)$", "主动加热，最高 $1"),
        (@"^Connecting to (.+)…$", "正在连接 $1…"), (@"^(.+) is offline$", "$1 已离线"),
        (@"^Forget (.+)\?$", "移除 $1？"), (@"^Use “(.+)”$", "使用“$1”"),
        (@"^The printer calls itself “(.+)”\. This name is only used in Creality Monitor\.$", "打印机自身名称为“$1”。此处名称仅用于 Creality Monitor。"),
        (@"^Print speed: (.+)$", "打印速度：$1"), (@"^Last: (.+)$", "上次任务：$1"),
        (@"^Finished (.+)$", "$1打印完成"), (@"^took (.+)$", "用时 $1"),
        (@"^Stopped at layer ([0-9]+) of ([0-9]+)$", "停止于第 $1 层，共 $2 层"),
        (@"^Connection failed: (.+) Check the IP and LAN access settings\.$", "连接失败：$1。请检查 IP 和局域网访问设置。"),
        (@"^Could not open Creality Print: (.+)$", "无法打开 Creality Print：$1"),
        (@"^Prints at (.+)$", "打印温度 $1"), (@"^Layer (.+)$", "层数 $1"),
        (@"^Only in Creality Monitor\. The printer still calls itself “(.+)”; rename it on the printer\.$", "仅用于 Creality Monitor，打印机自身名称仍为“$1”。")
    ];

    private static readonly (Regex Pattern, string Replacement)[] CompiledPatterns =
        [.. Patterns.Select(p => (new Regex(p.Pattern, RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant), p.Replacement))];

    public static void SetLanguage(string language)
    {
        SettingsStore.Shared.Set(Key, language);
        Version++;
        Live.Invalidate();
    }
}
