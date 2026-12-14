using System.Net.WebSockets;
using System.Text;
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
    public async void Search()
    {
        if (_cancel is null || _searching) return;
        _searching = true; var token = _cancel.Token;
        try
        {
            using var gate = new SemaphoreSlim(4);
            await Task.WhenAll(SlicerImport.Scan().Select(async p =>
            {
                await gate.WaitAsync(token);
                try
                {
                    var d = await Inspect(p.Host!, p.Serial, token);
                    MainThread.Post(() => { if (!token.IsCancellationRequested) Found?.Invoke(d with { Name = string.IsNullOrWhiteSpace(p.Name) ? d.Name : p.Name }); });
                }
                catch (Exception e) when (e is IOException or WebSocketException or OperationCanceledException or ArgumentException or System.Text.Json.JsonException) { }
                finally { gate.Release(); }
            }));
        }
        catch (OperationCanceledException) { }
        finally { _searching = false; }
    }
    public static async Task<DiscoveredPrinter> Inspect(string host, string? savedId = null, CancellationToken token = default)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token); timeout.CancelAfter(6000);
        using var ws = new ClientWebSocket();
        await ws.ConnectAsync(PrinterConnection.NativeUri(new PrinterConfig { Host = host }), timeout.Token);
        var buffer = new byte[32768];
        while (true)
        {
            using var message = new MemoryStream(); WebSocketReceiveResult r;
            do { r = await ws.ReceiveAsync(new ArraySegment<byte>(buffer), timeout.Token); message.Write(buffer,0,r.Count); if (message.Length > 4*1024*1024 || r.MessageType == WebSocketMessageType.Close) throw new IOException("No valid report"); } while (!r.EndOfMessage);
            var text = Encoding.UTF8.GetString(message.ToArray());
            if (text == "ok") continue;
            if (JsonNode.Parse(text) is not JsonObject data || !data.ContainsKey("model")) continue;
            string S(string key) => CrealityReportParser.Text(data[key]) ?? "";
            var model = S("model"); var name = S("hostname");
            return new DiscoveredPrinter { Host = host, Serial = savedId ?? S("deviceSn"), ModelCode = model, Name = name.Length > 0 ? name : PrinterModel.NameFor(model), Firmware = S("modelVersion"), ConnectMode = "lan", LastSeen = DateTime.UtcNow };
        }
    }
}
