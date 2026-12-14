using System.Text.Json.Nodes;
namespace BambuBar.Protocol;
public sealed record SlicerPrinter
{
    public string Serial { get; init; } = "";
    public IReadOnlyList<string> AccessCodes { get; init; } = [""];
    public string? Host { get; init; }
    public string? Name { get; init; }
    public string ModelCode { get; init; } = "";
    public string Source { get; init; } = "Creality Print";
}
public static class SlicerImport
{
    public static string LocalSupport => Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
    public static string SuggestedFolder => Path.Combine(LocalSupport, "Creality", "Creality Print");
    public static List<SlicerPrinter> Scan() => ReadPicked(SuggestedFolder);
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
                    string? S(string k) => CrealityReportParser.Text(device[k]);
                    var host = S("address") ?? S("ipAddress");
                    if (string.IsNullOrWhiteSpace(host)) continue;
                    // WSS devices require their own authorization flow; never silently downgrade them.
                    if (device["secureConnection"]?.ToString().Equals("true", StringComparison.OrdinalIgnoreCase) == true) continue;
                    var id = (S("mac") ?? S("macAddress") ?? host).ToUpperInvariant();
                    if (found.Any(d => d.Serial == id)) continue;
                    found.Add(new SlicerPrinter { Host = host, Serial = id, Name = S("name") ?? S("deviceName"), ModelCode = S("model") ?? S("modelName") ?? "", Source = "Creality Print · " + new DirectoryInfo(Path.GetDirectoryName(file)!).Name });
                }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Text.Json.JsonException) { }
        return found;
    }
}
