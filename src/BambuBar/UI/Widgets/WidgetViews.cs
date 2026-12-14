using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BambuBar.Models;
using static BambuBar.UI.Components;
using static BambuBar.UI.Ui;

namespace BambuBar.UI.Widgets;

/// <summary>What a widget works out from a snapshot. <c>Date</c> is the moment drawn: progress and time left are
/// projected to it, so a widget keeps moving between the printer's reports.</summary>
public readonly record struct WidgetState(SharedSnapshot Snapshot, DateTime Date)
{
    public PrinterStatus? Status => Snapshot.Link is SharedSnapshot.LinkState.Online or SharedSnapshot.LinkState.Connecting ? Snapshot.Status : null;
    public bool IsLive => Status is not null;
    public JobState State => Status?.State ?? JobState.Idle;
    public string StateTitle => Status?.StateTitle ?? State.Title();
    public Color StateColor => Status is { } s ? Palette.ColorFor(s) : Palette.ColorFor(State);
    public double Progress => Status?.ProjectedProgress(Date) ?? 0;
    public string PercentText => ((int)Math.Floor(Progress * 100)).ToString();

    public int? MinutesLeft
    {
        get
        {
            if (Status is not { } s || s.EstimatedEnd is not { } end || !s.State.IsActive()) return null;
            if (s.State == JobState.Paused) return s.RemainingMinutes;
            return Math.Max(0, (int)Math.Ceiling((end - Date).TotalMinutes));
        }
    }

    public Color Tint
    {
        get
        {
            if (State == JobState.Paused) return Palette.Paused;
            if (State == JobState.Failed) return Status?.Canceled == true ? Theme.PrimaryColor.WithOpacity(0.6) : Palette.Failed;
            return Palette.ColorFor(State);
        }
    }

    public string Headline
    {
        get
        {
            switch (Snapshot.Link)
            {
                case SharedSnapshot.LinkState.Unconfigured: return "Set up Creality Monitor";
                case SharedSnapshot.LinkState.Offline: return "Offline";
                case SharedSnapshot.LinkState.Unauthorized: return "Access code rejected";
                case SharedSnapshot.LinkState.Connecting when Status is null: return "Connecting…";
            }
            if (Status is not { } s) return "Offline";
            if (s.State == JobState.Idle) return "Ready";
            return s.JobName.Length == 0 ? s.State.Title() : s.JobName;
        }
    }

    public string StateLine
    {
        get
        {
            if (Status is not { } s)
            {
                return Snapshot.Link switch
                {
                    SharedSnapshot.LinkState.Unconfigured => "Open the app to connect your printer",
                    SharedSnapshot.LinkState.Unauthorized => "Enter the access code again in the app",
                    _ => LastJobLine ?? "Waiting for the printer",
                };
            }
            if (s.State == JobState.Printing && MinutesLeft is int left) return $"{Format.Duration(left)} left";
            if (s.State == JobState.Idle) return LastJobLine ?? "Ready to print";
            return s.DetailText;
        }
    }

    public string? LastJobLine => Snapshot.LastJob is { } last ? $"Last: {last.Name}" : null;

    public string? FinishText => MinutesLeft is int left && State == JobState.Printing ? Format.Finish(Date.AddMinutes(left), Date) : null;
}

/// <summary>The widget layouts of the macOS app, for the desktop widgets and the Widgets page. They always draw dark,
/// on the widget's own backdrop.</summary>
public static class WidgetViews
{
    public static Size FrameSize(this WidgetSize size) => size switch
    {
        WidgetSize.Small => new Size(216, 240),
        WidgetSize.Medium => new Size(400, 208),
        _ => new Size(400, 432),
    };

    public static string Title(this WidgetSize size) => size.ToString();

    public static UIElement View(WidgetSize size, SharedSnapshot snapshot, DateTime date) => size switch
    {
        WidgetSize.Small => SmallView(snapshot, date),
        WidgetSize.Medium => MediumView(snapshot, date),
        _ => LargeView(snapshot, date),
    };

    /// <summary>The widget with its chrome: rounded dark backdrop, hairline and padding, at its natural size.</summary>
    public static Border Framed(WidgetSize size, SharedSnapshot snapshot, DateTime date, bool shadow = true)
    {
        using var dark = Theme.Override(true);
        var frame = size.FrameSize();
        var backdrop = new SolidColorBrush(Theme.WindowColor);
        backdrop.Freeze();
        var card = new Border
        {
            CornerRadius = new CornerRadius(16),
            Background = backdrop,
            BorderBrush = new SolidColorBrush(Color.FromArgb(31, 255, 255, 255)),
            BorderThickness = new Thickness(0.75),
            Padding = new Thickness(16),
            Child = View(size, snapshot, date),
            ClipToBounds = true,
            SnapsToDevicePixels = true,
        };
        TextOptions.SetTextFormattingMode(card, TextFormattingMode.Ideal);
        // The shadow goes on a frame around the card: on the card itself, its rectangular clip would cut the shadow
        // off at the card's bounds, leaving it only in the corners outside the rounding.
        var frameBorder = new Border { Width = frame.Width, Height = frame.Height, Child = card };
        if (shadow) frameBorder.Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 4, Direction = 270, Opacity = 0.25 };
        return frameBorder;
    }

    private static TextBlock Rounded(string text, double size, FontWeight? weight = null, Brush? color = null) =>
        Text(text, size, weight ?? Semibold, color, display: true, digits: true);

    // MARK: - Small

    /// <summary>Numbers first: a progress ring with the percentage, time left and finish time, then the job. Every
    /// state leads with what's useful in it (the reason for a pause, how long ago a print finished, temperatures and
    /// spools when idle).</summary>
    public static UIElement SmallView(SharedSnapshot snapshot, DateTime date)
    {
        using var dark = Theme.Override(true);
        var w = new WidgetState(snapshot, date);
        var identity = Text(snapshot.PrinterName,12,Semibold).Tip(snapshot.PrinterName);
        var header = Row(8,Grow(identity),CameraButton(snapshot));
        var stateLabel = Text(w.IsLive ? w.StateTitle : w.Headline,12,Medium,w.IsLive ? Theme.Brush(w.StateColor) : Theme.Secondary);
        var top = Row(8,SmallDial(w).Sized(48,48),Grow(Column(2,[stateLabel,..SmallPrimary(w,snapshot)])));
        var footer = Column(2,[..SmallFooter(w,snapshot)]);
        if(w.Status is { } s && s.State.IsActive() && s.ActiveSpool is { IsLoaded:true } spool)
        {
            var material=Row(8,new SpoolSwatch(spool,true,16),Text(spool.DisplayName+" · "+spool.Label,12,color:Theme.Secondary));
            footer.Children.Insert(0,material);
        }
        return Column(8,header,top,footer);
    }

    private static IEnumerable<UIElement> SmallPrimary(WidgetState w, SharedSnapshot snapshot)
    {
        if (w.Status is not { } s)
        {
            yield return Text(snapshot.Link == SharedSnapshot.LinkState.Unconfigured ? "Open the app" : "No connection", 12, Semibold, wrap: true);
            yield break;
        }
        switch (s.State)
        {
            case JobState.Printing:
                yield return Fit(Rounded(w.MinutesLeft is int m ? Format.Duration(m) : "–", 19));
                yield return Text("left", 12, color: Theme.Secondary);
                break;
            case JobState.Preparing:
                yield return Lines(Text(s.StageText ?? "Getting ready", 12, Semibold, wrap: true), 3);
                break;
            case JobState.Paused:
                var reason = "Waiting";
                if (s.StageText is { } stage)
                {
                    var shorter = stage.Replace("Paused: ", "").Replace("Paused by ", "By ");
                    reason = shorter.Length > 0 ? char.ToUpper(shorter[0]) + shorter[1..] : shorter;
                }
                yield return Lines(Text(reason, 12, Semibold, wrap: true), 3);
                break;
            case JobState.Finished or JobState.Failed:
                if (snapshot.LastJob?.EndedAt is { } end)
                {
                    yield return Fit(Rounded(Ago(end, w.Date), 17));
                    if (snapshot.LastJob.Duration is { } d) yield return Text($"took {Format.Duration(d)}", 12, color: Theme.Secondary);
                }
                else
                {
                    yield return Rounded(s.State == JobState.Finished ? "Done" : "Stopped", 17);
                }
                break;
            default:
                var temps = new List<UIElement?>
                {
                    s.AllNozzles.Count == 1 ? TempLine(Icon.Flame, s.AllNozzles[0].Current, Palette.Nozzle, s.AllNozzles[0].IsHeating) : Text($"{s.AllNozzles.Count} nozzles",11,Semibold),
                    TempLine(Icon.Heat, s.Bed.Current, Palette.Bed, s.Bed.IsHeating),
                };
                if (s.Chamber is double c) temps.Add(TempLine(Icon.Thermometer, c, Palette.Chamber, false));
                yield return Column(2, [.. temps]).WithMargin(0, 2, 0, 0);
                break;
        }
    }

    private static FrameworkElement TempLine(Icon icon, double? value, Color tint, bool hot) =>
        Row(4, Icons.Make(icon, 9, hot ? Theme.Brush(tint) : Theme.Secondary).Sized(12), Rounded(value is double v ? Format.Temperature(v) : "—", 13));

    private static IEnumerable<UIElement> SmallFooter(WidgetState w, SharedSnapshot snapshot)
    {
        if (w.Status is { } s)
        {
            if (s.State == JobState.Idle)
            {
                // Idle: what's loaded, ready for the next job.
                var loaded = s.AllSpools.Where(sp => sp.IsLoaded).Take(5).ToList();
                if (loaded.Count > 0) yield return Row(5, [.. loaded.Select(sp => new SpoolSwatch(sp, false, 20))]).WithMargin(0, 0, 0, 4);
                yield return Text(snapshot.LastJob is { } last ? $"Last: {last.Name}" : snapshot.PrinterName, 12, color: Theme.Secondary);
            }
            else
            {
                yield return Text(s.JobName.Length == 0 ? snapshot.PrinterName : s.JobName, 12, Medium).Tip(s.JobName);
                yield return Text(Detail(w, s), 12, color: Theme.Secondary, digits: true);
            }
        }
        else
        {
            yield return Text(w.Headline, 12, Semibold);
            yield return Lines(Text(w.StateLine, 12, color: Theme.Secondary, wrap: true), 2);
        }
    }

    private static string Detail(WidgetState w, PrinterStatus s)
    {
        var layers = s.TotalLayers > 0 ? $"{s.Layer}/{s.TotalLayers}" : null;
        return s.State switch
        {
            JobState.Printing => string.Join(" · ", new[] { w.FinishText is { } f ? $"Done {f}" : null, layers }.OfType<string>()),
            JobState.Preparing => s.Nozzle.IsHeating ? $"Nozzle {(int)s.Nozzle.Current}° → {(int)s.Nozzle.Target}°" : "Starting soon",
            JobState.Paused => string.Join(" · ", new[] { layers is null ? null : $"Layer {layers}", $"{s.Progress}%" }.OfType<string>()),
            JobState.Finished => "Ready to remove" + (layers is null ? "" : $" · {layers}"),
            JobState.Failed => s.Canceled ? "Canceled" : s.Issues.FirstOrDefault()?.Message ?? "Print failed",
            _ => "",
        };
    }

    public static string Ago(DateTime utc, DateTime now)
    {
        var minutes = (int)((now - utc).TotalMinutes);
        return minutes < 1 ? "Just now" : Format.Duration(minutes) + " ago";
    }

    /// <summary>The small widget's dial: progress ring with the percentage, a check when done, the printer when idle.</summary>
    private static FrameworkElement SmallDial(WidgetState w)
    {
        var s = w.Status;
        var grid = new Grid();
        void Ring(double progress, Color tint) => grid.Children.Add(new ProgressRing(progress, tint, 6.5));
        UIElement Centre(UIElement e) { ((FrameworkElement)e).HorizontalAlignment = HorizontalAlignment.Center; ((FrameworkElement)e).VerticalAlignment = VerticalAlignment.Center; return e; }
        switch (s?.State)
        {
            case JobState.Printing or JobState.Paused:
                Ring(w.Progress, w.Tint);
                var percent = Row(0, Rounded(w.PercentText, 17, Bold), Text("%", 9, Bold, Theme.Secondary, display: true).WithMargin(0, 0, 0, 2).Aligned(vertical: VerticalAlignment.Bottom));
                percent.HorizontalAlignment = HorizontalAlignment.Center;
                grid.Children.Add(Centre(Column(-2, percent, s.State == JobState.Paused ? Icons.Make(Icon.Pause, 8, Theme.Brush(Palette.Paused)) : null)));
                break;
            case JobState.Preparing:
                Ring(s.Nozzle.Target > 0 ? Math.Min(1, s.Nozzle.Current / s.Nozzle.Target) : 0.1, Palette.Preparing);
                grid.Children.Add(Centre(Icons.Make(Icon.Flame, 18, Theme.Brush(Palette.Nozzle))));
                break;
            case JobState.Finished:
                Ring(1, Palette.Finished);
                grid.Children.Add(Centre(Icons.Make(Icon.Check, 20, Theme.Brush(Palette.Finished))));
                break;
            case JobState.Failed:
                var canceled = s.Canceled;
                Ring(w.Progress, canceled ? Theme.PrimaryColor.WithOpacity(0.6) : Palette.Failed);
                grid.Children.Add(Centre(canceled
                    ? Icons.Make(Icon.Close, 17, Theme.Secondary)
                    : Text("!", 22, Bold, Theme.Brush(Palette.Failed), display: true)));
                break;
            default:
                grid.Children.Add(new CrealityCoverView(w.Snapshot.Model, 54, 54) { Margin = new Thickness(2) });
                break;
        }
        return grid;
    }

    // MARK: - Medium

    public static UIElement MediumView(SharedSnapshot snapshot, DateTime date, bool showsTemps = true)
    {
        using var dark = Theme.Override(true);
        var w = new WidgetState(snapshot, date);
        var header = Row(4, Grow(Text(snapshot.PrinterName, 12, Semibold, Theme.Secondary)),
            w.IsLive ? Dot(w.StateColor, 6) : null,
            w.IsLive ? Text(w.StateTitle, 12, Semibold, Theme.Brush(w.StateColor)) : null, CameraButton(snapshot));
        var rows = new List<UIElement?> { header, Text(w.Headline, 15, Semibold).WithMargin(0, 3, 0, 0) };
        if (w.IsLive && w.State.IsActive())
        {
            var big = Row(1, Rounded(w.PercentText, 30), Text("%", 15, Semibold, Theme.Secondary, display: true).WithMargin(0, 0, 0, 5).Aligned(vertical: VerticalAlignment.Bottom),
                Spacer(),
                w.Status is { TotalLayers: > 0 } st ? Text($"{st.Layer}/{st.TotalLayers}", 12, Medium, Theme.Secondary, display: true, digits: true).WithMargin(0, 0, 0, 6).Aligned(vertical: VerticalAlignment.Bottom) : null);
            rows.Add(big);
            rows.Add(FilamentProgressBar(w.Progress, w.Tint, 6).WithMargin(0, 5, 0, 5));
            rows.Add(Row(4, Grow(Text(w.StateLine, 12, Medium)), w.FinishText is { } f ? Text($"Done {f}", 12, Medium, Theme.Secondary) : null));
        }
        else
        {
            rows.Add(Lines(Text(w.StateLine, 12, color: Theme.Secondary, wrap: true), 2).WithMargin(0, 2, 0, 6));
            if (w.Status is { } s) rows.Add(SpoolRow(s, 22));
        }
        var column = Column(0, [.. rows]);
        column.VerticalAlignment = VerticalAlignment.Top;
        var right = new Grid();
        right.Children.Add(column);
        if (showsTemps && w.Status is { } live && live.State.IsActive())
        {
            var temps = Temps(live);
            if (live.AllNozzles.Count != 1)
            {
                right.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
                right.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
                Grid.SetRow(temps, 1);
                temps.Margin = new Thickness(0, 4, 0, 0);
            }
            else temps.VerticalAlignment = VerticalAlignment.Bottom;
            right.Children.Add(temps);
        }
        FrameworkElement art = w.IsLive && w.State.IsActive() && w.Status is { } current
            ? new JobThumbnail(BambuBar.Services.PrinterStore.Shared.Session(snapshot.Serial),current,80,100)
            : new CrealityCoverView(snapshot.Model, 80, 100);
        return Row(12, art, Grow(right));
    }

    private static FrameworkElement CameraButton(SharedSnapshot snapshot)
    {
        var button = HeaderIcon(Icon.Video, () => BambuBar.App.CameraWindow.Open(snapshot.Serial), "View camera");
        button.IsEnabled = BambuBar.Services.PrinterStore.Shared.Session(snapshot.Serial) is not null;
        System.Windows.Automation.AutomationProperties.SetName(button,L10n.T("View camera"));
        return button;
    }

    private static FrameworkElement Temps(PrinterStatus s)
    {
        FrameworkElement Item(Icon icon, double? value, double? target, Color tint) =>
            Row(3, Icons.Make(icon, 9, target > 0 ? Theme.Brush(tint) : Theme.Secondary), Text(value is double v ? Format.Temperature(v) : "—", 12, Medium, display: true, digits: true));
        if (s.AllNozzles.Count != 1)
        {
            var entries = s.AllNozzles.Select(n => Row(3, Text(n.Label,10,Semibold),
                Text(n.Current is double c ? Format.Temperature(c) : "—",11))).Cast<FrameworkElement>().ToList();
            entries.Add(Item(Icon.Heat,s.Bed.Current,s.Bed.Target,Palette.Bed));
            var grid = TemperatureGrid(entries,70);
            return new ScrollViewer { Content=grid, MaxHeight=36, VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
        }
        return Row(12, Item(Icon.Flame, s.AllNozzles[0].Current, s.AllNozzles[0].Target, Palette.Nozzle), Item(Icon.Heat, s.Bed.Current, s.Bed.Target, Palette.Bed),
            s.Chamber is double c ? Item(Icon.Thermometer, c, 0, Palette.Chamber) : null).Aligned(HorizontalAlignment.Left);
    }

    private static FrameworkElement SpoolRow(PrinterStatus s, double size) => Row(6,
        [.. s.AllSpools.Where(sp => sp.IsLoaded || !sp.IsExternal).Take(8)
            .Select(sp => new SpoolSwatch(sp, sp.Id == s.ActiveSpoolId && s.State.IsActive(), size))]).Aligned(HorizontalAlignment.Left);

    // MARK: - Large

    public static UIElement LargeView(SharedSnapshot snapshot, DateTime date)
    {
        using var dark = Theme.Override(true);
        var w = new WidgetState(snapshot, date);
        var top = new Border { Height = 136, Child = MediumView(snapshot, date, showsTemps: false) };
        var rows = new List<UIElement?> { top };
        FrameworkElement? footer = null;
        if (w.Status is { } s)
        {
            var tiles = s.AllNozzles.Select(n => TempTile(n.Label,Icon.Flame,n.Current,n.Target,Palette.Nozzle)).ToList();
            tiles.Add(TempTile("Bed",Icon.Heat,s.Bed.Current,s.Bed.Target,Palette.Bed));
            if (s.Chamber is double chamber) tiles.Add(TempTile("Chamber",Icon.Thermometer,chamber,s.ChamberTarget,Palette.Chamber));
            else if (s.PartFan is int fan) tiles.Add(StatTile("Part fan",Icon.Fan,$"{fan}%","Part cooling",Palette.Chamber,fan>0));
            rows.Add(TemperatureGrid(tiles,90).WithMargin(0,14,0,0));
            if (s.Ams.FirstOrDefault() is { } unit)
            {
                var spools = new Flex { Orientation = Orientation.Horizontal };
                foreach (var spool in unit.Spools)
                {
                    var cell = Column(3,
                        new SpoolSwatch(spool, spool.Id == s.ActiveSpoolId && s.State.IsActive(), 34) { HorizontalAlignment = HorizontalAlignment.Center },
                        Text(spool.IsLoaded ? spool.Material : "Empty", 12, Semibold).Aligned(HorizontalAlignment.Center),
                        Text(spool.IsLoaded ? spool.AmountText : spool.Label, 12, color: Theme.Secondary).Aligned(HorizontalAlignment.Center));
                    spools.Children.Add(Grow(cell));
                }
                rows.Add(Column(9,
                    Row(4, Grow(Text(L10n.MaterialUnit(unit.Title), 12, Semibold, Theme.Secondary)),
                        unit.Humidity is int h ? TightLabel(Icon.Drop, $"{h}%", 12, Theme.Secondary) : null),
                    spools).WithMargin(0, 14, 0, 0));
            }
            footer = LargeFooter(w, s, snapshot);
        }
        else
        {
            var note = Row(8,
                Icons.Make(snapshot.Link == SharedSnapshot.LinkState.Unconfigured ? Icon.Printer : Icon.WifiOff, 13, Theme.Secondary).Aligned(vertical: VerticalAlignment.Top),
                Grow(Text(snapshot.Link == SharedSnapshot.LinkState.Unconfigured
                    ? "Open Creality Monitor, pick your printer and enter its access code. Progress, temperatures and filament show up here."
                    : "Creality Monitor shows the printer here again as soon as it's back on the network.", 12, color: Theme.Secondary, wrap: true)));
            footer = new Border { Child = note, Padding = new Thickness(12), CornerRadius = new CornerRadius(12), Background = Theme.Fill(0.07) };
        }
        if (w.Status?.AllNozzles.Count > 1)
        {
            if (footer is not null) rows.Add(footer.WithMargin(0,12,0,0));
            return new ScrollViewer { Content=Column(0,[.. rows]), VerticalScrollBarVisibility=ScrollBarVisibility.Auto, HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled };
        }
        var grid = new Grid();
        var column = Column(0, [.. rows]);
        column.VerticalAlignment = VerticalAlignment.Top;
        grid.Children.Add(column);
        if (footer is not null)
        {
            footer.VerticalAlignment = VerticalAlignment.Bottom;
            grid.Children.Add(footer);
        }
        return grid;
    }

    private static FrameworkElement? LargeFooter(WidgetState w, PrinterStatus s, SharedSnapshot snapshot)
    {
        if (s.MostSevereIssue is { } issue)
            return Row(6, Icons.Make(Icon.Warning, 12, Theme.Brush(Palette.Paused)).Aligned(vertical: VerticalAlignment.Top),
                Grow(Lines(Text(issue.Message, 12, Medium, wrap: true), 2)));
        if (snapshot.LastJob is { } last)
        {
            var ok = last.Outcome == JobOutcome.Finished;
            return Row(6, Icons.Make(ok ? Icon.CheckCircle : Icon.XCircle, 12, Theme.Brush(ok ? Palette.Finished : Palette.Failed)),
                Grow(Text($"Last: {last.Name}", 12, Medium)),
                last.EndedAt is { } end ? Text(Format.Relative(end, w.Date), 12, Medium, Theme.Secondary) : null);
        }
        return null;
    }

    private static FrameworkElement TempTile(string title, Icon icon, double? value, double? target, Color tint) => Tile(
        Row(3, Icons.Make(icon, 9, (target ?? 0) > 0 ? Theme.Brush(tint) : Theme.Secondary), Text(title, 12, Medium, Theme.Secondary)),
        Rounded(value is double v ? Format.Temperature(v) : "–", 18),
        Text(target is double t ? t > 0 ? $"{L10n.T("Target")} {(int)t}°" : "Off" : "Read only", 12, Medium, Theme.Tertiary));

    /// <summary>A tile like the temperature ones for a plain reading (fan speed on models without a chamber sensor).</summary>
    private static FrameworkElement StatTile(string title, Icon icon, string value, string detail, Color tint, bool active) => Tile(
        Row(3, Icons.Make(icon, 9, active ? Theme.Brush(tint) : Theme.Secondary), Text(title, 12, Medium, Theme.Secondary)),
        Rounded(value, 18),
        Text(detail, 12, Medium, Theme.Tertiary));

    private static FrameworkElement Tile(params UIElement[] rows) => new Border
    {
        Child = Column(2, rows), Padding = new Thickness(12, 8, 12, 8), CornerRadius = new CornerRadius(8), Background = Theme.Fill(0.07),
    };

    // MARK: - Helpers

    /// <summary>Shrinks a figure that doesn't fit, like SwiftUI's minimumScaleFactor.</summary>
    private static FrameworkElement Fit(TextBlock text) => new Viewbox
    {
        Child = text, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly, HorizontalAlignment = HorizontalAlignment.Left,
    };

    /// <summary>At most <paramref name="lines"/> lines, the last one cut with an ellipsis.</summary>
    private static TextBlock Lines(TextBlock text, int lines)
    {
        text.TextTrimming = TextTrimming.CharacterEllipsis;
        text.MaxHeight = text.FontSize * 1.34 * lines;
        return text;
    }
}
