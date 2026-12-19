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
    internal event Action<CrealityWss>? SecureProfileChanged;
    public event Action<string, bool, string?>? Acknowledged;
    public ConnectionPhase Phase { get; private set; } = ConnectionPhase.IdlePhase;
    private CancellationTokenSource? _cancel;
    private ClientWebSocket? _socket;
    private CrealityWss? _profile;
    private TaskCompletionSource<string>? _videoToken;
    private TaskCompletionSource<JsonArray>? _taskFiles;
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
        Stop(); _config = config; _key = config.UsesWss ? "" : accessCode; _cancel = new();
        var token = _cancel.Token; var generation = _generation;
        SetPhase(ConnectionPhase.ConnectingPhase);
        _ = NativeLoop(config, generation, token);
        if (!config.UsesWss) _ = MoonLoop(config, generation, token);
    }
    public void Stop()
    {
        _generation++; _cancel?.Cancel(); _cancel?.Dispose(); _cancel = null;
        _socket?.Abort(); _socket?.Dispose(); _socket = null;
        _profile = null;
        _videoToken?.TrySetCanceled(); _videoToken = null;
        _taskFiles?.TrySetCanceled(); _taskFiles = null;
        _nozzleObjects = null; _pending.Clear(); _native = new(); _moon = new(); _nativeOnline = _moonOnline = false; _config = null;
        SetPhase(ConnectionPhase.IdlePhase);
    }
    public void Refresh() { if (_config is { } c) Start(c, _key); }
    private void Deliver(int generation, Action action) => MainThread.Post(() => { if (generation == _generation && _cancel?.IsCancellationRequested == false) action(); });
    public static Uri NativeUri(PrinterConfig c)
    {
        if (c.SecureConnection)
            return new UriBuilder("wss", CrealityWss.Address(c.Host), c.WssPort > 0 ? c.WssPort : 443).Uri;
        if (Uri.TryCreate(c.Host, UriKind.Absolute, out var uri) && uri.Scheme is "ws" or "wss") return uri;
        var parts = c.Host.Split(':');
        int port = parts.Length == 2 && int.TryParse(parts[1], out var parsed) ? parsed : c.NativePort;
        return new UriBuilder("ws", parts[0], port).Uri;
    }
    public static Uri MoonUri(PrinterConfig c, string route)
    {
        if (c.UsesWss) throw new InvalidOperationException("Plaintext Moonraker is disabled for WSS printers.");
        var host = Uri.TryCreate(c.Host, UriKind.Absolute, out var uri) && uri.Scheme is "ws" or "wss" or "http" or "https" ? uri.Host : c.Host.Split(':')[0];
        return new Uri($"http://{host}:{c.MoonrakerPort}/{route}");
    }
    internal static async Task<JsonObject?> ReadReport(ClientWebSocket socket, CancellationToken token)
    {
        var buffer = System.Buffers.ArrayPool<byte>.Shared.Rent(32768);
        try
        {
            using var message = new MemoryStream();
            WebSocketReceiveResult result;
            do
            {
                result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close) throw new IOException("Printer closed connection");
                if (message.Length + result.Count > 4 * 1024 * 1024) throw new IOException("Oversized printer report");
                message.Write(buffer, 0, result.Count);
            } while (!result.EndOfMessage);
            if (result.MessageType != WebSocketMessageType.Text || message.Length <= 2) return null;
            try { return JsonNode.Parse(message.GetBuffer().AsSpan(0, (int)message.Length)) as JsonObject; }
            catch (System.Text.Json.JsonException) { return null; }
        }
        finally { System.Buffers.ArrayPool<byte>.Shared.Return(buffer); }
    }

    private async Task SendQuery(ClientWebSocket socket, string request, CancellationToken token)
    {
        await _send.WaitAsync(token).ConfigureAwait(false);
        try
        {
            await socket.SendAsync(Encoding.UTF8.GetBytes(request).AsMemory(), WebSocketMessageType.Text, true, token)
                .ConfigureAwait(false);
        }
        finally { _send.Release(); }
    }

    internal async Task<byte[]?> SecureThumbnail(PrinterStatus status, CancellationToken token)
    {
        if (!_nativeOnline || _profile is not { } profile || _cancel == null ||
            _socket is not { State: WebSocketState.Open } socket) return null;

        using var request = CancellationTokenSource.CreateLinkedTokenSource(token, _cancel.Token);
        string? path = null;
        if (status.State.IsActive() && !string.IsNullOrEmpty(status.JobName))
        {
            // Look up the current file only on a preview cache miss. Don't keep the file index in telemetry.
            var reply = new TaskCompletionSource<JsonArray>(TaskCreationOptions.RunContinuationsAsynchronously);
            _taskFiles?.TrySetCanceled();
            _taskFiles = reply;
            try
            {
                await SendQuery(socket, CrealitySecureMedia.FileQuery, request.Token);
                var files = await reply.Task.WaitAsync(TimeSpan.FromSeconds(6), request.Token);
                path = CrealitySecureMedia.ThumbnailPath(files, CrealityReportParser.Text(_native["filePath"]), status.JobName);
            }
            catch (TimeoutException) { /* Older firmware only supplies the current image. */ }
            finally { if (_taskFiles == reply) _taskFiles = null; }
        }
        bool SameJob() => _socket == socket && CrealitySecureMedia.SameJob(_native, status);
        if (!SameJob()) return null;
        var image = await CrealitySecureMedia.Thumbnail(profile, path, request.Token);
        return SameJob() ? image : null;
    }

    // Called on the session thread. A reconnect cancels a pending offer and invalidates its token.
    internal async Task<string> CameraAnswer(string offer, CancellationToken token)
    {
        if (!_nativeOnline || _socket is not { State: WebSocketState.Open } socket ||
            _profile is not { } profile || _cancel == null)
            throw new IOException("Secure camera session offline");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token, _cancel.Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        var reply = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        _videoToken?.TrySetCanceled();
        _videoToken = reply;
        try
        {
            await SendQuery(socket, """{"method":"get","params":{"getToken":1}}""", timeout.Token);
            var credential = await reply.Task.WaitAsync(timeout.Token);
            if (_socket != socket || _videoToken != reply) throw new OperationCanceledException();
            timeout.CancelAfter(TimeSpan.FromSeconds(16));
            return await CrealitySecureMedia.Exchange(profile, offer, credential, timeout.Token);
        }
        finally { if (_videoToken == reply) _videoToken = null; }
    }

    private async Task RequestDetails(ClientWebSocket socket, bool boxes, bool nozzles, CancellationToken token)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(6));
        if (boxes) await SendQuery(socket, """{"method":"get","params":{"boxsInfo":1}}""", timeout.Token).ConfigureAwait(false);
        if (nozzles) await SendQuery(socket, """{"method":"get","params":{"nozzleState":1}}""", timeout.Token).ConfigureAwait(false);
    }

    private async Task NativeLoop(PrinterConfig c, int generation, CancellationToken token)
    {
        var attempt = 0;
        while (!token.IsCancellationRequested)
        {
            using var socket = new ClientWebSocket();
            socket.Options.KeepAliveInterval = TimeSpan.FromSeconds(20);
            try
            {
                using var connect = CancellationTokenSource.CreateLinkedTokenSource(token);
                connect.CancelAfter(TimeSpan.FromSeconds(c.UsesWss ? 23 : 6));
                bool multiHead = false;
                if (c.UsesWss)
                {
                    var profile = await CrealityWss.Probe(c.Host, c.DeviceMac ?? CrealityWss.NormalizeMac(c.Serial),
                        c.ModelCode, connect.Token).ConfigureAwait(false);
                    await profile.Connect(socket, connect.Token).ConfigureAwait(false);
                    multiHead = profile.Model == "F039";
                    // Keep the verified identity on retries, wake and refresh, including a first
                    // connection made from a wss:// URL with no previously saved MAC.
                    var verified = profile.ApplyTo(c);
                    c = verified;
                    Deliver(generation, () =>
                    {
                        _config = verified;
                        _profile = profile;
                        SecureProfileChanged?.Invoke(profile);
                    });
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(_key)) socket.Options.SetRequestHeader("X-Api-Key", _key);
                    await socket.ConnectAsync(NativeUri(c), connect.Token).ConfigureAwait(false);
                }
                Deliver(generation, () => { _native = new(); _socket = socket; });
                bool haveBoxes = false, haveNozzles = !multiHead;
                int requests = 0;
                long nextRequest = 0;
                while (socket.State == WebSocketState.Open && !token.IsCancellationRequested)
                {
                    using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
                    idle.CancelAfter(TimeSpan.FromSeconds(65));
                    var delta = await ReadReport(socket, idle.Token).ConfigureAwait(false);
                    if (delta == null) continue;
                    if (c.UsesWss)
                    {
                        if (CrealityReportParser.Text(delta["model"])?.Trim() is { Length: > 0 } model &&
                            !string.Equals(model, c.ModelCode, StringComparison.OrdinalIgnoreCase))
                            throw new IOException("The printer identity does not match the saved device.");
                        haveBoxes |= delta["boxsInfo"] is JsonObject;
                        haveNozzles |= delta["nozzleState"] is JsonObject state && state["nozzles"] is JsonArray { Count: > 0 };
                        bool refresh = Environment.TickCount64 >= nextRequest;
                        bool boxes = haveBoxes || requests < 3;
                        bool nozzles = !haveNozzles && requests < 3;
                        if (refresh && (boxes || nozzles))
                        {
                            await RequestDetails(socket, boxes, nozzles, token).ConfigureAwait(false);
                            requests++;
                            nextRequest = Environment.TickCount64 + (requests < 3 && (!haveBoxes || !haveNozzles) ? 5000 : 20000);
                        }
                    }
                    attempt = 0;
                    Deliver(generation, () =>
                    {
                        // Credentials belong only to a pending camera negotiation, never the telemetry cache.
                        if (delta.Remove("videoToken", out var credential) &&
                            CrealityReportParser.Text(credential)?.Trim() is { Length: > 0 and <= 4096 } value)
                            _videoToken?.TrySetResult(value);
                        delta.Remove("retGcodeFileInfo");
                        delta.Remove("retGcodeFileInfo3");
                        if (delta.Remove("retGcodeFileInfo2", out var files) && files is JsonArray index)
                            _taskFiles?.TrySetResult(index);
                        CrealityReportParser.Merge(_native, delta);
                        if (!_native.ContainsKey("state")) return;
                        if (!_native.ContainsKey("nozzleTemp") && !_native.Any(p => System.Text.RegularExpressions.Regex.IsMatch(p.Key, @"^nozzleTemp[0-9]+$"))
                            && !(_native["nozzleState"] is JsonObject heads && heads["nozzles"] is JsonArray { Count: > 0 })) return;
                        _nativeOnline = true; Publish();
                    });
                }
                if (!token.IsCancellationRequested) throw new IOException("Printer closed connection");
            }
            catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or OperationCanceledException or ArgumentException or FormatException)
            {
                Deliver(generation, () =>
                {
                    if (ReferenceEquals(_socket, socket))
                    {
                        _socket = null;
                        _profile = null;
                        _videoToken?.TrySetCanceled();
                        _taskFiles?.TrySetCanceled();
                    }
                    _nativeOnline = false;
                    if (!_moonOnline) SetPhase(ex is PrinterCertificateException
                        ? new ConnectionPhase.CertificateRejected(ex.Message)
                        : new ConnectionPhase.Offline(c.UsesWss ? ex.Message : "Creality LAN connection unavailable: " + ex.Message));
                });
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
    public void Pause() => Command("pause", [new() { ["pause"] = 1 }], s => s.State == JobState.Paused, "printer/print/pause");
    public void Resume() => Command("resume", [new() { ["pause"] = 0 }], s => s.State is JobState.Printing or JobState.Preparing, "printer/print/resume");
    public void StopPrint() => Command("stop", [new() { ["stop"] = 1 }], s => !s.State.IsActive(), "printer/print/cancel");
    public void SetSpeed(SpeedLevel level) =>
        Command("print_speed", SpeedParameters(level, _native["speedMode"] is not null),
            s => level.Matches(s.ActualSpeedPercent), "printer/gcode/script?script=" + Uri.EscapeDataString("M220 S" + level.Percent()));

    internal static JsonObject[] SpeedParameters(SpeedLevel level, bool supportsMode)
    {
        // Creality Print sends separate LAN messages, in order, when leaving silent mode.
        var feedrate = new JsonObject { ["setFeedratePct"] = level.Percent() };
        if (!supportsMode) return [feedrate];
        if (level == SpeedLevel.CrealitySilent) return [new() { ["speedMode"] = 1 }];
        return [new() { ["speedMode"] = 0 }, feedrate];
    }

    public void SetChamberLight(bool on) => Command("ledctrl", [new() { ["lightSw"] = on ? 1 : 0 }], s => s.ChamberLightOn == on, null);
    private async void Command(string command, JsonObject[] messages, Func<PrinterStatus, bool> expected, string? fallback)
    {
        if (AppArguments.Current.Has("--observe")) { Acknowledged?.Invoke(command, false, "Read-only observation session"); return; }
        if (_config is not { } config || _cancel is null || Phase is not ConnectionPhase.Online) { Acknowledged?.Invoke(command, false, "Printer offline"); return; }
        var generation = _generation; var token = _cancel.Token;
        var pending = (Command: command, Match: expected, Sent: DateTime.UtcNow);
        try
        {
            await _send.WaitAsync(token);
            try
            {
                // Register before sending so an immediate delta cannot beat the acknowledgement handler.
                Deliver(generation, () =>
                {
                    if (command == "print_speed") _pending.RemoveAll(p => p.Command == command);
                    _pending.Add(pending);
                    _ = ExpirePending(generation, pending, token);
                });
                if (_socket is { State: WebSocketState.Open } socket && _nativeOnline)
                {
                    foreach (var parameters in messages)
                    {
                        var payload = Encoding.UTF8.GetBytes(new JsonObject { ["method"] = "set", ["params"] = parameters }.ToJsonString());
                        await socket.SendAsync(new ArraySegment<byte>(payload), WebSocketMessageType.Text, true, token);
                    }
                }
                else if (fallback is not null && _moonOnline)
                {
                    using var request = new HttpRequestMessage(HttpMethod.Post, MoonUri(config, fallback));
                    if (!string.IsNullOrWhiteSpace(_key)) request.Headers.Add("X-Api-Key", _key);
                    using var response = await _http.SendAsync(request, token); response.EnsureSuccessStatusCode();
                }
                else throw new IOException("This capability is unavailable on the current connection.");
            }
            finally { _send.Release(); }
        }
        catch (Exception ex) when (ex is WebSocketException or HttpRequestException or IOException or OperationCanceledException or ObjectDisposedException)
        { Deliver(generation, () => { if (_pending.Remove(pending)) Acknowledged?.Invoke(command, false, ex.Message); }); }
    }
    private async Task ExpirePending(int generation, (string Command, Func<PrinterStatus, bool> Match, DateTime Sent) pending, CancellationToken token)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(12), token).ConfigureAwait(false); } catch (OperationCanceledException) { return; }
        Deliver(generation, () => { if (_pending.Remove(pending)) Acknowledged?.Invoke(pending.Command, false, "No matching state received. Check the printer before retrying."); });
    }
    public void Dispose() { PowerEvents.DidWake -= Wake; PowerEvents.WillSleep -= Suspend; Stop(); _http.Dispose(); }
}
