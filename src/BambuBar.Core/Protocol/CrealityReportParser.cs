using System.Globalization;
using System.Text.Json.Nodes;
using BambuBar.Models;

namespace BambuBar.Protocol;

/// <summary>Creality Print LAN telemetry. Unknown measurements remain unknown.</summary>
public static class CrealityReportParser
{
    public static string? Text(JsonNode? n) => n is JsonValue ? n.ToString() : null;
    internal static string? Hostname(JsonObject native) =>
        Text(native["hostname"])?.Trim() is { Length: > 0 } name ? name : null;
    public static double? Number(JsonNode? n) => double.TryParse(Text(n), NumberStyles.Float, CultureInfo.InvariantCulture, out var d) && double.IsFinite(d) ? d : null;
    private static int Int(JsonNode? n, int fallback = 0) => Number(n) is double d ? (int)d : fallback;
    private static Temperature Temp(JsonObject n, string current, string target) => new(Number(n[current]) ?? 0, Number(n[target]) ?? 0);
    public static void Merge(JsonObject target, JsonObject delta)
    {
        foreach (var pair in delta)
        {
            // A new fault must not inherit the previous fault's code or formatting arguments.
            if (pair.Value is JsonObject child && target[pair.Key] is JsonObject existing &&
                !(pair.Key == "err" && child.ContainsKey("key") && Text(child["key"]) != Text(existing["key"])))
                Merge(existing, child);
            else target[pair.Key] = pair.Value?.DeepClone();
        }
    }
    public static PrinterStatus Parse(JsonObject native, JsonObject? moon = null, IEnumerable<string>? nozzleInventory = null, string? modelCode = null)
    {
        var rawState = Int(native["state"], -1);
        // Creality Print device manager uses the native state even when a poll is older.
        var nativeState = rawState switch
        {
            0 => JobState.Idle,
            1 or 9 => JobState.Printing,
            2 => JobState.Finished,
            3 or 4 => JobState.Failed,
            5 => JobState.Paused,
            6 => JobState.Pausing,
            7 => JobState.Stopping,
            8 => JobState.Restoring,
            _ => (JobState?)null,
        };
        var moonState = Text((moon?["print_stats"] as JsonObject)?["state"]);
        var s = new PrinterStatus
        {
            State = nativeState ?? (moonState switch
            {
                "printing" => JobState.Printing,
                "paused" => JobState.Paused,
                "complete" => JobState.Finished,
                "error" or "cancelled" or "canceled" => JobState.Failed,
                _ => JobState.Idle,
            }),
            Canceled = rawState == 4 || (nativeState is null && moonState is "cancelled" or "canceled"),
            JobName = (Text(native["printFileName"]) ?? "").Replace('\\', '/').Split('/').Last(),
            JobFilePath = Text(native["printFileName"]) ?? "",
            JobMediaId = Text(native["printStartTime"]),
            Hostname = Hostname(native),
            Progress = Math.Clamp(Int(native["printProgress"]), 0, 100),
            RemainingMinutes = Math.Max(0, (int)Math.Ceiling((Number(native["printLeftTime"]) ?? 0) / 60)),
            Layer = Int(native["layer"]), TotalLayers = Int(native["TotalLayer"]),
            Nozzle = Temp(native, "nozzleTemp", "targetNozzleTemp"), Bed = Temp(native, "bedTemp0", "targetBedTemp0"),
            NozzleDiameter = Number(native["nozzleSize"]),
            ChamberLightOn = native.ContainsKey("lightSw") ? Int(native["lightSw"]) == 1 : null,
            PartFan = native.ContainsKey("modelFanPct") ? Int(native["modelFanPct"]) : null,
            AuxFan = native.ContainsKey("auxiliaryFanPct") ? Int(native["auxiliaryFanPct"]) : null,
            ExhaustFan = native.ContainsKey("caseFanPct") ? Int(native["caseFanPct"]) : null,
            HasSdCard = native.ContainsKey("tfCard") ? Int(native["tfCard"]) == 1 : null,
            LiveViewEnabled = native.ContainsKey("video") ? Int(native["video"]) == 1 : null,
            Firmware = Text(native["modelVersion"])?.Split(';').FirstOrDefault(x => x.StartsWith("printer sw ver:"))?.Replace("printer sw ver:", ""),
            TaskId = Text(native["printId"]) is { Length: > 0 } id ? id : Number(native["printStartTime"]) is double started && started > 0 ? started.ToString(CultureInfo.InvariantCulture) : null,
            // Silent mode overrides the stored normal feedrate until the printer exits it.
            ActualSpeedPercent = Number(native["speedMode"]) == 1
                ? SpeedLevel.CrealitySilent.Percent() : Number(native["curFeedratePct"]),
            UpdatedAt = DateTime.UtcNow,
        };
        if (Number(native["maxBoxTemp"]) > 0) { s.Chamber = Number(native["boxTemp"]); s.ChamberTarget = Number(native["targetBoxTemp"]); }
        if (moon is not null) ApplyMoonraker(s, moon, native, nativeState?.IsActive() == true);
        // Prefer the printer's structured error over Moonraker's generic failure message.
        if (CrealityErrors.Parse(native, modelCode) is { } issue) s.Issues = [issue];
        if (native["boxsInfo"] is JsonObject boxes && boxes["materialBoxs"] is JsonArray units)
            ApplyNativeMaterials(s, units, moon);
        var percent = s.ActualSpeedPercent ?? 100;
        s.Speed = SpeedLevelExtensions.CrealityPresets.MinBy(l => Math.Abs(l.Percent() - percent));
        s.Nozzles = ReadNozzles(native, moon, nozzleInventory);
        if (s.AllNozzles.FirstOrDefault() is { Current: double current, Target: double target }) s.Nozzle = new(current,target);
        s.SecondNozzle = s.AllNozzles.Skip(1).FirstOrDefault() is { Current: double secondCurrent, Target: double secondTarget } ? new(secondCurrent,secondTarget) : null;
        if (!s.State.IsActive()) s.RemainingMinutes = 0;
        return s;
    }
    private static int SecondsToMinutes(double seconds) => (int)Math.Min(int.MaxValue, Math.Ceiling(seconds / 60));
    public static bool IsNozzleObject(string name) => System.Text.RegularExpressions.Regex.IsMatch(name, @"^extruder[0-9]*$");
    private static int NozzleIndex(string name) => name == "extruder" ? 0 : int.TryParse(name[8..], out var n) ? n : int.MaxValue;
    private static ValueList<NozzleStatus> ReadNozzles(JsonObject native, JsonObject? moon, IEnumerable<string>? inventory)
    {
        var heads = new SortedDictionary<int, NozzleStatus>();
        // Creality's nozzleState uses one-based physical ids. nozzleTemp on a multi-head
        // printer is the current tool, so do not duplicate it onto every other head.
        if (moon == null && native["nozzleState"] is JsonObject state && state["nozzles"] is JsonArray nozzles)
        {
            foreach (var nozzle in nozzles.OfType<JsonObject>())
            {
                int id = Int(nozzle["id"]);
                if (id is < 1 or > 64) continue;
                bool selected = id == Int(state["selected"]);
                heads[id - 1] = new(id - 1, id == 1 ? "extruder" : "extruder" + (id - 1),
                    Number(nozzle["temperature"]) ?? (selected ? Number(native["nozzleTemp"]) : null),
                    Number(nozzle["targetTemp"]) ?? (selected ? Number(native["targetNozzleTemp"]) : null));
            }
            if (heads.Count > 0) return heads.Values.ToValueList();
        }
        var names = (inventory ?? []).Concat(moon?.Select(p => p.Key) ?? []).Where(IsNozzleObject).Distinct();
        foreach (var name in names)
        {
            var index = NozzleIndex(name);
            var reading = moon?[name] as JsonObject;
            heads[index] = new(index,name,Number(reading?["temperature"]),Number(reading?["target"]));
        }
        foreach (var pair in native)
        {
            var match = System.Text.RegularExpressions.Regex.Match(pair.Key, @"^(?:nozzleTemp|targetNozzleTemp)([0-9]+)$");
            if (!match.Success || !int.TryParse(match.Groups[1].Value,out var index)) continue;
            var suffix = match.Groups[1].Value;
            var current = Number(native["nozzleTemp"+suffix]);
            var target = Number(native["targetNozzleTemp"+suffix]);
            if (heads.TryGetValue(index,out var known))
                heads[index] = known with { Current = known.Current ?? current, Target = known.Target ?? target };
            else heads[index] = new(index,index == 0 ? "extruder" : "extruder"+index,current,target);
        }
        if (heads.Count == 0 && (native.ContainsKey("nozzleTemp") || native.ContainsKey("targetNozzleTemp")))
            heads[0] = new(0,"extruder",Number(native["nozzleTemp"]),Number(native["targetNozzleTemp"]));
        else if (heads.Count == 1 && heads.TryGetValue(0,out var single))
            heads[0] = single with { Current = single.Current ?? Number(native["nozzleTemp"]), Target = single.Target ?? Number(native["targetNozzleTemp"]) };
        return heads.Values.ToValueList();
    }
    private static void ApplyNativeMaterials(PrinterStatus status, JsonArray boxes, JsonObject? moon)
    {
        // Moonraker can omit same_material entirely. Overlay the native slots by
        // physical id, retaining other slots and climate data from the poll.
        var units = status.Ams;
        foreach (var box in boxes.OfType<JsonObject>())
        {
            if (box["materials"] is not JsonArray materials) continue;
            int kind = Int(box["type"], -1);
            bool external = kind == 1;
            int unit = Int(box["id"]) - 1;
            if (!external && (kind != 0 || unit is < 0 or > 15)) continue;
            var existing = external ? null : units.FirstOrDefault(u => u.Id == unit && u.Kind == AmsKind.Cfs)
                ?? units.FirstOrDefault(u => u.Id == unit && u.Kind == AmsKind.Quad);
            var poll = existing?.Kind switch
            {
                AmsKind.Quad => (moon?["quad_rack"] as JsonObject)?["data"] as JsonObject,
                AmsKind.Cfs => (moon?["box"] as JsonObject)?[$"T{unit + 1}"] as JsonObject,
                _ => null
            };
            var spools = existing?.Spools.ToDictionary(s => s.Slot) ?? [];
            foreach (var material in materials.OfType<JsonObject>())
            {
                int slot = Int(material["id"], -1);
                if (slot is < 0 or > 3) continue;
                var fallback = external ? status.ExternalSpool : spools.GetValueOrDefault(slot);
                var type = MaterialName(Text(material["type"]));
                var name = MaterialName(Text(material["name"]));
                var raw = Valid(Text(material["color"]))?.TrimStart('#');
                // An explicit empty flag beats cached metadata. If neither source
                // reports occupancy, allow metadata from either to identify a spool.
                var moonFlag = external ? Number((moon?["filament_rack"] as JsonObject)?["filament"])
                    : Number((poll?["filament_loaded"] as JsonArray)?.ElementAtOrDefault(slot));
                bool loaded = Number(material["state"]) is double state ? state > 0 :
                    fallback?.IsLoaded == true || (moonFlag == null && (type != null || name != null || raw != null));
                // Native boxsInfo uses AARRGGBB. The Monitor model uses RRGGBBAA.
                if (raw?.Length == 8) raw = raw[2..];
                var color = loaded ? Color(raw ?? fallback?.Color) : Color(null);
                var spool = new Spool
                {
                    Id = external ? Spool.ExternalId : unit * 4 + slot,
                    Unit = external ? 0 : unit, Slot = slot, IsLoaded = loaded,
                    SlotLabel = external ? null : $"T{unit + 1}{(char)('A' + slot)}",
                    Material = loaded ? type ?? name ?? MaterialName(fallback?.Material) ?? "Unknown" : "",
                    Name = loaded ? name ?? "" : "",
                    Brand = loaded ? VendorName(Text(material["vendor"])) ?? fallback?.Brand : null,
                    Color = color, Colors = [color]
                };
                if (loaded && Int(material["selected"]) == 1) status.ActiveSpoolId = spool.Id;
                else if (!loaded && status.ActiveSpoolId == spool.Id) status.ActiveSpoolId = null;
                if (external) status.ExternalSpool = spool;
                else spools[slot] = spool;
            }
            if (external || spools.Count == 0) continue;
            var humidity = Number(box["humidity"]);
            var merged = existing ?? new AmsUnit { Id = unit, Kind = AmsKind.Cfs };
            merged.Temperature = Number(box["temp"]) ?? merged.Temperature;
            if (humidity is >= 0 and <= 100) merged.Humidity = (int)humidity;
            merged.Spools = spools.Values.OrderBy(s => s.Slot).ToValueList();
            if (existing == null) units.Add(merged);
        }
        units.Sort((a, b) => a.Id.CompareTo(b.Id));
    }

    private static void ApplyMoonraker(PrinterStatus s, JsonObject m, JsonObject native, bool nativeActive)
    {
        if (m["print_stats"] is JsonObject ps)
        {
            var state = Text(ps["state"]);
            if (Text(ps["filename"]) is { Length: > 0 } file) { s.JobName = file.Split('/').Last(); s.JobFilePath = file; }
            if (ps["info"] is JsonObject info) { s.Layer = Int(info["current_layer"], s.Layer); s.TotalLayers = Int(info["total_layer"], s.TotalLayers); }
            if (s.State == JobState.Failed && !s.Canceled && state == "error" && Text(ps["message"]) is { Length: > 0 } message) s.Issues = [new PrinterIssue("klipper", IssueSeverity.Serious, message, null)];
        }
        if (m["extruder"] is JsonObject nozzle) { s.Nozzle = Temp(nozzle, "temperature", "target"); s.NozzleDiameter = Number(nozzle["nozzle_diameter"]) ?? s.NozzleDiameter; }
        if (m["extruder1"] is JsonObject second) s.SecondNozzle = Temp(second, "temperature", "target");
        if (m["heater_bed"] is JsonObject bed) s.Bed = Temp(bed, "temperature", "target");
        if (m["heater_generic chamber"] is JsonObject chamber) { s.Chamber = Number(chamber["temperature"]); s.ChamberTarget = Number(chamber["target"]); }
        if (m["temperature_sensor chamber_temp"] is JsonObject sensor) s.Chamber = Number(sensor["temperature"]);
        if (m["virtual_sdcard"] is JsonObject sd)
        {
            if(sd["cur_print_data"] is JsonObject job && Text(job["filename"]) == s.JobFilePath && Number(job["start_time"]) is > 0)
                s.JobMediaId = Text(job["start_time"]) + ":" + Text(job["metadata"]?["uuid"]);
            if (s.State.IsActive())
            {
                // Native printProgress is already a percentage. Refresh and streaming use the same scale.
                var nativeName = (Text(native["printFileName"]) ?? "").Replace('\\', '/').Split('/').Last();
                var nativePercent = Number(native["printProgress"]);
                var sameJob = nativeName.Length == 0 || s.JobName.Length == 0 || nativeName == s.JobName;
                if (nativePercent is >= 0 and <= 100 && nativeActive && sameJob)
                    s.Progress = (int)Math.Round(nativePercent.Value);
                else if (Number(sd["progress"]) is double p && p >= 0 && p <= 100)
                {
                    // Creality's time-tracked stream reports 0..100, including values below 1%.
                    // Standard Moonraker reports 0..1. Do not multiply an existing percentage.
                    var percentUnits = p > 1 || (sd.ContainsKey("work_phase") &&
                        Number(sd["time_elapsed"]) is >= 0 && Number(sd["time_remaining"]) is >= 0);
                    s.Progress = Math.Clamp((int)Math.Round(percentUnits ? p : p * 100), 0, 100);
                }
            }
            s.Layer = Int(sd["layer"], s.Layer); s.TotalLayers = Int(sd["layer_count"], s.TotalLayers);
            // The printer's own countdown is authoritative; byte progress is not elapsed-time progress.
            var nativeJob = (Text(native["printFileName"]) ?? "").Replace('\\','/').Split('/').Last();
            var sameCountdownJob = nativeJob.Length == 0 || s.JobName.Length == 0 || nativeJob == s.JobName;
            if (Number(native["printLeftTime"]) is >= 0 and var nativeSeconds &&
                nativeActive && sameCountdownJob)
                s.RemainingMinutes = SecondsToMinutes(nativeSeconds);
            else if (Number(sd["time_remaining"]) is >= 0 and var seconds)
                s.RemainingMinutes = SecondsToMinutes(seconds);
            else s.RemainingMinutes = 0; // Show "Estimating" rather than inventing a time from file progress.
            s.StageDescription = Text(sd["work_phase"]) is { Length: > 0 } phase && phase != "idle" ? phase : null;
            if (s.State == JobState.Printing && s.Layer == 0 && s.Progress == 0 && (s.Nozzle.IsHeating && !s.Nozzle.IsAtTarget || s.Bed.IsHeating && !s.Bed.IsAtTarget)) s.State = JobState.Preparing;
        }
        if (s.ActualSpeedPercent is null && Number(m["gcode_move"]?["speed_factor"]) is double speed)
            s.ActualSpeedPercent = Math.Round(speed * 100);
        var units = new List<AmsUnit>();
        if (m["quad_rack"] is JsonObject quad && Int(quad["quad_rack_enabled"]) == 1 && quad["data"] is JsonObject data)
        {
            units.Add(Unit(data, 0, AmsKind.Quad, quad["same_material"] as JsonArray));
            s.ActiveSpoolId = SlotId(Text(quad["current_tnn"]));
        }
        if (m["box"] is JsonObject box && (Int(box["enable"]) == 1 || string.Equals(Text(box["state"]), "connect", StringComparison.OrdinalIgnoreCase)))
        {
            foreach (var entry in box)
            {
                if (!System.Text.RegularExpressions.Regex.IsMatch(entry.Key, @"^T[1-9][0-9]*$") ||
                    !int.TryParse(entry.Key[1..], out var index) || entry.Value is not JsonObject boxData) continue;
                if (Text(boxData["state"]) != "connect" && Valid(Text(boxData["sn"])) is null) continue;
                units.Add(Unit(boxData, index - 1, AmsKind.Cfs, box["same_material"] as JsonArray));
            }
            units.Sort((a,b) => a.Id.CompareTo(b.Id));
            var selected = Text(box["filament"]);
            s.ActiveSpoolId = SlotId(selected);
            // CFS-Nano reports the box number separately from its selected A/B/C/D slot.
            if (s.ActiveSpoolId is null && int.TryParse(selected,out var selectedBox) && selectedBox > 0 &&
                Text(box["T"+selectedBox]?["filament"]) is { Length: 1 } slot && slot[0] is >= 'A' and <= 'D')
                s.ActiveSpoolId = SlotId("T"+selectedBox+slot);
        }
        s.Ams = units.ToValueList();
        if (m["filament_rack"] is JsonObject rack && Int(rack["filament_rack_enable"]) == 1)
        {
            s.ExternalSpool = new Spool { Id = Spool.ExternalId, IsLoaded = Int(rack["filament"]) > 0, Color = Color(Text(rack["color_value"])), Material = MaterialName(Text(rack["material_type"])) ?? "Unknown", Brand = VendorName(Text(rack["vender"])) };
            s.ActiveSpoolId = Spool.ExternalId;
        }
    }
    public static string? Valid(string? text)
    {
        text = text?.Trim();
        return string.IsNullOrEmpty(text) || text == "-1" || text.Equals("none", StringComparison.OrdinalIgnoreCase) ||
            text.Equals("null", StringComparison.OrdinalIgnoreCase) ? null : text;
    }
    private static string? MaterialName(string? text) => Valid(text) is { } value &&
        !value.All(char.IsAsciiDigit) && !value.Equals("unknown", StringComparison.OrdinalIgnoreCase) ? value : null;
    public static string Color(string? color)
    {
        color = Valid(color)?.TrimStart('#');
        if (color?.Length == 7 && color[0] == '0') color = color[1..];
        return color?.Length == 6 && color.All(Uri.IsHexDigit) ? color + "FF" : color?.Length == 8 && color.All(Uri.IsHexDigit) ? color : "808080FF";
    }
    private static int? SlotId(string? value) => value is { Length: >= 3 } && value[0] == 'T' &&
        value[^1] is >= 'A' and <= 'D' && int.TryParse(value[1..^1],out var unit) && unit is > 0 and <= 16
        ? (unit - 1) * 4 + value[^1] - 'A' : null;
    private static string? VendorName(string? value)
    {
        value = Valid(value);
        // Creality RFID payloads are identifiers, not human-readable brand names.
        return value is null || value.Equals("unknown",StringComparison.OrdinalIgnoreCase) ||
            (value.Length >= 20 && value.All(Uri.IsHexDigit)) ? null : value;
    }
    private static AmsUnit Unit(JsonObject data, int unit, AmsKind kind, JsonArray? materials)
    {
        var spools = new List<Spool>();
        for (var i = 0; i < 4; i++)
        {
            var label = $"T{unit + 1}{(char)('A' + i)}";
            var code = Valid(Text((data["material_type"] as JsonArray)?.ElementAtOrDefault(i)));
            var material = materials?.OfType<JsonArray>().FirstOrDefault(x => x.ElementAtOrDefault(2) is JsonArray slots && slots.Any(n => Text(n) == label))?.ElementAtOrDefault(3);
            var rawColor = Valid(Text((data["color_value"] as JsonArray)?.ElementAtOrDefault(i)));
            var color = Color(rawColor);
            var loaded = Number((data["filament_loaded"] as JsonArray)?.ElementAtOrDefault(i));
            // CFS-Nano omits filament_loaded; material/colour then identify occupied slots.
            // An explicit empty flag always wins over cached metadata.
            var occupied = loaded is not null ? loaded == 1 : code is not null || rawColor is not null;
            spools.Add(new Spool { Id = unit * 4 + i, Unit = unit, Slot = i, SlotLabel = label,
                Material = occupied ? MaterialName(Text(material)) ?? MaterialName(code) ?? "Unknown" : "",
                Color = color, Colors = [color],
                IsLoaded = occupied,
                Brand = VendorName(Text((data["vender"] as JsonArray)?.ElementAtOrDefault(i))), Remain = null, Weight = null });
        }
        var humidity = Number(data["dry_and_humidity"]);
        return new AmsUnit { Id = unit, Kind = kind, Spools = spools.ToValueList(), Temperature = Number(data["temperature"]), Humidity = humidity is >= 0 and <= 100 ? (int)humidity : null };
    }
}
