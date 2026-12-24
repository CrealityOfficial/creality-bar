using System.Text.Json.Nodes;
using BambuBar.Models;
using BambuBar.Protocol;
using BambuBar.Services;

internal static class ErrorChecks
{
    private sealed class Notifications : INotifier
    {
        public List<(string Title, string Body, string Id)> Posts { get; } = [];
        public void RequestAuthorization() { }
        public void Post(string title, string body, string id) => Posts.Add((title, body, id));
    }

    public static void Run(Action<bool, string> check)
    {
        const string externalSpool = "[FR0122] 外置料架耗材使用中，如需使用CFS进行打印，请先退出外置料架耗材后重新发起打印";
        var settings = new SettingsStore(null);
        settings.Set("language", "zh");
        var notifications = new Notifications();
        var store = new PrinterStore(settings, new MemoryCredentialStore(), notifications, new HistoryStore(null));
        using var session = store.Add(new PrinterConfig { Host = "192.0.2.21", Name = "K2 Plus", Serial = "K2", ModelCode = "F008" });
        var report = new JsonObject { ["state"] = 0 };
        session.ShowDemoStatus(CrealityReportParser.Parse(report));
        report["err"] = new JsonObject { ["errcode"] = 1, ["key"] = 122, ["value"] = "[ ]" };
        var status = CrealityReportParser.Parse(report);
        session.ShowDemoStatus(status);
        session.ShowDemoStatus(status.DeepClone());
        check(notifications.Posts is [("K2 Plus: 错误", externalSpool, "creality-122.K2")],
            "K2 Plus sends the Creality Print FR0122 toast once, with the original notification ID");
        check(status.MostSevereIssue!.MessageFor(false).StartsWith("[FR0122] FR2358: Spool holder filament in use."),
            "English uses the device manager's original FR0122 description");

        report["err"] = new JsonObject { ["errcode"] = "FR0122", ["key"] = "122" };
        report["state"] = 3;
        var moon = new JsonObject { ["print_stats"] = new JsonObject { ["state"] = "error", ["message"] = "generic failure" } };
        check(CrealityReportParser.Parse(report, moon).MostSevereIssue?.MessageFor(true) == externalSpool,
            "String firmware code and native error take precedence over Moonraker failure text");
        report["err"] = new JsonObject { ["errcode"] = 0, ["key"] = 0 };
        check(CrealityReportParser.Parse(report, moon).MostSevereIssue?.Message == "generic failure",
            "Moonraker still supplies the error when the native fault clears");
        session.ShowDemoStatus(CrealityReportParser.Parse(report));
        settings.Set("language", "en");
        report["err"] = new JsonObject { ["errcode"] = 1, ["key"] = 2516 };
        session.ShowDemoStatus(CrealityReportParser.Parse(report));
        check(notifications.Posts.Last() == ("K2 Plus: Error", "[CB2516] Hotbed thermistor short circuit", "creality-2516.K2"),
            "Changing language selects the English title and description");
        check(CrealityErrors.Describe("2516", null, true) == "[CB2516] 热床热敏短路" &&
            CrealityErrors.Describe("2355", null, true).StartsWith("[BM2355] mcu任务调度失败"),
            "Printer cards and alerts share the localized CB and BM codes");

        report["err"] = new JsonObject { ["key"] = 201, ["errcode"] = 1 };
        check(CrealityReportParser.Parse(report, modelCode: "F039").MostSevereIssue?.DisplayCode == "XT0201" &&
            CrealityReportParser.Parse(report, modelCode: "F008").MostSevereIssue?.DisplayCode == "201",
            "K3 TF card overrides stay scoped to their model");
        report["err"] = new JsonObject { ["key"] = 3213, ["errcode"] = "te3213" };
        check(CrealityReportParser.Parse(report).MostSevereIssue?.DisplayCode == "TE3213" &&
            CrealityErrors.Describe("3213", null).StartsWith("[AD3213]"), "Disambiguate TE3213 and AD3213");

        CrealityReportParser.Merge(report, new JsonObject { ["err"] = new JsonObject { ["key"] = 122 } });
        check(CrealityReportParser.Parse(report).MostSevereIssue?.MessageFor(true) == externalSpool,
            "A changed fault key never reuses the previous string code");
        report["model"] = "F022";
        report["err"] = new JsonObject { ["key"] = 2939, ["errcode"] = 1, ["value"] = new JsonArray(1, "C") };
        check(CrealityReportParser.Parse(report).MostSevereIssue?.MessageFor(true) == "[FR2939] 3号料槽耗材用尽，请尽快插入耗材",
            "i7 maps the reported letter to the displayed slot");
        check(CrealityErrors.Describe("3239", """[2,"A"]""", true) == "[FR3239] 2A料槽耗材用尽，请尽快插入耗材" &&
            CrealityErrors.Describe("951302", "[3]", true).StartsWith("[951302] 3号料槽"), "CFS and numeric slot arguments");
        check(CrealityErrors.Describe("2870", """[1,"R","AUTO"]""", true).StartsWith("[FT2870] CFS2 1 右仓升温异常,主动烘干已停止!"),
            "CFS drying side and mode follow the UI language");
        check(CrealityErrors.Describe("2839", null, true).StartsWith("[TR0116] 当前耗材用尽") &&
            CrealityErrors.Describe("508", "[1024,2048,0.5]", true).Contains("1.0G/2.0G (50%)"),
            "Filament runout fallback and storage usage follow the device manager");
        report["err"] = new JsonObject { ["key"] = 2839, ["errcode"] = 1, ["value"] = new JsonArray(2, "B") };
        check(CrealityReportParser.Parse(report).MostSevereIssue?.MessageFor(true) == "[FR2839] 2B耗材用尽，请尽快插入耗材",
            "A multi-slot runout retains the reported slot");
        check(CrealityErrors.Describe("950000", null, true) == "[950000] 系统错误，可尝试重启" &&
            CrealityErrors.Describe("999999", "detail", true) == "[999999] 未知错误: detail",
            "Minified numeric keys and unknown error details are preserved");
    }
}
