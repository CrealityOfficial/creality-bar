using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Effects;
using System.Windows.Shapes;
using BambuBar.Models;
using static BambuBar.UI.Ui;

namespace BambuBar.UI;

/// <summary>A filament spool seen from the side: the colour, a hub, and a ring showing how much is left.</summary>
public sealed class SpoolSwatch : FrameworkElement
{
    private readonly Spool? _spool;
    private readonly bool _active;
    private readonly double _size;
    /// <summary>Printed on a wider hub, such as the full spool's weight.</summary>
    private readonly string? _hubText;

    public SpoolSwatch(Spool? spool, bool active = false, double size = 34, string? hubText = null)
    {
        _spool = spool;
        _active = active;
        _size = size;
        _hubText = hubText;
        Width = size;
        Height = size;
        VerticalAlignment = VerticalAlignment.Center;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var s = _size;
        var ring = Math.Max(2, s * 0.075);
        var gap = Math.Max(1.5, s * 0.06);
        var center = new Point(s / 2, s / 2);
        var ringRadius = (s - ring) / 2;
        Color? color = _spool is { IsLoaded: true } loaded ? Palette.Filament(loaded.Color) : null;

        dc.DrawEllipse(null, new Pen(Theme.Fill(0.10), ring), center, ringRadius, ringRadius);
        if (_spool?.Remain is int remain && color is not null)
        {
            var pen = new Pen(_active ? Theme.Brush(Palette.Accent) : Theme.Fill(0.55), ring) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
            DrawArc(dc, pen, center, ringRadius, Math.Clamp(remain, 0, 100) / 100.0);
        }
        else if (_active)
        {
            dc.DrawEllipse(null, new Pen(Theme.Brush(Palette.Accent), ring), center, ringRadius, ringRadius);
        }

        var inner = s / 2 - ring - gap;
        if (inner <= 0) return;
        if (color is { } c)
        {
            var colors = (_spool!.Colors ?? []).Select(Palette.Filament).OfType<Color>().ToList();
            if (colors.Count > 1)
            {
                // Multicolour filament: one wedge per colour (WPF has no angular gradient).
                for (var i = 0; i < colors.Count; i++)
                {
                    var start = i / (double)colors.Count * 2 * Math.PI - Math.PI / 2;
                    var end = (i + 1) / (double)colors.Count * 2 * Math.PI - Math.PI / 2;
                    var wedge = new StreamGeometry();
                    using (var g = wedge.Open())
                    {
                        g.BeginFigure(center, true, true);
                        g.LineTo(new Point(center.X + inner * Math.Cos(start), center.Y + inner * Math.Sin(start)), false, false);
                        g.ArcTo(new Point(center.X + inner * Math.Cos(end), center.Y + inner * Math.Sin(end)), new Size(inner, inner), 0,
                            end - start > Math.PI, SweepDirection.Clockwise, false, false);
                    }
                    dc.DrawGeometry(Theme.Brush(colors[i]), null, wedge);
                }
            }
            else
            {
                dc.DrawEllipse(Theme.Brush(c), null, center, inner, inner);
            }
            var shade = new LinearGradientBrush(
                [new GradientStop(Color.FromArgb(77, 255, 255, 255), 0), new GradientStop(Colors.Transparent, 0.5), new GradientStop(Color.FromArgb(56, 0, 0, 0), 1)],
                new Point(0, 0), new Point(1, 1));
            dc.DrawEllipse(shade, new Pen(Theme.Fill(BambuColor.Luminance(_spool.Color) > 0.85 ? 0.18 : 0.06), 0.75), center, inner, inner);
            if (_hubText is not null)
            {
                var hub = s * 0.29;
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(158, 0, 0, 0)), new Pen(new SolidColorBrush(Color.FromArgb(51, 255, 255, 255)), 0.5), center, hub, hub);
                var text = new FormattedText(_hubText, CultureInfo.CurrentUICulture, FlowDirection.LeftToRight,
                    new Typeface(Theme.DisplayFont, FontStyles.Normal, FontWeights.Bold, FontStretches.Normal), s * 0.18, Brushes.White, 1.0)
                {
                    MaxTextWidth = hub * 2 - s * 0.06, MaxLineCount = 1, Trimming = TextTrimming.None, TextAlignment = TextAlignment.Center,
                };
                // Shrink to fit, like minimumScaleFactor.
                if (text.WidthIncludingTrailingWhitespace > hub * 2 - s * 0.06) text.SetFontSize(s * 0.18 * 0.7);
                dc.DrawText(text, new Point(center.X - text.MaxTextWidth / 2, center.Y - text.Height / 2));
            }
            else
            {
                var hub = s * 0.1;
                dc.DrawEllipse(new SolidColorBrush(Color.FromArgb(140, 0, 0, 0)), new Pen(new SolidColorBrush(Color.FromArgb(46, 255, 255, 255)), 0.5), center, hub, hub);
            }
        }
        else
        {
            var dashed = new Pen(Theme.Fill(0.22), 1) { DashStyle = new DashStyle([2.5, 2.5], 0) };
            dc.DrawEllipse(null, dashed, center, inner - 0.5, inner - 0.5);
        }
    }

    /// <summary>An arc from 12 o'clock, clockwise, covering <paramref name="fraction"/> of the circle.</summary>
    public static void DrawArc(DrawingContext dc, Pen pen, Point center, double radius, double fraction)
    {
        if (fraction <= 0) return;
        if (fraction >= 0.999)
        {
            dc.DrawEllipse(null, pen, center, radius, radius);
            return;
        }
        var end = fraction * 2 * Math.PI - Math.PI / 2;
        var geometry = new StreamGeometry();
        using (var g = geometry.Open())
        {
            g.BeginFigure(new Point(center.X, center.Y - radius), false, false);
            g.ArcTo(new Point(center.X + radius * Math.Cos(end), center.Y + radius * Math.Sin(end)), new Size(radius, radius), 0,
                fraction > 0.5, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        dc.DrawGeometry(null, pen, geometry);
    }
}

/// <summary>A circular gauge for a single percentage, used by the small widget.</summary>
public sealed class ProgressRing : FrameworkElement
{
    private readonly double _progress;
    private readonly Color _tint;
    private readonly double _lineWidth;
    private readonly Brush? _track;

    public ProgressRing(double progress, Color tint, double lineWidth = 8, Brush? track = null)
    {
        _progress = Math.Clamp(progress, 0, 1);
        _tint = tint;
        _lineWidth = lineWidth;
        _track = track;
    }

    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;
        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = (size - _lineWidth) / 2;
        dc.DrawEllipse(null, new Pen(_track ?? Theme.Fill(0.10), _lineWidth), center, radius, radius);
        var gradient = new LinearGradientBrush(_tint.WithOpacity(0.55), _tint, new Point(0, 1), new Point(1, 0));
        var pen = new Pen(gradient, _lineWidth) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        SpoolSwatch.DrawArc(dc, pen, center, radius, _progress);
    }
}

/// <summary>A proportional progress track that lays out in one pass and updates in place without rebuilding.</summary>
public sealed class FilamentProgressTrack : Grid
{
    private static readonly SolidColorBrush SheenBrush = CreateSheen();

    private readonly ColumnDefinition _filled = new();
    private readonly ColumnDefinition _remaining = new();
    private readonly Border _track;
    private readonly Border _fill;
    private double _progress = -1;

    private static SolidColorBrush CreateSheen()
    {
        var brush = new SolidColorBrush(Color.FromArgb(18, 255, 255, 255));
        brush.Freeze();
        return brush;
    }

    public FilamentProgressTrack(double progress, Color tint, double height = 8)
    {
        Height = height;
        VerticalAlignment = VerticalAlignment.Center;
        ColumnDefinitions.Add(_filled);
        ColumnDefinitions.Add(_remaining);

        _track = new Border { CornerRadius = new CornerRadius(height / 2) };
        SetColumnSpan(_track, 2);
        Children.Add(_track);

        _fill = new Border
        {
            CornerRadius = new CornerRadius(height / 2),
            HorizontalAlignment = HorizontalAlignment.Stretch,
            Child = new Border
            {
                CornerRadius = new CornerRadius(height * 0.175),
                Background = SheenBrush,
                Height = height * 0.35,
                VerticalAlignment = VerticalAlignment.Top,
                Margin = new Thickness(height * 0.4, 1, height * 0.4, 0),
            },
        };
        SetColumn(_fill, 0);
        Children.Add(_fill);
        Update(progress, tint);
    }

    public void Update(double progress, Color tint)
    {
        progress = Math.Clamp(progress, 0, 1);
        var trackBrush = Theme.Fill(0.09);
        if (!ReferenceEquals(_track.Background, trackBrush)) _track.Background = trackBrush;
        var fillBrush = Theme.Brush(tint);
        if (!ReferenceEquals(_fill.Background, fillBrush)) _fill.Background = fillBrush;
        if (Math.Abs(_progress - progress) > 1e-6)
        {
            _progress = progress;
            _filled.Width = new GridLength(progress, GridUnitType.Star);
            _remaining.Width = new GridLength(Math.Max(0, 1 - progress), GridUnitType.Star);
            _fill.Visibility = progress > 0 ? Visibility.Visible : Visibility.Collapsed;
        }
    }
}

public static class Components
{
    /// <summary>A thin progress bar filled with the filament colour, with a soft glow along it.</summary>
    public static FilamentProgressTrack FilamentProgressBar(double progress, Color tint, double height = 8) =>
        new(progress, tint, height);

    /// <summary>"● Printing" capsule.</summary>
    public static FrameworkElement StatePill(JobState state, string? text = null, bool compact = false, Color? color = null)
    {
        var c = color ?? Palette.ColorFor(state);
        var content = Row(5, Dot(c, 6, glow: false), Text(text ?? state.Title(), compact ? 10.5 : 11.5, Semibold, Theme.Brush(c)));
        return new Border
        {
            Child = content,
            Padding = compact ? new Thickness(7, 3, 7, 3) : new Thickness(9, 4, 9, 4),
            CornerRadius = new CornerRadius(20),
            Background = Theme.Brush(c, 0.14),
            HorizontalAlignment = HorizontalAlignment.Left,
        };
    }

    /// <summary>A row of label/value pairs for detail sections.</summary>
    public static FrameworkElement DetailRow(string title, string value, Icon? icon = null, double size = 12)
    {
        var valueText = Text(value, size, Medium, wrap: true);
        valueText.TextAlignment = TextAlignment.Right;
        valueText.HorizontalAlignment = HorizontalAlignment.Right;
        return Row(8,
            icon is { } i ? Icons.Make(i, 11, Theme.Secondary).Sized(16) : null,
            Text(title, size, color: Theme.Secondary),
            Grow(valueText));
    }

    /// <summary>Nozzle (two on dual-nozzle models), bed, and the chamber where the model has a sensor; scaled to the
    /// model's maximum temperatures.</summary>
    public static FrameworkElement TemperatureGrid(IEnumerable<FrameworkElement> tiles, double minWidth = 144)
    {
        var grid = new AdaptiveGrid { MinColumnWidth = minWidth, Spacing = 12 };
        foreach (var tile in tiles) grid.Children.Add(tile);
        return grid;
    }
    public static FrameworkElement NozzleTile(NozzleStatus nozzle, double maxValue, bool dense = false)
    {
        var label = L10n.T(nozzle.Label);
        if (nozzle.Current is double current && nozzle.Target is double target)
            return TemperatureTile(label, Icon.Flame, new(current,target), null, Palette.Nozzle,maxValue,dense);
        return Panel(Column(6,
            Text(label,12,Medium,Theme.Secondary),
            Text(nozzle.Current is double c ? Format.Temperature(c) : "—",22,Semibold),
            Text(nozzle.Target is double t ? $"{L10n.T("Target")} {t:0}°" : L10n.T("Temperature unavailable"),12,color:Theme.Secondary)),14,11);
    }

    public static List<FrameworkElement> TemperatureTiles(PrinterStatus status, PrinterModel? model)
    {
        var tiles = new List<FrameworkElement>();
        var nozzleMax = (double)(model?.NozzleMax ?? 300);
        var dense = status.AllNozzles.Count > 4;
        foreach (var nozzle in status.AllNozzles) tiles.Add(NozzleTile(nozzle,nozzleMax,dense));
        tiles.Add(TemperatureTile("Bed", Icon.Heat, status.Bed, null, Palette.Bed, model?.BedMax ?? 110,dense));
        if (status.Chamber is double chamber)
        {
            if (model?.ChamberHeaterMax is int heater)
                tiles.Add(TemperatureTile("Chamber", Icon.Thermometer, new Temperature(chamber, status.ChamberTarget ?? 0), null, Palette.Chamber, heater,dense));
            else
                tiles.Add(TemperatureTile("Chamber", Icon.Thermometer, null, chamber, Palette.Chamber, 65,dense));
        }
        else if (model?.HasChamberSensor ?? true)
        {
            // A model with a sensor that hasn't reported yet.
            tiles.Add(TemperatureTile("Chamber", Icon.Thermometer, null, null, Palette.Chamber, 65,dense));
        }
        return tiles;
    }

    /// <summary>A temperature readout: value large, target small, a hairline gauge underneath.</summary>
    public static FrameworkElement TemperatureTile(string title, Icon icon, Temperature? temperature, double? plain, Color tint, double maxValue, bool dense = false)
    {
        var current = temperature?.Current ?? plain;
        string targetText;
        if (temperature is not { } temp) targetText = plain is null ? "No sensor" : "Read only";
        else if (temp.Target <= 0) targetText = "Off";
        else if (temp.IsAtTarget) targetText = $"At {temp.Target:0}°C";
        else targetText = temp.Current < temp.Target ? $"Heating to {temp.Target:0}°C" : $"Cooling to {temp.Target:0}°C";
        var value = Text(current is double v ? $"{Math.Round(v, MidpointRounding.AwayFromZero):0}°C" : "—", dense ? 20 : 24, Semibold, display: true, digits: true);
        var label = Row(8, Icons.Make(icon, 16, Theme.Secondary), Text(title, 12, Medium, Theme.Secondary));
        var detail = Text(targetText, 12, color: Theme.Secondary);
        var content = dense ? Column(4, Row(8, Grow(label), value), detail) : Column(8, label, value, detail);
        var tile = Panel(content, 12, dense ? 12 : 16);
        tile.ToolTip = L10n.T(title) + ": " + value.Text + " · " + L10n.T(targetText);
        return tile;
    }
    /// <summary>Part, aux, chamber and hotend fans as small bars.</summary>
    public static FrameworkElement FanTile(PrinterStatus status)
    {
        FrameworkElement Fan(string title, int? value)
        {
            var bar = new Grid { Height = 4, VerticalAlignment = VerticalAlignment.Center };
            bar.Children.Add(new Border { CornerRadius = new CornerRadius(2), Background = Theme.Fill(0.08) });
            var fill = new Border { CornerRadius = new CornerRadius(2), Background = Theme.Brush(Palette.Chamber, 0.85), HorizontalAlignment = HorizontalAlignment.Left };
            bar.Children.Add(fill);
            bar.SizeChanged += (_, e) => fill.Width = e.NewSize.Width * Math.Clamp(value ?? 0, 0, 100) / 100.0;
            var percent = Text(value is int p ? $"{p}%" : "–", 12, Medium, digits: true);
            percent.TextAlignment = TextAlignment.Right;
            return Row(6, Text(title, 12, color: Theme.Secondary).Sized(40), Grow(bar), percent.Sized(36));
        }

        var rows = new List<UIElement?>
        {
            Row(8, Icons.Make(Icon.Fan, 16, Theme.Secondary),
                Text("Fans", 12, Medium, Theme.Secondary)),
            Fan("Part", status.PartFan),
        };
        if (status.AuxFan is int aux) rows.Add(Fan("Aux", aux));
        if (status.ExhaustFan is int exhaust) rows.Add(Fan("Chamber", exhaust));
        if (status.HeatbreakFan is int hotend && (status.AuxFan is null || status.ExhaustFan is null)) rows.Add(Fan("Hotend", hotend));
        return Panel(Column(8, [.. rows]), 12, 16);
    }

    /// <summary>An icon and text in the panel's tight style (clock, "Ready to remove").</summary>
    public static FrameworkElement TightLabel(Icon icon, string text, double size, Brush? color = null, Brush? iconColor = null) =>
        Row(4, Icons.Make(icon, 10, iconColor ?? Theme.Secondary), Text(text, size, Medium, color));

    /// <summary>Relative time like "3 hr. ago", "yesterday".</summary>
    public static string RelativeTime(DateTime utc) => Format.Relative(utc);
}
