using System.Net.WebSockets;
using System.Net;
using System.Text.Json.Nodes;
using BambuBar.Models;
using BambuBar.Services;
namespace BambuBar.Protocol;
public sealed record DiscoveredPrinter
{
    public string Serial { get; init; } = "";
    public string Host { get; init; } = "";
    public string Name { get; init; } = "";
    public string ModelCode { get; init; } = "";
    public string? Firmware { get; init; }
    public string? ConnectMode { get; init; }
    public bool SecureConnection { get; init; }
    public int WssPort { get; init; }
    public int VideoPort { get; init; }
    public string? DeviceMac { get; init; }

    public PrinterConfig ToConfig(string? name = null)
    {
        var automatic = string.IsNullOrWhiteSpace(name);
        var deviceName = string.IsNullOrWhiteSpace(Name) ? ModelName : Name;
        return ApplyConnection(new PrinterConfig
        {
            Serial = Serial.ToUpperInvariant(),
            Name = automatic ? deviceName : name!.Trim(),
            UseDeviceName = automatic
        });
    }

    public PrinterConfig ApplyConnection(PrinterConfig config) => config with
    {
        Host = Host, ModelCode = ModelCode,
        SecureConnection = SecureConnection, DeviceMac = DeviceMac, WssPort = WssPort, VideoPort = VideoPort
    };
    public DateTime LastSeen { get; init; }
    public string ModelName => PrinterModel.NameFor(ModelCode, Serial);
}
public sealed class PrinterDiscovery
{
    public event Action<DiscoveredPrinter>? Found;
    private CancellationTokenSource? _cancel;
    private bool _searching;
    public PrinterDiscovery(params int[] extraPorts) { }
    public bool IsRunning => _cancel is not null;
    public void Start() { _cancel ??= new(); }
    public void Stop() { _cancel?.Cancel(); _cancel?.Dispose(); _cancel = null; }
    public async void Search(IEnumerable<SlicerPrinter>? printers = null)
    {
        if (_cancel is null || _searching) return;
        _searching = true; var token = _cancel.Token;
        try
        {
            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll((printers ?? SlicerImport.Scan()).Select(async p =>
            {
                await gate.WaitAsync(token);
                try
                {
                    var d = await Inspect(p.Host!, p.Serial, token, p.SecureConnection, p.ModelCode);
                    MainThread.Post(() => { if (!token.IsCancellationRequested) Found?.Invoke(d with { Name = string.IsNullOrWhiteSpace(p.Name) ? d.Name : p.Name }); });
                }
                catch (Exception e) when (e is IOException or HttpRequestException or WebSocketException or OperationCanceledException or ArgumentException or System.Text.Json.JsonException) { }
                finally { gate.Release(); }
            }));
        }
        catch (OperationCanceledException) { }
        finally { _searching = false; }
    }
    /// <summary>For a manually entered IPv4 address try HTTPS first. An explicit WS endpoint
    /// keeps its transport, except when a saved device already requires WSS.</summary>
    public static async Task<DiscoveredPrinter> Inspect(string host, string? savedId = null, CancellationToken token = default,
        bool? secureConnection = null, string? expectedModel = null)
    {
        host = host.Trim();
        bool required = secureConnection == true || host.StartsWith("wss://", StringComparison.OrdinalIgnoreCase);
        CrealityWss? profile = null;
        if (required || (secureConnection == null && IPAddress.TryParse(host, out var ip) &&
                         ip.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork))
        {
            try
            {
                var mac = string.Equals(savedId, host, StringComparison.OrdinalIgnoreCase) ? null : savedId;
                profile = await CrealityWss.Probe(host, mac, expectedModel, token, autoDetect: !required).ConfigureAwait(false);
            }
            // Some WS-only printers have an unrelated HTTPS listener. Require an explicit
            // protocol choice for unknown IPs rather than downgrading on certificate failure.
            catch (PrinterCertificateException e) when (!required)
            {
                throw new IOException("Cannot verify the HTTPS certificate. For a known WS-only printer, enter ws://IP:9999.", e);
            }
            catch (HttpRequestException e) when (!required && e.HttpRequestError == HttpRequestError.ConnectionError) { }
            catch (TaskCanceledException) when (!required && !token.IsCancellationRequested) { }
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromSeconds(8));
        using var ws = new ClientWebSocket();
        if (profile != null) await profile.Connect(ws, timeout.Token).ConfigureAwait(false);
        else await ws.ConnectAsync(PrinterConnection.NativeUri(new PrinterConfig { Host = host }), timeout.Token).ConfigureAwait(false);

        while (true)
        {
            var data = await PrinterConnection.ReadReport(ws, timeout.Token).ConfigureAwait(false);
            if (data == null) continue;
            string S(string key) => CrealityReportParser.Text(data[key])?.Trim() ?? "";
            if (profile == null && S("model").Length == 0) continue;
            if (profile != null && S("model").Length == 0 && !data.ContainsKey("state")) continue;
            var model = profile?.Model ?? S("model");
            if (profile != null && S("model").Length > 0 && S("model") != model)
                throw new IOException("The printer identity does not match the saved device.");
            var serial = profile != null ? (CrealityWss.NormalizeMac(savedId) != null ? savedId! : profile.Mac) : savedId ?? S("deviceSn");
            return new DiscoveredPrinter
            {
                Host = profile?.Host ?? host, Serial = serial, ModelCode = model, Firmware = S("modelVersion"),
                Name = CrealityReportParser.Hostname(data) ?? PrinterModel.NameFor(model),
                ConnectMode = "lan", LastSeen = DateTime.UtcNow, SecureConnection = profile != null,
                DeviceMac = profile?.Mac, WssPort = profile?.WssPort ?? 0, VideoPort = profile?.VideoPort ?? 0
            };
        }
    }
}
