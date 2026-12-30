using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Animation;
using BambuBar.App;
using BambuBar.Models;
using BambuBar.Protocol;
using BambuBar.Services;
using static BambuBar.UI.Components;
using static BambuBar.UI.Ui;

namespace BambuBar.UI;

/// <summary>The pieces of the tray panel, several of them reused by the main window.</summary>
public static class PanelViews
{
    private static PrinterStore Store => PrinterStore.Shared;

    // MARK: - Job hero

    /// <summary>The printer beside the job: name, stage, big percentage, filament-coloured progress and timing.</summary>
    public static FrameworkElement JobHero(PrinterStatus status, bool compact)
    {
        var pill = StatePill(status.State, PillText(status) ?? status.StateTitle, compact, Palette.ColorFor(status));
        var body = status.State == JobState.Idle ? IdleBody(compact) : JobBody(status, compact);
        var stateRow = Row(8, pill, Spacer(), status.ChamberLightOn is null ? null : LightToggle(compact));
        var column = Column(8, [stateRow, .. body]);
        var imageWidth = compact ? 88 : 136;
        var imageHeight = compact ? 96 : 136;
        FrameworkElement visual = status.State.IsActive()
            ? new JobThumbnail(Store.Current, status, imageWidth, imageHeight)
            : new CrealityCoverView(Store.Config?.ModelName, imageWidth, imageHeight);
        var row = Row(compact ? 12 : 20, visual, Grow(column));
        row.VerticalAlignment = VerticalAlignment.Center;
        visual.VerticalAlignment = VerticalAlignment.Center;
        column.VerticalAlignment = VerticalAlignment.Center;
        var panel = Panel(row, 16, compact ? 12 : 20);
        panel.Background = Theme.HeroBackground;
        panel.BorderBrush = Theme.Hairline;
        return panel;
    }

    private static string? PillText(PrinterStatus status)
    {
        if (status.State == JobState.Printing && ReportedSpeed(status) != 100) return $"{status.StateTitle} · {ReportedSpeed(status):0}%";
        if (status.State == JobState.Idle && status.DoorOpen == true) return $"{status.StateTitle} · Door open";
        return null;
    }

    /// <summary>The stage while it's doing something special, otherwise the filament it's printing with.</summary>
    private static string Subtitle(PrinterStatus status)
    {
        if (status.State == JobState.Printing && (status.StageId is null || status.StageId == 0))
        {
            if (status.ActiveSpool is { IsLoaded: true } spool) return $"{spool.DisplayName} · {spool.Label}";
            return ReportedSpeed(status) == 100 ? status.StateTitle : $"{ReportedSpeed(status):0}% speed";
        }
        if (status.State == JobState.Finished && Store.LastJob is { Outcome: JobOutcome.Finished, EndedAt: { } end } job)
            return $"Finished {Format.Relative(end)}" + (job.Duration is { } d ? $" · took {Format.Duration(d)}" : "");
        if (status.State == JobState.Failed)
            return status.TotalLayers > 0 ? $"Stopped at layer {status.Layer} of {status.TotalLayers}" : status.StateTitle;
        return status.DetailText;
    }

    private static Color Tint(PrinterStatus status)
    {
        if (status.State == JobState.Paused) return Palette.Paused;
        if (status.State == JobState.Failed) return status.Canceled ? Theme.PrimaryColor.WithOpacity(0.6) : Palette.Failed;
        if (status.State == JobState.Finished) return Palette.Finished;
        return Palette.ColorFor(status);
    }

    private static UIElement[] JobBody(PrinterStatus status, bool compact)
    {
        var name = Text(status.JobName.Length == 0 ? "Untitled print" : status.JobName, compact ? 14 : 18, Semibold);
        name.TextTrimming = TextTrimming.CharacterEllipsis;
        name.ToolTip = status.JobName;
        if (!compact) { name.TextWrapping = TextWrapping.Wrap; name.MaxHeight = 48; }
        var title = Column(2, name, Text(Subtitle(status), compact ? 11.5 : 13, color: Theme.Secondary));
        if (status.State == JobState.Preparing && status.Progress == 0)
        {
            // Before the first layer there's no percentage worth showing: the stage is the news.
            var preparing = Row(8, new Spinner(compact ? 14 : 18), Text("Getting ready", compact ? 18 : 28, Semibold, display: true));
            preparing.Margin = new Thickness(0, compact ? 4 : 8, 0, compact ? 4 : 8);
            return [title, preparing, Timing(status, compact)];
        }
        var percent = Row(2,
            Text($"{status.Progress}", compact ? 32 : 44, Semibold, display: true, digits: true),
            Text("%", compact ? 16 : 22, Semibold, Theme.Secondary, display: true).Aligned(vertical: VerticalAlignment.Bottom).WithMargin(0, 0, 0, compact ? 5 : 9),
            Spacer(4),
            status.TotalLayers > 0
                ? Column(0,
                    Text($"{status.Layer}/{status.TotalLayers}", compact ? 12 : 14, Semibold, display: true, digits: true).Aligned(HorizontalAlignment.Right),
                    Text("layers", 10, color: Theme.Tertiary).Aligned(HorizontalAlignment.Right)).Aligned(vertical: VerticalAlignment.Bottom).WithMargin(0, 0, 0, compact ? 4 : 8)
                : null);
        percent.Margin = new Thickness(0, compact ? -4 : 0, 0, 0);
        return [title, percent, FilamentProgressBar(status.Progress / 100.0, Tint(status), compact ? 6 : 8), Timing(status, compact)];
    }

    private static FrameworkElement Timing(PrinterStatus status, bool compact)
    {
        var size = compact ? 11.5 : 13;
        if (status.State == JobState.Finished) return TightLabel(Icon.Hand, "Ready to remove", size);
        if (status.State == JobState.Failed && status.Canceled) return TightLabel(Icon.XCircle, "Clear the plate to print again", size);
        if (status.State == JobState.Failed)
        {
            var red = Theme.Brush(Palette.Failed);
            return TightLabel(Icon.Warning, status.Issues.Count == 0 ? "Clear the plate to print again" : "Needs attention", size, red, red);
        }
        if (status.EstimatedEnd is { } end)
        {
            return Row(6,
                TightLabel(Icon.Clock, Format.Duration(status.RemainingMinutes) + " left", size),
                Spacer(4),
                status.State != JobState.Paused ? Text($"Done {Format.Finish(end)}", size, Medium, Theme.Secondary) : null);
        }
        return TightLabel(Icon.Clock, "Estimating…", size);
    }

    private static UIElement[] IdleBody(bool compact)
    {
        var size = compact ? 11.5 : 13;
        if (Store.LastJob is { } last && last.Outcome != JobOutcome.Running)
        {
            var ok = last.Outcome == JobOutcome.Finished;
            var lastLine = Text($"Last: {last.Name}", size, color: Theme.Secondary);
            return
            [
                Column(2, Text(JobState.Idle.Title(), compact ? 15 : 22, Semibold), lastLine),
                Row(6,
                    Icons.Make(ok ? Icon.CheckCircle : Icon.XCircle, size, Theme.Brush(ok ? Palette.Finished : Palette.Failed)),
                    Text(last.Outcome.Title(), size, Medium),
                    last.EndedAt is { } end ? Text($"· {Format.Relative(end)}", size, Medium, Theme.Secondary) : null,
                    last.Duration is { } d ? Text($"· {Format.Duration(d)}", size, Medium, Theme.Secondary) : null),
            ];
        }
        return
        [
            Column(3, Text(JobState.Idle.Title(), compact ? 15 : 22, Semibold),
                Text("Send a job from Creality Print or the printer and it shows up here.", size, color: Theme.Secondary, wrap: true)),
        ];
    }

    /// <summary>The chamber light, as a small switch in the corner of the printer card.</summary>
    public static FrameworkElement LightToggle(bool compact)
    {
        var on = Store.ChamberLightOn;
        var yellow = Theme.Brush(Palette.Yellow);
        var bulb = Icons.Make(Icon.Lightbulb, compact ? 11 : 12.5, on ? yellow : Theme.Secondary).Sized(compact ? 14 : 16);
        // On/off is conveyed by color and the label, without a glow.
        var label = Row(5, bulb, Text("Light", compact ? 11 : 12, Semibold, on ? Theme.Primary : Theme.Secondary));
        var body = new Border
        {
            Child = label, CornerRadius = new CornerRadius(8), BorderThickness = new Thickness(0.75),
            Padding = compact ? new Thickness(8, 4, 8, 4) : new Thickness(10, 6, 10, 6),
        };
        var tap = Button(body, () => Store.ToggleLight(), t =>
        {
            body.Background = on ? Theme.Brush(Palette.Yellow, 0.16) : Theme.Fill(t.IsMouseOver ? 0.10 : 0.06);
            body.BorderBrush = on ? Theme.Brush(Palette.Yellow, 0.4) : Theme.Fill(0.08);
        }, on ? "Turn the chamber light off" : "Turn the chamber light on");
        System.Windows.Automation.AutomationProperties.SetName(tap, $"Chamber light, {(on ? "on" : "off")}");
        return tap;
    }

    // MARK: - Filament

    /// <summary>One row per AMS unit (and the external spool), with spools, material and how much is left.</summary>
    public static FrameworkElement FilamentStrip(PrinterStatus status)
    {
        var rows = new List<UIElement>();
        foreach (var unit in status.Ams)
        {
            var spools = new Flex { Orientation = Orientation.Horizontal };
            foreach (var spool in unit.Spools) spools.Children.Add(Grow(SpoolColumn(status, spool)));
            if (ReferenceEquals(unit, status.Ams[^1]) && status.ExternalSpool is { IsLoaded: true } ext)
            {
                spools.Children.Add(Divider(vertical: true, length: 40).WithMargin(4, 0, 4, 0));
                spools.Children.Add(Grow(SpoolColumn(status, ext)));
            }
            rows.Add(Column(8, SectionLabel(L10n.MaterialUnit(unit.Title), Climate(unit)), spools));
        }
        if (status.Ams.Count == 0 && status.ExternalSpool is { IsLoaded: true } only)
        {
            rows.Add(SectionLabel("External spool"));
            rows.Add(Row(0, SpoolColumn(status, only), Spacer()));
        }
        return Panel(Column(9, [.. rows]), 18, 12);
    }

    private static string? Climate(AmsUnit unit)
    {
        var parts = new List<string>();
        if (unit.DryingMinutesLeft > 0) parts.Add($"Drying · {Format.Duration(unit.DryingMinutesLeft)}");
        if (unit.Humidity is int h) parts.Add($"{h}% RH");
        else if (unit.HumidityLevel is int level) parts.Add($"Humidity {level}/5");
        if (unit.Temperature is double t) parts.Add(Format.Temperature(t));
        return parts.Count == 0 ? null : string.Join(" · ", parts);
    }

    private static FrameworkElement SpoolColumn(PrinterStatus status, Spool spool)
    {
        var active = spool.Id == status.ActiveSpoolId && status.State.IsActive();
        var swatch = new Grid { Width = 34, Height = 34, HorizontalAlignment = HorizontalAlignment.Center };
        swatch.Children.Add(new SpoolSwatch(spool, active, 34));
        if (active)
        {
            swatch.Children.Add(new System.Windows.Shapes.Ellipse
            {
                Width = 8, Height = 8, Fill = Theme.Brush(Palette.Accent), Stroke = Theme.Brush(Theme.WindowColor), StrokeThickness = 1.5,
                HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Top, Margin = new Thickness(0, -2, -2, 0),
            });
        }
        var material = Text(spool.IsLoaded ? spool.Material : spool.Label, 10.5, Semibold, spool.IsLoaded ? Theme.Primary : Theme.Tertiary);
        var amount = Text(spool.IsLoaded ? spool.AmountText : "Empty", 10, color: Theme.Secondary, digits: true);
        material.HorizontalAlignment = HorizontalAlignment.Center;
        amount.HorizontalAlignment = HorizontalAlignment.Center;
        var column = Column(4, swatch, material, amount);
        var detail = string.Join(", ", new[]
        {
            string.Join(" ", new[] { spool.Brand, spool.DisplayName }.Where(s => !string.IsNullOrEmpty(s))),
            spool.ColorName,
            spool.Remain is null ? null : $"{spool.RemainDetail} left",
        }.Where(s => !string.IsNullOrEmpty(s)));
        column.Background = Brushes.Transparent;
        return column.Tip(!spool.IsLoaded ? $"{spool.Label}: empty" : $"{spool.Label}: {detail}");
    }

    // MARK: - Controls

    private const string LockedHelp = "The control connection is unavailable. Check the printer IP and LAN permissions.";

    public static FrameworkElement PrintControls(PrinterStatus status)
    {
        var locked = status.ControlsLocked;
        var row = new Flex { Orientation = Orientation.Horizontal, Spacing = 8 };
        if (status.State == JobState.Paused)
            row.Children.Add(Grow(ControlButton("Resume", locked ? Icon.Lock : Icon.Play, () => Store.Resume(), Palette.AccentDeep, prominent: true, tip: locked ? LockedHelp : "Resume the print")));
        else if (status.State.IsActive())
            row.Children.Add(Grow(ControlButton("Pause", locked ? Icon.Lock : Icon.Pause, () => Store.Pause(), tip: locked ? LockedHelp : "Pause the print")));
        if (status.State.IsActive())
        {
            row.Children.Add(ControlButton("Stop", locked ? Icon.Lock : Icon.Stop, () => Store.StopPrint(), Palette.Failed, tip: locked ? LockedHelp : "Stop the print"));
            Tap? speed = null;
            var percent = DisplaySpeed(status);
            speed = ControlButton($"{L10n.T("Speed")} {percent:0}%", SpeedIcon(Store.Speed), () => SpeedMenu(speed!), tip: $"Print speed: {percent:0}%");
            row.Children.Add(speed);
        }
        return row;
    }

    private static double ReportedSpeed(PrinterStatus status) => status.ActualSpeedPercent ?? status.Speed.Percent();

    private static double DisplaySpeed(PrinterStatus status) =>
        Store.Current?.PendingSpeed?.Percent() ?? ReportedSpeed(status);

    public static Icon SpeedIcon(SpeedLevel level) => level switch
    {
        SpeedLevel.CrealitySilent => Icon.SpeedSilent,
        SpeedLevel.Silent or SpeedLevel.Sport => Icon.Speed,
        SpeedLevel.Standard => Icon.SpeedStandard,
        _ => Icon.Bolt,
    };

    private static void SpeedMenu(FrameworkElement anchor)
    {
        if (Store.Current is not { Status: { } status } session) return;
        bool SamePrint() => Store.Current == session && session.Phase is ConnectionPhase.Online &&
            session.Status is { } current && current.State.CanControl() && current.JobName == status.JobName &&
            (status.TaskId is null || current.TaskId is null || status.TaskId == current.TaskId);
        if (!SamePrint()) return;

        var menu = AnchoredMenu(anchor);
        foreach (var level in SpeedLevelExtensions.CrealityPresets)
        {
            var item = new MenuItem
            {
                Header = level.Title(),
                Tag = level,
                IsCheckable = true,
                IsChecked = level.Matches(DisplaySpeed(status)),
                Icon = Icons.Make(SpeedIcon(level), 14, Theme.Primary),
            };
            item.Click += (_, _) => { if (SamePrint()) Store.SetSpeed(level); };
            menu.Items.Add(item);
        }
        Store.Changed += RefreshMenu;
        menu.Closed += (_, _) => Store.Changed -= RefreshMenu;
        menu.IsOpen = true;

        void RefreshMenu()
        {
            if (!SamePrint()) { menu.IsOpen = false; return; }
            var percent = DisplaySpeed(session.Status!);
            foreach (MenuItem item in menu.Items)
                item.IsChecked = ((SpeedLevel)item.Tag).Matches(percent);
        }
    }

    // MARK: - Without a live printer

    public static FrameworkElement ConnectionCard()
    {
        var phase = Store.Phase;
        var title = phase switch
        {
            ConnectionPhase.Connecting => $"Connecting to {Store.PrinterName}…",
            ConnectionPhase.Unauthorized => "Access code rejected",
            ConnectionPhase.CertificateRejected => "Can't verify the printer",
            _ => $"{Store.PrinterName} is offline",
        };
        FrameworkElement actions;
        if (phase is ConnectionPhase.Connecting) actions = new Spinner();
        else if (phase is ConnectionPhase.Unauthorized && Store.ReplacementCode is { } known)
            actions = Row(8, Push($"Use Code from {known.Source}", () => Store.UseReplacementCode(), small: true),
                Push("Settings…", () => Shell.ShowMainWindow(AppSection.Settings), small: true));
        else
            actions = Row(8, Push("Try Again", () => Store.Refresh(), small: true), Push("Settings…", () => Shell.ShowMainWindow(AppSection.Settings), small: true));
        actions.HorizontalAlignment = HorizontalAlignment.Left;
        var text = Column(5,
            Text(title, 15, Semibold),
            Text(Store.LinkDetail ?? "Creality Monitor keeps trying in the background.", 11.5, color: Theme.Secondary, wrap: true),
            actions.WithMargin(0, 2, 0, 0));
        return Panel(Row(14, new CrealityCoverView(Store.Config?.ModelName, 70, 84), Grow(text)), 20, 14);
    }

    public static FrameworkElement SetupPrompt()
    {
        var discovered = Store.Discovered;
        var rows = new List<UIElement>
        {
            Row(14, new CrealityCoverView(null, 70, 84),
                Grow(Column(4, Text("Connect your printer", 15, Semibold),
                    Text(discovered.Count == 0
                        ? "Reading Creality Print devices…"
                        : $"Found {(discovered.Count == 1 ? "a printer" : $"{discovered.Count} printers")} on your network.", 11.5, color: Theme.Secondary, wrap: true)))),
        };
        foreach (var printer in discovered.Take(3))
        {
            var content = Row(10,
                Icons.Make(Icon.Printer, 14, Theme.Brush(Palette.Accent)),
                Grow(Column(1, Text(printer.Name, 12, Semibold), Text($"{printer.ModelName} · {printer.Host}", 10.5, color: Theme.Secondary))),
                Icons.Make(Icon.ChevronRight, 10, Theme.Tertiary));
            rows.Add(Plain(Panel(content, 12, 9), () => Shell.ShowMainWindow(AppSection.Overview, printer), radius: 12, padding: new Thickness(0)));
        }
        rows.Add(ControlButton("Set Up…", null, () => Shell.ShowMainWindow(AppSection.Overview), Palette.AccentDeep, prominent: true));
        return Panel(Column(12, [.. rows]), 20, 14);
    }

    public static FrameworkElement IssueBanner(PrinterIssue issue)
    {
        var color = issue.Severity <= IssueSeverity.Fatal ? Palette.Failed : issue.Severity == IssueSeverity.Serious ? Palette.Paused : Palette.Preparing;
        var code = issue.DisplayCode is { Length: > 0 } ? $"[{issue.DisplayCode}]" : issue.Id;
        var meta = Row(8, Text(code, 10, color: Theme.Secondary, mono: true),
            issue.WikiUrl is { } url ? Link("Wiki", () => Open(url), size: 10.5) : null);
        meta.HorizontalAlignment = HorizontalAlignment.Left;
        var content = Row(10,
            Icons.Make(issue.Severity <= IssueSeverity.Serious ? Icon.Warning : Icon.Info, 14, Theme.Brush(color)).Aligned(vertical: VerticalAlignment.Top),
            Grow(Column(3, Text(issue.Description(L10n.IsChinese, L10n.IsRussian), 11.5, Medium, wrap: true), meta)));
        return Panel(content, 14, 11, color);
    }

    /// <summary>A newer release, one line above the footer.</summary>
    public static FrameworkElement UpdateRow(UpdateChecker.Release release)
    {
        var updates = UpdateChecker.Shared;
        return Panel(Row(8,
            Icons.Make(Icon.Download, 13, Theme.Brush(Palette.Accent)),
            Grow(Text($"Creality Monitor {release.Version} is available", 11.5, Medium)),
            Plain(Text("Later", 11.5, color: Theme.Secondary), updates.DismissOffer, padding: new Thickness(6, 2, 6, 2)),
            Push("Download", () => { Open(release.PageUrl); updates.DismissOffer(); }, small: true)), 12, 10);
    }

    public static FrameworkElement ToastView(PrinterStore.ToastMessage toast) => Panel(Row(8,
        Icons.Make(toast.IsError ? Icon.Warning : Icon.CheckCircle, 13, Theme.Brush(toast.IsError ? Palette.Paused : Palette.Accent)).Aligned(vertical: VerticalAlignment.Top),
        Grow(Text(toast.Message, 11.5, Medium, wrap: true))), 12, 10);

    // MARK: - Printers

    /// <summary>A dot in the colour of a printer's state.</summary>
    public static FrameworkElement SessionDot(PrinterSession session)
    {
        Color color;
        if (session.Status is not { } status || !session.IsOnline) color = session.Phase is ConnectionPhase.Connecting ? Palette.Paused : Palette.Failed.WithOpacity(0.8);
        else color = Palette.ColorFor(status);
        return Dot(color, 7);
    }

    internal static Color FleetTint(JobState? state, bool canceled) =>
        state is { } s ? (s == JobState.Failed && canceled ? Palette.ColorFor(JobState.Idle) : Palette.ColorFor(s)) : Palette.Failed;

    internal static (string Title, Brush Foreground, Brush Background) StateChipStyle(bool isOnline, bool isConnecting, JobState? state, bool canceled)
    {
        if (!isOnline || state is not { } jobState)
        {
            var title = isConnecting ? "Connecting" : "Offline";
            var color = isConnecting ? Theme.Brush(Palette.Paused) : Theme.Secondary;
            var background = isConnecting ? Palette.Paused : Theme.PrimaryColor.WithOpacity(0.6);
            return (title, color, Theme.Brush(background, 0.14));
        }
        var c = FleetTint(jobState, canceled);
        return (jobState.Title(canceled), Theme.Brush(c), Theme.Brush(c, 0.14));
    }

    internal static string FleetProgressTiming(PrinterStatus s)
    {
        switch (s.State)
        {
            case JobState.Finished: return s.StateTitle;
            case JobState.Paused: return $"{Format.Duration(s.RemainingMinutes)} left · {s.StateTitle}";
            default:
                if (s.EstimatedEnd is not { } end) return s.StageText ?? "";
                var left = Format.Duration(s.RemainingMinutes);
                // The finish time only when it's today; "tomorrow 06:01" doesn't fit beside the percentage.
                return end.ToLocalTime().Date == DateTime.Now.Date ? $"{left} · {Format.Finish(end)}" : $"{left} left";
        }
    }

    /// <summary>The printer's state as a small coloured label.</summary>
    public static FrameworkElement StateChip(PrinterSession session)
    {
        var (title, color, background) = StateChipStyle(
            session.Status is not null && session.IsOnline,
            session.Phase is ConnectionPhase.Connecting,
            session.Status?.State,
            session.Status?.Canceled ?? false);
        return new Border
        {
            Child = Text(title, 10.5, Semibold, color),
            Padding = new Thickness(7, 2, 7, 2),
            CornerRadius = new CornerRadius(10),
            Background = background,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>Progress and time left for a printing job; finish time or nothing otherwise.</summary>
    public static FrameworkElement FleetProgress(PrinterSession session, bool compact = false)
    {
        if (session.Status is not { } s || !session.IsOnline || !(s.State.IsActive() || s.State == JobState.Finished))
            return new Border { Height = compact ? 18 : 21 };  // same height as a job, so cards line up
        var timing = FleetProgressTiming(s);
        var size = compact ? 10 : 10.5;
        var timingText = Text(timing, size, color: Theme.Secondary, digits: true);
        timingText.TextAlignment = TextAlignment.Right;
        return Column(4,
            FilamentProgressBar(s.Progress / 100.0, Palette.ColorFor(s), compact ? 4 : 5),
            Row(6, Text($"{s.Progress}%", size, Semibold, digits: true), Grow(timingText)));
    }

    /// <summary>The tray panel's list of every printer: one row each, click to see it.</summary>
    public static FrameworkElement FleetList(Action<PrinterSession> open)
    {
        var column = new Flex { Orientation = Orientation.Vertical, Spacing = 6 };
        foreach (var session in Store.FleetSessions)
        {
            var s = session.Status;
            var detail = s is not null && session.IsOnline && (s.State.IsActive() || s.State == JobState.Finished)
                ? FleetProgress(session, compact: true)
                : Text(session.FleetDetail, 10.5, color: Theme.Secondary);
            var content = Row(10,
                new CrealityCoverView(session.Config.ModelName, 30, 36),
                Grow(Column(3, Row(6, Grow(Text(session.Config.Name, 12.5, Semibold)), StateChip(session)), detail)));
            var background = session.NeedsAttention ? Theme.Brush(Palette.ColorFor(session.Status ?? new PrinterStatus()), 0.12) : Theme.Fill(0.05);
            var card = new Border { Child = content, Padding = new Thickness(10, 7, 10, 7), CornerRadius = new CornerRadius(12), Background = background };
            var captured = session;
            column.Children.Add(Button(card, () => open(captured), t =>
            {
                card.Background = t.IsMouseOver && !captured.NeedsAttention ? Theme.Fill(0.08) : background;
            }));
        }
        return column;
    }

    private static ContextMenu AnchoredMenu(FrameworkElement anchor)
    {
        var menu = new ContextMenu { PlacementTarget = anchor, Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom };
        if (Window.GetWindow(anchor) is { } host)
        {
            // Status reports rebuild the button. Keep the popup attached to the window at the same position.
            menu.PlacementRectangle = anchor.TransformToAncestor(host).TransformBounds(new Rect(anchor.RenderSize));
            menu.PlacementTarget = host;
            host.IsVisibleChanged += OnHostVisibilityChanged;
            menu.Closed += (_, _) => host.IsVisibleChanged -= OnHostVisibilityChanged;
        }

        return menu;

        void OnHostVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (!(bool)e.NewValue) menu.IsOpen = false;
        }
    }

    /// <summary>Switches which printer the panel and window show: each entry has the printer's state; "Add Printer…" at the end.</summary>
    public static void ShowPrinterMenu(FrameworkElement anchor, Action<string>? selectPrinter = null)
    {
        var menu = AnchoredMenu(anchor);
        foreach (var session in Store.Sessions)
        {
            // WPF treats a single underscore in a menu header as a keyboard shortcut.
            var name = Store.SelectorName(session).Replace("_", "__");
            var item = new MenuItem { Header = $"{name} — {L10n.T(session.ShortState)}", IsCheckable = true, IsChecked = session.Id == Store.Current?.Id };
            var id = session.Id;
            item.Click += (_, _) => (selectPrinter ?? Store.Select)(id);
            menu.Items.Add(item);
        }
        menu.Items.Add(new Separator());
        var add = new MenuItem { Header = L10n.T("Add Printer…") };
        add.Click += (_, _) => Shell.AddPrinter();
        menu.Items.Add(add);
        menu.IsOpen = true;
    }
}

/// <summary>Asks the printer for a full report. The arrow spins until fresh data arrives, and the label says how
/// recent the data is, so it's clear what the button does and that it worked.</summary>
public sealed class RefreshControl : ContentControl
{
    private readonly bool _compact;
    private readonly RotateTransform _rotation = new();
    private readonly TextBlock _label = Ui.Text("", 11.5, color: Theme.Secondary, digits: true);
    private readonly Tap _button;
    private readonly System.Windows.Threading.DispatcherTimer _clock = new() { Interval = TimeSpan.FromSeconds(1) };
    private DateTime? _requestedAt;
    private bool _spinning;

    private static PrinterStore Store => PrinterStore.Shared;

    public RefreshControl(bool compact)
    {
        _compact = compact;
        var arrow = new Live(() => Theme.Version, () => Icons.Make(Icon.Refresh, 12, Theme.Secondary));
        arrow.RenderTransformOrigin = new Point(0.5, 0.5);
        arrow.RenderTransform = _rotation;
        _button = Ui.HeaderIcon(arrow, Refresh, "Ask the printer for a full status report");
        Content = compact ? _button : Ui.Row(8, _label, _button);
        Focusable = false;
        _clock.Tick += (_, _) => Tick();
        IsVisibleChanged += (_, _) =>
        {
            if (IsVisible) { _clock.Start(); Tick(); }
            else _clock.Stop();
        };
        Store.Changed += OnStoreChanged;
        Loaded += (_, _) => Theme.Changed += Tick;
        Unloaded += (_, _) => Theme.Changed -= Tick;
    }

    private void OnStoreChanged()
    {
        // A reply after the request ends the spin.
        if (_spinning && Store.Current?.LastHeard is { } heard && _requestedAt is { } requested && heard >= requested) Finish();
        _button.IsEnabled = Store.IsConfigured;
    }

    private void Tick()
    {
        _label.Foreground = Theme.Secondary;
        _button.Restyle();
        _button.IsEnabled = Store.IsConfigured;
        if (_compact) return;
        if (_spinning) { _label.Text = L10n.T("Refreshing…"); return; }
        if (Store.Current?.LastHeard is not { } heard || !Store.IsOnline) { _label.Text = L10n.T(Store.LinkSummary); return; }
        var seconds = (int)(DateTime.UtcNow - heard).TotalSeconds;
        _label.Text = L10n.T(seconds < 3 ? "Updated just now" : seconds < 60 ? $"Updated {seconds}s ago" : "Updated " + Format.Relative(heard));
    }

    private void Refresh()
    {
        if (_spinning) return;
        _requestedAt = DateTime.UtcNow;
        _spinning = true;
        _rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(0, 360, TimeSpan.FromSeconds(0.8)) { RepeatBehavior = RepeatBehavior.Forever });
        Tick();
        Store.Refresh();
        MainTimer.After(TimeSpan.FromSeconds(4), () => { if (_spinning) Finish(); });
    }

    private void Finish()
    {
        _spinning = false;
        // Finish the turn rather than snapping back.
        var current = _rotation.Angle % 360;
        _rotation.BeginAnimation(RotateTransform.AngleProperty, new DoubleAnimation(current, 360, TimeSpan.FromSeconds(0.8 * (360 - current) / 360)));
        Tick();
    }
}
