using System.Text.Json.Nodes;
using BambuBar.Models;

namespace BambuBar.Protocol;
public sealed record SlicerPrinter
{
    public string Serial { get; init; } = "";
    public IReadOnlyList<string> AccessCodes { get; init; } = [""];
    public string? Host { get; init; }
    public string? Name { get; init; }
    public string ModelCode { get; init; } = "";
    public string ModelName => PrinterModel.NameFor(ModelCode);
    public string DisplayName => string.IsNullOrWhiteSpace(Name) ? ModelName : Name;
    public bool SecureConnection { get; init; }
    public int WssPort { get; init; }
    public int VideoPort { get; init; }
    public string Source { get; init; } = "Creality Print";
}
public static class SlicerImport
{
    public static string LocalSupport => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string SuggestedFolder => Path.Combine(LocalSupport, "Creality", "Creality Print");
    public static List<SlicerPrinter> Scan() => ReadPicked(SuggestedFolder);
    // Creality Print versions use different separators for the same MAC address.
    private static string Id(string serial) => CrealityWss.NormalizeMac(serial) ?? serial;
    internal static bool SameDevice(string a, string b) =>
        string.Equals(a, b, StringComparison.OrdinalIgnoreCase) ||
        string.Equals(Id(a), Id(b), StringComparison.OrdinalIgnoreCase);

    // Preserve the preferred source within a transport, but never replace WSS with a stale WS entry.
    internal static List<SlicerPrinter> Merge(IEnumerable<SlicerPrinter> printers) =>
        printers.GroupBy(p => Id(p.Serial), StringComparer.OrdinalIgnoreCase)
            .Select(group => group.FirstOrDefault(p => p.SecureConnection) ?? group.First()).ToList();

    public static List<SlicerPrinter> ReadPicked(string path)
    {
        var found = new List<SlicerPrinter>();
        try
        {
            var paths = File.Exists(path) ? new[] { path } : Directory.Exists(path) ? Directory.EnumerateFiles(path, "deviceInfo.json", new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 3, IgnoreInaccessible = true }).OrderByDescending(File.GetLastWriteTimeUtc).ToArray() : [];
            foreach (var file in paths)
            {
                JsonObject? root;
                try { root = JsonNode.Parse(File.ReadAllText(file)) as JsonObject; } catch { continue; }
                var devices = (root?["groups"] as JsonArray)?.OfType<JsonObject>().SelectMany(g => (g["list"] as JsonArray)?.OfType<JsonObject>() ?? [])
                    ?? (root?["deviceInfomation"] as JsonArray)?.OfType<JsonObject>() ?? [];
                foreach (var device in devices)
                {
                    string? S(string k) => CrealityReportParser.Text(device[k])?.Trim() is { Length: > 0 } value ? value : null;
                    var host = S("address") ?? S("ipAddress");
                    if (host is null) continue;
                    var id = (S("mac") ?? S("macAddress") ?? host).ToUpperInvariant();
                    var secure = S("secureConnection");
                    var isSecure = secure == "1" || string.Equals(secure, "true", StringComparison.OrdinalIgnoreCase)
                        || host.StartsWith("wss://", StringComparison.OrdinalIgnoreCase);
                    found.Add(new SlicerPrinter
                    {
                        Host = host, Serial = id,
                        Name = S("name") ?? S("deviceName"),
                        ModelCode = S("model") ?? S("modelName") ?? "",
                        SecureConnection = isSecure,
                        WssPort = isSecure ? CrealityWss.Port(device["wssPort"]) : 0,
                        VideoPort = isSecure ? CrealityWss.Port(device["videoPort"]) : 0,
                        Source = "Creality Print · " + new DirectoryInfo(Path.GetDirectoryName(file)!).Name
                    });
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        return Merge(found);
    }
}
