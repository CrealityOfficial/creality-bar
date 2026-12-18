using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BambuBar.Models;
using BambuBar.Protocol;

namespace BambuBar.Services;

/// <summary>Read-only, bounded job media access. Never downloads the whole print file.</summary>
public static class PrinterMedia
{
    public const int MaxBytes = 2 * 1024 * 1024;
    public static Uri FileUri(PrinterConfig config, string filename)
    {
        var normalized = filename.Replace('\\', '/');
        var marker = normalized.IndexOf("/gcodes/", StringComparison.OrdinalIgnoreCase);
        if (marker >= 0) normalized = normalized[(marker + 8)..];
        else if (normalized.StartsWith('/')) normalized = normalized.Split('/').Last();
        if (normalized.Split('/').Any(x => x is ".." or ".")) throw new ArgumentException("Invalid job path");
        var escaped = string.Join("/", normalized.Split('/').Select(Uri.EscapeDataString));
        return PrinterConnection.MoonUri(config, "server/files/gcodes/" + escaped);
    }
    public static HttpClient Client() => new(new HttpClientHandler { AllowAutoRedirect = false })
        { Timeout = TimeSpan.FromSeconds(12) };
    public static HttpRequestMessage Request(Uri uri, string? key)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, uri);
        if (!string.IsNullOrWhiteSpace(key)) request.Headers.TryAddWithoutValidation("X-Api-Key", key);
        return request;
    }
    public static async Task<byte[]> ReadBounded(HttpResponseMessage response, int limit, CancellationToken token)
    {
        response.EnsureSuccessStatusCode();
        await using var stream = await response.Content.ReadAsStreamAsync(token);
        using var buffer = new MemoryStream();
        var chunk = new byte[16384];
        while (buffer.Length < limit)
        {
            var count = await stream.ReadAsync(chunk.AsMemory(0, (int)Math.Min(chunk.Length, limit - buffer.Length)), token);
            if (count == 0) break;
            buffer.Write(chunk, 0, count);
        }
        return buffer.ToArray();
    }
    public static byte[]? ParseGcodeThumbnail(string header)
    {
        byte[]? best = null; long area = 0;
        foreach (Match match in Regex.Matches(header,
            @";\s*thumbnail(?:_PNG|_JPG)?\s+begin\s+(\d+)x(\d+)\s+\d+[^\r\n]*\r?\n(.*?)\r?\n;\s*thumbnail(?:_PNG|_JPG)?\s+end",
            RegexOptions.Singleline | RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1)))
        {
            if (!int.TryParse(match.Groups[1].Value,out var w) || !int.TryParse(match.Groups[2].Value,out var h) ||
                w <= 0 || h <= 0 || w > 4096 || h > 4096 || (long)w*h <= area) continue;
            try
            {
                var raw = Regex.Replace(match.Groups[3].Value, @"[;\s]", "");
                if (raw.Length > MaxBytes) continue;
                var bytes = Convert.FromBase64String(raw);
                if (!IsImage(bytes)) continue;
                best = bytes; area = (long)w*h;
            }
            catch (FormatException) { }
        }
        return best;
    }
    public static bool IsImage(byte[] bytes) => bytes.Length > 12 &&
        (bytes.AsSpan(0,8).SequenceEqual(new byte[]{137,80,78,71,13,10,26,10}) ||
         bytes[0] == 255 && bytes[1] == 216 && bytes[2] == 255);

    public static async Task<byte[]?> Thumbnail(PrinterConfig config, string? key, string filename, CancellationToken token)
    {
        if (config.UsesWss)
        {
            // Revalidate the address for this independent request, including after a DHCP change.
            var mac = config.DeviceMac ?? CrealityWss.NormalizeMac(config.Serial);
            if (mac == null) return null;
            var profile = await CrealityWss.Probe(config.Host, mac, config.ModelCode, token).ConfigureAwait(false);
            return await CrealitySecureMedia.Thumbnail(profile, null, token).ConfigureAwait(false);
        }
        using var client = Client();
        var file = FileUri(config, filename);
        try
        {
            var relative = Uri.UnescapeDataString(file.AbsolutePath["/server/files/gcodes/".Length..]);
            using var req = Request(PrinterConnection.MoonUri(config, "server/files/metadata?filename=" + Uri.EscapeDataString(relative)), key);
            using var res = await client.SendAsync(req,HttpCompletionOption.ResponseHeadersRead,token);
            var metadata = JsonNode.Parse(await ReadBounded(res, MaxBytes, token));
            var thumbs = (metadata?["result"]?["thumbnails"] as JsonArray)?.OfType<JsonObject>()
                .OrderByDescending(x => CrealityReportParser.Number(x["width"]) * CrealityReportParser.Number(x["height"])).ToArray() ?? [];
            foreach (var thumb in thumbs.Take(3))
            {
                var relativePath = CrealityReportParser.Text(thumb["relative_path"]);
                if (string.IsNullOrWhiteSpace(relativePath)) continue;
                var parent = relative.Contains('/') ? relative[..(relative.LastIndexOf('/')+1)] : "";
                using var imageReq = Request(FileUri(config, parent + relativePath), key);
                using var imageRes = await client.SendAsync(imageReq,HttpCompletionOption.ResponseHeadersRead,token);
                var bytes = await ReadBounded(imageRes,MaxBytes,token);
                if (IsImage(bytes)) return bytes;
            }
        }
        catch (Exception e) when (e is HttpRequestException or System.Text.Json.JsonException or ArgumentException or IOException) { }
        using var request = Request(file,key);
        request.Headers.Range = new RangeHeaderValue(0,MaxBytes-1);
        using var response = await client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token);
        return ParseGcodeThumbnail(Encoding.UTF8.GetString(await ReadBounded(response,MaxBytes,token)));
    }
    public static Uri CameraEndpoint(PrinterConfig config)
    {
        var native = PrinterConnection.NativeUri(config);
        return new UriBuilder(native.Scheme == "wss" ? "https" : "http",native.Host,
            config.UsesWss ? (config.VideoPort > 0 ? config.VideoPort : 443) : 8000,"/call/webrtc_local").Uri;
    }
}
