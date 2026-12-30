using BambuBar.Models;
using BambuBar.Protocol;

namespace BambuBar.Services;

/// <summary>What the tray icon's tooltip and badge show while printing.</summary>
public enum MenuBarStyle { Icon, Percent, Remaining, Both }

public static class MenuBarStyleExtensions
{
    public static readonly MenuBarStyle[] All = [MenuBarStyle.Icon, MenuBarStyle.Percent, MenuBarStyle.Remaining, MenuBarStyle.Both];

    public static string Title(this MenuBarStyle style) => style switch
    {
        MenuBarStyle.Icon => "Icon only",
        MenuBarStyle.Percent => "Progress",
        MenuBarStyle.Remaining => "Time left",
        _ => "Progress and time left",
    };

    public static string Key(this MenuBarStyle style) => style switch
    {
        MenuBarStyle.Icon => "icon",
        MenuBarStyle.Percent => "percent",
        MenuBarStyle.Remaining => "remaining",
        _ => "both",
    };

    public static MenuBarStyle Parse(string? key) => All.FirstOrDefault(s => s.Key() == key, MenuBarStyle.Both);
}

/// <summary>
/// The app's single source of truth: the printers, which one is in view, job history and settings.
///
/// The window and the tray panel show the <i>selected</i> printer; the members below without a session
/// argument (<see cref="Status"/>, <see cref="Pause"/>…) act on it. The tray icon shows <see cref="MenuBarSession"/>, which follows
/// the Settings choice ("Automatic" picks whichever printer is busy). Lives on the main thread.
/// </summary>
public sealed class PrinterStore
{
    public static PrinterStore Shared { get; set; } = null!;

    public sealed record ToastMessage(string Message, bool IsError)
    {
        public Guid Id { get; } = Guid.NewGuid();
    }

    private readonly List<PrinterSession> _sessions = [];
    public IReadOnlyList<PrinterSession> Sessions => _sessions;
    public string? SelectedSerial { get; private set; }
    public List<JobRecord> History { get; private set; } = [];
    public List<DiscoveredPrinter> Discovered { get; } = [];
    /// <summary>All printers from Creality Print, including WSS devices.</summary>
    public IReadOnlyList<SlicerPrinter> SlicerPrinters { get; private set; } = [];
    private List<SlicerPrinter> _importedPrinters = [];
    /// <summary>A short-lived message after a command ("The printer refused…").</summary>
    public ToastMessage? Toast { get; private set; }
    public bool IsDemo { get; private set; }

    /// <summary>Anything shown anywhere changed. Raised on the main thread, possibly many times in a row.</summary>
    public event Action? Changed;

    /// <summary>Asks the person to confirm stopping a print: (title, message) → stop?</summary>
    public Func<string, string, bool>? ConfirmStopPrompt { get; set; }

    private readonly SettingsStore _settings;
    private readonly ICredentialStore _credentials;
    private readonly INotifier _notifier;
    private readonly HistoryStore _historyStore;
    private readonly PrinterDiscovery _discovery;
    private MainTimer? _toastTimer;
    private bool _insecureTls;

    private static class Keys
    {
        public const string Printers = "printers", Selected = "selectedPrinter", MenuBarPrinter = "menuBarPrinter",
            MenuBarStyle = "menuBarStyle", NotifyFinished = "notifyFinished", NotifyFailed = "notifyFailed",
            NotifyPaused = "notifyPaused", NotifyStarted = "notifyStarted", ConfirmStop = "confirmStop",
            PanelShowsAll = "panelShowsAllPrinters";
    }

    public PrinterStore(SettingsStore settings, ICredentialStore credentials, INotifier notifier, HistoryStore history,
        PrinterDiscovery? discovery = null)
    {
        _settings = settings;
        _credentials = credentials;
        _notifier = notifier;
        _historyStore = history;
        _discovery = discovery ?? new PrinterDiscovery(AppArguments.Current.Has("--emulator") ? [2121] : []);
        _insecureTls = AppArguments.Current.InsecureTls;
        SelectedSerial = settings.GetString(Keys.Selected);
    }

    // MARK: - Preferences

    /// <summary><c>null</c> = automatic.</summary>
    public string? MenuBarSerial
    {
        get => _settings.GetString(Keys.MenuBarPrinter);
        set { _settings.Set(Keys.MenuBarPrinter, value); NotifyChanged(); }
    }

    public MenuBarStyle MenuBarStyle
    {
        get => MenuBarStyleExtensions.Parse(_settings.GetString(Keys.MenuBarStyle));
        set { _settings.Set(Keys.MenuBarStyle, value.Key()); NotifyChanged(); }
    }

    public bool NotifyFinished { get => _settings.GetBool(Keys.NotifyFinished) ?? true; set => SetNotify(Keys.NotifyFinished, value); }
    public bool NotifyFailed { get => _settings.GetBool(Keys.NotifyFailed) ?? true; set => SetNotify(Keys.NotifyFailed, value); }
    public bool NotifyPaused { get => _settings.GetBool(Keys.NotifyPaused) ?? true; set => SetNotify(Keys.NotifyPaused, value); }
    public bool NotifyStarted { get => _settings.GetBool(Keys.NotifyStarted) ?? false; set => SetNotify(Keys.NotifyStarted, value); }

    public bool ConfirmStop
    {
        get => _settings.GetBool(Keys.ConfirmStop) ?? true;
        set { _settings.Set(Keys.ConfirmStop, value); NotifyChanged(); }
    }

    /// <summary>The tray panel lists every printer instead of showing one.</summary>
    public bool PanelShowsAll
    {
        get => _settings.GetBool(Keys.PanelShowsAll) ?? false;
        set { _settings.Set(Keys.PanelShowsAll, value); NotifyChanged(); }
    }

    private void SetNotify(string key, bool value)
    {
        _settings.Set(key, value);
        RequestNotificationsIfNeeded();
        NotifyChanged();
    }

    private void NotifyChanged() => Changed?.Invoke();

    // MARK: - Developer runs

    /// <summary><c>--emulator &lt;BambuStudio.conf&gt; [--add-all]</c>: the mock fleet from scripts/fleet. Its printers come from the
    /// settings file it writes, as if Bambu Studio had saved them; nothing is saved, not even the access codes.</summary>
    public static string? EmulatorSettings => AppArguments.Current.Value("--emulator") is { } path
        ? Environment.ExpandEnvironmentVariables(path.StartsWith('~') ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), path[1..].TrimStart('/', '\\')) : path)
        : null;

    public static (string Host, string Serial, string Code)? DeveloperConnection =>
        AppArguments.Current.Values("--connect", 3) is { } v ? (v[0], v[1], v[2]) : null;

    // MARK: - Lifecycle

    public void Start()
    {
        _discovery.Found += OnFound;
        if (AppArguments.Current.Values("--observe", 3) is { } observation)
        {
            IsDemo = true; // Live read-only observation: suppress notifications and persistence.
            var watched = Add(new PrinterConfig { Host=observation[0], Serial=observation[1], ModelCode=observation[2], Name=PrinterModel.NameFor(observation[2])+" · Live" });
            SelectedSerial=watched.Id; watched.Start(""); NotifyChanged(); return;
        }

        if (DemoDriver.RequestedScenario is { } scenario)
        {
            StartDemo(scenario);
            return;
        }
        if (DeveloperConnection is { } dev)
        {
            // `--connect <host> <serial> <code>`: a throwaway session (the local emulator, a borrowed printer).
            // Nothing is saved: not the printer, not the access code, not the history.
            IsDemo = true;
            var session = Add(new PrinterConfig { Host = dev.Host, Serial = dev.Serial, Name = "P2S Emulator", ModelCode = "N7" });
            SelectedSerial = session.Id;
            session.Start(dev.Code, insecure: _insecureTls);
            NotifyChanged();
            return;
        }
        if (EmulatorSettings is { } settings)
        {
            IsDemo = true;
            _insecureTls = true;
            _discovery.Start();
            ImportSlicerSettings(settings);
            if (AppArguments.Current.Has("--add-all")) _ = AddAllWhenAnnounced();
            return;
        }

        var configs = LoadConfigs();
        // Check for a firmware upgrade to WSS before the first WS/Moonraker request.
        if (configs.Any(c => !c.UsesWss)) SlicerPrinters = SlicerImport.Scan();
        foreach (var config in configs)
        {
            var session = Add(RequireSavedTransport(config));
            session.Start(session.AccessCode ?? "", insecure: _insecureTls);
        }
        History = _historyStore.Load();
        // History from single-printer versions belongs to the printer that was set up then.
        if (_sessions.FirstOrDefault() is { } first && History.Any(j => j.PrinterSerial is null))
        {
            foreach (var job in History.Where(j => j.PrinterSerial is null)) job.PrinterSerial = first.Id;
            _historyStore.Save(History);
        }
        if (SelectedSerial is null || Session(SelectedSerial) is null) SelectedSerial = _sessions.FirstOrDefault()?.Id;
        _discovery.Start();
        if (configs.All(c => c.UsesWss)) ReloadSlicerPrinters();
        NotifyChanged();
    }

    /// <summary>Waits a little for the fleet's announcements, which carry the printers' names and models.</summary>
    private async Task AddAllWhenAnnounced()
    {
        for (var i = 0; i < 16; i++)
        {
            if (SlicerPrinters.Count > 0 && SlicerPrinters.All(p => p.SecureConnection || Discovered.Any(d => d.Serial == p.Serial))) break;
            await Task.Delay(500);
        }
        MainThread.Post(() => _ = AddAllAsync(SlicerPrinters));
    }

    public void Stop()
    {
        foreach (var session in _sessions) session.Stop();
        _discovery.Stop();
    }

    private List<PrinterConfig> LoadConfigs() => _settings.Get<List<PrinterConfig>>(Keys.Printers) ?? [];

    private void SaveConfigs()
    {
        if (IsDemo) return;
        _settings.SetObject(Keys.Printers, _sessions.Select(s => s.Config).ToList());
    }

    internal PrinterSession Add(PrinterConfig config)
    {
        var session = new PrinterSession(ResolveName(config), _credentials);
        session.StatusChanged += (s, old, fresh, canceled) => TrackJob(s, old, fresh, canceled);
        session.Acknowledged += (s, _, ok, reason) => OnAcknowledged(s, ok, reason);
        session.ProfileChanged += SaveConfigs;
        session.Changed += NotifyChanged;
        _sessions.Add(session);
        return session;
    }

    // MARK: - Printers

    private PrinterConfig ResolveName(PrinterConfig config)
    {
        if (config.UseDeviceName is null)
        {
            // Older bulk imports saved "Printer " followed by this device's last three ID characters.
            var suffix = config.Serial.Length > 3 ? config.Serial[^3..] : config.Serial;
            if (!string.IsNullOrWhiteSpace(config.Name) && config.Name != $"Printer {suffix}" &&
                config.Name != PrinterModel.UnknownName && config.Name != config.ModelName)
                return config with { UseDeviceName = false };
            config = config with { Name = config.ModelName, UseDeviceName = true };
        }
        if (config.UseDeviceName == true && SlicerPrinter(config.Serial)?.Name is { } saved)
            return config with { Name = saved, UseDeviceName = false };
        return config;
    }

    public PrinterSession? Session(string serial) => _sessions.FirstOrDefault(s =>
        SlicerImport.SameDevice(s.Id, serial) || s.Config.DeviceMac is { } mac && SlicerImport.SameDevice(mac, serial));

    internal PrinterConfig RequireSavedTransport(PrinterConfig config)
    {
        if (config.UsesWss) return config;
        var saved = SlicerPrinter(config.Serial) ?? SlicerPrinterAt(config.Host);
        if (saved?.SecureConnection != true) return config;
        // Never replace a known identity just because its old IP was reassigned.
        var mac = config.DeviceMac ?? CrealityWss.NormalizeMac(config.Serial) ?? CrealityWss.NormalizeMac(saved.Serial);
        return config with { SecureConnection = true, DeviceMac = mac };
    }

    private bool RequiresWss(SlicerPrinter printer, string host) =>
        printer.SecureConnection || SlicerPrinter(printer.Serial)?.SecureConnection == true ||
        SlicerPrinterAt(host)?.SecureConnection == true || Session(printer.Serial)?.Config.UsesWss == true ||
        _sessions.Any(s => s.Config.UsesWss && Address(s.Config.Host) == Address(host));

    /// <summary>The printer the window and panel show.</summary>
    public PrinterSession? Current => (SelectedSerial is { } serial ? Session(serial) : null) ?? _sessions.FirstOrDefault();

    public void Select(string serial)
    {
        if (Session(serial) is null || SelectedSerial == serial) return;
        SelectedSerial = serial;
        if (!IsDemo) _settings.Set(Keys.Selected, serial);
        NotifyChanged();
    }

    /// <summary>The printer the tray icon follows: the one chosen in Settings, or automatically the busiest.</summary>
    public PrinterSession? MenuBarSession
    {
        get
        {
            if (MenuBarSerial is { } chosenSerial && Session(chosenSerial) is { } chosen) return chosen;
            static int Rank(PrinterSession s)
            {
                if (s.Status is not { } status || !s.IsOnline) return 0;
                if (status.MostSevereIssue is { } issue && issue.Severity <= IssueSeverity.Serious && status.State.IsActive()) return 4;
                return status.State switch
                {
                    JobState.Paused => 4,
                    _ when status.State.IsActive() => 3,
                    JobState.Failed or JobState.Finished => 1,
                    _ => 0,
                };
            }
            // Ties go to the last-listed printer, like Swift's max(by:).
            PrinterSession? best = null;
            foreach (var s in _sessions) if (best is null || Rank(s) >= Rank(best)) best = s;
            if (best is not null && Rank(best) >= 3) return best;
            return Current;
        }
    }

    public bool HasMultiplePrinters => _sessions.Count > 1;

    public string SelectorName(PrinterSession session)
    {
        var name = session.Config.Name;
        bool duplicate = _sessions.Any(other => other != session && string.Equals(other.Config.Name, name, StringComparison.OrdinalIgnoreCase));
        return duplicate || name == PrinterModel.UnknownName ? $"{name} ({session.Config.Host})" : name;
    }

    /// <summary>Saves a printer and connects using its stored credential unless a new one is supplied.</summary>
    public void Connect(PrinterConfig config, string? accessCode = null, IEnumerable<string>? alternatives = null)
    {
        var existing = Session(config.Serial);
        if (!config.UsesWss && (existing?.Config.UsesWss == true || RequireSavedTransport(config).UsesWss))
            throw new IOException("A secure printer requires WSS.");
        if (existing != null) config = config with { Serial = existing.Id };
        var code = config.UsesWss ? "" : accessCode?.Trim() ?? _credentials.AccessCode(config.Serial) ?? "";
        if (!config.UsesWss && !IsDemo && accessCode is not null) _credentials.SetAccessCode(code, config.Serial);
        PrinterSession session;
        if (existing != null)
        {
            existing.Config = config;
            session = existing;
        }
        else
        {
            session = Add(config);
        }
        SaveConfigs();
        Select(config.Serial);
        session.Start(code, alternatives, _insecureTls);
        NotifyChanged();
    }

    /// <summary>Slicer printers that can be added right away: not set up yet, with an address from the network or the
    /// slicer's settings.</summary>
    public List<SlicerPrinter> ReadySlicerPrinters =>
        SlicerPrinters.Where(p => Session(p.Serial) is null && HostFor(p) is not null).ToList();

    private string? HostFor(SlicerPrinter printer) =>
        Discovered.FirstOrDefault(d => SlicerImport.SameDevice(d.Serial, printer.Serial) && d.SecureConnection == printer.SecureConnection)?.Host ?? printer.Host;

    /// <summary>Check the transport and identity before saving a new address or changing an existing one.</summary>
    public Task<DiscoveredPrinter> InspectPrinter(string host, PrinterConfig? current = null, CancellationToken token = default)
    {
        var match = SlicerPrinterAt(host);
        var saved = current ?? _sessions.Select(s => s.Config).FirstOrDefault(c => Address(c.Host) == Address(host));
        bool? secure = saved?.UsesWss == true || host.TrimStart().StartsWith("wss://", StringComparison.OrdinalIgnoreCase)
            ? true : match?.SecureConnection;
        var identity = saved?.DeviceMac ?? saved?.Serial ?? match?.Serial;
        if (secure == true && CrealityWss.NormalizeMac(identity) == null)
            identity = CrealityWss.NormalizeMac(match?.Serial);
        return PrinterDiscovery.Inspect(host, identity, token, secure, saved?.ModelCode ?? match?.ModelCode);
    }

    /// <summary>Keep legacy WS bulk import immediate. Verify secure devices individually before persisting them.</summary>
    public async Task<int> AddAllAsync(IEnumerable<SlicerPrinter> printers, CancellationToken token = default)
    {
        int failed = 0;
        foreach (var printer in printers.OrderBy(NameFor, NaturalStringComparer.Instance).ToList())
        {
            token.ThrowIfCancellationRequested();
            if (Session(printer.Serial) != null || HostFor(printer) is not { } host) continue;
            PrinterConfig config;
            if (RequiresWss(printer, host))
            {
                try
                {
                    var device = await PrinterDiscovery.Inspect(host, printer.Serial, token, true, printer.ModelCode);
                    config = device.ToConfig(printer.Name);
                }
                catch (Exception e) when (!token.IsCancellationRequested && e is IOException or HttpRequestException
                    or System.Net.WebSockets.WebSocketException or OperationCanceledException or ArgumentException)
                {
                    failed++;
                    continue;
                }
            }
            else
            {
                var seen = Discovered.FirstOrDefault(d => SlicerImport.SameDevice(d.Serial, printer.Serial));
                config = new PrinterConfig
                {
                    Host = host, Serial = printer.Serial.ToUpperInvariant(), ModelCode = seen?.ModelCode ?? printer.ModelCode,
                    Name = NameFor(printer), UseDeviceName = printer.Name is null
                };
            }
            token.ThrowIfCancellationRequested();
            if (Session(config.Serial) != null) continue;
            var code = config.UsesWss ? "" : printer.AccessCodes.FirstOrDefault() ?? "";
            if (!IsDemo && !config.UsesWss) _credentials.SetAccessCode(code, config.Serial);
            var session = Add(config);
            session.Start(code, printer.AccessCodes.Skip(1), _insecureTls);
            SaveConfigs();
            if (SelectedSerial == null) Select(session.Id);
            NotifyChanged();
        }
        return failed;
    }

    private string NameFor(SlicerPrinter printer)
    {
        return printer.Name ?? AnnouncedName(printer.Serial) ?? printer.ModelName;
    }

    /// <summary>The most recent name reported by this printer.</summary>
    public string? AnnouncedName(string serial) =>
        Session(serial)?.Status?.Hostname ??
        (Discovered.FirstOrDefault(d => SlicerImport.SameDevice(d.Serial, serial))?.Name is { Length: > 0 } name && name != serial ? name : null);

    public void Rename(string serial, string name)
    {
        if (Session(serial) is not { } session) return;
        var trimmed = name.Trim();
        if (trimmed.Length == 0) return;
        session.Config = session.Config with { Name = trimmed, UseDeviceName = false };
        SaveConfigs();
        NotifyChanged();
    }

    public void Forget(string serial)
    {
        if (Session(serial) is not { } session) return;
        session.Stop();
        session.Dispose();
        _credentials.RemoveAccessCode(serial);
        _sessions.Remove(session);
        if (SelectedSerial == serial) SelectedSerial = _sessions.FirstOrDefault()?.Id;
        if (MenuBarSerial == serial) _settings.Remove(Keys.MenuBarPrinter);
        SaveConfigs();
        NotifyChanged();
    }

    public void Refresh()
    {
        SearchForPrinters();
        Current?.Refresh();
    }

    public void SearchForPrinters()
    {
        UpdateSlicerPrinters(SlicerImport.Scan());
        _discovery.Search(SlicerPrinters.Select(p => RequiresWss(p, p.Host!)
            ? p with { SecureConnection = true } : p).ToArray());
    }

    private void OnFound(DiscoveredPrinter printer)
    {
        var index = Discovered.FindIndex(d => SlicerImport.SameDevice(d.Serial, printer.Serial));
        if (index >= 0) Discovered[index] = printer;
        else Discovered.Add(printer);
        // Follow a printer when DHCP hands it a new address.
        if (Session(printer.Serial) is { } session && !IsDemo &&
            (session.Config.Host != printer.Host || session.Config.UsesWss != printer.SecureConnection))
        {
            if (session.Config.UsesWss && !printer.SecureConnection) return;
            if (printer.SecureConnection && session.Config.DeviceMac is { } mac && mac != printer.DeviceMac) return;
            session.Config = printer.SecureConnection
                ? printer.ApplyConnection(session.Config)
                : session.Config with { Host = printer.Host };
            SaveConfigs();
            session.Restart();
        }
        NotifyChanged();
    }

    // MARK: - Access codes from slicers

    /// <summary>Rescans this PC's slicer settings.</summary>
    public void ReloadSlicerPrinters()
    {
        _ = Task.Run(() =>
        {
            var scanned = SlicerImport.Scan();
            MainThread.Post(() => UpdateSlicerPrinters(scanned));
        });
    }

    private void UpdateSlicerPrinters(IEnumerable<SlicerPrinter> scanned)
    {
        var all = SlicerImport.Merge(_importedPrinters.Concat(scanned));
        if (all.SequenceEqual(SlicerPrinters)) return;
        SlicerPrinters = all;
        if (!IsDemo)
        {
            bool renamed = false;
            foreach (var session in _sessions)
            {
                var config = ResolveName(session.Config);
                renamed |= config != session.Config;
                session.Config = RequireSavedTransport(config);
                if (!config.UsesWss && session.Config.UsesWss) session.Restart();
            }
            if (renamed) SaveConfigs();
        }
        NotifyChanged();
    }

    /// <summary>Reads a picked or dropped Creality Print device list for this session only.</summary>
    public int ImportSlicerSettings(string path)
    {
        var found = SlicerImport.ReadPicked(path);
        _importedPrinters = SlicerImport.Merge(found.Concat(_importedPrinters));
        UpdateSlicerPrinters(SlicerPrinters);
        return found.Count;
    }

    public SlicerPrinter? SlicerPrinter(string serial) =>
        SlicerPrinters.FirstOrDefault(p => SlicerImport.SameDevice(p.Serial, serial));

    private static string Address(string value) =>
        Uri.TryCreate(value.Contains("://") ? value : "ws://" + value, UriKind.Absolute, out var uri) ? uri.Host : value;

    /// <summary>Match the same printer when the address is entered as an IP, host:port or WebSocket URL.</summary>
    public SlicerPrinter? SlicerPrinterAt(string host)
    {
        if (string.IsNullOrWhiteSpace(host)) return null;
        var address = Address(host.Trim());
        return SlicerPrinters.Where(p => p.Host is not null &&
            string.Equals(Address(p.Host), address, StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(p => p.SecureConnection).FirstOrDefault();
    }

    /// <summary>A slicer code for the current printer that differs from the one that was just rejected.</summary>
    public SlicerPrinter? ReplacementCode
    {
        get
        {
            if (Current is not { } current || current.Config.UsesWss ||
                SlicerPrinter(current.Id) is not { SecureConnection: false } printer) return null;
            var code = current.AccessCode;
            return printer.AccessCodes.Any(c => c != code) ? printer : null;
        }
    }

    public void UseReplacementCode()
    {
        if (Current is not { } current || ReplacementCode is not { } printer) return;
        var code = current.AccessCode;
        var codes = printer.AccessCodes.Where(c => c != code).ToList();
        Connect(current.Config, codes[0], codes.Skip(1));
    }

    // MARK: - The current printer

    public bool IsConfigured => _sessions.Count > 0;
    public PrinterConfig? Config => Current?.Config;
    public ConnectionPhase Phase => Current?.Phase ?? ConnectionPhase.IdlePhase;
    public PrinterStatus? Status => Current?.Status;
    public bool IsOnline => Current?.IsOnline ?? false;
    public string PrinterName => Current?.Config.Name ?? "Printer";
    public bool ChamberLightOn => Current?.ChamberLightOn ?? false;
    public SpeedLevel Speed => Current?.Speed ?? SpeedLevel.Standard;
    public string? AccessCode => Current?.AccessCode;
    public string LinkSummary => Current?.LinkSummary ?? "No printer set up";
    public string? LinkDetail => Current?.LinkDetail;

    /// <summary>The current printer's most recent print (for "Last: …" and "finished 3h ago").</summary>
    public JobRecord? LastJob => HistoryFor(Current?.Id).FirstOrDefault();

    public List<JobRecord> HistoryFor(string? serial) => serial is null ? [] : History.Where(j => j.PrinterSerial == serial).ToList();

    // MARK: - Commands (current printer)

    public void Pause()
    {
        if (Current is not { } current || !EnsureControllable(current)) return;
        current.Pause();
        ShowToast("Pausing…");
    }

    public void Resume()
    {
        if (Current is not { } current || !EnsureControllable(current)) return;
        current.Resume();
        ShowToast("Resuming…");
    }

    public void StopPrint()
    {
        if (Current is not { } current || !EnsureControllable(current)) return;
        if (ConfirmStop && ConfirmStopPrompt is { } confirm)
        {
            var job = current.Status?.JobName ?? "";
            var title = $"Stop “{(job.Length == 0 ? "this print" : job)}”?";
            var message = (HasMultiplePrinters ? $"On {current.Config.Name}. " : "") + "The print can't be resumed after it's stopped.";
            if (!confirm(title, message)) return;
        }
        current.StopPrint();
        ShowToast("Stopping…");
    }

    public void ToggleLight() => Current?.ToggleLight();

    public void SetSpeed(SpeedLevel level)
    {
        if (Current is not { } current || !EnsureControllable(current)) return;
        current.SetSpeed(level);
    }

    /// <summary>Print commands need the printer in Developer Mode; say so instead of sending something it will refuse.</summary>
    private bool EnsureControllable(PrinterSession session)
    {
        if (session.Status?.ControlsLocked == true)
        {
            ShowToast("The control connection is unavailable. Check its IP and LAN permissions.", error: true);
            return false;
        }
        return true;
    }

    private void OnAcknowledged(PrinterSession session, bool ok, string? reason)
    {
        if (ok) return;
        var detail = (reason ?? "").Contains("verify", StringComparison.OrdinalIgnoreCase)
            ? "The printer did not authorize this command."
            : reason is not null ? $"Command not confirmed: {reason}" : "The printer refused the command.";
        ShowToast(HasMultiplePrinters ? $"{session.Config.Name}: {detail}" : detail, error: true);
    }

    public void ShowToast(string message, bool error = false)
    {
        Toast = new ToastMessage(message, error);
        _toastTimer?.Dispose();
        var shown = Toast;
        _toastTimer = MainTimer.After(TimeSpan.FromSeconds(error ? 6 : 3), () =>
        {
            if (Toast == shown) { Toast = null; NotifyChanged(); }
        });
        NotifyChanged();
    }

    // MARK: - Recent prints and notifications

    private void TrackJob(PrinterSession session, PrinterStatus? old, PrinterStatus fresh, bool canceled)
    {
        var serial = session.Id;
        // Simulated printers never post real notifications.
        var notify = session.HasBaseline && !IsDemo;
        var name = fresh.JobName.Length == 0 ? "Untitled print" : fresh.JobName;
        var spool = fresh.ActiveSpool;
        // Notification titles name the printer once there's more than one.
        var prefix = HasMultiplePrinters ? $"{session.Config.Name} · " : "";
        var running = History.FindIndex(j => j.PrinterSerial == serial && j.Outcome == JobOutcome.Running);

        // Start of a job, or the first report of one already running.
        if (fresh.State.IsActive() && (old is null || !old.State.IsActive()))
        {
            var current = running >= 0 ? History[running] : null;
            var sameJob = current?.Name == name && (current?.TaskId is null || fresh.TaskId is null || current.TaskId == fresh.TaskId);
            if (!sameJob)
            {
                // Anything still marked running on this printer ended while the app wasn't looking.
                foreach (var job in History.Where(j => j.PrinterSerial == serial && j.Outcome == JobOutcome.Running)) job.Outcome = JobOutcome.Ended;
                var elapsed = EstimateElapsed(fresh);
                History.Insert(0, new JobRecord
                {
                    Name = name, StartedAt = DateTime.UtcNow - elapsed, EndedAt = null, Outcome = JobOutcome.Running,
                    TotalLayers = fresh.TotalLayers, FilamentColor = spool?.Color, FilamentMaterial = spool?.Material,
                    TaskId = fresh.TaskId, PrinterSerial = serial,
                });
                _historyStore.Save(History);
            }
            if (notify && old is not null && NotifyStarted)
                _notifier.Post(prefix + "Print started", name, $"start.{serial}");
        }
        var index = History.FindIndex(j => j.PrinterSerial == serial && j.Outcome == JobOutcome.Running);
        if (index >= 0)
        {
            var before = History[index];
            var job = before with { };
            // Keep details fresh while it runs (the name arrives late on printer-started jobs).
            job.Name = name;
            if (fresh.TotalLayers > 0) job.TotalLayers = fresh.TotalLayers;
            if (spool is not null) { job.FilamentColor = spool.Color; job.FilamentMaterial = spool.Material; }
            if (!fresh.State.IsActive())
            {
                job.EndedAt = DateTime.UtcNow;
                job.Outcome = fresh.State switch
                {
                    JobState.Finished => JobOutcome.Finished,
                    JobState.Failed => canceled ? JobOutcome.Canceled : JobOutcome.Failed,
                    // Straight back to idle without FINISH: stopped from the printer, or the report was missed.
                    _ => canceled ? JobOutcome.Canceled : JobOutcome.Ended,
                };
                if (notify) NotifyEnd(job, fresh, prefix, serial);
            }
            if (job != before)
            {
                History[index] = job;
                _historyStore.Save(History);
            }
        }
        if (notify && old is not null && old.State is JobState.Printing or JobState.Preparing or JobState.Pausing && fresh.State == JobState.Paused && NotifyPaused)
            _notifier.Post(prefix + fresh.StateTitle, fresh.DetailText == fresh.StateTitle ? name : $"{name}: {fresh.DetailText}", $"pause.{serial}");
        if (notify && old is not null)
        {
            var freshIssues = fresh.Issues.Where(i => i.Severity <= IssueSeverity.Serious && !old.Issues.Any(o => o.Id == i.Id)).ToList();
            if (freshIssues.FirstOrDefault() is { } issue && (NotifyFailed || NotifyPaused))
            {
                var chinese = _settings.IsChinese;
                var russian = _settings.IsRussian;
                var title = issue.DisplayCode is null ? issue.Severity.Title() : chinese ? "错误" : russian ? "Ошибка" : "Error";
                _notifier.Post($"{session.Config.Name}: {title}", issue.MessageFor(chinese, russian), $"{issue.Id}.{serial}");
            }
        }
    }

    private void NotifyEnd(JobRecord job, PrinterStatus status, string prefix, string serial)
    {
        var duration = job.Duration is TimeSpan d ? $" in {Format.Duration(d)}" : "";
        switch (job.Outcome)
        {
            case JobOutcome.Finished when NotifyFinished:
                _notifier.Post(prefix + job.Outcome.Title(), $"{job.Name} finished{duration}. It's ready to take off the plate.", $"end.{serial}");
                break;
            case JobOutcome.Failed when NotifyFailed:
                _notifier.Post(prefix + job.Outcome.Title(), $"{job.Name}: {status.Issues.FirstOrDefault()?.MessageFor(_settings.IsChinese, _settings.IsRussian) ?? "the printer stopped the job."}", $"end.{serial}");
                break;
            case JobOutcome.Canceled when NotifyFailed:
                _notifier.Post(prefix + job.Outcome.Title(), job.Name, $"end.{serial}");
                break;
        }
    }

    private static TimeSpan EstimateElapsed(PrinterStatus s)
    {
        if (s.Progress <= 0 || s.Progress >= 100 || s.RemainingMinutes <= 0) return TimeSpan.Zero;
        return TimeSpan.FromSeconds(s.RemainingMinutes * 60.0 * s.Progress / (100 - s.Progress));
    }

    private void RequestNotificationsIfNeeded()
    {
        if (NotifyFinished || NotifyFailed || NotifyPaused || NotifyStarted) _notifier.RequestAuthorization();
    }

    // MARK: - Widgets

    public SharedSnapshot SnapshotOf(PrinterSession session)
    {
        var link = session.Phase switch
        {
            ConnectionPhase.Online => SharedSnapshot.LinkState.Online,
            ConnectionPhase.Connecting => session.Status is null ? SharedSnapshot.LinkState.Connecting : SharedSnapshot.LinkState.Online,
            ConnectionPhase.Unauthorized => SharedSnapshot.LinkState.Unauthorized,
            _ => SharedSnapshot.LinkState.Offline,
        };
        return new SharedSnapshot
        {
            Serial = session.Id, PrinterName = session.Config.Name, Model = session.Config.ModelName, Link = link, Status = session.Status,
            LastJob = History.FirstOrDefault(j => j.PrinterSerial == session.Id && j.Outcome != JobOutcome.Running), SavedAt = DateTime.UtcNow,
        };
    }

    /// <summary>The current printer as a widget would show it.</summary>
    public SharedSnapshot Snapshot => Current is { } current ? SnapshotOf(current) : SharedSnapshot.Unconfigured();

    public SharedFleet Fleet => new(_sessions.Select(SnapshotOf).ToList(), MenuBarSession?.Id, DateTime.UtcNow);

    // MARK: - Fleet

    /// <summary>Every printer, the ones that need someone first, then by soonest finish, then by name.</summary>
    public List<PrinterSession> FleetSessions => _sessions
        .OrderBy(s => s.AttentionRank.Group).ThenBy(s => s.AttentionRank.Minutes)
        .ThenBy(s => s.Config.Name, NaturalStringComparer.Instance).ToList();

    /// <summary>Count each printer once under the same label used by its state chip.</summary>
    public string FleetSummary => string.Join(" · ", FleetSessions
        .GroupBy(s => s.IsOnline && s.Status is { } status ? status.StateTitle : "Offline")
        .Select(group => $"{group.Count()} {group.Key}"));

    // MARK: - Demo

    private void StartDemo(DemoDriver.Scenario scenario)
    {
        IsDemo = true;
        if (scenario == DemoDriver.Scenario.Unconfigured) { NotifyChanged(); return; }
        // Not saved: a demo run must not replace the real printers' settings.
        var printers = new List<(PrinterConfig, DemoDriver.Scenario)>
        {
            (new PrinterConfig { Host = "192.168.1.50", Serial = "22E00A000000000", Name = "SPARKX i8 Demo", ModelCode = "F030" }, scenario),
        };
        if (AppArguments.Current.Has("--fleet"))
        {
            printers.Add((new PrinterConfig { Host = "192.168.1.51", Serial = "00M00A000000000", Name = "K1 Demo", ModelCode = "K1" }, DemoDriver.Scenario.Idle));
            printers.Add((new PrinterConfig { Host = "192.168.1.52", Serial = "039000000000000", Name = "Ender-3 V3 KE Demo", ModelCode = "Ender-3 V3 KE" }, DemoDriver.Scenario.Paused));
            printers.Add((new PrinterConfig { Host = "192.168.1.53", Serial = "094000000000000", Name = "K2 Plus Demo", ModelCode = "K2 Plus" }, DemoDriver.Scenario.Printing));
            printers.Add((new PrinterConfig { Host = "192.168.1.54", Serial = "030000000000000", Name = "SPARKX i7 Demo", ModelCode = "SPARKX i7" }, DemoDriver.Scenario.Finished));
            printers.Add((new PrinterConfig { Host = "192.168.1.55", Serial = "01P000000000000", Name = "K1C Demo", ModelCode = "K1C" }, DemoDriver.Scenario.Printing));
        }
        for (var i = 0; i < printers.Count; i++) Add(printers[i].Item1).StartDemo(printers[i].Item2, i);
        SelectedSerial = _sessions.FirstOrDefault()?.Id;
        History = DemoDriver.SampleHistory(_sessions.Select(s => s.Id).ToList());
        NotifyChanged();
    }
}

/// <summary>Orders "Printer 2" before "Printer 10", ignoring case, like Finder's <c>localizedStandardCompare</c>.</summary>
public sealed class NaturalStringComparer : IComparer<string>
{
    public static readonly NaturalStringComparer Instance = new();

    public int Compare(string? a, string? b)
    {
        if (a is null || b is null) return string.Compare(a, b, StringComparison.Ordinal);
        int i = 0, j = 0;
        while (i < a.Length && j < b.Length)
        {
            if (char.IsDigit(a[i]) && char.IsDigit(b[j]))
            {
                int si = i, sj = j;
                while (i < a.Length && char.IsDigit(a[i])) i++;
                while (j < b.Length && char.IsDigit(b[j])) j++;
                var na = a[si..i].TrimStart('0');
                var nb = b[sj..j].TrimStart('0');
                if (na.Length != nb.Length) return na.Length.CompareTo(nb.Length);
                var c = string.CompareOrdinal(na, nb);
                if (c != 0) return c;
            }
            else
            {
                var c = string.Compare(a[i].ToString(), b[j].ToString(), StringComparison.CurrentCultureIgnoreCase);
                if (c != 0) return c;
                i++;
                j++;
            }
        }
        return (a.Length - i).CompareTo(b.Length - j);
    }
}
