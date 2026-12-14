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
    private static readonly Dictionary<string, string> Files = ReadCatalog();
    public static IReadOnlyDictionary<string, string> Catalog => Files;
    private static Dictionary<string, string> ReadCatalog()
    {
        using var stream = typeof(CrealityCovers).Assembly.GetManifestResourceStream("CrealityCovers.catalog.json")!;
        return JsonSerializer.Deserialize<Dictionary<string,string>>(stream)!;
    }
    private static string Normalize(string name)
    {
        name = Regex.Replace(name, @"\s+[0-9]+(?:\.[0-9]+)?\s+nozzle$", "", RegexOptions.IgnoreCase);
        if (name.StartsWith("Creality", StringComparison.OrdinalIgnoreCase)) name = name[8..];
        return string.Concat(name.Where(char.IsLetterOrDigit)).ToLowerInvariant();
    }
    public static BitmapSource? Load(string? name)
    {
        name = PrinterModel.Named(name)?.Name ?? name ?? "";
        var key = Normalize(name);
        if (Cache.TryGetValue(key, out var cached)) return cached;
        if (!Files.TryGetValue(key, out var file)) return Cache[key] = null;
        if (Cache.TryGetValue(file, out var byFile)) return Cache[key] = byFile;
        try
        {
            var image = new BitmapImage();
            image.BeginInit();
            image.UriSource = new Uri("pack://application:,,,/Resources/CrealityCovers/" + Uri.EscapeDataString(file));
            image.CacheOption = BitmapCacheOption.OnLoad;
            image.EndInit();
            image.Freeze();
            return Cache[file] = Cache[key] = image;
        }
        catch (Exception e) when (e is IOException or NotSupportedException or ArgumentException)
        { return Cache[key] = null; }
    }
    public static void Draw(DrawingContext dc, string? name, Size size)
    {
        if (size.Width <= 0 || size.Height <= 0) return;
        if (Load(name) is { } image)
        {
            var scale = Math.Min(size.Width / image.PixelWidth, size.Height / image.PixelHeight);
            var w = image.PixelWidth * scale; var h = image.PixelHeight * scale;
            dc.DrawImage(image, new Rect((size.Width-w)/2, (size.Height-h)/2, w, h));
            return;
        }
        // A neutral printer outline; never pretend a different model is the detected device.
        var unit = Math.Min(size.Width,size.Height);
        var pen = new Pen(Theme.Secondary, Math.Max(1,unit/40));
        var x = (size.Width-unit)/2; var y = (size.Height-unit)/2;
        dc.DrawRoundedRectangle(null,pen,new Rect(x+unit*.12,y+unit*.35,unit*.76,unit*.5),unit*.04,unit*.04);
        dc.DrawRectangle(null,pen,new Rect(x+unit*.28,y+unit*.1,unit*.44,unit*.25));
        dc.DrawLine(pen,new Point(x+unit*.3,y+unit*.68),new Point(x+unit*.7,y+unit*.68));
    }
}

public sealed class CrealityCoverView : FrameworkElement
{
    private readonly string? _name;
    public CrealityCoverView(string? modelName, double width, double height)
    {
        _name = modelName; Width = width; Height = height;
        VerticalAlignment = VerticalAlignment.Center; HorizontalAlignment = HorizontalAlignment.Center;
        ToolTip = L10n.T(CrealityCovers.Load(modelName) is null ? "Model image unavailable" : "Official Creality Print model image");
        RenderOptions.SetBitmapScalingMode(this, BitmapScalingMode.HighQuality);
    }
    protected override void OnRender(DrawingContext dc) => CrealityCovers.Draw(dc, _name, RenderSize);
}
