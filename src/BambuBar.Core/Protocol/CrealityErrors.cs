using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using BambuBar.Models;
using static BambuBar.Protocol.CrealityReportParser;

namespace BambuBar.Protocol;

/// <summary>Creality Print device manager's ErrorTip. Refresh with scripts/make-creality-errors.py.</summary>
public static class CrealityErrors
{
    private sealed record Entry(string Code, string En, string Zh, string Ru);

    private static readonly Lazy<Dictionary<string, Dictionary<string, Entry>>> Catalog = new(() =>
    {
        using var stream = EmbeddedResources.Open("creality-errors.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, Dictionary<string, Entry>>>(stream, JsonOptions.Default)!;
    });

    public static string Describe(string code, string? value, bool chinese = false, bool russian = false) =>
        Resolve(code, null, JsonValue.Create(value), "", new()).MessageFor(chinese, russian);

    internal static PrinterIssue? Parse(JsonObject native, string? modelCode)
    {
        if (native["err"] is not JsonObject error || Number(error["errcode"]) == 0 ||
            !int.TryParse(Text(error["key"]), out var key) || key <= 0) return null;

        // Numeric errcode can be just a status flag. Only string codes participate in lookup.
        var reported = error["errcode"] is JsonValue code && code.TryGetValue<string>(out var text)
            ? text.Trim().ToUpperInvariant() : null;
        var model = Text(native["model"])?.Trim();
        if (string.IsNullOrEmpty(model)) model = modelCode?.Trim();
        return Resolve(key.ToString(CultureInfo.InvariantCulture), reported, error["rawValue"] ?? error["value"],
            model?.ToUpperInvariant() ?? "", native);
    }

    private static PrinterIssue Resolve(string key, string? reported, JsonNode? value, string model, JsonObject native)
    {
        var common = Catalog.Value["common"];
        Entry? entry = null;
        if (Catalog.Value.TryGetValue(model, out var overrides))
        {
            // K3 reuses numeric keys from other models, including the TF card errors.
            if (!string.IsNullOrEmpty(reported)) entry = overrides.Values.FirstOrDefault(e => e.Code == reported);
            if (entry == null && (string.IsNullOrEmpty(reported) || reported.All(char.IsAsciiDigit)))
                entry = overrides.GetValueOrDefault(key);
        }
        if (entry == null)
        {
            // TE3213 and AD3213 have the same numeric key but different meanings.
            if (reported != null && common.ContainsKey(reported)) key = reported;
            entry = common.GetValueOrDefault(key);
        }

        if (entry == null)
        {
            var detail = string.Join(", ", ReadValues(value));
            var suffix = string.IsNullOrWhiteSpace(detail) ? "" : ": " + detail;
            entry = new(key, "Unknown error" + suffix, "未知错误" + suffix, "Неизвестная ошибка" + suffix);
        }
        else if (key == "2839")
        {
            var multicolor = native["IsMultiColorDevice"] is JsonValue flag && flag.TryGetValue<bool>(out var active) && active ||
                native["boxsInfo"] is JsonObject boxes && boxes["boxColorInfo"] is JsonArray { Count: > 0 };
            if (model != "F022" && (!multicolor || value == null || Text(value) == ""))
                entry = common["116"];
            else
            {
                var slot = string.Concat(ReadValues(value));
                entry = entry with { En = slot + entry.En, Zh = slot + entry.Zh, Ru = slot + entry.Ru };
            }
        }
        else if (entry.En.Contains('{') || entry.Zh.Contains('{') || entry.Ru.Contains('{'))
            entry = Format(entry, key, model, ReadValues(value), native);

        return new PrinterIssue("creality-" + key, IssueSeverity.Serious, entry.En, null)
        {
            DisplayCode = entry.Code,
            ChineseMessage = entry.Zh,
            RussianMessage = entry.Ru,
        };
    }

    private static Entry Format(Entry entry, string key, string model, string[] args, JsonObject native)
    {
        static string Fill(string template, params string[] fields) =>
            Regex.Replace(template, @"\{([0-9]+)\}", m =>
                int.TryParse(m.Groups[1].Value, out var i) ? fields.ElementAtOrDefault(i) ?? "?" : "?");

        if (key is "2870" or "2871" or "2872" or "2873" or "2874")
        {
            var unit = args.FirstOrDefault() ?? "";
            var side = args.ElementAtOrDefault(1)?.Trim().ToUpperInvariant() switch
            {
                "L" => ("Left", "左", "Слева"),
                "R" => ("Right", "右", "Справа"),
                _ => ("", "", ""),
            };
            var mode = args.ElementAtOrDefault(2)?.Trim().ToUpperInvariant() switch
            {
                "AUTO" => ("Active Drying", "主动烘干", "Активная сушка"),
                "ACTIVE" => ("Auto Dehumidification", "自动除湿", "Автоматическое осушение"),
                _ => ("", "", ""),
            };
            return entry with
            {
                En = Fill(entry.En, unit, side.Item1, mode.Item1),
                Zh = Fill(entry.Zh, unit, side.Item2, mode.Item2),
                Ru = Fill(entry.Ru, unit, side.Item3, mode.Item3),
            };
        }

        if (key == "508")
            args = [StorageUsage(args, native)];
        else if (key is "3239" or "3251")
            args = [string.Concat(args.Take(2))];
        else if (key == "2939" && model == "F022" && args.Length > 1)
            args = [Regex.Replace(args[1].ToUpperInvariant(), "[A-Z]", m => (m.Value[0] - 'A' + 1).ToString(CultureInfo.InvariantCulture))];

        return entry with { En = Fill(entry.En, args), Zh = Fill(entry.Zh, args), Ru = Fill(entry.Ru, args) };
    }

    // LAN firmware may send an array directly or encode it as a JSON string.
    private static string[] ReadValues(JsonNode? value)
    {
        if (Text(value) is { Length: > 0 } text)
        {
            try { value = JsonNode.Parse(text); }
            catch (JsonException) { return [text]; }
        }
        if (value is JsonArray array) return array.Select(v => Text(v) ?? "").ToArray();
        return Text(value) is { Length: > 0 } single ? [single] : [];
    }

    private static string StorageUsage(string[] args, JsonObject native)
    {
        // The slicer's toFixed rounds half values away from zero.
        static double Round(double n, int digits) => Math.Round(n, digits, MidpointRounding.AwayFromZero);
        static double? Field(string? s) =>
            double.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var n) && double.IsFinite(n) ? n : null;

        if (Field(args.ElementAtOrDefault(0)) is double used && Field(args.ElementAtOrDefault(1)) is double total && total > 0)
        {
            var percent = Field(args.ElementAtOrDefault(2)) switch
            {
                > 0 and <= 1 and double ratio => ratio * 100,
                >= 2 and <= 100 and double p => p,
                _ => used / total * 100,
            };
            return FormattableString.Invariant($"{Round(used / 1024, 1):F1}G/{Round(total / 1024, 1):F1}G ({Round(percent, 0):F0}%)");
        }
        // Without an error payload the LAN report gives disk sizes in bytes instead of MB.
        if (Number(native["diskUsedSize"]) is not double bytes || Number(native["diskTotalSize"]) is not double capacity || capacity <= 0)
            return "";
        var usedGb = Round(bytes / (1 << 30), 2);
        var totalGb = Round(capacity / (1 << 30), 2);
        return totalGb > 0 ? FormattableString.Invariant($"{usedGb:F2}/{totalGb:F2}GB {Round(usedGb / totalGb * 100, 0):F0}%") : "";
    }
}
