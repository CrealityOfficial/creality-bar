using System.IO;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using BambuBar.Models;

namespace BambuBar.UI;

public static class CrealityCovers
{
    private static readonly Dictionary<string, BitmapSource?> Cache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<(string File, int Bucket), BitmapSource?> ScaledCache = [];
    private static readonly Dictionary<(Brush Brush, double Thickness), Pen> FallbackPens = [];
    private static readonly Dictionary<string, string> Files = ReadCatalog();
    private static readonly Regex NozzleSuffix = new(@"\s+[0-9]+(?:\.[0-9]+)?\s+nozzle$", RegexOptions.IgnoreCase | RegexOptions.Compiled | RegexOptions.CultureInvariant);

    public static IReadOnlyDictionary<string, string> Catalog => Files;

    private static Dictionary<string, string> ReadCatalog()
    {
        using var stream = typeof(CrealityCovers).Assembly.GetManifestResourceStream("CrealityCovers.catalog.json")!;
        return JsonSerializer.Deserialize<Dictionary<string, string>>(stream)!;
    }

    private static string Normalize(string name)
    {
        name = NozzleSuffix.Replace(name, "");
        if (name.StartsWith("Creality", StringComparison.OrdinalIgnoreCase)) name = name[8..];
        return string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    }

    private static string? ResolveFile(string? name, out string key)
    {
        name = PrinterModel.Named(name)?.Name ?? name ?? "";
        key = Normalize(name);
        return Files.TryGetValue(key, out var file) ? file : null;
    }

    internal static bool HasCover(string? name) => ResolveFile(name, out _) is not null;

    public static BitmapSource? Load(string? name)
    {
        var file = ResolveFile(name, out var key);
        if (Cache.TryGetValue(key, out var cached)) return cached;
        if (file is null) return Cache[key] = null;
        if (Cache.TryGetValue(file, out var byFile)) return Cache[key] = byFile;
        var image = Decode(file, decodePixelWidth: 0);
        return Cache[file] = Cache[key] = image;
    }

    internal static BitmapSource? LoadForSize(string? name, Size size)
    {
        var file = ResolveFile(name, out _);
        if (file is null) return null;
        var px = (int)Math.Ceiling(Math.Max(size.Width, size.Height) * 2.0);
        var bucket = px <= 0 ? 0 : px <= 96 ? 96 : px <= 160 ? 160 : px <= 320 ? 320 : 0;
        if (bucket == 0) return Load(name);
        var key = (file, bucket);
        if (ScaledCache.TryGetValue(key, out var cached)) return cached;
        return ScaledCache[key] = Decode(file, bucket);
    }

    private static BitmapSource? Decode(string file, int decodePixelWidth)
    {
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/Resources/CrealityCovers/" + Uri.EscapeDataString(file));
            if (decodePixelWidth > 0) image.DecodePixelWidth = decodePixelWidth;
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException)
        {
            return null;
        }
    }

    private static Pen FallbackPen(double thickness)
    {
        var brush = Theme.Secondary;
        var rounded = Math.Round(thickness * 4) / 4;
        var key = (brush, rounded);
        if (FallbackPens.TryGetValue(key, out var cached)) return cached;
        var pen = new Pen(brush, rounded);
        pen.Freeze();
        if (FallbackPens.Count < 128) FallbackPens[key] = pen;
        return pen;
    }

    public static void Draw(DrawingContext dc, string? name, Size size) => Draw(dc, LoadForSize(name, size), size);

    internal static void Draw(DrawingContext dc, BitmapSource? image, Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        if (image is not null)
        {
            var scale = Math.Min(size.Width / image.PixelWidth, size.Height / image.PixelHeight);
            var w = image.PixelWidth * scale;
            var h = image.PixelHeight * scale;
            dc.DrawImage(image, new Rect((size.Width - w) / 2, (size.Height - h) / 2, w, h));
            return;
        }
        // A neutral printer outline; never pretend a different model is the detected device.
        var unit = Math.Min(size.Width, size.Height);
        var pen = FallbackPen(Math.Max(1, unit / 40));
        var x = (size.Width - unit) / 2;
        var y = (size.Height - unit) / 2;
        dc.DrawRoundedRectangle(null, pen, new Rect(x + unit * .12, y + unit * .35, unit * .76, unit * .5), unit * .04, unit * .04);
        dc.DrawRectangle(null, pen, new Rect(x + unit * .28, y + unit * .1, unit * .44, unit * .25));
        dc.DrawLine(pen, new Point(x + unit * .3, y + unit * .68), new Point(x + unit * .7, y + unit * .68));
    }
}

public sealed class CrealityCoverView : FrameworkElement
{
    private readonly Size _targetSize;
    private string? _name;
    private BitmapSource? _image;

    public CrealityCoverView(string? modelName, double width, double height)
    {
        _targetSize = new Size(width, height);
        Width = width;
        Height = height;
        VerticalAlignment = VerticalAlignment.Center;
        HorizontalAlignment = HorizontalAlignment.Center;
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.Linear);
        Apply(modelName, forceTooltip: true, redraw: false);
    }

    public void Update(string? modelName, bool themeChanged = false, bool l10nChanged = false)
    {
        var modelChanged = !string.Equals(_name, modelName, StringComparison.Ordinal);
        if (modelChanged || l10nChanged)
        {
            Apply(modelName, forceTooltip: true, redraw: modelChanged);
        }
        else if (themeChanged && _image is null)
        {
            InvalidateVisual();
        }
    }

    private void Apply(string? modelName, bool forceTooltip, bool redraw)
    {
        _name = modelName;
        var nextImage = CrealityCovers.LoadForSize(modelName, _targetSize);
        var imageChanged = !ReferenceEquals(_image, nextImage);
        _image = nextImage;
        if (forceTooltip || imageChanged)
            ToolTip = L10n.T(_image is null ? "Model image unavailable" : "Official Creality Print model image");
        if (redraw && imageChanged)
            InvalidateVisual();
    }

    protected override void OnRender(DrawingContext dc) => CrealityCovers.Draw(dc, _image, RenderSize);
}