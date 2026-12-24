namespace BambuBar.Models;

/// <summary>Where to find the printer. The access code lives in Windows Credential Manager, not here.</summary>
public sealed record PrinterConfig
{
    public string Host { get; set; } = "";
    public string Serial { get; set; } = "";
    public string Name { get; set; } = "";
    // Older profiles didn't record whether the user chose a name.
    public bool? UseDeviceName { get; init; }
    /// <summary>SSDP model code ("N7" for the P2S).</summary>
    public string ModelCode { get; set; } = "";
    public int NativePort { get; set; } = 9999;
    public int MoonrakerPort { get; set; } = 7125;
    public bool SecureConnection { get; init; }
    public int WssPort { get; init; }
    public int VideoPort { get; init; }
    public string? DeviceMac { get; init; }

    [System.Text.Json.Serialization.JsonIgnore]
    public bool UsesWss => SecureConnection || Host.TrimStart().StartsWith("wss://", StringComparison.OrdinalIgnoreCase);

    public string ModelName => PrinterModel.NameFor(ModelCode, Serial);
    public PrinterModel? Model => PrinterModel.Find(ModelCode, Serial);

    /// <summary>Printers listen on 8883; <c>host:port</c> reaches a mock printer (scripts/fleet).</summary>
    public (string Host, int Port) Endpoint
    {
        get
        {
            var parts = Host.Split(':');
            return parts.Length == 2 && int.TryParse(parts[1], out var port) && port is > 0 and < 65536
                ? (parts[0], port)
                : (Host, 8883);
        }
    }
}

/// <summary>What a widget shows about one printer.</summary>
public sealed record SharedSnapshot
{
    public enum LinkState
    {
        /// <summary>No printer set up yet.</summary>
        Unconfigured,
        Connecting,
        Online,
        /// <summary>Configured, but the printer isn't answering.</summary>
        Offline,
        Unauthorized,
    }

    public string Serial { get; set; } = "";
    public string PrinterName { get; set; } = "";
    public string Model { get; set; } = "";
    public LinkState Link { get; set; }
    public PrinterStatus? Status { get; set; }
    public JobRecord? LastJob { get; set; }
    public DateTime SavedAt { get; set; } = DateTime.UtcNow;

    public static SharedSnapshot Placeholder => new()
    {
        PrinterName = "SPARKX i8", Model = "SPARKX i8", Link = LinkState.Online, Status = SamplePrinter.Status(), SavedAt = DateTime.UtcNow,
    };

    public static SharedSnapshot Unconfigured(DateTime? now = null) => new()
    {
        PrinterName = "Creality Monitor", Model = "SPARKX i8", Link = LinkState.Unconfigured, SavedAt = now ?? DateTime.UtcNow,
    };
}

/// <summary>Every printer, as the widgets see them.</summary>
public sealed record SharedFleet(IReadOnlyList<SharedSnapshot> Printers, string? MenuBarSerial, DateTime SavedAt)
{
    /// <summary>The snapshot for a widget: its chosen printer, else the tray's, else the first.</summary>
    public SharedSnapshot SnapshotFor(string? serial)
    {
        if (serial is not null && Printers.FirstOrDefault(p => p.Serial == serial) is { } match) return match;
        if (MenuBarSerial is not null && Printers.FirstOrDefault(p => p.Serial == MenuBarSerial) is { } tray) return tray;
        return Printers.FirstOrDefault() ?? SharedSnapshot.Unconfigured(SavedAt);
    }
}

public static class SamplePrinter
{
    /// <summary>A mid-print P2S with an AMS 2 Pro, for previews, placeholders and the demo.</summary>
    public static PrinterStatus Status() => new()
    {
        State = JobState.Printing,
        StageId = 0,
        JobName = "Rear Dry Pod",
        Progress = 64,
        RemainingMinutes = 62,
        Layer = 170,
        TotalLayers = 305,
        Nozzle = new(220, 220),
        Bed = new(55, 55),
        Chamber = 38,
        PartFan = 90,
        AuxFan = 40,
        Speed = SpeedLevel.Standard,
        ChamberLightOn = true,
        DoorOpen = false,
        WifiSignal = -52,
        Ams =
        [
            new AmsUnit
            {
                Id = 0, Kind = AmsKind.Cfs, Humidity = 16, HumidityLevel = 1, Temperature = 28.4, DryingMinutesLeft = 0,
                Spools =
                [
                    new Spool { Id = 0, Unit = 0, Slot = 0, Material = "PLA", Name = "PLA Matte", Color = "E8DBB7FF", Colors = ["E8DBB7FF"], Remain = 81, Weight = 1000,
                                IsLoaded = true, IsBambu = false, Preset = "GFA01", Brand = "Demo", ColorName = "Desert Tan", NozzleRange = new(190, 230) },
                    new Spool { Id = 1, Unit = 0, Slot = 1, Material = "PLA", Name = "PLA Basic", Color = "000000FF", Colors = ["000000FF"], Remain = 39, Weight = 1000,
                                IsLoaded = true, IsBambu = false, Preset = "GFA00", Brand = "Demo", ColorName = "Black", NozzleRange = new(190, 230) },
                    new Spool { Id = 2, Unit = 0, Slot = 2, Material = "PLA", Name = "PLA+", Color = "3F8E43FF", Colors = ["3F8E43FF"], Remain = null,
                                IsLoaded = true, IsBambu = false, Preset = "GFSNL03", Brand = "SUNLU", NozzleRange = new(200, 230) },
                    new Spool { Id = 3, Unit = 0, Slot = 3, Material = "PLA", Name = "PLA Silk+", Color = "F4A925FF", Colors = ["F4A925FF"], Remain = 22, Weight = 1000,
                                IsLoaded = true, IsBambu = false, Preset = "GFA06", Brand = "Demo", ColorName = "Gold", NozzleRange = new(200, 240) },
                ],
            },
        ],
        ActiveSpoolId = 3,
        ExternalSpool = new Spool
        {
            Id = Spool.ExternalId, Unit = 255, Slot = 0, Material = "PETG", Name = "PETG HF", Color = "1F79E5FF", Colors = ["1F79E5FF"],
            Remain = null, Weight = 1000, IsLoaded = true, IsBambu = false, Preset = "GFG02", Brand = "Demo", ColorName = "Lake Blue",
            NozzleRange = new(230, 270),
        },
        Firmware = "01.03.00.00",
        NozzleDiameter = 0.4,
        NozzleType = "HS01",
        HasSdCard = true,
    };
}
