using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shell;
using BambuBar.Models;
using BambuBar.Platform;
using BambuBar.Services;
using BambuBar.UI;
using BambuBar.UI.Pages;
using static BambuBar.UI.PanelViews;
using static BambuBar.UI.Ui;

namespace BambuBar.App;

/// <summary>The main window: a sidebar of pages beside the page itself, on Mica. Closing it hides it; the app keeps
/// running in the tray.</summary>
internal sealed class MainWindow : Window
{
    private static PrinterStore Store => PrinterStore.Shared;
    private static Navigation Navigation => Navigation.Shared;
    private const string BoundsKey = "mainWindowBounds";
    private const double CaptionHeight = 30;

    private readonly OverviewPage _overview = new();
    private readonly SetupPage _setup = new();
    private readonly FilamentPageHost _filament = new();
    private readonly WidgetsPage _widgets = new();
    private readonly SettingsPage _settings = new();
    private readonly AboutPage _about = new();
    private readonly FleetPageHost _fleet = new();
    private readonly ScrollViewer _scroller;
    private readonly Live? _caption;
    private readonly Border _layer = new() { CornerRadius = new CornerRadius(8, 0, 0, 0), BorderThickness = new Thickness(1, 1, 0, 0) };
    private readonly Border _wash = new() { CornerRadius = new CornerRadius(8, 0, 0, 0) };
    private readonly Border _corner = new() { CornerRadius = new CornerRadius(8, 0, 0, 0) };
    private AppSection _shownSection;
    private bool? _darkCaption;
    private JobState? _washState;
    private int _washVersion;

    public bool Quitting { get; set; }

    public MainWindow()
    {
        Title = "Creality Monitor";
        Width = 980;
        Height = 700;
        MinWidth = 820;
        MinHeight = 600;
        WindowStartupLocation = WindowStartupLocation.CenterScreen;
        Icon = System.Windows.Media.Imaging.BitmapFrame.Create(new Uri("pack://application:,,,/Resources/CrealityMonitor.ico"));
        LoadBounds();

        var page = new Live(() => (PageFor(Navigation.Section, Navigation.AddingPrinter), Theme.Version), () =>
        {
            var shown = PageFor(Navigation.Section, Navigation.AddingPrinter);
            if (_shownSection != Navigation.Section) _scroller?.ScrollToTop();
            _shownSection = Navigation.Section;
            return Reuse.Place(shown);
        });
        var centered = new Border { MaxWidth = 1440, Padding = new Thickness(24), Child = page };
        _scroller = new ScrollViewer
        {
            Content = centered,
            VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
            HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled,
            Focusable = false,
            PanningMode = PanningMode.VerticalOnly,
        };
        var detail = new Grid();
        detail.Children.Add(_layer);
        detail.Children.Add(_wash);
        detail.Children.Add(_corner);
        detail.Children.Add(_scroller);
        detail.Children.Add(new Live(() => (UpdateChecker.Shared.Offered, Theme.Version), UpdateOffer));

        var root = new Grid();
        root.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(208) });
        root.ColumnDefinitions.Add(new ColumnDefinition());
        var sidebar = new Live(SidebarKey, Sidebar, deferWhileCaptured: true);
        Grid.SetColumn(sidebar, 0);
        Grid.SetColumn(detail, 1);
        root.Children.Add(sidebar);
        root.Children.Add(detail);
        if (Native.IsWindows11)
        {
            Content = root;
        }
        else
        {
            // Keep Windows' caption hit testing and resize borders; draw the caption in the same surface as the page.
            const double resizeBorder = 6;
            WindowChrome.SetWindowChrome(this, new WindowChrome
            {
                CaptionHeight = CaptionHeight - resizeBorder,
                ResizeBorderThickness = new Thickness(resizeBorder),
                GlassFrameThickness = new Thickness(0),
                CornerRadius = new CornerRadius(0),
                UseAeroCaptionButtons = false,
            });
            _caption = new Live(() => (WindowState, SystemParameters.HighContrast), BuildCaption);
            DockPanel.SetDock(_caption, Dock.Top);
            Content = new DockPanel { Children = { _caption, root } };
            StateChanged += (_, _) => _caption.Update();
        }

        SourceInitialized += (_, _) =>
        {
            if (Native.IsWindows11) Backdrop.Apply(this, Backdrop.Kind.Mica);
            ApplyTheme();
        };
        Theme.Changed += ApplyTheme;
        SystemParameters.StaticPropertyChanged += OnSystemParametersChanged;
        Closed += (_, _) =>
        {
            Theme.Changed -= ApplyTheme;
            SystemParameters.StaticPropertyChanged -= OnSystemParametersChanged;
            Store.Changed -= UpdateWash;
        };
        Store.Changed += UpdateWash;
        PreviewKeyDown += OnKey;
        Activated += (_, _) => LoginItem.Shared.Refresh();
    }

    public void ShowAndActivate()
    {
        if (!IsVisible) Show();
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        // Windows only lets the foreground app take focus; Topmost for a moment brings the window up from the tray.
        Topmost = true;
        Topmost = false;
        Focus();
        Live.Invalidate();
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        SaveBounds();
        if (!Quitting)
        {
            e.Cancel = true;
            Hide();
        }
        base.OnClosing(e);
    }

    private UIElement PageFor(AppSection section, bool adding) => section switch
    {
        AppSection.Fleet => Store.HasMultiplePrinters ? _fleet : Store.IsConfigured ? _overview : _setup,
        AppSection.Overview => Store.IsConfigured && !adding ? _overview : _setup,
        AppSection.Filament => _filament,
        AppSection.Widgets => _widgets,
        AppSection.Settings => _settings,
        _ => _about,
    };

    // MARK: - Sidebar

    private static object SidebarKey() => (Navigation.Section, Store.HasMultiplePrinters, Store.Current?.Id, Store.Current?.Config.Name,
        Store.Current?.ShortState, Store.Current?.IsOnline, Store.Status?.State, Store.Status?.Progress, Store.LinkSummary, Store.Phase);

    private UIElement Sidebar()
    {
        var items = new List<UIElement?> { Row(10, new System.Windows.Controls.Image { Source = new System.Windows.Media.Imaging.BitmapImage(new Uri("pack://application:,,,/Resources/CrealityMonitor.png")), Width = 34, Height = 34 }, Column(2, Text("CREALITY",14,Bold), Text("MONITOR",10,Semibold,Theme.Secondary))).WithMargin(12,8,8,24) };
        if (Store.HasMultiplePrinters) items.Add(SidebarPicker().WithMargin(0, 0, 0, 6));
        foreach (var section in AppSections.All)
        {
            if (section == AppSection.Fleet && !Store.HasMultiplePrinters) continue;
            items.Add(SidebarRow(section));
        }
        var list = Column(2, [.. items]);
        list.VerticalAlignment = VerticalAlignment.Top;
        var grid = new Grid { Margin = new Thickness(12, 12, 12, 0) };
        grid.Children.Add(list);
        if (!Store.HasMultiplePrinters)
        {
            var footer = SidebarFooter();
            footer.VerticalAlignment = VerticalAlignment.Bottom;
            grid.Children.Add(footer);
        }
        return grid;
    }

    private static FrameworkElement SidebarRow(AppSection section)
    {
        var selected = Navigation.Section == section;
        var accent = Theme.Brush(Palette.Accent);
        var indicator = new Border
        {
            Width = 3, Height = 16, CornerRadius = new CornerRadius(1.5), Background = accent,
            Visibility = selected ? Visibility.Visible : Visibility.Hidden, VerticalAlignment = VerticalAlignment.Center,
        };
        var content = Row(12, indicator, Icons.Make(section.Icon(), 16, selected ? accent : Theme.Primary).Sized(18), Text(section.Title(), 13, selected ? Semibold : FontWeights.Normal));
        var body = new Border { Child = content, CornerRadius = new CornerRadius(8), MinHeight=36, Padding = new Thickness(0, 8, 8, 8) };
        return Button(body, () => Navigation.Section = section, t =>
        {
            body.Background = selected ? Theme.Brush(Theme.AccentColor,t.IsMouseOver ? 0.14 : 0.09) : t.IsPressed ? Theme.Fill(0.05) : t.IsMouseOver ? Theme.Fill(0.04) : Brushes.Transparent;
        });
    }

    /// <summary>The selector at the top of the sidebar: the drawn printer, its name and state.</summary>
    private static FrameworkElement SidebarPicker()
    {
        if (Store.Current is not { } current) return new Border();
        var content = Row(10,
            new CrealityCoverView(current.Config.ModelName, 26, 31),
            Grow(Column(1, Text(current.Config.Name, 12.5, Semibold),
                Row(4, SessionDot(current), Text(current.ShortState, 10.5, color: Theme.Secondary)).Aligned(HorizontalAlignment.Left))),
            Icons.Make(UI.Icon.ChevronDown, 10, Theme.Secondary));
        var body = new Border { Child = content, Padding = new Thickness(10, 8, 10, 8), CornerRadius = new CornerRadius(10) };
        Tap? picker = null;
        picker = Button(body, () => ShowPrinterMenu(picker!, id =>
        {
            Store.Select(id);
            if (Navigation.AddingPrinter || Navigation.Section == AppSection.Fleet)
                Navigation.Section = AppSection.Overview;
        }), t => body.Background = Theme.Fill(t.IsMouseOver ? 0.09 : 0.06), "Choose a printer");
        return picker;
    }

    /// <summary>Printer name and live state, always visible under the sidebar.</summary>
    private static FrameworkElement SidebarFooter()
    {
        var line = Store.Current?.ShortState ?? "Set up to begin";
        return Row(10,
            new CrealityCoverView(Store.Config?.ModelName, 26, 31),
            Grow(Column(1, Text(Store.IsConfigured ? Store.PrinterName : "No printer", 12, Semibold), Text(line, 10.5, color: Theme.Secondary))))
            .WithMargin(4, 12, 4, 12);
    }

    // MARK: - Update offer

    /// <summary>A newer release, offered once in the window's corner (Later hides it until the next launch).</summary>
    private static UIElement? UpdateOffer()
    {
        var updates = UpdateChecker.Shared;
        if (updates.Offered is not { } release) return null;
        var buttons = Row(8, Spacer(),
            Push("Skip This Version", () => updates.Skip(release)),
            Push("Later", updates.DismissOffer),
            Push("Download", () => { Open(release.PageUrl); updates.DismissOffer(); }, accent: true));
        var card = new Border
        {
            Width = 380, Padding = new Thickness(16), CornerRadius = new CornerRadius(16),
            Background = Theme.Brush(Theme.FlyoutColor), BorderBrush = Theme.Fill(0.1), BorderThickness = new Thickness(1),
            Effect = new System.Windows.Media.Effects.DropShadowEffect { BlurRadius = 40, ShadowDepth = 8, Direction = 270, Opacity = 0.3 },
            HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Bottom, Margin = new Thickness(22),
            Child = Column(12,
                Row(12, Icons.Make(UI.Icon.Download, 26, Theme.Brush(Palette.Accent)).Aligned(vertical: VerticalAlignment.Top),
                    Grow(Column(3, Text($"Creality Monitor {release.Version} is available", 13.5, Semibold),
                        Text($"You have {updates.CurrentVersion}. Download the new CrealityMonitor.exe from GitHub and replace this one; your printers and settings stay.", 12, color: Theme.Secondary, wrap: true)))),
                buttons),
        };
        // Slides in from the right.
        var slide = new TranslateTransform(40, 0);
        card.RenderTransform = slide;
        card.Opacity = 0;
        card.Loaded += (_, _) =>
        {
            var ease = new BackEase { Amplitude = 0.3, EasingMode = EasingMode.EaseOut };
            slide.BeginAnimation(TranslateTransform.XProperty, new DoubleAnimation(0, TimeSpan.FromMilliseconds(450)) { EasingFunction = ease });
            card.BeginAnimation(OpacityProperty, new DoubleAnimation(1, TimeSpan.FromMilliseconds(300)));
        };
        return card;
    }

    // MARK: - Look

    private void ApplyTheme()
    {
        ApplyCaptionTheme();
        Background = Theme.Brush(Theme.WindowColor);
        // The page sits on a slightly lighter layer than the sidebar, as in Windows 11's own apps.
        _layer.Background = Theme.Brush(Theme.WindowColor);
        _layer.BorderBrush = Theme.Fill(Theme.Dark ? 0.08 : 0.06);
        UpdateWash();
    }

    private FrameworkElement BuildCaption()
    {
        var highContrast = SystemParameters.HighContrast;
        var background = highContrast ? SystemColors.WindowBrush : Theme.Dark ? Brushes.Black : Brushes.White;
        var foreground = highContrast ? SystemColors.WindowTextBrush : Theme.Dark ? Brushes.White : Brushes.Black;
        var title = Text(Title, 12, color: foreground);
        title.VerticalAlignment = VerticalAlignment.Center;
        title.Margin = new Thickness(6, 0, 0, 0);
        var captionSource = (Icon as System.Windows.Media.Imaging.BitmapFrame)?.Decoder?.Frames
            .OrderBy(f => Math.Abs(f.PixelWidth - 32))
            .FirstOrDefault() ?? Icon;
        var icon = new Image { Source = captionSource, Width = 16, Height = 16, Margin = new Thickness(8, 0, 0, 0) };
        RenderOptions.SetBitmapScalingMode(icon, BitmapScalingMode.HighQuality);
        var maximized = WindowState == WindowState.Maximized;
        var buttons = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Children =
            {
                CaptionButton("\uE921", "Minimize", () => SystemCommands.MinimizeWindow(this)),
                CaptionButton(maximized ? "\uE923" : "\uE922", maximized ? "Restore" : "Maximize", () =>
                {
                    if (WindowState == WindowState.Maximized) SystemCommands.RestoreWindow(this);
                    else SystemCommands.MaximizeWindow(this);
                }),
                CaptionButton("\uE8BB", "Close", () => SystemCommands.CloseWindow(this)),
            },
        };
        DockPanel.SetDock(buttons, Dock.Right);
        DockPanel.SetDock(icon, Dock.Left);
        return new DockPanel
        {
            Name = "ThemedCaption", Height = CaptionHeight, Background = background,
            Children = { buttons, icon, title },
        };

        Tap CaptionButton(string glyph, string label, Action action)
        {
            var symbol = new TextBlock
            {
                Text = glyph, FontFamily = Theme.IconFont, FontSize = 10, Foreground = foreground,
                HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            };
            var hitArea = new Border { Child = symbol, Width = 46, Background = Brushes.Transparent };
            var button = Button(hitArea, action, tap =>
            {
                var highlighted = tap.IsMouseOver || tap.IsPressed;
                hitArea.Background = highContrast && highlighted ? SystemColors.HighlightBrush
                    : Theme.Brush(Theme.Dark ? Colors.White : Colors.Black, tap.IsPressed ? .18 : highlighted ? .10 : 0);
                symbol.Foreground = highContrast && highlighted ? SystemColors.HighlightTextBrush : foreground;
            }, label);
            button.Cursor = Cursors.Arrow;
            button.IsTabStop = false;
            System.Windows.Automation.AutomationProperties.SetName(button, L10n.T(label));
            WindowChrome.SetIsHitTestVisibleInChrome(button, true);
            return button;
        }
    }

    private void OnSystemParametersChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName != nameof(SystemParameters.HighContrast)) return;
        _caption?.Update();
        ApplyCaptionTheme();
    }

    private void ApplyCaptionTheme()
    {
        if (!Native.IsWindows11) return;
        var hwnd = new WindowInteropHelper(this).Handle;
        var dark = Theme.Dark && !SystemParameters.HighContrast;
        if (hwnd == IntPtr.Zero || _darkCaption == dark) return;
        Backdrop.SetCaptionTheme(hwnd, dark);
        _darkCaption = dark;
    }

    /// <summary>A faint wash in the colour of the current state behind every page.</summary>
    private void UpdateWash()
    {
        var state = Store.Status?.State;
        if (state == _washState && _wash.Background is not null && _washVersion == Theme.Version) return;
        _washState = state;
        _washVersion = Theme.Version;
        _wash.Background = PageKit.PageWash(Store.Status, top: true);
        _corner.Background = PageKit.PageWash(Store.Status, top: false);
    }

    private void OnKey(object sender, KeyEventArgs e)
    {
        if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) return;
        var sections = AppSections.All.Where(s => s != AppSection.Fleet).ToList();
        var digit = e.Key is >= Key.D0 and <= Key.D9 ? e.Key - Key.D0 : e.Key is >= Key.NumPad0 and <= Key.NumPad9 ? e.Key - Key.NumPad0 : -1;
        if (digit == 0 && Store.HasMultiplePrinters) Navigation.Section = AppSection.Fleet;
        else if (digit >= 1 && digit <= sections.Count) Navigation.Section = sections[digit - 1];
        else if (e.Key == Key.R) Store.Refresh();
        else if (e.Key == Key.L && Store.IsOnline && Store.Status?.ChamberLightOn is not null) Store.ToggleLight();
        else if (e.Key == Key.OemComma) Navigation.Section = AppSection.Settings;
        else if (e.Key == Key.W) Close();
        else return;
        e.Handled = true;
    }

    // MARK: - Size and place

    private sealed record Bounds(double Left, double Top, double Width, double Height, bool Maximized);

    private void LoadBounds()
    {
        if (SettingsStore.Shared.Get<Bounds>(BoundsKey) is not { } b) return;
        // Only where it's still on a screen.
        var screen = new Rect(SystemParameters.VirtualScreenLeft, SystemParameters.VirtualScreenTop, SystemParameters.VirtualScreenWidth, SystemParameters.VirtualScreenHeight);
        if (!screen.IntersectsWith(new Rect(b.Left + 40, b.Top + 10, Math.Max(1, b.Width - 80), 40))) return;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = b.Left;
        Top = b.Top;
        Width = Math.Max(MinWidth, b.Width);
        Height = Math.Max(MinHeight, b.Height);
        if (b.Maximized) WindowState = WindowState.Maximized;
    }

    private void SaveBounds()
    {
        var r = WindowState == WindowState.Normal ? new Rect(Left, Top, Width, Height) : RestoreBounds;
        if (r.IsEmpty) return;
        SettingsStore.Shared.SetObject(BoundsKey, new Bounds(r.Left, r.Top, r.Width, r.Height, WindowState == WindowState.Maximized));
    }
}

/// <summary>Pages that are a plain build from state, hosted so they stay put across visits.</summary>
internal sealed class FleetPageHost : ContentControl
{
    public FleetPageHost() { Focusable = false; Content = new FleetPageView(); }
}

internal sealed class FilamentPageHost : ContentControl
{
    public FilamentPageHost() { Focusable = false; Content = new Live(FilamentPage.Key, FilamentPage.Build); }
}
