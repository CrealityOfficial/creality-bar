using System.Windows;
using System.Windows.Media;
using BambuBar.Models;
using BambuBar.Services;
using Microsoft.Win32;

namespace BambuBar.UI;

public sealed record ColorTheme(string Id,string Name,string Description,string First,string Second,string Third,
    string Background,string Surface,string Text,string Accent,string Highlight,string Detail,bool IsDark=false);

public static class Theme
{
    public static readonly IReadOnlyList<ColorTheme> Themes =
    [
        new("solar","Solar Atelier","Confident cobalt, a sunlit highlight and vermilion details.","#FCE61E","#0824A8","#E8340C","#F5F6F8","#FFFFFF","#20242B","#0824A8","#FCE61E","#E8340C"),
        new("parchment","Paper & Matcha","Warm paper, editorial black and a fresh matcha accent.","#E7DBB8","#121212","#A4CE46","#F6F5F2","#FCFCFA","#21211F","#A4CE46","#E7DBB8","#121212"),
        new("mist","Blue Hour","Quiet blue, crisp white and precise orange highlights.","#2E4980","#FFFFFF","#F3693A","#F4F5F7","#FFFFFF","#20242B","#2E4980","#F3693A","#FFFFFF"),
        new("signal","Carbon Signal","Cool paper, carbon typography and a clear red accent.","#EAEAEA","#111111","#D53740","#F3F3F3","#FFFFFF","#202020","#D53740","#111111","#EAEAEA"),
        new("botanical","Botanical Pop","Fresh green with restrained lemon and pink highlights.","#43991B","#FEEE01","#FD6ECB","#F4F5F2","#FCFDFC","#222620","#43991B","#FEEE01","#FD6ECB"),
        new("midnight","Midnight Violet","A deep black canvas, silver typography and electric violet.","#0E0E16","#E7E7E7","#715CB2","#0E0E16","#19191F","#E7E7E7","#715CB2","#E7E7E7","#715CB2",true),
        new("sunset","Sunset Studio","Warm orange, lilac structure and soft blossom surfaces.","#F29B05","#7A5CE6","#F2B6C6","#F6F4F4","#FDFCFD","#29252B","#7A5CE6","#F29B05","#F2B6C6")
    ];
    private static string? _selected;
    private static ColorTheme _current = Themes[2];
    private static readonly Dictionary<string, Color> HexCache = new(StringComparer.OrdinalIgnoreCase);
    private static readonly Dictionary<(Color Color, Color Surface, Color Primary, bool Dark), Color> InkCache = [];
    [ThreadStatic] private static bool? _override;
    public static int Version { get; private set; }
    public static event Action? Changed;
    public static bool TaskbarDark { get; private set; } = true;
    public static ColorTheme Current => _current;
    public static bool Dark => _override ?? Current.IsDark;
    public static bool? CurrentOverride => _override;
    static Theme() => Read();
    public static void Read()
    {
        using var key=Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        var taskbarDark=key?.GetValue("SystemUsesLightTheme") is int value ? value==0 : true;
        var requested=AppArguments.Current.Value("--theme") ?? SettingsStore.Shared.GetString("colorTheme") ?? "mist";
        var theme=Themes.FirstOrDefault(t=>t.Id==requested) ?? Themes[2];
        var selected=theme.Id;
        if(_selected==selected && TaskbarDark==taskbarDark && Version>0)return;
        _selected=selected;_current=theme;TaskbarDark=taskbarDark;Version++;Changed?.Invoke();
    }
    public static void Select(string id)
    {
        var theme=Themes.FirstOrDefault(t=>t.Id==id);
        if(theme is null)return;
        SettingsStore.Shared.Set("colorTheme",id);
        if (_selected == id) return;
        _selected = id;
        _current = theme;
        Version++;
        Changed?.Invoke();
    }
    public static IDisposable Override(bool? dark)
    {
        var previous=_override;_override=dark;return new Restore(()=>_override=previous);
    }
    private sealed class Restore(Action action):IDisposable { public void Dispose()=>action(); }
    public static Color Hex(string hex)
    {
        if (HexCache.TryGetValue(hex, out var hit)) return hit;
        var color = (Color)ColorConverter.ConvertFromString(hex);
        if (HexCache.Count < 512) HexCache[hex] = color;
        return color;
    }
    public static Color Mix(Color a,Color b,double amount)=>Color.FromRgb(
        (byte)Math.Round(a.R+(b.R-a.R)*amount),(byte)Math.Round(a.G+(b.G-a.G)*amount),(byte)Math.Round(a.B+(b.B-a.B)*amount));
    public static Color AccentColor=>Hex(Current.Accent);
    public static Color HighlightColor=>Hex(Current.Highlight);
    public static Color DetailColor=>Hex(Current.Detail);
    public static Color WindowColor=>Dark&&!Current.IsDark ? Hex("#111318") : Hex(Current.Background);
    public static Color SurfaceColor=>Dark&&!Current.IsDark ? Hex("#1C1F25") : Hex(Current.Surface);
    public static Color PrimaryColor=>Dark&&!Current.IsDark ? Hex("#F0F2F7") : Hex(Current.Text);
    public static Color FlyoutColor=>SurfaceColor;
    public static Brush Surface=>Brush(SurfaceColor);
    public static Brush Primary=>Brush(PrimaryColor);
    public static Brush Secondary=>Brush(Mix(PrimaryColor,SurfaceColor,0.28));
    public static Brush Tertiary=>Brush(Mix(PrimaryColor,SurfaceColor,0.40));
    public static Brush Hairline=>Brush(Mix(PrimaryColor,SurfaceColor,Dark?0.84:0.90));
    public static Brush Fill(double opacity)=>Brush(PrimaryColor,opacity);
    public static Brush HeroBackground=>Surface;
    public static Brush OnColor(Color background)=>Brush(Contrast(Hex("#FFFFFF"),background)>Contrast(Hex("#111111"),background)?Hex("#FFFFFF"):Hex("#111111"));
    public static double Luminance(Color c)
    {
        double Linear(byte b){var x=b/255.0;return x<=0.04045?x/12.92:Math.Pow((x+0.055)/1.055,2.4);}
        return .2126*Linear(c.R)+.7152*Linear(c.G)+.0722*Linear(c.B);
    }
    public static double Contrast(Color a,Color b){var x=Luminance(a);var y=Luminance(b);return (Math.Max(x,y)+.05)/(Math.Min(x,y)+.05);}
    public static Color Ink(Color color)
    {
        var surface=SurfaceColor;
        var primary=PrimaryColor;
        var dark=Dark;
        var key=(color,surface,primary,dark);
        if(InkCache.TryGetValue(key,out var hit))return hit;
        var resolved=primary;
        if(Contrast(color,surface)>=4.5)resolved=color;
        else
        {
            var destination=dark?Hex("#FFFFFF"):Hex("#10121A");
            for(var i=1;i<=20;i++){var candidate=Mix(color,destination,i/20.0);if(Contrast(candidate,surface)>=4.5){resolved=candidate;break;}}
        }
        if(InkCache.Count<512)InkCache[key]=resolved;
        return resolved;
    }
    public static readonly FontFamily UiFont=new("Segoe UI Variable Text, Microsoft YaHei UI, Segoe UI");
    public static readonly FontFamily DisplayFont=new("Segoe UI Variable Display, Microsoft YaHei UI, Segoe UI");
    public static readonly FontFamily MonoFont=new("Cascadia Mono, Consolas");
    public static readonly FontFamily IconFont=new("Segoe Fluent Icons, Segoe MDL2 Assets");
    private static readonly Dictionary<(Color,double),SolidColorBrush> Brushes=[];
    public static SolidColorBrush Brush(Color color,double opacity=1)
    {
        if(Brushes.TryGetValue((color,opacity),out var hit))return hit;
        var brush=new SolidColorBrush(Color.FromArgb((byte)Math.Round(color.A*Math.Clamp(opacity,0,1)),color.R,color.G,color.B));
        brush.Freeze();if(Brushes.Count<4096)Brushes[(color,opacity)]=brush;return brush;
    }
    public static Color WithOpacity(this Color color,double opacity)=>Color.FromArgb((byte)Math.Round(color.A*Math.Clamp(opacity,0,1)),color.R,color.G,color.B);
}

public static class Palette
{
    public static Color Accent=>Theme.Ink(Theme.AccentColor);
    public static Color AccentDeep=>Theme.AccentColor;
    public static Color Printing=>Theme.Ink(Theme.Hex("#26704D"));
    public static Color Preparing=>Theme.Ink(Theme.Hex("#477FC2"));
    public static Color Paused=>Theme.Ink(Theme.Hex("#B9790A"));
    public static Color Failed=>Theme.Ink(Theme.Hex("#D53740"));
    public static Color Finished=>Theme.Ink(Theme.Hex("#26844C"));
    public static Color IdleGray=>Theme.Mix(Theme.PrimaryColor,Theme.SurfaceColor,0.38);
    public static Color Nozzle=>Theme.Ink(Theme.Hex("#C25730"));
    public static Color Bed=>Theme.Ink(Theme.Hex("#A57918"));
    public static Color Chamber=>Theme.Ink(Theme.Hex("#5476AB"));
    public static Color Yellow=>Theme.Ink(Theme.Hex("#BC9300"));
    public static Color ColorFor(JobState state)=>state switch
    {
        JobState.Idle=>IdleGray, JobState.Preparing=>Preparing, JobState.Printing=>Printing,
        JobState.Pausing or JobState.Stopping or JobState.Restoring=>Preparing,
        JobState.Paused=>Paused,JobState.Finished=>Finished,_=>Failed
    };
    public static Color ColorFor(PrinterStatus status)=>status.State==JobState.Failed&&status.Canceled?ColorFor(JobState.Idle):ColorFor(status.State);
    public static Color? Filament(string? hex)=>BambuColor.Parse(hex) is {} c?Color.FromArgb(c.A,c.R,c.G,c.B):null;
}
