using System.Net.Http;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json.Nodes;
using BambuBar.Models;
using BambuBar.Services;
namespace BambuBar.Protocol;
public abstract record ConnectionPhase
{
    public sealed record Idle : ConnectionPhase;
    public sealed record Connecting : ConnectionPhase;
    public sealed record Online : ConnectionPhase;
    public sealed record Offline(string Reason) : ConnectionPhase;
    public sealed record Unauthorized : ConnectionPhase;
    public sealed record CertificateRejected(string Reason) : ConnectionPhase;
    public static readonly ConnectionPhase IdlePhase = new Idle();
    public static readonly ConnectionPhase ConnectingPhase = new Connecting();
    public static readonly ConnectionPhase OnlinePhase = new Online();
}
public sealed class PrinterConnection : IDisposable
{
    public event Action<ConnectionPhase>? PhaseChanged;
    public event Action<PrinterStatus, ReportDocument>? StatusChanged;
    public event Action? Heartbeat;
    public event Action<string, bool, string?>? Acknowledged;
    public ConnectionPhase Phase { get; private set; } = ConnectionPhase.IdlePhase;
    private CancellationTokenSource? _cancel;
    private ClientWebSocket? _socket;
    private PrinterConfig? _config;
    private string _key = "";
    private JsonObject _native = new(), _moon = new();
    private readonly SemaphoreSlim _send = new(1, 1);
    private readonly HttpClient _http = new() { Timeout = TimeSpan.FromSeconds(5) };
    private readonly ReportDocument _document = new();
    private int _generation;
    private bool _nativeOnline, _moonOnline;
    private string[]? _nozzleObjects;
    private readonly List<(string Command, Func<PrinterStatus, bool> Match, DateTime Sent)> _pending = [];
    public PrinterConnection() { PowerEvents.DidWake += Wake; PowerEvents.WillSleep += Suspend; }
    private void Wake() { if (_config is { } config) Start(config, _key); }
    private void Suspend() { _cancel?.Cancel(); _socket?.Abort(); SetPhase(new ConnectionPhase.Offline("Computer sleeping")); }
    private void SetPhase(ConnectionPhase phase) { if (Phase == phase) return; Phase = phase; PhaseChanged?.Invoke(phase); }
    public void Start(PrinterConfig config, string accessCode, bool insecure = false)
    {
        Stop(); _config = config; _key = accessCode; _cancel = new();
        var token = _cancel.Token; var generation = _generation;
        SetPhase(ConnectionPhase.ConnectingPhase);
        _ = NativeLoop(config, generation, token);
        if (NativeUri(config).Scheme != "wss") _ = MoonLoop(config, generation, token);
    }
    public void Stop()
    {
        _generation++; _cancel?.Cancel(); _cancel?.Dispose(); _cancel = null;
        _socket?.Abort(); _socket?.Dispose(); _socket = null;
        _nozzleObjects = null; _pending.Clear(); _native = new(); _moon = new(); _nativeOnline = _moonOnline = false; _config = null;
        SetPhase(ConnectionPhase.IdlePhase);
    }
    public void Refresh() { if (_config is { } c) Start(c, _key); }
    private void Deliver(int generation, Action action) => MainThread.Post(() => { if (generation == _generation && _cancel?.IsCancellationRequested == false) action(); });
    public static Uri NativeUri(PrinterConfig c)
    {
        if (Uri.TryCreate(c.Host, UriKind.Absolute, out var uri) && uri.Scheme is "ws" or "wss") return uri;
        var host = c.Host.Split(':')[0]; return new Uri($"ws://{host}:{c.NativePort}/");
    }
    public static Uri MoonUri(PrinterConfig c, string route)
    {
        var host = Uri.TryCreate(c.Host, UriKind.Absolute, out var uri) && uri.Scheme is "ws" or "wss" or "http" or "https" ? uri.Host : c.Host.Split(':')[0];
        return new Uri($"http://{host}:{c.MoonrakerPort}/{route}");
    }
    private async Task NativeLoop(PrinterConfig c, int generation, CancellationToken token)
    {
        var attempt = 0;
        while (!token.IsCancellationRequested)
        {
            using var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            if (!string.IsNullOrWhiteSpace(_key)) socket.Options.SetRequestHeader("X-Api-Key", _key);
            try
            {
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(token); connect.CancelAfter(TimeSpan.FromSeconds(6));
                await socket.ConnectAsync(NativeUri(c), connect.Token).ConfigureAwait(false);
                Deliver(generation, () => _socket = socket);
                var buffer = new byte[32768];
                while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
                {
                    using var message = new MemoryStream(); WebSocketReceiveResult result;
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(token); idle.CancelAfter(TimeSpan.FromSeconds(65));
                    do
                    {
                        result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), idle.Token).ConfigureAwait(false);
                        if (result.MessageType == WebSocketMessageType.Close) throw new IOException("Printer closed connection");
                        message.Write(buffer, 0, result.Count);
                        if (message.Length > 4 * 1024 * 1024) throw new IOException("Oversized printer report");
                    } while (!result.EndOfMessage);
                    if (result.MessageType != WebSocketMessageType.Text) continue;
                    var text = Encoding.UTF8.GetString(message.ToArray());
                    if (text == "ok") continue;
                    JsonObject? delta;
                    try { delta = JsonNode.Parse(text) as JsonObject; } catch (System.Text.Json.JsonException) { continue; }
                    if (delta is null) continue;
                    attempt = 0;
                    Deliver(generation, () =>
                    {
                        CrealityReportParser.Merge(_native, delta);
                        if (!_native.ContainsKey("state") || !_native.Any(p => p.Key == "nozzleTemp" || System.Text.RegularExpressions.Regex.IsMatch(p.Key, @"^nozzleTemp[0-9]+$"))) return;
                        _nativeOnline = true; Publish();
                    });
                }
            }
            catch (Exception ex) when (ex is WebSocketException or IOException or OperationCanceledException or ArgumentException)
            {
                Deliver(generation, () => { if (ReferenceEquals(_socket, socket)) _socket = null; _nativeOnline = false; if (!_moonOnline) SetPhase(new ConnectionPhase.Offline("Creality LAN connection unavailable: " + ex.Message)); });
            }
            if (token.IsCancellationRequested) return;
            try { await Task.Delay(TimeSpan.FromSeconds(Math.Min(30, Math.Pow(2, Math.Min(++attempt, 5)))), token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        }
    }
    private async Task<JsonObject> Get(PrinterConfig c, string route, CancellationToken token)
    {
        using var req = new HttpRequestMessage(HttpMethod.Get, MoonUri(c, route));
        if (!string.IsNullOrWhiteSpace(_key)) req.Headers.Add("X-Api-Key", _key);
        using var response = await _http.SendAsync(req, token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        return JsonNode.Parse(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false)) as JsonObject ?? throw new IOException("Invalid telemetry");
    }
    private async Task MoonLoop(PrinterConfig c, int generation, CancellationToken token)
    {
        string? route = null;
        var discoveredAt = DateTime.MinValue;
        while (!token.IsCancellationRequested)
        {
            try
            {
                if (route is null || DateTime.UtcNow - discoveredAt > TimeSpan.FromMinutes(1))
                {
                    var list = await Get(c, "printer/objects/list", token).ConfigureAwait(false);
                    var names = (list["result"]?["objects"] as JsonArray)?.Select(n => n?.ToString()).ToHashSet() ?? [];
                    string[] wanted = ["print_stats", "virtual_sdcard", "toolhead", "heaters", "heater_bed", "gcode_move", "webhooks", "box", "quad_rack", "filament_rack", "temperature_sensor chamber_temp", "heater_generic chamber"];
                    var discovered = names.OfType<string>().Where(CrealityReportParser.IsNozzleObject).ToArray();
                    Deliver(generation, () => _nozzleObjects = discovered);
                    discoveredAt = DateTime.UtcNow;
                    route = "printer/objects/query?" + string.Join("&", wanted.Where(names.Contains).Concat(discovered).Distinct().Select(Uri.EscapeDataString));
                    if (!names.Contains("print_stats")) throw new IOException("Printer status interface unavailable");
                }
                var report = await Get(c, route, token).ConfigureAwait(false);
                if (report["result"]?["status"] is not JsonObject status) throw new IOException("Missing printer status");
                Deliver(generation, () => { _moon = status; _moonOnline = true; Publish(); });
                await Task.Delay(2000, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is HttpRequestException or IOException or OperationCanceledException or System.Text.Json.JsonException)
            {
                Deliver(generation, () => { _moonOnline = false; _moon = new(); if (!_nativeOnline) SetPhase(new ConnectionPhase.Offline("Printer unavailable; check IP and LAN permissions.")); });
                if (token.IsCancellationRequested) return;
                route = null;
                try { await Task.Delay(10000, token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
            }
        }
    }
    private void Publish()
    {
        var status = CrealityReportParser.Parse(_nativeOnline ? _native : new(), _moonOnline ? _moon : null, _nozzleObjects);
        status.ControlsLocked = !_nativeOnline && !_moonOnline;
        SetPhase(ConnectionPhase.OnlinePhase); Heartbeat?.Invoke();
        foreach (var pending in _pending.ToArray())
        {
            if (pending.Match(status)) { _pending.Remove(pending); Acknowledged?.Invoke(pending.Command, true, null); }
            
        }
        StatusChanged?.Invoke(status, _document);
    }
    public void Pause() => Command("pause", new() { ["pause"] = 1 }, s => s.State == JobState.Paused, "printer/print/pause");
    public void Resume() => Command("resume", new() { ["pause"] = 0 }, s => s.State is JobState.Printing or JobState.Preparing, "printer/print/resume");
    public void StopPrint() => Command("stop", new() { ["stop"] = 1 }, s => !s.State.IsActive(), "printer/print/cancel");
    public void SetSpeed(SpeedLevel level) => Command("print_speed", new() { ["setFeedratePct"] = level.Percent() }, s => Math.Abs((s.ActualSpeedPercent ?? -1) - level.Percent()) < 1, "printer/gcode/script?script=" + Uri.EscapeDataString("M220 S" + level.Percent()));
    public void SetChamberLight(bool on) => Command("ledctrl", new() { ["lightSw"] = on ? 1 : 0 }, s => s.ChamberLightOn == on, null);
    private async void Command(string command, JsonObject parameters, Func<PrinterStatus, bool> expected, string? fallback)
    {
        if (AppArguments.Current.Has("--observe")) { Acknowledged?.Invoke(command, false, "Read-only observation session"); return; }
        if (_config is not { } config || _cancel is null || Phase is not ConnectionPhase.Online) { Acknowledged?.Invoke(command, false, "Printer offline"); return; }
        var generation = _generation; var token = _cancel.Token;
        try
        {
            await _send.WaitAsync(token);
            try
            {
                if (_socket is { State: WebSocketState.Open } socket && _nativeOnline)
                {
                    var payload = Encoding.UTF8.GetBytes(new JsonObject { ["method"] = "set", ["params"] = parameters }.ToJsonString());
                    await socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, token);
                }
                else if (fallback is not null && _moonOnline)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, MoonUri(config, fallback));
                    if (!string.IsNullOrWhiteSpace(_key)) request.Headers.Add("X-Api-Key", _key);
                    using var response = await _http.SendAsync(request, token); response.EnsureSuccessStatusCode();
                }
                else throw new IOException("This capability is unavailable on the current connection.");
                Deliver(generation, () => { var pending = (Command: command, Match: expected, Sent: DateTime.UtcNow); _pending.Add(pending); _ = ExpirePending(generation, pending, token); });
            }
            finally { _send.Release(); }
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException)
        { Deliver(generation, () => Acknowledged?.Invoke(command, false, ex.Message)); }
    }
    private async Task ExpirePending(int generation, (string Command, Func<PrinterStatus, bool> Match, DateTime Sent) pending, CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(12), token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        Deliver(generation, () => { if (_pending.Remove(pending)) Acknowledged?.Invoke(pending.Command, false, "No matching state received. Check the printer before retrying."); });
    }
    public void Dispose() { PowerEvents.DidWake -= Wake; PowerEvents.WillSleep -= Suspend; Stop(); _http.Dispose(); }
}
