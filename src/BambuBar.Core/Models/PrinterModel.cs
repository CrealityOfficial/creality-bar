namespace BambuBar.Models;

/// <summary>Which drawing fits a printer model.</summary>
public enum PrinterShape
{
    /// <summary>P2S, P1S, X1 family, X2D: a closed box with a glass door.</summary>
    Enclosed,
    /// <summary>H2 family: a wider closed box with a dual-nozzle toolhead.</summary>
    Wide,
    /// <summary>P1P: the CoreXY frame without panels.</summary>
    OpenFrame,
    /// <summary>A1 and A2L: an open bed-slinger under an arch-shaped gantry.</summary>
    BedSlinger,
    /// <summary>A1 mini: a bed-slinger with a single Z column.</summary>
    Mini,
}

/// <summary>
/// What a Bambu Lab model has, so the app and widgets show only what the printer can report.
///
/// From the printer profiles Bambu Lab publishes with Bambu Studio: <c>resources/printers/&lt;model&gt;.json</c>
/// (<c>support_chamber</c>, <c>support_chamber_temp_display</c>, <c>support_chamber_temp_edit_range</c>, <c>support_aux_fan</c>,
/// <c>support_chamber_fan</c>, <c>support_ams_humidity</c>, <c>nozzle_temp_range</c>, <c>bed_temp_range</c>, the tool heads) and
/// <c>resources/profiles/BBL/machine/&lt;name&gt; 0.4 nozzle.json</c> (<c>printable_area</c>, <c>printable_height</c>).
/// </summary>
public sealed class PrinterModel
{
    /// <summary>Bambu's model id, as SSDP and Bambu Studio name it ("N7").</summary>
    public required string Code { get; init; }
    /// <summary>"P2S", "X1 Carbon"…</summary>
    public required string Name { get; init; }
    public required PrinterShape Shape { get; init; }
    /// <summary>The first three characters of its serial numbers.</summary>
    public required string SerialPrefix { get; init; }
    /// <summary>A closed chamber with a door.</summary>
    public bool IsEnclosed { get; init; }
    /// <summary>Reports a chamber temperature worth showing (the P1S has a chamber but no sensor).</summary>
    public bool HasChamberSensor { get; init; }
    /// <summary>Highest chamber temperature it can heat to; null without active chamber heating.</summary>
    public int? ChamberHeaterMax { get; init; }
    public bool HasAuxFan { get; init; }
    public bool HasChamberFan { get; init; }
    /// <summary>A switchable chamber light (none on the A series).</summary>
    public bool HasChamberLight => Code == "F030" || Shape != PrinterShape.BedSlinger && Shape != PrinterShape.Mini;
    /// <summary>The AMS reports humidity (not the AMS Lite of the A series).</summary>
    public bool HasAmsHumidity { get; init; }
    /// <summary>Only the AMS Lite fits (A1, A1 mini).</summary>
    public bool UsesAmsLite { get; init; }
    /// <summary>Two tool heads (H2D, H2C, X2D).</summary>
    public int NozzleCount { get; init; } = 1;
    public int NozzleMax { get; init; }
    public int BedMax { get; init; }
    /// <summary>Width × depth × height in millimetres.</summary>
    public (int X, int Y, int Z) BuildVolume { get; init; }
    public bool HasLidar { get; init; }
    /// <summary>Takes the laser and cutting modules (H2 family).</summary>
    public bool HasLaserModule { get; init; }

    public string BuildVolumeText => $"{BuildVolume.X} × {BuildVolume.Y} × {BuildVolume.Z} mm";

    public string ChamberText =>
        ChamberHeaterMax is int max ? $"Heated, up to {max} °C"
        : HasChamberSensor ? "Enclosed, with temperature sensor"
        : IsEnclosed ? "Enclosed" : "Open frame";

    public override bool Equals(object? obj) => obj is PrinterModel other && other.Code == Code;
    public override int GetHashCode() => Code.GetHashCode();

    private static PrinterModel M(string code, string name, PrinterShape shape, string prefix, bool enclosed, bool sensor,
        int? heater, bool aux, bool chamberFan, bool humidity, bool lite, int nozzles, int nozzleMax, int bedMax,
        (int, int, int) volume, bool lidar, bool laser) => new()
    {
        Code = code, Name = name, Shape = shape, SerialPrefix = prefix, IsEnclosed = enclosed, HasChamberSensor = sensor,
        ChamberHeaterMax = heater, HasAuxFan = aux, HasChamberFan = chamberFan, HasAmsHumidity = humidity, UsesAmsLite = lite,
        NozzleCount = nozzles, NozzleMax = nozzleMax, BedMax = bedMax, BuildVolume = volume, HasLidar = lidar, HasLaserModule = laser,
    };

    public static readonly IReadOnlyList<PrinterModel> All =
    [
        M("F030", "SPARKX i8", PrinterShape.BedSlinger, "830", false, false, null, true, false, false, false, 1, 300, 100, (260, 260, 255), false, false),
    ];

    /// <summary>Other ids the same models report (older firmware, Pro and V2 variants).</summary>
    private static readonly Dictionary<string, string> Aliases = new()
    {
        ["BL-P003"] = "C13", ["A12"] = "N1", ["A04"] = "N1", ["A11"] = "N2S", ["O2D"] = "O1E", ["O1C2"] = "O1C",
    };

    /// <summary>By model id, then by serial prefix.</summary>
    public static PrinterModel? Find(string code, string serial = "")
    {
        var upper = code.ToUpperInvariant();
        var id = Aliases.TryGetValue(upper, out var alias) ? alias : upper;
        if (All.FirstOrDefault(m => m.Code == id) is { } match) return match;
        var prefix = serial.Length >= 3 ? serial[..3].ToUpperInvariant() : serial.ToUpperInvariant();
        return prefix.Length == 0 ? null : All.FirstOrDefault(m => m.SerialPrefix == prefix);
    }

    /// <summary>By display name ("P2S", "A1 mini") or model id; what a widget gets in its snapshot.</summary>
    public static PrinterModel? Named(string? name)
    {
        if (string.IsNullOrEmpty(name)) return null;
        return All.FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase)) ?? Find(name);
    }

    // Public names from Creality Print's machineList.json. Capabilities come from telemetry.
    private static readonly Dictionary<string, string> DisplayNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["CR-K1"] = "K1", ["CR-K1 Max"] = "K1 Max",
        ["F001"] = "Ender-3 V3", ["F002"] = "Ender-3 V3 Plus", ["F003"] = "CR-10 SE",
        ["F004"] = "Ender-5 Max", ["F005"] = "Ender-3 V3 KE", ["F006"] = "CR-M4 SE",
        ["F008"] = "K2 Plus", ["F012"] = "K2 Pro", ["F016"] = "K2 SE", ["F018"] = "Creality Hi",
        ["F021"] = "K2", ["F022"] = "SPARKX i7", ["F025"] = "Sermoon M300",
        ["F027"] = "Ender-3 V3 Mega", ["F029"] = "GS-03", ["F033"] = "Ender-3 V3 Neo",
        ["F038"] = "mBox", ["F039"] = "K3", ["F058"] = "F1S",
    };
    internal const string UnknownName = "Creality printer";
    public static string NameFor(string code, string serial = "") =>
        DisplayNames.TryGetValue(code, out var name) ? name : Find(code, serial)?.Name ??
        (System.Text.RegularExpressions.Regex.IsMatch(code, @"^F[0-9]+$", System.Text.RegularExpressions.RegexOptions.IgnoreCase)
            || string.IsNullOrWhiteSpace(code) ? UnknownName : code);
}

public static class PrinterStatusFitting
{
    /// <summary>Drops readings the model has no sensor or fan for, on <paramref name="status"/> itself (pass a copy). Some firmware reports placeholders there (a P1S sends
    /// a chamber temperature without a sensor, an A1 sends fan fields it doesn't have).</summary>
    public static void Fit(this PrinterStatus status, PrinterModel? model)
    {
        return; // Creality capabilities are supplied by live telemetry.
    }
}
