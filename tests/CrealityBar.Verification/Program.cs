using System.Text.Json.Nodes;
using BambuBar.Models;
using BambuBar.Protocol;
using BambuBar.Services;
var results = new List<string>();
void Check(bool ok, string name) { if (!ok) throw new Exception("FAIL: " + name); results.Add(name); }
var dir = args.FirstOrDefault(a => !a.StartsWith("--")) ?? Path.Combine(AppContext.BaseDirectory,"Fixtures");
string DeviceHost(string name) => Environment.GetEnvironmentVariable(name) is { Length: > 0 } host ? host : throw new InvalidOperationException("Set " + name + " explicitly before live tests.");
var native = JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"native-report.json")))!.AsObject();
var moon = JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"printer-initial.json")))!["result"]!["status"]!.AsObject();
var extras = JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"printer-extras.json")))!["result"]!["status"]!.AsObject();
CrealityReportParser.Merge(moon,extras);
var s = CrealityReportParser.Parse(native,moon);
Check(s.Nozzle.Current > 0 && s.Bed.Current > 0,"Real nozzle and bed temperatures parsed");
Check(s.Ams.Count == 1 && s.Ams[0].Kind == AmsKind.Quad,"Real quad rack identified");
Check(s.Ams[0].Spools.Count == 4 && s.Ams[0].Spools.Count(x=>x.IsLoaded)==3,"Four real slots and occupancy parsed");
Check(s.Ams[0].Spools.All(x=>x.Remain is null && x.GramsLeft is null),"666666 placeholder never becomes percent or grams");
Check(s.Ams[0].Spools[0].Color=="F7CA99FF" && s.Ams[0].Spools[0].Material=="PLA","Real color and material names parsed");
Check(s.ActiveSpoolId==3 && s.ActiveSpool?.Label=="T1D","Native slot identity preserved");
Check(s.State == JobState.Printing, "Native printing wins over an older standby poll");
Check(SpeedLevelExtensions.CrealityPresets.Select(l => l.Percent()).SequenceEqual(new[] { 25, 50, 100, 125 }),
    "Creality Print speed presets");
foreach (var level in SpeedLevelExtensions.CrealityPresets)
{
    var plain = PrinterConnection.SpeedParameters(level, supportsMode: false);
    Check(plain.Length == 1 && (int?)plain[0]["setFeedratePct"] == level.Percent(),
        $"Feedrate-only printer selects {level.Title()}");
    var commands = PrinterConnection.SpeedParameters(level, supportsMode: true);
    Check(level == SpeedLevel.CrealitySilent
        ? commands.Length == 1 && (int?)commands[0]["speedMode"] == 1 && commands[0].Count == 1
        : commands.Length == 2 && (int?)commands[0]["speedMode"] == 0 && (int?)commands[1]["setFeedratePct"] == level.Percent(),
        $"Mode-aware printer selects {level.Title()}");
}
var speedReport = new JsonObject { ["state"] = 5, ["curFeedratePct"] = 100, ["speedMode"] = 1 };
var staleSpeed = new JsonObject { ["gcode_move"] = new JsonObject { ["speed_factor"] = 1.0 } };
Check(CrealityReportParser.Parse(speedReport, staleSpeed) is { Speed: SpeedLevel.CrealitySilent, ActualSpeedPercent: 25 },
    "Paused printer reports silent mode over the stored feedrate");
CrealityReportParser.Merge(speedReport, new() { ["speedMode"] = 0 });
CrealityReportParser.Merge(speedReport, new() { ["curFeedratePct"] = "125" });
Check(CrealityReportParser.Parse(speedReport, staleSpeed) is { Speed: SpeedLevel.UltraFast, ActualSpeedPercent: 125 },
    "Normal speed delta survives stale polling data");
Check(CrealityReportParser.Parse(new(), staleSpeed).ActualSpeedPercent == 100, "Moonraker speed fallback");
Check(!SpeedLevel.UltraFast.Matches(120) && !SpeedLevel.Standard.Matches(null), "Nearest and missing readings do not confirm a speed");
var idle = CrealityReportParser.Parse(new JsonObject { ["state"] = 0, ["printLeftTime"] = 600 }, moon);
Check(idle.State == JobState.Idle && idle.RemainingMinutes == 0, "Idle ignores stale ETA");
Check(s.Chamber is null,"Missing chamber sensor remains unknown");
var states = new (JobState State, string Title)[]
{
    (JobState.Idle, "Idle"), (JobState.Printing, "Printing"), (JobState.Finished, "Printing Complete"),
    (JobState.Failed, "Printing Failed"), (JobState.Failed, "Print Abort"), (JobState.Paused, "Printing Paused"),
    (JobState.Pausing, "Printing Pausing"), (JobState.Stopping, "Printing Stopping"),
    (JobState.Restoring, "Printing Restoring"), (JobState.Printing, "Printing"),
};
for (int code = 0; code < states.Length; code++)
{
    var report = new JsonObject { ["state"] = code, ["printProgress"] = 10, ["printLeftTime"] = 600 };
    var parsed = CrealityReportParser.Parse(report);
    Check(parsed.State == states[code].State && parsed.StateTitle == states[code].Title, "Creality Print native state " + code);
    Check(parsed.Canceled == (code == 4), "Cancellation distinction " + code);
    var expected = states[code].Title + (code is 1 or >= 5 ? " · 10%" : "");
    Check(CrealityReportParser.Parse(report, moon).ShortState == expected, "Printer selector with stale standby poll " + code);
    if (code is 6 or 7 or 8)
        Check(!parsed.State.CanControl() && parsed.RemainingMinutes == 10, "Keep pending command active without duplicate controls " + code);
}
foreach (var (value, code) in new[] { ("standby", 0), ("printing", 1), ("complete", 2), ("error", 3), ("cancelled", 4), ("canceled", 4), ("paused", 5) })
{
    var poll = new JsonObject { ["print_stats"] = new JsonObject { ["state"] = value } };
    Check(CrealityReportParser.Parse(new(), poll).StateTitle == states[code].Title, "Moonraker fallback " + value);
}
var partial=(JsonObject)native.DeepClone();var oldBed=partial["bedTemp0"]!.ToString();CrealityReportParser.Merge(partial,new JsonObject{["nozzleTemp"]="215.5"});Check(partial["bedTemp0"]!.ToString()==oldBed && CrealityReportParser.Parse(partial).Nozzle.Current==215.5,"Delta merge preserves unchanged fields");
Check(PrinterModel.NameFor("F030")=="SPARKX i8","Official model registry");
Check(new[] { "F001", "F008", "F012", "F018", "F021", "f022", "K1C", "K1 Max" }
    .Select(code => PrinterModel.NameFor(code)).SequenceEqual(["Ender-3 V3", "K2 Plus", "K2 Pro", "Creality Hi", "K2", "SPARKX i7", "K1C", "K1 Max"]),
    "Creality Print model identifiers resolve to public names");

// A saved legacy name is only a placeholder if its suffix belongs to this printer.
{
    var settings = new SettingsStore(null);
    var store = new PrinterStore(settings, new MemoryCredentialStore(), new NullNotifier(), new HistoryStore(null));
    var legacy = new PrinterConfig { Host = "192.0.2.21", Serial = "AABBCC000663", Name = "Printer 663", ModelCode = "F030" };
    using var first = store.Add(legacy);
    using var second = store.Add(legacy with { Host = "192.0.2.22", Serial = "AABBCC00063A", Name = "Printer 63A" });
    using var custom = store.Add(legacy with { Host = "192.0.2.23", Serial = "AABBCC000123", Name = "123" });
    using var other = store.Add(legacy with { Host = "192.0.2.24", Serial = "AABBCC000456", Name = "Printer 101" });
    Check(first.Config.Name == "SPARKX i8" && store.SelectorName(first) == "SPARKX i8 (192.0.2.21)" &&
        store.SelectorName(second) == "SPARKX i8 (192.0.2.22)", "Disambiguate matching model names only in the selector");
    var report = CrealityReportParser.Parse(new JsonObject { ["hostname"] = "  Lab_i8  " });
    first.ShowDemoStatus(report);
    first.ShowDemoStatus(CrealityReportParser.Parse(new JsonObject { ["hostname"] = "  " }));
    Check(store.SelectorName(first) == "Lab_i8" && store.SelectorName(second) == "SPARKX i8" &&
        store.SnapshotOf(first).PrinterName == "Lab_i8", "Keep the reported name across blank updates and remove obsolete IP hints");
    var saved = settings.Get<PrinterConfig[]>("printers")!.Single(p => p.Serial == first.Id);
    Check(saved is { Name: "Lab_i8", UseDeviceName: true }, "Cache the device name for offline startup");
    custom.ShowDemoStatus(report);
    other.ShowDemoStatus(report);
    Check(custom.Config.Name == "123" && other.Config.Name == "Printer 101", "Preserve existing user names on first report");
    store.Rename(first.Id, "Printer 663");
    first.ShowDemoStatus(report);
    Check(first.Config is { Name: "Printer 663", UseDeviceName: false }, "An explicit rename can match the legacy template");
    var device = new DiscoveredPrinter { Serial = second.Id, Host = "192.0.2.25", ModelCode = "F039", Name = "Lab K3", SecureConnection = true };
    Check(device.ToConfig() is { Name: "Lab K3", UseDeviceName: true } &&
        device.ToConfig("Studio") is { Name: "Studio", UseDeviceName: false } &&
        device.ApplyConnection(second.Config).UseDeviceName == true, "Secure setup and reconnection keep the name preference");
}

// Creality Print 8.0 stores model codes even when the user has not named the printer.
var importDir = Directory.CreateTempSubdirectory("CrealityMonitor-import-");
try
{
    var path = Path.Combine(importDir.FullName, "deviceInfo.json");
    File.WriteAllText(path, """
        {"groups":[{"list":[
            {"address":"192.0.2.12","mac":"AA:BB:CC:00:00:01","model":"F039","secureConnection":false},
            {"address":"192.0.2.10","mac":"aabbcc000001","model":"F039","name":"","secureConnection":true,"wssPort":"8443","videoPort":9443},
            {"address":"192.0.2.11","mac":"aabbcc000002","model":"F030","name":"  ","secureConnection":false}
        ]}]}
        """);
    var store = new PrinterStore(new SettingsStore(null), new MemoryCredentialStore(), new NullNotifier(), new HistoryStore(null));
    Check(store.ImportSlicerSettings(path) == 2, "Import lists both protected and standard printers");
    var protectedPrinter = store.SlicerPrinter("AABBCC000001")!;
    Check(protectedPrinter is { SecureConnection: true, ModelCode: "F039", DisplayName: "K3" }, "Protected K3 keeps its model and gets a default display name");
    Check(store.ReadySlicerPrinters.OrderBy(p => p.Serial).ToArray() is [{ SecureConnection: true, WssPort: 8443, VideoPort: 9443 },
        { SecureConnection: false, ModelCode: "F030", DisplayName: "SPARKX i8" }], "Bulk add accepts WSS and WS with model name fallback");
    Check(store.SlicerPrinterAt("ws://192.0.2.10:9999") == protectedPrinter && store.SlicerPrinterAt("192.0.2.10:9999") == protectedPrinter,
        "Entering a port or WebSocket URL still identifies a protected printer");
    Check(store.SlicerPrinterAt("wss://192.0.2.10:8443") == protectedPrinter, "WSS URL matches protected printer");
    Check(await store.AddAllAsync([protectedPrinter with { Host = "invalid-host" }]) == 1 && store.Sessions.Count == 0,
        "Bulk add never persists an unverified WSS endpoint");
    Check(store.ImportSlicerSettings(importDir.FullName) == 2 && store.SlicerPrinters.Count == 2, "Rescanning the folder keeps both models without duplicates");

    File.WriteAllText(path, """
        {"deviceInfomation":[{"ipAddress":"192.0.2.11","macAddress":"aabbcc000002","modelName":"F030","deviceName":"Workshop"}]}
        """);
    Check(SlicerImport.ReadPicked(path).Single() is { ModelName: "SPARKX i8", DisplayName: "Workshop" },
        "A saved custom name takes precedence over the model on legacy imports");

    var named = store.Add(new PrinterConfig { Host = "192.0.2.11", Serial = "AABBCC000002", Name = "Printer 002", ModelCode = "F030" });
    store.ImportSlicerSettings(path);
    named.ShowDemoStatus(CrealityReportParser.Parse(new JsonObject { ["hostname"] = "Another name" }));
    Check(named.Config is { Name: "Workshop", UseDeviceName: false }, "Reimport replaces a legacy default with the slicer name");
    store.Forget(named.Id);

    File.WriteAllText(path, """
        {"deviceInfomation":[{"ipAddress":"192.0.2.12","macAddress":"aa-bb-cc-00-00-01","modelName":"F039"}]}
        """);
    store.ImportSlicerSettings(path);
    Check(store.SlicerPrinters.Count == 2 && store.SlicerPrinter("aa:bb:cc:00:00:01") is { SecureConnection: true, Host: "192.0.2.10", WssPort: 8443 },
        "A stale manual import with MAC separators cannot override a secure printer");
    var old = new PrinterConfig { Host = "192.0.2.10", Serial = "AA:BB:CC:00:00:01", ModelCode = "F039" };
    var upgraded = store.RequireSavedTransport(old);
    Check(upgraded.UsesWss && upgraded.DeviceMac == "AABBCC000001" && upgraded.Serial == old.Serial,
        "An old Monitor profile for a known WSS printer upgrades before connecting");
    Check(store.RequireSavedTransport(old with { Serial = "AABBCC000099" }).DeviceMac == "AABBCC000099",
        "A reused IP cannot override a saved MAC");
    var ws = new PrinterConfig { Host = "192.0.2.11", Serial = "AABBCC000002", ModelCode = "F030" };
    Check(store.RequireSavedTransport(ws) == ws, "Keep the transport of the other WS printer");
    using var session = store.Add(upgraded);
    Check(store.Session("aabbcc000001") == session && store.ReadySlicerPrinters.Single().Serial == ws.Serial,
        "Same MAC with different separators refers to the existing session");
    bool rejected = false;
    try { store.Connect(old with { Serial = "aabbcc000001" }); }
    catch (IOException) { rejected = true; }
    Check(rejected, "Refuse reconnecting a protected device via an old WS alias");
}
finally { importDir.Delete(true); }

Check(CrealityErrors.Describe("951302", "[3]").Contains("slot 3"), "Official fault description interpolates slot");
Check(CrealityErrors.Describe("999999", null).Contains("999999"), "Unknown fault code preserved");
ErrorChecks.Run(Check);
await LanChecks.Offline(Check);
if (args.Contains("--wss-thumbnail-live"))
    await LanChecks.ThumbnailLive(DeviceHost("CREALITY_TEST_WSS_HOST"), Check);
if (args.Contains("--wss-live"))
{
    MainThread.Initialize(new SerialContext());
    await LanChecks.Live(DeviceHost("CREALITY_TEST_WSS_HOST"), Check);
}
if(args.Contains("--live"))
{
    var host = DeviceHost("CREALITY_TEST_I8_HOST");
    var store = new PrinterStore(new SettingsStore(null), new MemoryCredentialStore(), new NullNotifier(), new HistoryStore(null));
    store.ImportSlicerSettings(SlicerImport.SuggestedFolder);
    var device = await store.InspectPrinter(host);
    Check(device is { ModelCode: "F030", SecureConnection: false }, "Live native discovery returns F030 over WS");
    if (System.Net.IPAddress.TryParse(host, out var ip) && ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
    {
        var manual = await PrinterDiscovery.Inspect($"ws://{host}:9999");
        Check(manual is { ModelCode: "F030", SecureConnection: false }, "Live native discovery via explicit WS URL without saved profiles");
    }
    MainThread.Initialize(new SerialContext());using var connection=new PrinterConnection();var ready=new TaskCompletionSource<PrinterStatus>();
    connection.StatusChanged+=(status,_)=>{if(status.Ams.Count>0)ready.TrySetResult(status);};
    connection.Start(device.ToConfig(), "");
    var live=await ready.Task.WaitAsync(TimeSpan.FromSeconds(15));Check(live.Nozzle.Current>0 && live.Ams.Count>0,"Live native plus Moonraker telemetry");connection.Stop();
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{live.State,live.JobName,live.Progress,live.Nozzle,live.Bed,slots=live.Ams.SelectMany(u=>u.Spools).Select(x=>new{x.Label,x.Material,x.IsLoaded,x.Color})}));
}

if(args.Contains("--simulation"))
{
 MainThread.Initialize(new SerialContext());
 using var sim=new PrinterConnection();PrinterStatus? latest=null;
 sim.StatusChanged+=(status,_)=>latest=status;
 var acknowledgements=new List<string>();
 sim.Acknowledged+=(cmd,ok,why)=>{lock(acknowledgements) acknowledgements.Add(cmd+":"+ok);};
 sim.Start(new PrinterConfig{Host="127.0.0.1",NativePort=19999,MoonrakerPort=19998,Serial="SIM"},"");
 async Task Wait(Func<bool> condition){var start=DateTime.UtcNow;while(!condition()){if(DateTime.UtcNow-start>TimeSpan.FromSeconds(20))throw new Exception("Simulator timeout");await Task.Delay(100);}}
 await Wait(()=>latest is not null);
 sim.Pause();await Wait(()=>latest?.State==JobState.Paused);Check(true,"Pause command and confirmed state");
 sim.Resume();await Wait(()=>latest?.State==JobState.Printing);Check(true,"Resume command and confirmed state");
 sim.SetSpeed(SpeedLevel.Sport);await Wait(()=>latest?.ActualSpeedPercent==124);Check(true,"Speed command and reported percentage");
 sim.SetChamberLight(false);await Wait(()=>latest?.ChamberLightOn==false);Check(true,"Light command and confirmed state");
 sim.StopPrint();await Wait(()=>latest?.Canceled==true);Check(true,"Stop command preserves canceled outcome");
 await Wait(()=>acknowledgements.Count==5);Check(acknowledgements.All(x=>x.EndsWith("True")),"All five commands acknowledged from telemetry");
 sim.SetSpeed(SpeedLevel.Ludicrous); await Wait(()=>acknowledgements.Any(x=>x=="print_speed:False")); Check(true,"Command timeout without subsequent telemetry");
 sim.Stop();
}

// Multi-nozzle telemetry must scale with device inventory, never a model whitelist.
foreach (var count in new[] { 1, 2, 4, 6, 12, 32 })
{
    var inventory = Enumerable.Range(0,count).Select(i => i == 0 ? "extruder" : "extruder"+i).Reverse().ToArray();
    var report = new JsonObject();
    foreach (var name in inventory)
    {
        var index = name == "extruder" ? 0 : int.Parse(name[8..]);
        report[name] = new JsonObject { ["temperature"] = 200+index, ["target"] = index == 0 ? 220 : 140 };
    }
    report["extruder_stepper extra"] = new JsonObject { ["temperature"] = 999 };
    var multi = CrealityReportParser.Parse(new JsonObject(),report,inventory);
    Check(multi.AllNozzles.Count == count,"Discovered "+count+" heads without a model limit");
    Check(multi.AllNozzles.Select(n => n.Index).SequenceEqual(Enumerable.Range(0,count)),"Numeric nozzle ordering for "+count+" heads");
    Check(multi.AllNozzles.All(n => n.Current == 200+n.Index),"Temperature identity preserved for "+count+" heads");
    var roundtrip = System.Text.Json.JsonSerializer.Deserialize<PrinterStatus>(System.Text.Json.JsonSerializer.Serialize(multi,JsonOptions.Default),JsonOptions.Default)!;
    Check(roundtrip.AllNozzles.SequenceEqual(multi.AllNozzles),"Nozzle snapshot roundtrip for "+count+" heads");
}
var missing = CrealityReportParser.Parse(new JsonObject { ["nozzleTemp"] = 999 },new JsonObject { ["extruder"] = new JsonObject { ["temperature"] = 212 } },new[]{"extruder","extruder1","extruder2","extruder3"});
Check(missing.AllNozzles.Count == 4 && missing.AllNozzles[0].Target is null && missing.AllNozzles.Skip(1).All(n => n.Current is null && n.Target is null),"Missing head readings remain unknown, not zero or active-head values");
var nativeOnly = CrealityReportParser.Parse(new JsonObject { ["nozzleTemp0"] = 50, ["targetNozzleTemp0"] = 0, ["nozzleTemp5"] = 230, ["targetNozzleTemp5"] = 240 });
Check(nativeOnly.AllNozzles.Select(n => n.Index).SequenceEqual(new[]{0,5}) && nativeOnly.AllNozzles[1].Current==230,"Indexed native heads keep sparse identities");
var stoppedMoon = CrealityReportParser.Parse(new JsonObject{["nozzleTemp"] = 220},null,new[]{"extruder","extruder1","extruder2","extruder3"});
Check(stoppedMoon.AllNozzles.Count==4 && stoppedMoon.AllNozzles.All(n=>n.Current is null),"Disconnected multi-head telemetry does not collapse to one nozzle");
var fixturePath=Path.Combine(dir,"k3-nozzles.json");
if(File.Exists(fixturePath))
{
    var fixture=JsonNode.Parse(File.ReadAllText(fixturePath))!["result"]!["status"]!.AsObject();
    var actual=CrealityReportParser.Parse(new JsonObject(),fixture);
    Check(actual.AllNozzles.Count==4,"K3 recorded telemetry exposes four heads");
    foreach(var nozzle in actual.AllNozzles)
        Check(nozzle.Current==CrealityReportParser.Number(fixture[nozzle.Id]!["temperature"]) && nozzle.Target==CrealityReportParser.Number(fixture[nozzle.Id]!["target"]),"K3 exact temperature pair "+nozzle.Id);
}
if(args.Contains("--k3-live"))
{
    MainThread.Initialize(new SerialContext());
    using var connection=new PrinterConnection();
    var ready=new TaskCompletionSource<PrinterStatus>();
    connection.StatusChanged+=(status,_)=>{if(status.AllNozzles.Count==4 && status.AllNozzles.All(n=>n.Current is not null))ready.TrySetResult(status);};
    connection.Start(new PrinterConfig{Host=DeviceHost("CREALITY_TEST_K3_HOST"),Serial="K3-READ-ONLY",ModelCode="F039"},"");
    var actual=await ready.Task.WaitAsync(TimeSpan.FromSeconds(20));
    Check(actual.AllNozzles.Count==4,"Live K3 connection discovers and polls all four heads");
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(actual.AllNozzles));
    connection.Stop();
}

// Regression coverage for v2.2: CFS-Nano occupancy and percentage-vs-fraction progress.
var k3Fixture=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"k3-materials.json")))!["data"]!["result"]!["status"]!.AsObject();
var k3=CrealityReportParser.Parse(new JsonObject(),k3Fixture);
Check(k3.AllNozzles.Select(n=>n.Label).SequenceEqual(new[]{"Nozzle 1","Nozzle 2","Nozzle 3","Nozzle 4"}),"Nozzle labels are one-based without T prefixes");
Check(k3.Ams.Count==1 && k3.Ams[0].Spools.All(x=>x.IsLoaded),"CFS-Nano without filament_loaded exposes all four occupied slots");
Check(k3.Ams[0].Spools.Select(x=>x.Color).SequenceEqual(new[]{"000000FF","FFFFFFFF","ff1e1eFF","0A2989FF"}),"CFS-Nano retains exact black, white, red and blue colours");
Check(k3.Ams[0].Spools.All(x=>x.Material=="PLA"),"CFS-Nano resolves material names via same_material");
Check(k3.ActiveSpool?.Label=="T1A","CFS-Nano numeric box and letter slot resolve active spool");
Check(k3.Ams[0].Spools.All(x=>x.Brand is null),"RFID payloads are not displayed as brand names");
Check(k3.Ams[0].Spools.All(x=>x.Remain is null && x.Weight is null),"Unverified remain_len never becomes an invented percentage or weight");
var explicitEmpty=(JsonObject)k3Fixture.DeepClone();
explicitEmpty["box"]!["T1"]!["filament_loaded"]=new JsonArray("0","1","1","1");
Check(!CrealityReportParser.Parse(new JsonObject(),explicitEmpty).Ams[0].Spools[0].IsLoaded,"Explicit empty signal overrides cached material metadata");
var missingMaterial=(JsonObject)k3Fixture.DeepClone();
missingMaterial["box"]!["T1"]!["material_type"]![0]="-1";
missingMaterial["box"]!["T1"]!["color_value"]![0]="-1";
Check(!CrealityReportParser.Parse(new JsonObject(),missingMaterial).Ams[0].Spools[0].IsLoaded,"Missing occupancy and missing metadata remain empty");

var i8Fixture=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"i8-progress.json")))!["data"]!["result"]!["status"]!.AsObject();
var i8Native=JsonNode.Parse(File.ReadAllText(Path.Combine(dir,"i8-native-current.json")))!.AsObject();
Check(CrealityReportParser.Parse(new JsonObject(),i8Fixture).Progress==17,"i8 percentage 16.76 is 17 percent, never 100 percent");
Check(CrealityReportParser.Parse(i8Native,i8Fixture).Progress==17,"Refresh/native and Moonraker update use the same percentage");
foreach(var percentage in new[]{0.0,0.25,0.75,1.0,16.75,99.0,100.0})
{
    var telemetry=(JsonObject)i8Fixture.DeepClone();telemetry["virtual_sdcard"]!["progress"]=percentage;
    Check(CrealityReportParser.Parse(new JsonObject(),telemetry).Progress==(int)Math.Round(percentage),"Creality percentage scale at "+percentage);
}
var standard=new JsonObject {["print_stats"]=new JsonObject{["state"]="printing"},["virtual_sdcard"]=new JsonObject{["progress"]=0.25}};
Check(CrealityReportParser.Parse(new JsonObject(),standard).Progress==25,"Standard Moonraker fractional progress remains compatible");
var streamNative=(JsonObject)i8Native.DeepClone();
foreach(var percentage in new[]{17,18,19,20})
{
    CrealityReportParser.Merge(streamNative,new JsonObject{["printProgress"]=percentage});
    Check(CrealityReportParser.Parse(streamNative,i8Fixture).Progress==percentage,"Native progress delta survives older Moonraker poll at "+percentage);
}
var wrongJob=(JsonObject)i8Native.DeepClone();wrongJob["printFileName"]="previous-job.gcode";wrongJob["printProgress"]=100;
Check(CrealityReportParser.Parse(wrongJob,i8Fixture).Progress==17,"Another job's native progress cannot overwrite current Moonraker job");
if(args.Contains("--fixes-live"))
{
    MainThread.Initialize(new SerialContext());
    using var connection=new PrinterConnection();
    var samples=new List<PrinterStatus>();
    connection.StatusChanged+=(status,_)=>{lock(samples) samples.Add(status);};
    connection.Start(new PrinterConfig{Host=DeviceHost("CREALITY_TEST_I8_HOST"),Serial="I8-READ-ONLY",ModelCode="F030"},"");
    await Task.Delay(TimeSpan.FromSeconds(35));
    connection.Stop();
    PrinterStatus[] captured; lock(samples) captured=samples.ToArray();
    using var client=new System.Net.Http.HttpClient{Timeout=TimeSpan.FromSeconds(5)};
    var raw=JsonNode.Parse(await client.GetStringAsync("http://"+DeviceHost("CREALITY_TEST_I8_HOST")+":7125/printer/objects/query?virtual_sdcard&print_stats"))!["result"]!["status"]!.AsObject();
    var expected=CrealityReportParser.Parse(new JsonObject(),raw).Progress;
    Check(captured.Length>=10 && captured.Select(x=>x.UpdatedAt).Distinct().Count()>=10,"i8 updates continuously for 35 seconds without manual refresh");
    Check(captured.All(x=>Math.Abs(x.Progress-expected)<=2),"i8 continuous updates remain close to device percentage without jumping to 100");
    File.WriteAllText(Path.Combine(dir,"v2.2-i8-continuous.json"),System.Text.Json.JsonSerializer.Serialize(new{expected,samples=captured.Select(x=>new{x.UpdatedAt,x.Progress,x.Layer,x.TotalLayers,x.Nozzle.Current})},JsonOptions.Indented));
    var liveK3=JsonNode.Parse(await client.GetStringAsync("http://"+DeviceHost("CREALITY_TEST_K3_HOST")+":7125/printer/objects/query?box&extruder&extruder1&extruder2&extruder3"))!["result"]!["status"]!.AsObject();
    var parsedK3=CrealityReportParser.Parse(new JsonObject(),liveK3);
    Check(parsedK3.Ams.Count>0 && parsedK3.Ams.SelectMany(x=>x.Spools).Count(x=>x.IsLoaded)==4,"Live K3 reports four material slots with colour and material");
    Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{samples=captured.Length,first=captured.First().Progress,last=captured.Last().Progress,expected,k3=parsedK3.Ams}));
}


// v3: machine countdown wins over polling estimates, and public names hide engineering codes.
Check(PrinterModel.NameFor("F039")=="K3" && PrinterModel.NameFor("f039")=="K3","K3 engineering code resolves to public model name");
Check(PrinterModel.NameFor("F999") == "Creality printer","Unknown internal codes are not user-facing model names");
var countdownNative=new JsonObject{["state"]=1,["printFileName"]="job.gcode",["printLeftTime"]=3661,["printProgress"]=4};
var countdownMoon=new JsonObject{["print_stats"]=new JsonObject{["state"]="printing",["filename"]="job.gcode",["print_duration"]=7200},["virtual_sdcard"]=new JsonObject{["progress"]=.04,["time_remaining"]=90000}};
Check(CrealityReportParser.Parse(countdownNative,countdownMoon).RemainingMinutes==62,"Machine countdown is not overwritten by Moonraker or elapsed/progress estimation");
countdownMoon["virtual_sdcard"]!.AsObject().Remove("time_remaining");
Check(CrealityReportParser.Parse(countdownNative,countdownMoon).RemainingMinutes==62,"K3 missing time_remaining preserves native countdown");
countdownNative["printLeftTime"]=3600;
Check(CrealityReportParser.Parse(countdownNative,countdownMoon).RemainingMinutes==60,"New native countdown updates immediately");
countdownNative["state"]=5;countdownMoon["print_stats"]!["state"]="paused";
Check(CrealityReportParser.Parse(countdownNative,countdownMoon).RemainingMinutes==60,"Paused machine countdown remains authoritative");
countdownNative["printLeftTime"]=0;
Check(CrealityReportParser.Parse(countdownNative,countdownMoon).RemainingMinutes==0,"Zero countdown does not turn into a fabricated long estimate");
countdownNative["printLeftTime"]=3600;countdownNative["printFileName"]="previous.gcode";
countdownMoon["virtual_sdcard"]!["time_remaining"]=121;
Check(CrealityReportParser.Parse(countdownNative,countdownMoon).RemainingMinutes==3,"Previous job countdown cannot overwrite current task");
Check(CrealityReportParser.Parse(new JsonObject(),countdownMoon).RemainingMinutes==3,"Moonraker seconds are converted to minutes once when native countdown unavailable");
countdownMoon["virtual_sdcard"]!.AsObject().Remove("time_remaining");
Check(CrealityReportParser.Parse(new JsonObject(),countdownMoon).RemainingMinutes==0,"Unknown countdown stays estimating without byte-progress extrapolation");


// Task media: use exact job paths, choose largest valid thumbnail, reject corrupt/truncated images.
var imageHeader=Convert.FromBase64String("iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVQIHWP4z8DwHwAFgAI/ScLbtAAAAABJRU5ErkJggg==");
string Block(int width,byte[] data)=>"; thumbnail begin "+width+"x"+width+" "+Convert.ToBase64String(data).Length+"\n; "+Convert.ToBase64String(data)+"\n; thumbnail end";
Check(PrinterMedia.ParseGcodeThumbnail(Block(96,imageHeader))!.SequenceEqual(imageHeader),"Gcode embedded PNG thumbnail decoded");
Check(PrinterMedia.ParseGcodeThumbnail("; thumbnail begin 300x300 100\n; invalid\n; thumbnail end") is null,"Corrupt thumbnail stays unavailable");
Check(PrinterMedia.ParseGcodeThumbnail("; thumbnail begin 300x300 100\n; iVBORw0KGgo=") is null,"Incomplete gcode header never yields stale image");
Check(PrinterMedia.ParseGcodeThumbnail("; plate_top_image begin 300x300 100\n; "+Convert.ToBase64String(imageHeader)+"\n; plate_top_image end") is null,"Auxiliary plate mask never becomes task thumbnail");
Check(PrinterMedia.FileUri(new PrinterConfig{Host="192.168.1.2"},"folder/中文 file.gcode").AbsoluteUri.Contains("folder/%E4%B8%AD%E6%96%87%20file.gcode"),"Unicode names and nested job directories encoded");
Check(PrinterMedia.FileUri(new PrinterConfig{Host="192.168.1.2"},"/mnt/UDISK/printer_data/gcodes/folder/a.gcode").AbsolutePath.EndsWith("/gcodes/folder/a.gcode"),"Printer filesystem path normalizes to gcode API");
try{PrinterMedia.FileUri(new PrinterConfig{Host="192.168.1.2"},"../secret");Check(false,"Traversal rejected");}catch(ArgumentException){Check(true,"Traversal rejected");}
Check(PrinterMedia.CameraEndpoint(new PrinterConfig{Host="192.168.1.2"}).AbsoluteUri=="http://192.168.1.2:8000/call/webrtc_local","Native camera endpoint follows Creality local protocol");
Check(PrinterMedia.CameraEndpoint(new PrinterConfig{Host="wss://192.168.1.2:9998"}).Scheme=="https","Secure camera never falls back to plaintext");
var pathStatus=CrealityReportParser.Parse(new JsonObject(),new JsonObject{["print_stats"]=new JsonObject{["state"]="printing",["filename"]="folder/part.gcode"}});
Check(pathStatus.JobName=="part.gcode"&&pathStatus.JobFilePath=="folder/part.gcode","Task display name and exact media path stay separate");
// The public handoff excludes real job thumbnails. Use deterministic in-memory image inputs.
var largeSynthetic = imageHeader.Concat(new byte[]{0}).ToArray();
var choices = Block(96,imageHeader) + "\n" + Block(300,largeSynthetic);
Check(PrinterMedia.ParseGcodeThumbnail(choices)!.SequenceEqual(largeSynthetic),"Largest valid synthetic thumbnail wins");
Check(PrinterMedia.ParseGcodeThumbnail(Block(300,largeSynthetic) + "\n" + Block(96,imageHeader))!.SequenceEqual(largeSynthetic),"Thumbnail choice is independent of input order");

// Brand migration must preserve user data and never overwrite newer settings.
var migrationRoot=Path.Combine(Path.GetTempPath(),"CrealityMonitor-migration-"+Guid.NewGuid());
var legacyData=Path.Combine(migrationRoot,"Creality Bar v2");
Directory.CreateDirectory(legacyData);
File.WriteAllText(Path.Combine(legacyData,"settings.json"),"settings-v3");
File.WriteAllText(Path.Combine(legacyData,"history.json"),"history-v3");
var monitorData=AppPaths.PrepareDirectory(migrationRoot);
Check(Path.GetFileName(monitorData)=="Creality Monitor","Product data directory uses new brand");
Check(File.ReadAllText(Path.Combine(monitorData,"settings.json"))=="settings-v3","Legacy settings copied into Monitor");
Check(File.ReadAllText(Path.Combine(monitorData,"history.json"))=="history-v3","Print history migrated intact");
Check(File.ReadAllText(Path.Combine(legacyData,"settings.json"))=="settings-v3","Legacy data left intact");
File.WriteAllText(Path.Combine(monitorData,"settings.json"),"monitor-settings");
AppPaths.PrepareDirectory(migrationRoot);
Check(File.ReadAllText(Path.Combine(monitorData,"settings.json"))=="monitor-settings","Relaunch never overwrites current settings");
var fresh=AppPaths.PrepareDirectory(Path.Combine(migrationRoot,"fresh"));
Check(!File.Exists(Path.Combine(fresh,"settings.json")),"Fresh install has no bundled device settings");
Directory.Delete(migrationRoot,recursive:true);
Console.WriteLine(System.Text.Json.JsonSerializer.Serialize(new{passed=results.Count,checks=results}));

sealed class SerialContext : SynchronizationContext
{
 private readonly System.Collections.Concurrent.BlockingCollection<(SendOrPostCallback Callback,object? State)> _queue = new();
 public SerialContext(){new Thread(()=>{foreach(var item in _queue.GetConsumingEnumerable()) item.Callback(item.State);}){IsBackground=true}.Start();}
 public override void Post(SendOrPostCallback callback,object? state)=>_queue.Add((callback,state));
}
