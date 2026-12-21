using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using BambuBar.App;
using BambuBar.Models;
using BambuBar.Protocol;
using BambuBar.Services;
using static BambuBar.UI.Components;
using static BambuBar.UI.PanelViews;
using static BambuBar.UI.Pages.PageKit;
using static BambuBar.UI.Ui;

namespace BambuBar.UI.Pages;

internal sealed record FleetCardState(
    string Id,
    string Name,
    string ModelName,
    bool IsOnline,
    bool IsConnecting,
    JobState? State,
    bool Canceled,
    bool NeedsAttention,
    string Detail,
    bool ShowProgress,
    int Progress,
    string? ProgressTiming)
{
    public static FleetCardState From(PrinterSession session)
    {
        var status = session.Status;
        var online = status is not null && session.IsOnline;
        var showProgress = online && (status!.State.IsActive() || status.State == JobState.Finished);
        return new FleetCardState(
            session.Id,
            session.Config.Name,
            session.Config.ModelName,
            online,
            !online && session.Phase is ConnectionPhase.Connecting,
            status?.State,
            status?.Canceled ?? false,
            session.NeedsAttention,
            session.FleetDetail,
            showProgress,
            showProgress ? status!.Progress : 0,
            showProgress ? FleetProgressTiming(status!) : null);
    }
}

/// <summary>Every printer at a glance, for people with more than a couple.</summary>
public static class FleetPage
{
    private static PrinterStore Store => PrinterStore.Shared;

    /// <summary>Only the fields shown in the fleet grid, in display order, so unrelated telemetry doesn't rebuild it.</summary>
    public static object Key() => Snapshot();

    internal static ValueList<FleetCardState> Snapshot()
    {
        var list = new ValueList<FleetCardState>();
        foreach (var session in Store.FleetSessions) list.Add(FleetCardState.From(session));
        return list;
    }

    internal static string Summary(IReadOnlyList<FleetCardState> states) => string.Join(" · ", states
        .GroupBy(s => s.IsOnline && s.State is { } st ? st.Title(s.Canceled) : "Offline")
        .Select(group => $"{group.Count()} {group.Key}"));

    public static UIElement Build()
    {
        var grid = new AdaptiveGrid { MinColumnWidth = 250, Spacing = 14 };
        foreach (var session in Store.FleetSessions)
        {
            var id = session.Id;
            grid.Children.Add(FleetCard(session, () =>
            {
                Store.Select(id);
                Navigation.Shared.Section = AppSection.Overview;
            }));
        }
        return Column(18,
            PageHeader("All Printers", $"{Store.Sessions.Count} printers · {Store.FleetSummary}", Push("Add Printer…", Shell.AddPrinter)),
            grid);
    }

    /// <summary>One printer in the fleet grid: its render, state and job.</summary>
    public static FrameworkElement FleetCard(PrinterSession session, Action open)
    {
        var tint = session.Status is { } st ? Palette.ColorFor(st) : Palette.Failed;
        var content = Row(12,
            new CrealityCoverView(session.Config.ModelName, 64, 76),
            Grow(Column(5,
                Row(6, Grow(Text(session.Config.Name, 13.5, Semibold)), StateChip(session)),
                Text(session.FleetDetail, 11.5, color: Theme.Secondary),
                FleetProgress(session))));
        var panel = Panel(Pad(content, 12), 16, 0, session.NeedsAttention ? tint : null);
        if (session.NeedsAttention)
        {
            panel.BorderBrush = Theme.Brush(tint, 0.55);
            panel.BorderThickness = new Thickness(1);
        }
        var idle = panel.Background;
        return Button(panel, open, t =>
        {
            panel.Background = t.IsMouseOver && !session.NeedsAttention ? Theme.Fill(0.08) : idle;
        });
    }
}

/// <summary>Retained fleet grid that updates changed printer cards in place instead of rebuilding the whole page.</summary>
internal sealed class FleetPageView : ContentControl
{
    private static PrinterStore Store => PrinterStore.Shared;

    private readonly Border _headerHost = new();
    private readonly AdaptiveGrid _grid = new() { MinColumnWidth = 250, Spacing = 14 };
    private readonly UIElement _root;
    private readonly Dictionary<string, FleetCardView> _cards = new(StringComparer.Ordinal);
    private TextBlock? _subtitle;
    private ValueList<FleetCardState>? _pendingStates;
    private int _headerThemeVersion = -1;
    private int _headerL10nVersion = -1;
    private string? _lastSubtitleRaw;

    public FleetPageView()
    {
        Focusable = false;
        HorizontalContentAlignment = HorizontalAlignment.Stretch;
        VerticalContentAlignment = VerticalAlignment.Stretch;
        _root = Column(18, _headerHost, _grid);
        Content = new Live(ReadKey, Sync, deferWhileCaptured: true);
    }

    private object ReadKey()
    {
        _pendingStates = FleetPage.Snapshot();
        return _pendingStates;
    }

    private UIElement Sync()
    {
        var states = _pendingStates ?? FleetPage.Snapshot();
        _pendingStates = null;
        var themeVersion = Theme.Version;
        var l10nVersion = L10n.Version;
        var subtitleRaw = $"{states.Count} printers · {FleetPage.Summary(states)}";

        if (_headerHost.Child is null || _headerThemeVersion != themeVersion || _headerL10nVersion != l10nVersion)
        {
            _subtitle = Text(subtitleRaw, 13, color: Theme.Secondary);
            var left = Column(4, Text("All Printers", 26, Semibold, display: true), _subtitle);
            var add = Push("Add Printer…", Shell.AddPrinter);
            add.VerticalAlignment = VerticalAlignment.Bottom;
            _headerHost.Child = Row(12, Grow(left), add).WithMargin(0, 0, 0, 4);
            _headerThemeVersion = themeVersion;
            _headerL10nVersion = l10nVersion;
            _lastSubtitleRaw = subtitleRaw;
        }
        else if (!string.Equals(_lastSubtitleRaw, subtitleRaw, StringComparison.Ordinal))
        {
            _lastSubtitleRaw = subtitleRaw;
            _subtitle!.Text = L10n.T(subtitleRaw);
        }

        if (_cards.Count > 0)
        {
            var sameIds = _cards.Count == states.Count;
            if (sameIds)
            {
                for (var i = 0; i < states.Count; i++)
                {
                    if (!_cards.ContainsKey(states[i].Id)) { sameIds = false; break; }
                }
            }
            if (!sameIds)
            {
                var keep = new HashSet<string>(states.Count, StringComparer.Ordinal);
                foreach (var state in states) keep.Add(state.Id);
                foreach (var id in _cards.Keys.Where(id => !keep.Contains(id)).ToList())
                {
                    _grid.Children.Remove(_cards[id].Element);
                    _cards.Remove(id);
                }
            }
        }

        for (var i = 0; i < states.Count; i++)
        {
            var state = states[i];
            if (!_cards.TryGetValue(state.Id, out var card))
            {
                var id = state.Id;
                card = new FleetCardView(() =>
                {
                    Store.Select(id);
                    Navigation.Shared.Section = AppSection.Overview;
                });
                _cards[id] = card;
            }
            card.Apply(state, themeVersion, l10nVersion);
            if (i < _grid.Children.Count && ReferenceEquals(_grid.Children[i], card.Element)) continue;
            if (_grid.Children.Contains(card.Element)) _grid.Children.Remove(card.Element);
            _grid.Children.Insert(i, card.Element);
        }

        return _root;
    }

    private sealed class FleetCardView
    {
        private readonly CrealityCoverView _cover;
        private readonly TextBlock _nameText;
        private readonly TextBlock _chipText;
        private readonly Border _chipBorder;
        private readonly TextBlock _detailText;
        private readonly Border _progressSpacer;
        private readonly FilamentProgressTrack _progressBar;
        private readonly TextBlock _percentText;
        private readonly TextBlock _timingText;
        private readonly Flex _progressColumn;
        private readonly Border _panel;
        private readonly Tap _button;

        private FleetCardState? _state;
        private int _themeVersion = -1;
        private int _l10nVersion = -1;
        private bool _needsAttention;
        private Brush _idleBackground;

        public FrameworkElement Element => _button;

        public FleetCardView(Action open)
        {
            _cover = new CrealityCoverView(null, 64, 76);
            _nameText = Text("", 13.5, Semibold);
            _chipText = Text("", 10.5, Semibold);
            _chipBorder = new Border
            {
                Child = _chipText,
                Padding = new Thickness(7, 2, 7, 2),
                CornerRadius = new CornerRadius(10),
                VerticalAlignment = VerticalAlignment.Center,
            };
            _detailText = Text("", 11.5, color: Theme.Secondary);
            _progressSpacer = new Border { Height = 21 };
            _progressBar = FilamentProgressBar(0, Palette.IdleGray, 5);
            _percentText = Text("", 10.5, Semibold, digits: true);
            _timingText = Text("", 10.5, color: Theme.Secondary, digits: true);
            _progressColumn = Column(4, _progressBar, Row(0, _percentText, Spacer(), _timingText));
            _progressColumn.Visibility = Visibility.Collapsed;

            var progressHost = new Grid();
            progressHost.Children.Add(_progressSpacer);
            progressHost.Children.Add(_progressColumn);

            var content = Row(12,
                _cover,
                Grow(Column(5,
                    Row(6, Grow(_nameText), _chipBorder),
                    _detailText,
                    progressHost)));

            _panel = Panel(Pad(content, 12), 16, 0);
            _idleBackground = _panel.Background;
            _button = Button(_panel, open, t =>
            {
                var bg = t.IsMouseOver && !_needsAttention ? Theme.Fill(0.08) : _idleBackground;
                if (!ReferenceEquals(_panel.Background, bg)) _panel.Background = bg;
            });
        }

        public void Apply(FleetCardState state, int themeVersion, int l10nVersion)
        {
            var prev = _state;
            var themeChanged = _themeVersion != themeVersion;
            var l10nChanged = _l10nVersion != l10nVersion;
            if (prev == state && !themeChanged && !l10nChanged) return;

            _state = state;
            _themeVersion = themeVersion;
            _l10nVersion = l10nVersion;

            var tint = FleetTint(state.State, state.Canceled);
            _cover.Update(state.ModelName, themeChanged, l10nChanged);

            if (prev is null || !string.Equals(prev.Name, state.Name, StringComparison.Ordinal) || l10nChanged)
                _nameText.Text = L10n.T(state.Name);
            if (themeChanged) _nameText.Foreground = Theme.Primary;

            if (prev is null || !string.Equals(prev.Detail, state.Detail, StringComparison.Ordinal) || l10nChanged)
                _detailText.Text = L10n.T(state.Detail);
            if (themeChanged) _detailText.Foreground = Theme.Secondary;

            if (prev is null || prev.IsOnline != state.IsOnline || prev.IsConnecting != state.IsConnecting ||
                prev.State != state.State || prev.Canceled != state.Canceled || themeChanged || l10nChanged)
            {
                var (chipTitle, chipFg, chipBg) = StateChipStyle(state.IsOnline, state.IsConnecting, state.State, state.Canceled);
                _chipText.Text = L10n.T(chipTitle);
                _chipText.Foreground = chipFg;
                _chipBorder.Background = chipBg;
            }

            if (state.ShowProgress)
            {
                if (_progressSpacer.Visibility != Visibility.Collapsed) _progressSpacer.Visibility = Visibility.Collapsed;
                if (_progressColumn.Visibility != Visibility.Visible) _progressColumn.Visibility = Visibility.Visible;
                _progressBar.Update(state.Progress / 100.0, tint);
                if (prev is null || !prev.ShowProgress || prev.Progress != state.Progress || l10nChanged)
                    _percentText.Text = L10n.T($"{state.Progress}%");
                if (themeChanged) _percentText.Foreground = Theme.Primary;
                if (prev is null || !prev.ShowProgress || !string.Equals(prev.ProgressTiming, state.ProgressTiming, StringComparison.Ordinal) || l10nChanged)
                    _timingText.Text = L10n.T(state.ProgressTiming ?? "");
                if (themeChanged) _timingText.Foreground = Theme.Secondary;
            }
            else
            {
                if (_progressColumn.Visibility != Visibility.Collapsed) _progressColumn.Visibility = Visibility.Collapsed;
                if (_progressSpacer.Visibility != Visibility.Visible) _progressSpacer.Visibility = Visibility.Visible;
            }

            var appearanceChanged = prev is null || prev.NeedsAttention != state.NeedsAttention ||
                (state.NeedsAttention && (prev.State != state.State || prev.Canceled != state.Canceled)) || themeChanged;
            if (appearanceChanged)
            {
                _needsAttention = state.NeedsAttention;
                _idleBackground = state.NeedsAttention
                    ? Theme.Brush(Theme.Mix(Theme.SurfaceColor, tint, Theme.Dark ? 0.12 : 0.07))
                    : Theme.Surface;
                _panel.BorderBrush = state.NeedsAttention ? Theme.Brush(tint, 0.55) : Theme.Hairline;
                _panel.BorderThickness = new Thickness(state.NeedsAttention ? 1 : 0.75);
                _button.Restyle();
            }

        }
    }
}