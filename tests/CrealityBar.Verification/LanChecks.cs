using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json.Nodes;
using BambuBar.Models;
using BambuBar.Protocol;
using BambuBar.Services;

internal static class LanChecks
{
    internal static async Task Offline(Action<bool, string> check)
    {
        const string ip = "192.0.2.10";
        var info = JsonNode.Parse("""{"mac":"AA:BB:CC:00:00:01","model":"F039","wssPort":"8443","videoPort":9443}""")!.AsObject();
        var profile = CrealityWss.Parse(ip, info, "aabbcc000001", "F039", "test");
        check(profile.Mac == "AABBCC000001" && profile.WssPort == 8443 && profile.VideoPort == 9443, "Verified /info ports and MAC normalization");
        check(CrealityWss.NormalizeMac("192.168.100.200") == null, "An IPv4 address is never used as a device MAC");
        void Reject(string key, JsonNode? value)
        {
            var invalid = info.DeepClone().AsObject();
            invalid[key] = value;
            try { CrealityWss.Parse(ip, invalid, profile.Mac, profile.Model, "test"); }
            catch (IOException) { check(true, "Reject invalid or changed /info " + key); return; }
            throw new Exception("Unexpected /info acceptance: " + key);
        }
        Reject("mac", "aabbcc000002");
        Reject("model", "F030");
        Reject("wssPort", 0);
        Reject("videoPort", "65536");
        Reject("wssPort", "443/other");
        Reject("mac", null);

        using var key = RSA.Create(2048);
        var csr = new CertificateRequest("CN=Untrusted test device", key, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var unrelated = csr.CreateSelfSigned(DateTimeOffset.UtcNow.AddMinutes(-1), DateTimeOffset.UtcNow.AddDays(1));
        check(!CrealityWss.Trusted(unrelated, null), "Reject a device certificate outside the Creality CA");
        var config = new DiscoveredPrinter
        {
            Serial = profile.Mac, Host = ip, ModelCode = profile.Model, SecureConnection = true,
            DeviceMac = profile.Mac, WssPort = profile.WssPort, VideoPort = profile.VideoPort
        }.ToConfig("Lab");
        var settings = new SettingsStore(null);
        settings.SetObject("printers", new[] { config });
        var restored = settings.Get<PrinterConfig[]>("printers")!.Single();
        check(restored == config && PrinterConnection.NativeUri(restored) == new Uri("wss://192.0.2.10:8443/"), "WSS config survives restart");
        check(PrinterConnection.NativeUri(restored with { Host = "ws://192.0.2.10:9999" }).Scheme == "wss", "Saved WSS transport wins over a plaintext input");
        check(PrinterMedia.CameraEndpoint(config).Port == 9443, "Keep secure video port");
        check(await PrinterMedia.Thumbnail(config with { DeviceMac = null, Serial = "unknown" }, null, "sample.gcode", default) == null,
            "No thumbnail request without WSS device identity");
        bool refused = false;
        try { PrinterConnection.MoonUri(config, "printer/objects/list"); }
        catch (InvalidOperationException) { refused = true; }
        check(refused, "No plaintext Moonraker on WSS");
        var files = JsonNode.Parse("""
            [{"name":"task.gcode","path":"/one/task.gcode","thumbnail":"dir/single image.png"},
             {"name":"双盘 A","custom_types":3,"file":[
                {"name":"task.gcode","path":"/two/task.gcode","thumbnail":"/preview/plate 2.png"}]}]
            """)!.AsArray();
        check(CrealitySecureMedia.ThumbnailPath(files, "/two/task.gcode", "task.gcode") ==
            "/downloads/humbnail/%E5%8F%8C%E7%9B%98%20A/plate%202.png", "Match multi-plate path and escape UTF-8 segments");
        check(CrealitySecureMedia.ThumbnailPath(files, "/other/task.gcode", "task.gcode") == null,
            "Do not match another folder by filename when the job path is known");
        check(CrealitySecureMedia.ThumbnailPath(files, null, "task.gcode") == "/downloads/humbnail/single%20image.png",
            "Missing path uses a matching filename");
        files[1]!["name"] = "..";
        check(CrealitySecureMedia.ThumbnailPath(files, "/two/task.gcode", null) == null, "Reject thumbnail traversal");
        var task = JsonNode.Parse("""{"printFileName":"task.gcode","printStartTime":42,"printId":"job1"}""")!.AsObject();
        var original = CrealityReportParser.Parse(task);
        check(CrealitySecureMedia.SameJob(task, original), "Original task accepts its own thumbnail");
        task["printId"] = "job2";
        check(!CrealitySecureMedia.SameJob(task, original), "Reject late thumbnails after a job change");
        task["printId"] = "job1";
        task["printStartTime"] = 55;
        check(!CrealitySecureMedia.SameJob(task, original), "Reject a late thumbnail after a same-file restart");
        const string sdp = "v=0\r\na=candidate:1 1 udp 123 client.local 50100 typ host\r\na=candidate:2 1 udp 123 192.0.2.30 50000 typ host\r\n";
        var offer = CrealitySecureMedia.LocalOffer(sdp, "192.0.2.20");
        check(offer.Contains("192.0.2.20 50100") && !offer.Contains("client.local") && !offer.Contains("192.0.2.30"),
            "Use the LAN address instead of mDNS and drop unrelated interfaces");
        var answer = Convert.ToBase64String(System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { type = "answer", sdp }));
        check(CrealitySecureMedia.Answer(answer) == sdp, "Decode the printer's Base64 WebRTC answer");
        try { CrealitySecureMedia.Answer("invalid"); throw new Exception("Invalid camera answer accepted"); }
        catch (IOException) { check(true, "Reject invalid WebRTC signaling"); }
        check(PrinterMedia.CameraEndpoint(new PrinterConfig { Host = ip }) == new Uri("http://192.0.2.10:8000/call/webrtc_local"),
            "Preserve the original WS camera endpoint");
        var legacy = new PrinterConfig { Host = ip };
        check(PrinterConnection.NativeUri(legacy) == new Uri("ws://192.0.2.10:9999/") &&
            PrinterConnection.MoonUri(legacy, "printer/info").Port == 7125, "Legacy WS and Moonraker default ports");
        check(PrinterConnection.NativeUri(legacy with { Host = "ws://192.0.2.10:19999/" }).Port == 19999,
            "Preserve explicit legacy WS URL");
        var report = JsonNode.Parse("""
            {"state":1,"nozzleTemp":218,"nozzleState":{"selected":2,"nozzles":[
                {"id":2,"temperature":218,"targetTemp":220},{"id":1,"temperature":34,"targetTemp":0}]},
             "boxsInfo":{"materialBoxs":[{"id":0,"type":1,"materials":[{"id":0,"state":0}]},
                {"id":1,"type":0,"humidity":40,"materials":[
                    {"id":1,"type":"PETG","color":"FF001122","state":0},
                    {"id":0,"type":"PLA","color":"FFEE4433","state":1,"selected":1}]}]}}
            """)!.AsObject();
        var parsed = CrealityReportParser.Parse(report);
        check(parsed.AllNozzles is [{ Current: 34 }, { Current: 218, Target: 220 }], "Ordered WSS nozzleState values");
        check(parsed.Ams.Count == 1 && parsed.ExternalSpool?.IsLoaded == false, "WSS external rack is separate from CFS");
        check(parsed.ActiveSpool is { Color: "EE4433FF", Material: "PLA", Label: "T1A" } &&
            !parsed.Ams[0].Spools[1].IsLoaded, "Native ARGB, selection and explicitly empty CFS slots");

        // i7 over plain WS: the poll has no name table or occupancy flags.
        var poll = JsonNode.Parse("""
            {"box":{"enable":1,"same_material":[],"T1":{"state":"connect","dry_and_humidity":"37",
                "material_type":["001001","none","none","101001"],
                "color_value":["0763E29","none","none","00A2989"]}}}
            """)!.AsObject();
        var details = JsonNode.Parse("""
            {"boxsInfo":{"materialBoxs":[
                {"id":0,"type":1,"materials":[{"id":0,"state":1,"selected":1,"type":"PLA","name":"Hyper PLA","color":"#031d251"}]},
                {"id":1,"type":0,"temp":26,"materials":[
                    {"id":3,"state":2,"type":"PLA","name":"Hyper PLA","color":"#00a2989"},
                    {"id":1,"state":0},{"id":2,"state":0},
                    {"id":0,"state":1,"type":"PLA","name":"Hyper PLA","color":"#0763e29"}]}]}}
            """)!.AsObject();
        var pending = CrealityReportParser.Parse(new(), poll).Ams.Single();
        check(pending.Spools is [{ IsLoaded: true, Material: "Unknown" }, { IsLoaded: false },
            { IsLoaded: false }, { IsLoaded: true, Material: "Unknown" }], "No numeric names or phantom spools while waiting for boxsInfo");
        var combined = CrealityReportParser.Parse(details, poll);
        check(combined.Ams.Single() is { Temperature: 26, Humidity: 37, Spools: [
            { Label: "T1A", Material: "PLA", DisplayName: "Hyper PLA", Color: "763e29FF" },
            { IsLoaded: false }, { IsLoaded: false },
            { Label: "T1D", IsLoaded: true, Material: "PLA", DisplayName: "Hyper PLA", Color: "0a2989FF" }] },
            "Plain WS merges i7 CFS names, occupancy, colours and climate by slot");
        check(combined.ActiveSpool is { IsExternal: true, Color: "31d251FF" }, "External holder stays separate from CFS slot zero");
        poll["box"]!["same_material"] = JsonNode.Parse("""[["001001","0763E29",["T1A"],"PETG"],["101001","00A2989",["T1D"],"ABS"]]""");
        poll["box"]!["T1"]!["material_type"]![1] = "001001";
        poll["box"]!["T1"]!["material_type"]![2] = " NuLL ";
        poll["box"]!["T1"]!["color_value"]![2] = "NONE";
        details["boxsInfo"]!["materialBoxs"]![1]!["materials"] = JsonNode.Parse("""
            [{"id":0,"state":1,"type":"PLA"},{"id":1,"state":0},{"id":3,"state":1,"type":"NONE","name":"null"}]
            """);
        check(CrealityReportParser.Parse(details, poll).Ams.Single().Spools is [
            { Material: "PLA", Color: "763E29FF" }, { IsLoaded: false }, { IsLoaded: false }, { Material: "ABS" }],
            "Native type and empty state win while missing slots, colours and names fall back to Moonraker");
        details["boxsInfo"]!["materialBoxs"]![1]!["materials"] = JsonNode.Parse("""[{"id":2,"name":"Silk PLA"}]""");
        check(CrealityReportParser.Parse(details, poll).Ams.Single().Spools[2] is { IsLoaded: true, Material: "Silk PLA" },
            "Native name can identify an occupied slot when both occupancy flags are missing");
        poll["box"]!["T1"]!["filament_loaded"] = new JsonArray(1, 0, 0, 1);
        check(!CrealityReportParser.Parse(details, poll).Ams.Single().Spools[2].IsLoaded,
            "Explicit Moonraker empty flag beats native metadata without a state");
    }

    // Exercise the image route even if there is no active print. Never print paths or retain images.
    internal static async Task ThumbnailLive(string host, Action<bool, string> check)
    {
        var saved = SlicerImport.Scan().Single(p => p.Host == host && p.SecureConnection);
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        var token = timeout.Token;
        var profile = await CrealityWss.Probe(host, saved.Serial, saved.ModelCode, token);
        using var socket = new System.Net.WebSockets.ClientWebSocket();
        await profile.Connect(socket, token);
        await socket.SendAsync(System.Text.Encoding.UTF8.GetBytes(CrealitySecureMedia.FileQuery).AsMemory(),
            System.Net.WebSockets.WebSocketMessageType.Text, true, token);
        while (true)
        {
            var data = await PrinterConnection.ReadReport(socket, token);
            if (data == null) continue;
            if (data["retGcodeFileInfo2"] is not JsonArray files)
            {
                if (data.ContainsKey("retGcodeFileInfo")) Console.WriteLine("Legacy file information");
                continue;
            }
            var paths = files.OfType<JsonObject>().SelectMany(entry =>
                    entry["file"] is JsonArray group ? group.OfType<JsonObject>() : [entry])
                .Select(item => CrealitySecureMedia.ThumbnailPath(files, CrealityReportParser.Text(item["path"]),
                    CrealityReportParser.Text(item["name"]))).OfType<string>().Take(3).ToList();
            check(paths.Count > 0, "WSS printer has thumbnail metadata");
            foreach (var path in paths)
            {
                var image = await CrealitySecureMedia.Thumbnail(profile, path, token);
                if (image == null) continue;
                check(PrinterMedia.IsImage(image), "Verified HTTPS task thumbnail received");
                return;
            }
            throw new IOException("No image returned for the sampled local tasks.");
        }
    }

    // Opt-in, current Creality Print LAN device only. No device controls or video requests.
    internal static async Task Live(string host, Action<bool, string> check)
    {
        var saved = SlicerImport.Scan().Single(p => p.Host == host && p.SecureConnection);
        var settings = new SettingsStore(null);
        var store = new PrinterStore(settings, new MemoryCredentialStore(), new NullNotifier(), new HistoryStore(null));
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(55));
        var token = timeout.Token;
        try
        {
            var detected = await PrinterDiscovery.Inspect(host, token: token);
            check(detected.SecureConnection && detected.DeviceMac == CrealityWss.NormalizeMac(saved.Serial), "Automatic WSS detection matches saved identity");
            check(await store.AddAllAsync([saved], token) == 0, "Verified WSS device added from Creality Print");
            var session = store.Current!;
            for (int i = 0; i < 2; i++)
            {
                if (i != 0) session.Start("");
                while (session.Phase is not ConnectionPhase.Online || session.Status == null)
                    await Task.Delay(100, token);
                check(session.Config.UsesWss && session.Config.WssPort == detected.WssPort, "WSS session online " + (i+1));
                if (i == 0 && saved.ModelCode == "F039")
                {
                    while (session.Status?.AllNozzles.Count != 4 || session.Status.Ams.Count == 0)
                        await Task.Delay(100, token);
                    check(session.Status.AllNozzles.All(n => n.Current != null), "Live K3 WSS temperatures");
                    check(session.Status.Ams.Any(u => u.Spools.Count == 4), "Live K3 WSS CFS slots");
                }
            }
            check(settings.Get<PrinterConfig[]>("printers")!.Single().DeviceMac == detected.DeviceMac, "Secure identity saved");
        }
        finally { store.Stop(); }
    }
}
