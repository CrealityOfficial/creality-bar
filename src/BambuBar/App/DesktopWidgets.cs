using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using BambuBar.Models;
using BambuBar.Platform;
using BambuBar.Services;
using BambuBar.UI;
using BambuBar.UI.Widgets;

namespace BambuBar.App;

/// <summary>
/// Desktop widgets. macOS has WidgetKit; Windows has no widget API an app like this can put a live view in, so each
/// widget is a small borderless window of its own that draws the same layouts. They sit on the desktop under other
/// windows (or above them, if you'd rather), stay where you drag them, and each can follow a different printer.
/// </summary>
public sealed class DesktopWidgets
{
    public static DesktopWidgets Shared { get; } = new();

    private const string SettingsKey = "desktopWidgets";

    public sealed record Placement
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public WidgetSize Size { get; init; }
        /// <summary>null follows the tray printer.</summary>
        public string? Serial { get; init; }
        /// <summary>Top-left corner in screen pixels; null until placed.</summary>
        public int? X { get; init; }
        public int? Y { get; init; }
        public bool OnTop { get; init; }
    }

    private readonly List<WidgetWindow> _windows = [];

    public event Action? Changed;

    public IReadOnlyList<Placement> Placements => _windows.Select(w => w.Placement).ToList();

    /// <summary>Puts back the widgets from last time.</summary>
    public void Restore()
    {
        var saved = SettingsStore.Shared.Get<List<Placement>>(SettingsKey) ?? [];
        foreach (var placement in saved) Open(placement);
    }

    public void Add(WidgetSize size, string? serial)
    {
        // A new widget goes top right of the main screen, below any already there.
        var work = SystemParameters.WorkArea;
        var dpi = Native.DpiAt(0, 0) / 96.0;
        var frame = size.FrameSize();
        var offset = _windows.Count % 6 * 28;
        var placement = new Placement
        {
            Size = size, Serial = serial,
            X = (int)((work.Right - frame.Width - 40 - offset) * dpi),
            Y = (int)((work.Top + 40 + offset) * dpi),
        };
        var window = Open(placement);
        window.Activate();
        Save();
    }

    private WidgetWindow Open(Placement placement)
    {
        var window = new WidgetWindow(placement);
        window.PlacementChanged += Save;
        window.Removed += () =>
        {
            _windows.Remove(window);
            window.Close();
            Save();
        };
        _windows.Add(window);
        window.Show();
        return window;
    }

    /// <summary>Hides them while the app shows a snapshot or quits.</summary>
    public void CloseAll()
    {
        foreach (var window in _windows.ToList()) window.Close();
        _windows.Clear();
    }

    private void Save()
    {
        SettingsStore.Shared.SetObject(SettingsKey, _windows.Select(w => w.Placement).ToList());
        Changed?.Invoke();
    }
}

/// <summary>One widget on the desktop. Right-click it for its printer, size and layer.</summary>
internal sealed class WidgetWindow : Window
{
    private static PrinterStore Store => PrinterStore.Shared;
    private const int WM_WINDOWPOSCHANGING = 0x0046, WM_MOVING = 0x0216, SPI_SETWORKAREA = 0x002F;
    private const double ShadowMargin = 14;

    public DesktopWidgets.Placement Placement { get; private set; }
    public event Action? PlacementChanged;
    public event Action? Removed;

    private readonly Live _view;
    private readonly Viewbox _frame;
    private bool _dragged;

    public WidgetWindow(DesktopWidgets.Placement placement)
    {
        Placement = placement;
        Title = "Creality Monitor widget";
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        SizeToContent = SizeToContent.WidthAndHeight;
        Topmost = placement.OnTop;
        _view = new Live(Key, Build);
        _frame = new Viewbox
        {
            Child = _view, Margin = new Thickness(ShadowMargin), StretchDirection = StretchDirection.DownOnly,
        };
        Content = _frame;
        SourceInitialized += (_, _) =>
        {
            var hwnd = Handle;
            var style = Native.GetWindowLongPtr(hwnd, Native.GWL_EXSTYLE).ToInt64();
            // Out of Alt+Tab and the taskbar.
            Native.SetWindowLongPtr(hwnd, Native.GWL_EXSTYLE, new IntPtr((style | Native.WS_EX_TOOLWINDOW) & ~Native.WS_EX_APPWINDOW));
            HwndSource.FromHwnd(hwnd)?.AddHook(WndProc);
            if (Placement.X is int x && Placement.Y is int y) MoveTo(x, y);
            if (!Placement.OnTop) SendToBottom();
        };
        MouseLeftButtonDown += (_, _) =>
        {
            // DragMove runs a native move loop until the mouse is released.
            var before = Position();
            DragMove();
            // Dragging outwards from an edge can leave the window at its starting point.
            var dragged = _dragged;
            _dragged = false;
            var after = Position();
            if (before != after) Remember(after);
            else if (!dragged) OpenPrinter();
        };
        MouseRightButtonUp += (_, e) => { ShowMenu(); e.Handled = true; };
        Theme.Changed += RefreshTheme;
        Closed += (_, _) => Theme.Changed -= RefreshTheme;
    }

    private void RefreshTheme() => _view.Update();

    private IntPtr Handle => new WindowInteropHelper(this).Handle;

    private SharedSnapshot Snapshot() => Store.Fleet.SnapshotFor(Placement.Serial);

    /// <summary>Rebuilds when the printer's data changes, and once a minute for the projected time left; not on every
    /// tick. SavedAt changes with every read, so it's left out.</summary>
    private object Key()
    {
        var snapshot = Snapshot() with { SavedAt = default };
        var now = DateTime.UtcNow;
        var state = new WidgetState(snapshot, now);
        return (snapshot, Placement.Size, state.PercentText, state.MinutesLeft, now.Minute);
    }

    private UIElement Build() => WidgetViews.Framed(Placement.Size, Snapshot(), DateTime.UtcNow);

    private void OpenPrinter()
    {
        var serial = Snapshot().Serial;
        if (Store.Session(serial) is not null) Store.Select(serial);
        Shell.ShowMainWindow(AppSection.Overview);
    }

    private void ShowMenu()
    {
        var menu = new ContextMenu { PlacementTarget = this, Placement = System.Windows.Controls.Primitives.PlacementMode.MousePoint };
        if (Store.HasMultiplePrinters || Placement.Serial is not null)
        {
            var printer = new MenuItem { Header = L10n.T("Printer") };
            printer.Items.Add(Check("Follow the tray icon", Placement.Serial is null, () => Change(Placement with { Serial = null })));
            printer.Items.Add(new Separator());
            foreach (var session in Store.Sessions)
            {
                var id = session.Id;
                printer.Items.Add(Check(session.Config.Name, Placement.Serial == id, () => Change(Placement with { Serial = id })));
            }
            menu.Items.Add(printer);
        }
        var size = new MenuItem { Header = L10n.T("Size") };
        foreach (var s in Enum.GetValues<WidgetSize>())
        {
            var chosen = s;
            size.Items.Add(Check(s.Title(), Placement.Size == s, () => Change(Placement with { Size = chosen })));
        }
        menu.Items.Add(size);
        menu.Items.Add(Check("Keep Above Other Windows", Placement.OnTop, () =>
        {
            Change(Placement with { OnTop = !Placement.OnTop });
            Topmost = Placement.OnTop;
            if (!Placement.OnTop) SendToBottom();
        }));
        menu.Items.Add(new Separator());
        menu.Items.Add(Item("View camera", () => CameraWindow.Open(Snapshot().Serial)));
        menu.Items.Add(Item("Open Creality Monitor", OpenPrinter));
        menu.Items.Add(Item("Remove Widget", () => Removed?.Invoke()));
        menu.IsOpen = true;
    }

    private static MenuItem Item(string title, Action action)
    {
        var item = new MenuItem { Header = L10n.T(title) };
        item.Click += (_, _) => action();
        return item;
    }

    private static MenuItem Check(string title, bool on, Action action)
    {
        var item = Item(title, action);
        item.IsCheckable = true;
        item.IsChecked = on;
        return item;
    }

    private void Change(DesktopWidgets.Placement placement)
    {
        Placement = placement;
        _view.Update();
        PlacementChanged?.Invoke();
    }

    private (int X, int Y) Position() => Native.GetWindowRect(Handle, out var r) ? (r.Left, r.Top) : (0, 0);

    private void Remember((int X, int Y) at) => Change(Placement with { X = at.X, Y = at.Y });

    private void MoveTo(int x, int y) =>
        Native.SetWindowPos(Handle, IntPtr.Zero, x, y, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOZORDER | Native.SWP_NOACTIVATE);

    private void SendToBottom() =>
        Native.SetWindowPos(Handle, Native.HWND_BOTTOM, 0, 0, 0, 0, Native.SWP_NOSIZE | Native.SWP_NOMOVE | Native.SWP_NOACTIVATE);

    /// <summary>Constrain the proposed move before Windows draws it, including size-only changes near an edge.</summary>
    private void KeepVisible(IntPtr hwnd, ref WINDOWPOS pos)
    {
        var move = (pos.flags & Native.SWP_NOMOVE) == 0;
        var resize = (pos.flags & Native.SWP_NOSIZE) == 0;
        if ((!move && !resize) || !Native.GetWindowRect(hwnd, out var current)) return;
        var x = move ? pos.x : current.Left;
        var y = move ? pos.y : current.Top;
        var width = resize ? pos.cx : current.Width;
        var height = resize ? pos.cy : current.Height;

        // Follow the pointer across monitors. A resize should stay on the original monitor.
        var work = _dragged && Native.GetCursorPos(out var cursor)
            ? Native.WorkAreaAt(cursor.X, cursor.Y)
            : Native.WorkAreaAt(x + current.Width / 2, y + current.Height / 2);
        if (work.Width <= 0 || work.Height <= 0) return;

        // The card can touch an edge. Only the transparent space for its shadow may extend past it.
        var scale = Native.GetDpiForWindow(hwnd) / 96.0;
        var margin = (int)Math.Floor(ShadowMargin * scale);
        _frame.MaxWidth = work.Width / scale;
        _frame.MaxHeight = work.Height / scale;

        int left = work.Left - margin, top = work.Top - margin;
        // Windows may stop the native drag at the top of the work area to keep a title bar accessible.
        if (_dragged && y == work.Top) y = top;
        pos.x = Math.Clamp(x, left, Math.Max(left, work.Right + margin - width));
        pos.y = Math.Clamp(y, top, Math.Max(top, work.Bottom + margin - height));
        if (pos.x != x || pos.y != y) pos.flags &= ~Native.SWP_NOMOVE;
    }

    private IntPtr WndProc(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (message == WM_MOVING) _dragged = true;
        else if (message == WM_WINDOWPOSCHANGING)
        {
            var pos = Marshal.PtrToStructure<WINDOWPOS>(lParam);
            KeepVisible(hwnd, ref pos);
            if (!Placement.OnTop && (pos.flags & Native.SWP_NOZORDER) == 0)
                pos.hwndInsertAfter = Native.HWND_BOTTOM;
            Marshal.StructureToPtr(pos, lParam, false);
        }
        else if (message == Native.WM_DISPLAYCHANGE || (message == Native.WM_SETTINGCHANGE && wParam == SPI_SETWORKAREA))
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (IsVisible && Native.GetWindowRect(hwnd, out var r)) MoveTo(r.Left, r.Top);
            });
        }
        return IntPtr.Zero;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WINDOWPOS
    {
        public IntPtr hwnd, hwndInsertAfter;
        public int x, y, cx, cy, flags;
    }
}
