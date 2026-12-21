using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using BambuBar.Models;
using BambuBar.Platform;
using BambuBar.Services;
using BambuBar.UI;
using BambuBar.UI.Pages;
using BambuBar.UI.Widgets;

namespace BambuBar.App;

/// <summary>
/// <c>--snapshot &lt;dir&gt;</c> (with <c>--demo</c>): renders the tray panel, the widgets, every page of the window and
/// the tray icon's states to PNG files, then quits. Used for README images and for checking the UI on machines nobody
/// is looking at (CI). Add <c>--dark</c> or <c>--light</c> for either look.
/// </summary>
internal static class Snapshots
{
    private const double Scale = 2;

    private static void ValidateV2(string dir)
    {
        var originalArgs = AppArguments.Current;
        var originalLanguage = SettingsStore.Shared.GetString("language");
        var checks = new List<string>();
        void Check(bool ok, string name) { if (!ok) throw new InvalidOperationException(name); checks.Add(name); }
        try
        {
            AppArguments.Current = new AppArguments([]);
            L10n.SetLanguage("en");
            var live = new Live(() => 1, () => Ui.Text("Settings"));
            Check(((TextBlock)live.Content).Text == "Settings", "English UI");
            L10n.SetLanguage("zh"); live.Update();
            Check(((TextBlock)live.Content).Text == "设置", "Live language switch updates existing UI");
            Check(L10n.T(new NozzleStatus(0,"extruder",200,220).Label) == "喷嘴1" && L10n.T(new NozzleStatus(3,"extruder3",200,220).Label) == "喷嘴4", "One-based Chinese nozzle labels");
            Check(L10n.T("Pause") == "暂停" && L10n.T("Stop") == "停止", "Chinese print controls");
            Check(L10n.T("Updated 12s ago") == "12 秒前更新", "Chinese dynamic refresh label");
            string[] labels = ["空闲", "正在打印", "打印完成", "打印失败", "打印终止", "打印已暂停", "暂停中", "停止中", "恢复中", "正在打印"];
            for (int code = 0; code < labels.Length; code++)
            {
                var status = Protocol.CrealityReportParser.Parse(new() { ["state"] = code, ["printProgress"] = 64 });
                var expected = labels[code] + (code is 1 or >= 5 ? " · 64%" : "");
                Check(L10n.T(status.ShortState) == expected, $"Chinese printer selector state {code}");
                Check(L10n.T($"2 {status.StateTitle}") == $"2 台{labels[code]}", $"Chinese fleet summary state {code}");
            }
            Check(L10n.T("Offline") == "离线", "Chinese offline state");
            Check(Ui.Rich("**Right-click** a widget to change its size or keep it above other windows. Add more printers later and each widget can show a different one.").Inlines.OfType<System.Windows.Documents.Run>().Any(r => r.Text.Contains("右键")), "Chinese rich text");
            foreach (var key in CrealityCovers.Catalog.Keys)
                Check(CrealityCovers.Load(key) is { PixelWidth: > 0, PixelHeight: > 0 }, "Official cover: " + key);
            Check(ReferenceEquals(CrealityCovers.Load("K1 Max"), CrealityCovers.Load("Creality_K1_Max")), "Official profile ID aliases");
            Check(ReferenceEquals(CrealityCovers.Load("SPARKX i8"), CrealityCovers.Load("F030")), "F030 maps to SPARKX i8");
            Check(ReferenceEquals(CrealityCovers.Load("K3"), CrealityCovers.Load("F039")), "F039 maps to official K3 cover");
            Check(CrealityCovers.Load("Unknown model") is null, "Unknown model does not borrow another model image");
            var idleHero = PanelViews.JobHero(new PrinterStatus { State = JobState.Idle }, compact: false);
            Check(idleHero is Border { Child: Flex row } && row.Children.OfType<CrealityCoverView>().Any(),
                "Idle hero shows a Creality cover");
            File.WriteAllText(Path.Combine(dir,"v2-ui-checks.json"), System.Text.Json.JsonSerializer.Serialize(new { passed = checks.Count, checks }, JsonOptions.Indented));
        }
        finally
        {
            SettingsStore.Shared.Set("language", originalLanguage);
            AppArguments.Current = originalArgs;
            Live.Invalidate(force:true);
        }
    }

    private static async Task ValidateNozzleLayouts(string dir)
    {
        var checks = new List<string>();
        foreach (var count in new[] {1,2,4,6,12})
        {
            var status = SamplePrinter.Status();
            status.Nozzles = Enumerable.Range(0,count).Select(i => new NozzleStatus(i,i==0?"extruder":"extruder"+i,200+i,i==0?220:140)).ToValueList();
            var tiles = Components.TemperatureTiles(status,null);
            if (tiles.Count != count+2) throw new InvalidOperationException("Nozzle tiles truncated");
            var grid = Components.TemperatureGrid(tiles);
            grid.Width = 650;
            await Render(Card(grid,Theme.WindowColor),Path.Combine(dir,$"temperature-{count}-heads.png"));
            var positions = tiles.Select(t => t.TranslatePoint(new Point(),grid)).ToArray();
            if (count>=4 && positions.Last().Y<=positions.First().Y) throw new InvalidOperationException("Temperature grid did not wrap");
            checks.Add($"{count} nozzle tiles with bed and chamber, wrapped at 650px");
            var compact = Components.TemperatureGrid(Components.TemperatureTiles(status,null),100); compact.Width=348;
            await Render(Card(compact,Theme.WindowColor),Path.Combine(dir,$"temperature-{count}-heads-compact.png"));
            var snapshot = new SharedSnapshot { Model="F039", PrinterName=$"K3 / {count} head layout test", Link=SharedSnapshot.LinkState.Online, Status=status };
            await Render(WidgetViews.Framed(WidgetSize.Large,snapshot,DateTime.UtcNow,shadow:false),Path.Combine(dir,$"widget-{count}-heads.png"));
            await Render(WidgetViews.Framed(WidgetSize.Medium,snapshot,DateTime.UtcNow,shadow:false),Path.Combine(dir,$"widget-medium-{count}-heads.png"));
            checks.Add($"{count} nozzle compact and desktop layouts rendered");
        }
        File.WriteAllText(Path.Combine(dir,"nozzle-ui-checks.json"),System.Text.Json.JsonSerializer.Serialize(new {passed=checks.Count,checks},JsonOptions.Indented));
    }


    private static async Task ValidateThemes(string dir)
    {
        var originalSettings=SettingsStore.Shared;
        var originalTheme=Theme.Current.Id;
        var originalSection=Navigation.Shared.Section;
        var checks=new List<string>();
        void Check(bool ok,string name){if(!ok)throw new InvalidOperationException(name);checks.Add(name);}
        IEnumerable<DependencyObject> Walk(DependencyObject node)
        {
            yield return node;
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var child in Walk(VisualTreeHelper.GetChild(node,i)))yield return child;
        }
        var tempSettings=Path.Combine(dir,"theme-test-settings.json");
        SettingsStore.Shared=new SettingsStore(tempSettings);
        var window=new MainWindow{Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false};
        try
        {
            window.Show();
            foreach(var theme in Theme.Themes)
            {
                var gallery = new Live(() => 0, ThemeGallery.Build) { Width = 760 };
                // Use the real selector button, not just a direct setter.
                var container=new Window{Content=gallery,Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false,SizeToContent=SizeToContent.WidthAndHeight};
                container.Show();await Settle();
                var button=Walk(gallery).OfType<Tap>().First(b=>System.Windows.Automation.AutomationProperties.GetName(b).StartsWith(L10n.T(theme.Name),StringComparison.Ordinal));
                Live.Invalidate(); // A printer update may already have queued a background rebuild.
                button.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await gallery.Dispatcher.InvokeAsync(() =>
                {
                    var selectedName = L10n.T(theme.Name) + " \u00b7 " + L10n.T("Selected");
                    Check(Walk(gallery).OfType<Tap>().Any(b => System.Windows.Automation.AutomationProperties.GetName(b) == selectedName),
                        "Selector updates before render: " + theme.Id);
                    if (!BambuBar.Platform.Native.IsWindows11)
                    {
                        var caption = Walk(window).OfType<DockPanel>().Single(panel => panel.Name == "ThemedCaption");
                        var expected = SystemParameters.HighContrast ? SystemColors.WindowColor : theme.IsDark ? Colors.Black : Colors.White;
                        Check(caption.Background is SolidColorBrush brush && brush.Color == expected,
                            "Windows 10 caption updates before render: " + theme.Id);
                    }
                }, DispatcherPriority.Render);
                await Settle();container.Content=null;container.Close();
                Check(Theme.Current.Id==theme.Id,"Selector changes theme: "+theme.Id);
                SettingsStore.Shared=new SettingsStore(tempSettings);Theme.Read();
                Check(Theme.Current.Id==theme.Id,"Theme survives settings reload: "+theme.Id);
                Check(Theme.Contrast(Theme.PrimaryColor,Theme.SurfaceColor)>=7,"Primary text contrast: "+theme.Id);
                Check(Theme.Contrast(((SolidColorBrush)Theme.Secondary).Color,Theme.SurfaceColor)>=4.5,"Secondary text contrast: "+theme.Id);
                Check(Theme.Contrast(Palette.Accent,Theme.SurfaceColor)>=4.5,"Accent text contrast: "+theme.Id);
                Check(Theme.Contrast(((SolidColorBrush)Theme.OnColor(Theme.AccentColor)).Color,Theme.AccentColor)>=4.5,"Button label contrast: "+theme.Id);
                Navigation.Shared.Section=AppSection.Overview;await Settle();
                var refreshed=Walk(window).OfType<TextBlock>().FirstOrDefault(t=>t.Text==L10n.T("Updated just now"));
                Check(refreshed is null || refreshed.Foreground is SolidColorBrush fresh && fresh.Color==((SolidColorBrush)Theme.Secondary).Color,"Retained refresh text follows theme: "+theme.Id);
                await RenderWindow(window,Path.Combine(dir,"theme-"+theme.Id+"-overview.png"));
                var picker=ThemeGallery.Build();picker.Width=760;
                await Render(Card(picker,Theme.WindowColor),Path.Combine(dir,"theme-"+theme.Id+"-picker.png"));
                var snapshot=PrinterStore.Shared.Snapshot;
                await Render(WidgetViews.Framed(WidgetSize.Large,snapshot,DateTime.UtcNow,shadow:false),Path.Combine(dir,"theme-"+theme.Id+"-widget.png"));
                var sample=SamplePrinter.Status();
                sample.Nozzles=Enumerable.Range(0,4).Select(i=>new NozzleStatus(i,i==0?"extruder":"extruder"+i,200+i,220)).ToValueList();
                var job=PanelViews.JobHero(sample,false);job.Width=760;
                await Render(Card(job,Theme.WindowColor),Path.Combine(dir,"theme-"+theme.Id+"-printing.png"));
                var panel=new MenuPanel(showsAllOverride:false);panel.Opened();
                await Render(Card(panel,Theme.FlyoutColor),Path.Combine(dir,"theme-"+theme.Id+"-tray.png"));
                using(Theme.Override(true))Check(Theme.Contrast(Palette.Accent,Theme.SurfaceColor)>=4.5,"Dark widget accent contrast: "+theme.Id);
            }
            File.WriteAllText(Path.Combine(dir,"theme-checks.json"),System.Text.Json.JsonSerializer.Serialize(new{passed=checks.Count,checks},JsonOptions.Indented));
        }
        finally
        {
            window.Quitting=true;window.Close();
            SettingsStore.Shared=originalSettings;Theme.Select(originalTheme);Navigation.Shared.Section=originalSection;
        }
    }

    private static async Task ValidateV16(string dir)
    {
        var checks=new List<string>();
        void Check(bool ok,string name) { if(!ok)throw new InvalidOperationException(name); checks.Add(name); }
        IEnumerable<DependencyObject> Walk(DependencyObject node)
        {
            yield return node;
            for(var i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                foreach(var child in Walk(VisualTreeHelper.GetChild(node,i)))yield return child;
        }
        ContextMenu? OpenMenu() => PresentationSource.CurrentSources.OfType<PresentationSource>()
            .SelectMany(source => Walk(source.RootVisual)).OfType<ContextMenu>().SingleOrDefault(popup => popup.IsOpen);

        var previous=Theme.Current.Id;
        try
        {
            foreach(var theme in Theme.Themes)
            {
                Theme.Select(theme.Id);
                Check(Palette.Printing!=Palette.Failed,"Printing and failure colors differ: "+theme.Id);
                Check(Theme.Contrast(Palette.Printing,Theme.SurfaceColor)>=4.5,"Printing label contrast: "+theme.Id);
                using(Theme.Override(true))Check(Palette.Printing!=Palette.Failed,"Widget state colors differ: "+theme.Id);
            }
        }
        finally { Theme.Select(previous); }
        var button=Ui.ControlButton("Connect",null,()=>{},Palette.AccentDeep,prominent:true);
        await Render(button,Path.Combine(dir,"v16-connect-button.png"));
        Check(button.ActualWidth>=88 && button.ActualHeight>=36,"Connect button preserves minimum hit area");
        Check(button.Template.Triggers.OfType<Trigger>().Any(t=>t.Property==UIElement.IsKeyboardFocusedProperty),"Shared button template includes keyboard focus state");
        var snap=new SharedSnapshot { PrinterName="K3 Workshop A",Serial="v16-layout",Model="F039",Link=SharedSnapshot.LinkState.Online,Status=SamplePrinter.Status() };
        foreach(var size in Enum.GetValues<WidgetSize>())
        {
            var widget=WidgetViews.Framed(size,snap,DateTime.UtcNow,shadow:false);
            await Render(widget,Path.Combine(dir,"v16-identity-"+size+".png"));
            Check(Walk(widget).OfType<TextBlock>().Any(t=>t.Text==snap.PrinterName),"Printer identity remains visible: "+size);
            var camera=Walk(widget).OfType<Tap>().First(t=>System.Windows.Automation.AutomationProperties.GetName(t)==L10n.T("View camera"));
            Check(camera.ActualWidth>=32 && camera.ActualHeight>=32,"Camera hit area: "+size);

            var work = Native.WorkAreaAt(0, 0);
            var desktop = new WidgetWindow(new DesktopWidgets.Placement
            {
                Size = size, OnTop = size == WidgetSize.Medium, X = work.Left - 60, Y = work.Top - 60,
            }) { Opacity = 0 };
            try
            {
                desktop.Show();
                await Settle();
                var hwnd = new WindowInteropHelper(desktop).Handle;
                var card = Walk(desktop).OfType<Live>().First();
                var start = card.PointToScreen(new Point());
                Check(Math.Abs(start.X - work.Left) <= 1 && Math.Abs(start.Y - work.Top) <= 1,
                    $"Restored {size} widget stays on screen");

                if (!Native.GetWindowRect(hwnd, out var bounds)) throw new InvalidOperationException("Missing widget bounds");
                static bool Fits(int direction, double start, double end, int min, int max)
                {
                    if (start < min || end > max) return false;
                    return direction switch
                    {
                        -1 => start - min <= 1,
                        1 => max - end <= 1,
                        _ => Math.Abs((start + end) - (min + max)) <= 2,
                    };
                }
                foreach (var dx in new[] { -1, 0, 1 })
                foreach (var dy in new[] { -1, 0, 1 })
                {
                    // Request a position partway over each edge, with the center still on this monitor.
                    var x = work.Left + (work.Width - bounds.Width) / 2 + dx * (work.Width / 2 - bounds.Width / 4);
                    var y = work.Top + (work.Height - bounds.Height) / 2 + dy * (work.Height / 2 - bounds.Height / 4);
                    Native.SetWindowPos(hwnd, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);
                    var first = card.PointToScreen(new Point());
                    var last = card.PointToScreen(new Point(card.ActualWidth, card.ActualHeight));
                    Check(Fits(dx, first.X, last.X, work.Left, work.Right) && Fits(dy, first.Y, last.Y, work.Top, work.Bottom),
                        $"{size} widget at ({dx}, {dy}) stays fully visible: {first} to {last}");
                }
            }
            finally { desktop.Close(); }
        }
        var window=new MainWindow { Width=820,Height=600,Left=-20000,Top=-20000,ShowActivated=false,ShowInTaskbar=false };
        try
        {
            window.Show();
            if (PrinterStore.Shared.HasMultiplePrinters && DemoDriver.RequestedScenario == DemoDriver.Scenario.Printing)
                await CheckFleetNavigation();
            foreach(var section in new[]{AppSection.Overview,AppSection.Settings,AppSection.Widgets})
            {
                Navigation.Shared.Section=section;await Settle();
                await RenderWindow(window,Path.Combine(dir,"v16-minimum-"+section+".png"));
                checks.Add("Minimum window rendered for visual review: "+section);
                if (section == AppSection.Overview && DemoDriver.RequestedScenario is DemoDriver.Scenario.Printing or DemoDriver.Scenario.Paused &&
                    PrinterStore.Shared.Current is { Status: { } initial } demo)
                {
                    var speed = Walk(window).OfType<Tap>().Single(t => Equals(t.ToolTip, L10n.T("Print speed: 100%")));
                    speed.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Settle();
                    var menu = OpenMenu();
                    Check(menu is not null && menu.PlacementTarget == window, "Speed menu anchored to the overview window");
                    for (int i = 1; i <= 3; i++)
                    {
                        demo.ShowDemoStatus(initial with { WifiSignal = -40 - i });
                        await Settle();
                    }
                    Check(PresentationSource.FromVisual(speed) is null && menu!.IsOpen, "Speed menu stays open across printer reports");
                    demo.ShowDemoStatus(initial with { ActualSpeedPercent = 50, Speed = SpeedLevel.Silent });
                    await Settle();
                    Check(Equals(menu!.Items.OfType<MenuItem>().Single(item => item.IsChecked).Header, "50%"),
                        "Open speed menu reflects a speed change from the printer");
                    var fast = menu.Items.OfType<MenuItem>().Single(item => Equals(item.Header, "125%"));
                    fast.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                    menu.IsOpen = false;
                    await Settle();
                    Check(demo.Status?.ActualSpeedPercent == 125 && demo.PendingSpeed is null &&
                        Walk(window).OfType<Tap>().Any(t => Equals(t.ToolTip, L10n.T("Print speed: 125%"))),
                        "Speed selection after refresh reaches the demo printer and updates the button");
                    var updated = Walk(window).OfType<Tap>().Single(t => Equals(t.ToolTip, L10n.T("Print speed: 125%")));
                    updated.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                    await Settle();
                    var reopened = OpenMenu();
                    demo.ShowDemoStatus(initial with { State = JobState.Finished });
                    await Settle();
                    Check(reopened is { IsOpen: false }, "Speed menu closes when the print finishes");
                    demo.SetSpeed(initial.Speed);
                    await Settle();
                }
            }
            if (PrinterStore.Shared.HasMultiplePrinters)
            {
                Navigation.Shared.Section = AppSection.Fleet;
                await Settle();
                var fleetView = Walk(window).OfType<UI.Pages.FleetPageView>().Single();
                var fleetGrid = Walk(fleetView).OfType<AdaptiveGrid>().Single();
                var cardsBefore = Walk(fleetGrid).OfType<Tap>().ToList();
                Check(cardsBefore.Count == PrinterStore.Shared.Sessions.Count, "Fleet page renders one card per printer");
                Check(cardsBefore.All(card => card.ToolTip is null), "Fleet cards do not show redundant hover tooltips");

                var fleetScroller = Walk(window).OfType<ScrollViewer>().Single();
                if (fleetScroller.ScrollableHeight > 0)
                {
                    fleetScroller.ScrollToVerticalOffset(Math.Min(120, fleetScroller.ScrollableHeight));
                    await Settle();
                }
                var scrolledOffset = fleetScroller.VerticalOffset;

                var active = PrinterStore.Shared.Sessions.First(s => s.Status is { State: JobState.Printing });
                var activeInitial = active.Status!;
                var keyBefore = UI.Pages.FleetPage.Key();
                active.ShowDemoStatus(activeInitial with
                {
                    UpdatedAt = new DateTime(activeInitial.UpdatedAt.Ticks - (activeInitial.UpdatedAt.Ticks % TimeSpan.TicksPerMinute), DateTimeKind.Utc).AddSeconds(5),
                    Nozzle = new Temperature(activeInitial.Nozzle.Current + 0.4, activeInitial.Nozzle.Target),
                    WifiSignal = activeInitial.WifiSignal == -50 ? -55 : -50,
                });
                Check(Equals(keyBefore, UI.Pages.FleetPage.Key()), "Fleet key ignores non-displayed telemetry updates");
                await Settle();
                var cardsAfterTelemetry = Walk(fleetGrid).OfType<Tap>().ToList();
                Check(cardsBefore.Count == cardsAfterTelemetry.Count && cardsBefore.Zip(cardsAfterTelemetry).All(p => ReferenceEquals(p.First, p.Second)),
                    "Fleet cards stay mounted across non-displayed telemetry updates");
                Check(Math.Abs(fleetScroller.VerticalOffset - scrolledOffset) <= 0.1,
                    "Fleet scroll offset stays unchanged across telemetry updates");

                var nextProgress = activeInitial.Progress >= 99 ? 50 : activeInitial.Progress + 1;
                active.ShowDemoStatus(activeInitial with { Progress = nextProgress });
                await Settle();
                var cardsAfterProgress = Walk(fleetGrid).OfType<Tap>().ToList();
                Check(cardsBefore.Count == cardsAfterProgress.Count && cardsBefore.Zip(cardsAfterProgress).All(p => ReferenceEquals(p.First, p.Second)),
                    "Fleet cards update progress in place without rebuilding the grid");
                Check(Walk(fleetGrid).OfType<TextBlock>().Any(tb => tb.Text == $"{nextProgress}%"),
                    "In-place fleet card update displays the new progress");
                Check(Math.Abs(fleetScroller.VerticalOffset - scrolledOffset) <= 0.1,
                    "Fleet scroll offset stays unchanged across in-place progress updates");

                active.ShowDemoStatus(activeInitial);
                await Settle();
            }
        }
        finally { window.Quitting=true;window.Close();Navigation.Shared.Section=AppSection.Overview; }
        if (PrinterStore.Shared.HasMultiplePrinters)
        {
            var store = PrinterStore.Shared;
            var trayPrinter = store.MenuBarSession!.Id;
            var previousTrayPrinter = store.MenuBarSerial;
            store.MenuBarSerial = trayPrinter;
            var flyout = new FlyoutWindow();
            try
            {
                flyout.ShowPanel(null);
                await Settle();
                var initialBounds = TrayBounds();
                var geometryChanged = false;
                flyout.LocationChanged += (_, _) => geometryChanged = true;
                flyout.SizeChanged += (_, _) => geometryChanged = true;
                var picker = Walk(flyout).OfType<Tap>().Single(tap => Equals(tap.ToolTip, L10n.T("Show another printer")));
                picker.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var menu = OpenMenu();
                Check(flyout.IsVisible && menu is not null, "Tray printer picker opens without hiding the panel");
                var headers = menu!.Items.OfType<MenuItem>().Select(entry => entry.Header as string).ToList();
                foreach (var session in store.Sessions)
                    Check(headers.Contains($"{session.Config.Name} — {L10n.T(session.ShortState)}"), $"Printer picker state for {session.Config.Name}");
                Save(menu, menu.ActualWidth, menu.ActualHeight, null, Path.Combine(dir, "printer-picker.png"));

                var report = SamplePrinter.Status();
                report.WifiSignal = store.Status?.WifiSignal == -90 ? -40 : -90;
                report.Nozzles = Enumerable.Range(0, 32).Select(i => new NozzleStatus(i, i == 0 ? "" : $"E{i}", 200, 220)).ToValueList();
                store.Current!.ShowDemoStatus(report);
                await Settle();
                Check(PresentationSource.FromVisual(picker) is null, "Printer report rebuilds the tray header");
                Check(flyout.IsVisible && menu is { IsOpen: true }, "Tray printer picker stays open during a printer report");

                Check(!geometryChanged && TrayBounds().Equals(initialBounds), "Printer reports leave the tray panel bounds unchanged");
                var panel = Walk(flyout).OfType<MenuPanel>().Single();
                var details = Walk(flyout).OfType<ScrollViewer>().Single();
                Check(details.ScrollableHeight > 0, "Tall printer details scroll inside the tray panel");
                var vbar = (System.Windows.Controls.Primitives.ScrollBar)details.Template.FindName("PART_VerticalScrollBar", details);
                var presenter = (ScrollContentPresenter)details.Template.FindName("PART_ScrollContentPresenter", details);
                var vbarRect = vbar.TransformToAncestor(panel).TransformBounds(new Rect(vbar.RenderSize));
                var presenterRect = presenter.TransformToAncestor(panel).TransformBounds(new Rect(presenter.RenderSize));
                Check(panel.ActualWidth - vbarRect.Right <= 2.5, "Tray vertical scrollbar sits near the panel right edge");
                Check(presenterRect.Right <= vbarRect.Left - 1.5, "Tray scrollable content clears the vertical scrollbar");
                details.ScrollToEnd();
                await Settle();
                Check(details.VerticalOffset > 0, "Tray details scroll to the last controls");

                var next = store.Sessions.First(session => session.Id != trayPrinter && session.Status?.State == JobState.Idle);
                var item = menu!.Items.OfType<MenuItem>().Single(entry =>
                    entry.Header is string text && text.StartsWith(next.Config.Name + " \u2014 ", StringComparison.Ordinal));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Check(store.SelectedSerial == next.Id, "Tray printer picker switches to the selected printer");
                await Settle();
                Check(!geometryChanged && TrayBounds().Equals(initialBounds), "Switching from printing to an idle printer leaves the tray panel bounds unchanged");
                Check(details.VerticalOffset == 0, "Switching printers returns the tray details to the top");
                flyout.HidePanel();
                await Settle();
                Check(!menu.IsOpen, "Hiding the tray panel dismisses the printer picker");

                flyout.ShowPanel(null);
                await Settle();
                Check(store.SelectedSerial == next.Id, "Reopening the tray panel keeps the manually selected printer");

                var previousShowsAll = store.PanelShowsAll;
                try
                {
                    store.PanelShowsAll = true;
                    Live.Invalidate(force: true);
                    await Settle();
                    var summary = Walk(panel).OfType<TextBlock>().Single(t => t.Text == L10n.T(store.FleetSummary));
                    Check(summary.ActualWidth >= 180 && summary.TextWrapping == TextWrapping.Wrap,
                        "Tray fleet summary uses full header width and wraps cleanly");
                }
                finally
                {
                    store.PanelShowsAll = previousShowsAll;
                    Live.Invalidate(force: true);
                }
            }
            finally
            {
                flyout.Close();
                store.MenuBarSerial = previousTrayPrinter;
            }

            Native.RECT TrayBounds()
            {
                if (Native.GetWindowRect(new WindowInteropHelper(flyout).Handle, out var bounds)) return bounds;
                throw new InvalidOperationException("Could not read tray panel bounds");
            }
        }
        File.WriteAllText(Path.Combine(dir,"v16-ui-checks.json"),System.Text.Json.JsonSerializer.Serialize(new{passed=checks.Count,checks},JsonOptions.Indented));

        async Task CheckFleetNavigation()
        {
            var store = PrinterStore.Shared;
            var printer = store.Current!;
            var initial = printer.Status!;
            var shell = Shell.Current;
            Tap ButtonWithText(string label) => Walk(window).OfType<Tap>().Single(tap =>
                Walk(tap).OfType<TextBlock>().Any(text => text.Text == L10n.T(label)));
            async Task Click(Tap tap)
            {
                tap.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
            }
            async Task ReportDuringPress(Tap tap, string name)
            {
                Check(tap.CaptureMouse(), name + " captures mouse");
                try
                {
                    printer.ShowDemoStatus(initial with { Progress = printer.Status!.Progress + 1 });
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                    Check(tap.IsMouseCaptured && Window.GetWindow(tap) == window, name + " survives a progress update");
                }
                finally { tap.ReleaseMouseCapture(); }
            }
            try
            {
                Shell.Current = null; // Keep Add Printer in this off-screen test window.
                Navigation.Shared.Section = AppSection.Overview;
                await Settle();
                var fleet = ButtonWithText("All Printers");
                await ReportDuringPress(fleet, "All Printers");
                await Click(fleet);
                Check(Walk(window).OfType<FleetPageHost>().Any(), "Sidebar opens the fleet");
                var add = ButtonWithText("Add Printer…");
                printer.ShowDemoStatus(printer.Status! with { WifiSignal = -90 });
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(Window.GetWindow(add) == window, "Unrelated telemetry keeps fleet controls in place");
                await ReportDuringPress(add, "Canceled press");
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(Walk(window).OfType<TextBlock>().Any(t => t.Text == $"{printer.Status!.Progress}%"),
                    "Release without a click applies the deferred progress update");
                add = ButtonWithText("Add Printer…");
                await ReportDuringPress(add, "Add Printer");
                await Click(add);
                Check(Walk(window).OfType<SetupPage>().Any(), "Add Printer opens setup");
                await Click(ButtonWithText("All Printers"));
                Check(Walk(window).OfType<FleetPageHost>().Any() && !Navigation.Shared.AddingPrinter, "Fleet exits setup without Cancel");
                var other = store.Sessions.First(s => s.Id != printer.Id);
                var card = ButtonWithText(other.Config.Name);
                await ReportDuringPress(card, "Printer card");
                await Click(card);
                Check(store.Current == other && Walk(window).OfType<OverviewPage>().Any(), "Card opens the chosen printer");
                await Click(ButtonWithText("All Printers"));
                await Click(ButtonWithText("Add Printer…"));
                await Click(ButtonWithText("Printer"));
                Check(Walk(window).OfType<OverviewPage>().Any(), "Reselecting Printer exits setup");

                await Click(ButtonWithText("All Printers"));
                await Click(Walk(window).OfType<Tap>().Single(t => Equals(t.ToolTip, L10n.T("Choose a printer"))));
                var menu = OpenMenu() ?? throw new InvalidOperationException("Missing sidebar printer menu");
                var item = menu.Items.OfType<MenuItem>().Single(entry =>
                    entry.Header is string text && text.StartsWith(printer.Config.Name + " — ", StringComparison.Ordinal));
                item.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                menu.IsOpen = false;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Check(store.Current == printer && Walk(window).OfType<OverviewPage>().Any(), "Sidebar picker opens the chosen printer from the fleet");
            }
            finally
            {
                Shell.Current = shell;
                store.Select(printer.Id);
                printer.ShowDemoStatus(initial);
                Navigation.Shared.Section = AppSection.Overview;
            }
        }
    }
    private static async Task ValidateMedia(string dir)
    {
        var session=PrinterStore.Shared.Current;
        if(session is null)throw new InvalidOperationException("Missing live session");
        var checks=new List<string>();
        var only = AppArguments.Current.Has("--media-only");
        var readyBy = DateTime.UtcNow.AddSeconds(25);
        while (!session.IsOnline && DateTime.UtcNow < readyBy) await Task.Delay(250);
        var status = session.Status ?? throw new InvalidOperationException("Missing live telemetry");
        byte[]? bytes = null;
        if (status.State.IsActive() || (only && session.Config.UsesWss))
        {
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(36));
            bytes = await session.Thumbnail(status, timeout.Token);
            if (status.State.IsActive() && bytes == null) throw new InvalidOperationException("Live task thumbnail unavailable");
        }
        if (only) File.WriteAllText(Path.Combine(dir, "preview-result.json"),
            System.Text.Json.JsonSerializer.Serialize(new { active = status.State.IsActive(), available = bytes != null }));
        if (bytes != null)
        {
            if (!only) File.WriteAllBytes(Path.Combine(dir,"actual-task-thumbnail.png"),bytes);
            checks.Add("Current live job thumbnail decoded from printer");
            var view=new JobThumbnail(session,status,260,260);
            if (!only) await Render(Card(view,Theme.WindowColor),Path.Combine(dir,"task-thumbnail-view.png"));
            view=new JobThumbnail(session,status,260,260);
            var host=new Window{Content=view,Left=-20000,Top=-20000,ShowInTaskbar=false};
            host.Show();
            var imageDeadline=DateTime.UtcNow.AddSeconds(36);
            while(view.Child is not System.Windows.Controls.Image && DateTime.UtcNow<imageDeadline)await Task.Delay(300);
            if(view.Child is not System.Windows.Controls.Image)throw new InvalidOperationException("Thumbnail UI not displaying decoded image");
            host.Content=null;host.Close();
            checks.Add("Thumbnail UI displays current job image");
        }
        var window=CameraWindow.Open(session.Id)!;
        var same=CameraWindow.Open(session.Id);
        if(!ReferenceEquals(window,same))throw new InvalidOperationException("Duplicate camera window");
        checks.Add("Repeated open reuses the same printer camera window");
        var deadline=DateTime.UtcNow.AddSeconds(95);
        while (window.Frames < 5 && DateTime.UtcNow < deadline)
        {
            if (only && window.ConnectionState == "failed" && window.StreamGeneration >= 3) break;
            await Task.Delay(500);
        }
        var first=window.Frames;
        await Task.Delay(AppArguments.Current.Has("--media-long") ? 30000 : 3000);
        // Static LAN scenes sometimes produce a short burst followed by several seconds of silence.
        var advanceBy = DateTime.UtcNow.AddSeconds(9);
        while (first > 0 && window.Frames == first && window.ConnectionState == "live" && DateTime.UtcNow < advanceBy)
            await Task.Delay(300);
        if (!only) await window.Capture(Path.Combine(dir,"camera-frame.png"));
        File.WriteAllText(Path.Combine(dir,"camera-result.json"),System.Text.Json.JsonSerializer.Serialize(
            new{window.ConnectionState,window.Diagnostic,first,window.Frames,window.FrameWidth,window.FrameHeight},JsonOptions.Indented));
        if(first<=0||window.Frames<=first||window.ConnectionState!="live"){window.Close();throw new InvalidOperationException("Camera frames did not remain live and advancing");}
        checks.Add("Live camera frames decode and advance");
        window.Close();
        await Task.Delay(500);
        var reopened=CameraWindow.Open(session.Id)!;
        if(ReferenceEquals(window,reopened))throw new InvalidOperationException("Closed camera reused");
        deadline=DateTime.UtcNow.AddSeconds(95);
        while(reopened.Frames<3 && DateTime.UtcNow<deadline)await Task.Delay(500);
        if(reopened.Frames<3||reopened.ConnectionState!="live"){reopened.Close();throw new InvalidOperationException("Camera did not reconnect after close");}
        reopened.Close();
        checks.Add("Close releases camera; reopen reconnects successfully");
        File.WriteAllText(Path.Combine(dir,"media-checks.json"),System.Text.Json.JsonSerializer.Serialize(new{passed=checks.Count,checks},JsonOptions.Indented));
    }

    public static void Run(string dir, IShell shell) => _ = RunAsync(dir, shell);

    private static async Task RunAsync(string dir, IShell shell)
    {
        Directory.CreateDirectory(dir);
        var suffix = Theme.Dark ? "dark" : "light";
        var written = new List<string>();
        try
        {
            // Let the demo emit its first status.
            await Task.Delay(AppArguments.Current.Has("--observe") ? 6000 : 1500);
            var store = PrinterStore.Shared;
            if (AppArguments.Current.Has("--media-only"))
            {
                await ValidateMedia(dir);
                shell.Quit();
                return;
            }
            ValidateV2(dir);
            if(AppArguments.Current.Has("--ui-audit"))await ValidateV16(dir);
            if(AppArguments.Current.Has("--media-audit"))await ValidateMedia(dir);
            if(AppArguments.Current.Has("--theme-audit")) await ValidateThemes(dir);
            await ValidateNozzleLayouts(dir);
            File.WriteAllText(Path.Combine(dir, "live-status.json"), System.Text.Json.JsonSerializer.Serialize(store.Snapshot, JsonOptions.Indented));

            // The tray panel, on the flyout's colour (acrylic is the desktop's doing, not the app's).
            var panel = new MenuPanel(showsAllOverride: false);
            panel.Opened();
            written.Add(await Render(Card(panel, Theme.FlyoutColor), Path.Combine(dir, $"panel-{suffix}.png")));
            if (store.HasMultiplePrinters)
                written.Add(await Render(Card(new MenuPanel(showsAllOverride: true), Theme.FlyoutColor), Path.Combine(dir, $"panel-fleet-{suffix}.png")));

            // The three widgets on a wallpaper.
            var row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(24) };
            foreach (var size in Enum.GetValues<WidgetSize>())
            {
                var widget = WidgetViews.Framed(size, store.Snapshot, DateTime.UtcNow);
                widget.Margin = new Thickness(0, 0, 18, 0);
                widget.VerticalAlignment = VerticalAlignment.Top;
                row.Children.Add(widget);
            }
            var wallpaper = new Border
            {
                Child = row,
                Background = Theme.Brush(Theme.Hex("#30343B")),
            };
            written.Add(await Render(wallpaper, Path.Combine(dir, $"widgets-{suffix}.png")));

            // Every page of the window.
            var window = new MainWindow { Left = -20000, Top = -20000, ShowActivated = false, ShowInTaskbar = false };
            window.Show();
            var pages = new List<(string Name, AppSection Section, bool Adding)>();
            if (store.HasMultiplePrinters) pages.Add(("fleet", AppSection.Fleet, false));
            pages.AddRange([("printer", AppSection.Overview, false), ("filament", AppSection.Filament, false), ("widgets", AppSection.Widgets, false),
                ("settings", AppSection.Settings, false), ("about", AppSection.About, false), ("add-printer", AppSection.Overview, true)]);
            foreach (var (name, section, adding) in pages)
            {
                Navigation.Shared.Section = section;
                Navigation.Shared.AddingPrinter = adding;
                await Settle();
                written.Add(await RenderWindow(window, Path.Combine(dir, $"window-{name}-{suffix}.png")));
            }
            Navigation.Shared.AddingPrinter = false;
            window.Quitting = true;
            window.Close();

            written.Add(TrayIcons(Path.Combine(dir, "tray-icons.png")));
            File.WriteAllLines(Path.Combine(dir, $"snapshots-{suffix}.txt"), written.Select(Path.GetFileName)!);
        }
        catch (Exception e)
        {
            File.WriteAllText(Path.Combine(dir, $"snapshot-error-{suffix}.txt"), e.ToString());
            Environment.ExitCode = 1;
        }
        shell.Quit();
    }

    private static Border Card(UIElement content, Color background) => new()
    {
        Child = content, Background = new SolidColorBrush(background), CornerRadius = new CornerRadius(8),
        BorderBrush = Theme.Fill(0.12), BorderThickness = new Thickness(1),
    };

    /// <summary>Waits until rebuilds, layout and rendering are done.</summary>
    private static async Task Settle()
    {
        Live.Invalidate();
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        await Task.Delay(300);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
    }

    /// <summary>Renders an element at its natural size, hosted in an off-screen window so it lays out and updates like
    /// it does on screen.</summary>
    private static async Task<string> Render(FrameworkElement element, string path)
    {
        var host = new Window
        {
            WindowStyle = WindowStyle.None, ShowInTaskbar = false, ShowActivated = false, SizeToContent = SizeToContent.WidthAndHeight,
            Left = -20000, Top = -20000, Content = element, AllowsTransparency = true, Background = Brushes.Transparent,
        };
        host.Show();
        await Settle();
        Save(element, element.ActualWidth, element.ActualHeight, null, path);
        host.Content = null;
        host.Close();
        return path;
    }

    /// <summary>The window's content on its plain background (Mica comes from the desktop compositor, which a render
    /// can't capture).</summary>
    private static Task<string> RenderWindow(Window window, string path)
    {
        var content = (FrameworkElement)window.Content;
        Save(content, content.ActualWidth, content.ActualHeight, Theme.WindowColor, path);
        return Task.FromResult(path);
    }

    private static void Save(Visual visual, double width, double height, Color? background, string path)
    {
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            var bounds = new Rect(0, 0, width, height);
            if (background is { } b) dc.DrawRectangle(new SolidColorBrush(b), null, bounds);
            dc.DrawRectangle(new VisualBrush(visual) { Stretch = Stretch.None, AlignmentX = AlignmentX.Left, AlignmentY = AlignmentY.Top }, null, bounds);
        }
        var bitmap = new RenderTargetBitmap((int)Math.Ceiling(width * Scale), (int)Math.Ceiling(height * Scale), 96 * Scale, 96 * Scale, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
    }

    /// <summary>Every tray icon state at 16, 24 and 32 pixels, on a dark and a light taskbar.</summary>
    private static string TrayIcons(string path)
    {
        var states = new List<TrayIconState>
        {
            new(null, 0, false, false, null, "", true),
            new(null, 0, false, true, null, "", true),
            new(JobState.Idle, 0, false, false, null, "", true),
            new(JobState.Preparing, 0, false, false, null, "", true),
            new(JobState.Printing, 6, false, false, null, "", true),
            new(JobState.Printing, 14, false, false, null, "", true),
            new(JobState.Paused, 13, false, false, null, "", true),
            new(JobState.Paused, 13, true, false, null, "", true),
            new(JobState.Finished, 20, false, false, null, "", true),
            new(JobState.Failed, 9, false, false, null, "", true),
            new(JobState.Printing, 8, false, false, "42", "", true),
            new(JobState.Printing, 19, false, false, "100", "", true),
            new(JobState.Printing, 12, false, false, "2h", "", true),
            new(JobState.Printing, 17, true, false, "45m", "", true),
        };
        int[] sizes = [16, 24, 32];
        const int pad = 8;
        var cell = 32 + pad * 2;
        var width = states.Count * cell;
        var height = sizes.Length * 2 * cell;
        var drawing = new DrawingVisual();
        using (var dc = drawing.RenderOpen())
        {
            for (var band = 0; band < 2; band++)
            {
                var dark = band == 0;
                dc.DrawRectangle(new SolidColorBrush(dark ? Color.FromRgb(0x1C, 0x1C, 0x1C) : Color.FromRgb(0xEE, 0xEE, 0xEE)), null,
                    new Rect(0, band * sizes.Length * cell, width, sizes.Length * cell));
                for (var r = 0; r < sizes.Length; r++)
                {
                    for (var c = 0; c < states.Count; c++)
                    {
                        var image = TrayIconArt.Render(states[c] with { Dark = dark }, sizes[r]);
                        var x = c * cell + (cell - sizes[r]) / 2.0;
                        var y = (band * sizes.Length + r) * cell + (cell - sizes[r]) / 2.0;
                        dc.DrawImage(image, new Rect(x, y, sizes[r], sizes[r]));
                    }
                }
            }
        }
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        bitmap.Render(drawing);
        var encoder = new PngBitmapEncoder();
        encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(path);
        encoder.Save(file);
        return path;
    }
}
