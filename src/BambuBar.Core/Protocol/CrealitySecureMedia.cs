using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using BambuBar.Services;
using BambuBar.Models;

namespace BambuBar.Protocol;

/// <summary>Creality Print's device image and WebRTC routes, bound to the verified LAN device.</summary>
internal static class CrealitySecureMedia
{
    internal const string FileQuery = """{"method":"get","params":{"reqGcodeFile":1,"reqGcodeList":1}}""";
    internal const string CurrentImage = "/downloads/original/current_print_image.png";
    private const int MaxSignal = 128 * 1024;

    private static HttpClient Client(CrealityWss profile, Uri endpoint, int limit)
    {
        var handler = new HttpClientHandler { AllowAutoRedirect = false, UseProxy = false, UseCookies = false };
        handler.ServerCertificateCustomValidationCallback = (request, cert, chain, _) =>
            request.RequestUri == endpoint && cert != null && profile.MatchesCertificate(cert, chain);
        return new HttpClient(handler) { Timeout = TimeSpan.FromSeconds(15), MaxResponseContentBufferSize = limit };
    }

    internal static bool SameJob(JsonObject native, PrinterStatus status) =>
        CrealityReportParser.Text(native["printStartTime"]) == status.JobMediaId &&
        (CrealityReportParser.Text(native["printFileName"]) ?? "") == status.JobFilePath &&
        (CrealityReportParser.Text(native["printId"]) is not { Length: > 0 } id || status.TaskId == id);

    // The firmware spells the directory "humbnail". Never use a device-provided URL or arbitrary path.
    internal static string? ThumbnailPath(JsonArray? files, string? filePath, string? fileName)
    {
        if (files == null || (string.IsNullOrEmpty(filePath) && string.IsNullOrEmpty(fileName))) return null;
        static bool Safe(string? value) => !string.IsNullOrWhiteSpace(value) && value.Length <= 255 &&
            value is not ("." or "..") && !value.Any(c => char.IsControl(c) || c is '/' or '\\' or '%' or '?' or '#');
        foreach (var entry in files.OfType<JsonObject>())
        {
            bool group = entry["custom_types"]?.ToString() == "3";
            var folder = group ? CrealityReportParser.Text(entry["name"]) : null;
            if (group && !Safe(folder)) continue;
            IEnumerable<JsonObject> candidates = group ? (entry["file"] as JsonArray)?.OfType<JsonObject>() ?? [] : [entry];
            foreach (var item in candidates)
            {
                if (!string.IsNullOrEmpty(filePath) ? item["path"]?.ToString() != filePath : item["name"]?.ToString() != fileName)
                    continue;
                var leaf = CrealityReportParser.Text(item["thumbnail"])?.Split('/').Last();
                if (!Safe(leaf)) continue;
                return "/downloads/humbnail/" + (group ? Uri.EscapeDataString(folder!) + "/" : "") + Uri.EscapeDataString(leaf!);
            }
        }
        return null;
    }

    internal static async Task<byte[]?> Thumbnail(CrealityWss profile, string? jobImage, CancellationToken token)
    {
        var origin = new Uri($"https://{profile.Host}:443/");
        async Task<byte[]?> Fetch(Uri uri)
        {
            using var client = Client(profile, uri, PrinterMedia.MaxBytes);
            using var response = await client.GetAsync(uri, token).ConfigureAwait(false);
            if (response.StatusCode != HttpStatusCode.OK) return null;
            var bytes = await response.Content.ReadAsByteArrayAsync(token).ConfigureAwait(false);
            return PrinterMedia.IsImage(bytes) ? bytes : null;
        }
        if (jobImage?.StartsWith("/downloads/humbnail/", StringComparison.Ordinal) == true &&
            Uri.TryCreate(origin, jobImage, out var url) && url.Host == origin.Host &&
            url.AbsolutePath == jobImage && url.Query.Length == 0 && url.Fragment.Length == 0)
        {
            var image = await Fetch(url).ConfigureAwait(false);
            if (image != null) return image;
        }
        return await Fetch(new Uri(origin, CurrentImage)).ConfigureAwait(false);
    }

    // Only the local interface routed to the printer is useful. Embedded peers cannot resolve WebView's mDNS names.
    internal static string LocalOffer(string sdp, string address)
    {
        if (sdp.Length > MaxSignal || !sdp.StartsWith("v=0\r\n", StringComparison.Ordinal))
            throw new IOException("Invalid camera offer");
        var lines = new List<string>();
        bool haveCandidate = false;
        foreach (var line in sdp.Split("\r\n"))
        {
            if (!line.StartsWith("a=candidate:", StringComparison.Ordinal)) { lines.Add(line); continue; }
            var parts = line.Split(' ');
            if (parts.Length < 8 || parts[7] != "host" || !parts[2].Equals("udp", StringComparison.OrdinalIgnoreCase)) continue;
            if (parts[4] != address && !parts[4].EndsWith(".local", StringComparison.OrdinalIgnoreCase)) continue;
            parts[4] = address;
            lines.Add(string.Join(" ", parts));
            haveCandidate = true;
        }
        if (!haveCandidate) throw new IOException("No local camera candidate");
        return string.Join("\r\n", lines);
    }

    internal static string Answer(string encoded)
    {
        try
        {
            var bytes = Convert.FromBase64String(encoded);
            if (JsonNode.Parse(bytes) is JsonObject data && data["type"]?.ToString() == "answer" &&
                CrealityReportParser.Text(data["sdp"]) is { } sdp && sdp.StartsWith("v=0", StringComparison.Ordinal))
                return sdp;
        }
        catch (Exception e) when (e is FormatException or JsonException or ArgumentException) { }
        throw new IOException("Invalid camera answer");
    }

    internal static async Task<string> Exchange(CrealityWss profile, string sdp, string videoToken, CancellationToken token)
    {
        var url = new Uri($"https://{profile.Host}:{profile.VideoPort}/call/webrtc_local");
        using var route = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        route.Connect(IPAddress.Parse(profile.Host), profile.VideoPort);
        var local = ((IPEndPoint)route.LocalEndPoint!).Address.ToString();
        var offer = new { type = "offer", sdp = LocalOffer(sdp, local), token = videoToken };
        var payload = Convert.ToBase64String(JsonSerializer.SerializeToUtf8Bytes(offer));
        using var client = Client(profile, url, MaxSignal);
        using var content = new ByteArrayContent(Encoding.ASCII.GetBytes(payload));
        content.Headers.ContentType = new("plain/text");
        using var response = await client.PostAsync(url, content, token).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode) throw new IOException($"Camera signaling HTTP {(int)response.StatusCode}");
        return Answer(await response.Content.ReadAsStringAsync(token).ConfigureAwait(false));
    }
}
