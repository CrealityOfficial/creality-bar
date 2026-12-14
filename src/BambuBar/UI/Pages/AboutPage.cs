using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media.Imaging;
using BambuBar.Services;
using static BambuBar.UI.Components;
using static BambuBar.UI.Ui;

namespace BambuBar.UI.Pages;

/// <summary>About the app: version details for bug reports, how it works, privacy and credits.</summary>
public sealed class AboutPage : ContentControl
{
    private static UpdateChecker Updates => UpdateChecker.Shared;
    private bool _copied;

    public AboutPage()
    {
        Focusable = false;
        Content = new Live(() => (Updates.State, Updates.LastChecked, _copied), Build);
    }

    public static string SystemName
    {
        get
        {
            var v = Environment.OSVersion.Version;
            var name = v.Build >= 22000 ? "Windows 11" : "Windows 10";
            return $"{name} (build {v.Build})";
        }
    }

    public static string ArchitectureName => RuntimeInformation.OSArchitecture switch
    {
        global::System.Runtime.InteropServices.Architecture.Arm64 => "ARM64",
        global::System.Runtime.InteropServices.Architecture.X86 => "x86",
        _ => "x64",
    };

    public static string Summary => $"Creality Monitor for Windows {AppInfo.Version} · {SystemName} · {ArchitectureName}";

    private string UpdateLine => Updates.State switch
    {
        UpdateChecker.CheckState.Available a => $"{a.Release.Version} is available",
        UpdateChecker.CheckState.UpToDate => "Up to date",
        UpdateChecker.CheckState.Checking => "Checking…",
        UpdateChecker.CheckState.Failed => "Couldn’t check",
        _ => Updates.LastChecked is null ? "Not checked yet" : "Up to date",
    };

    private UIElement Build()
    {
        var icon = new System.Windows.Controls.Image
        {
            Source = new BitmapImage(new Uri("pack://application:,,,/Resources/CrealityMonitor.png")), Width = 96, Height = 96,
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 20, ShadowDepth = 5, Direction = 270, Opacity = 0.25 },
        };
        var heading = new List<UIElement?>
        {
            Text("Creality Monitor", 30, Bold, display: true),
            Text($"Version {AppInfo.Version} for Windows", 12.5, color: Theme.Secondary),
            Text("Your Creality printer, one click away in the notification area.", 13, color: Theme.Tertiary),
        };
        if (Updates.Available is { } release)
        {
            var get = Push($"Get Creality Monitor {release.Version}", () => Open(release.PageUrl), accent: true);
            get.HorizontalAlignment = HorizontalAlignment.Left;
            get.Margin = new Thickness(0, 6, 0, 0);
            get.ToolTip = $"Opens the {release.Version} release on GitHub";
            heading.Add(get);
        }
        UIElement updateAction = Updates.Available is { } r
            ? Push("Download", () => Open(r.PageUrl), small: true)
            : Updates.State is UpdateChecker.CheckState.Checking ? new Spinner(12) : Push("Check Now", () => _ = Updates.Check(), small: true);

        return Column(22,
            Row(20, icon, Grow(Column(4, [.. heading]))).WithMargin(0, 0, 0, 4),
            Section("This copy",
                DetailRow("Version", AppInfo.Version),
                DetailRow("System", $"{SystemName} · {ArchitectureName}"),
                DetailRow("License", "MIT, free and open source"),
                Row(8, Text("Updates", 12, color: Theme.Secondary), Spacer(),
                    Text(UpdateLine, 12, color: Updates.Available is null ? Theme.Secondary : Theme.Brush(Palette.Accent)), updateAction),
                Row(8, Text("For bug reports", 12, color: Theme.Secondary), Spacer(), Push(_copied ? "Copied" : "Copy Version Info", Copy, small: true))),
            Section("How it works",
                Paragraph("Creality Monitor uses the Creality Print LAN WebSocket protocol (9999) and optional Moonraker status (7125). Standard LAN traffic is unencrypted; use a trusted local network. WSS certificate verification is never bypassed."),
                Paragraph("The printer streams its status about once a second. Creality Monitor shows it in the notification area, keeps a short history of your prints, and draws its desktop widgets from the same live data.")),
            Section("Privacy",
                Paragraph("No account, no cloud, no analytics. Creality Monitor talks to your printer on your network, and the access code is stored in Windows Credential Manager."),
                Paragraph("This local adaptation has no release feed. Bambu upstream downloads are not compatible upgrades for this edition.")),
            Section("Links",
                Link("Original Windows project", () => Open(AppInfo.ProjectUrl), Icon.Code, tip: AppInfo.ProjectUrl),
                Link("The original macOS app", () => Open(AppInfo.UpstreamUrl), Icon.Window, tip: AppInfo.UpstreamUrl)),
            Section("Credits",
                Paragraph("Based on Bambu Bar by rolottr and the Windows port by Precog29 (MIT). Creality adaptation retains their UI, widgets and notification design."),
                Paragraph("Creality mappings were verified against installed Creality Print resources and read-only SPARKX i8 telemetry. Unknown measurements are not fabricated. Control commands were validated against a local simulator, not executed on your printer."),
                Paragraph("The inherited interactive 3D drawings are generic visual approximations, not accurate SPARKX i8 CAD."),
                Paragraph("Bambu Lab, Bambu Studio and P2S are trademarks of Bambu Lab. Creality Monitor is an independent local adaptation, not affiliated with or endorsed by Creality or Bambu Lab.")));
    }

    private static FrameworkElement Section(string title, params UIElement[] content) =>
        Column(8, SectionLabel(title), Panel(Column(10, content), 16, 16));

    private static TextBlock Paragraph(string text) => Text(text, 12.5, color: Theme.Secondary, wrap: true);

    private void Copy()
    {
        try { Clipboard.SetText(Summary); }
        catch (COMException) { return; }  // the clipboard is busy in another app
        _copied = true;
        Live.Invalidate();
        MainTimer.After(TimeSpan.FromSeconds(2), () => { _copied = false; Live.Invalidate(); });
    }
}
