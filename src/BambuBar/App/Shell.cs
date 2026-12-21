using System.ComponentModel;
using System.IO;
using System.Windows;
using BambuBar.Platform;
using BambuBar.Protocol;
using BambuBar.Services;
using BambuBar.UI;

namespace BambuBar.App;

/// <summary>What views ask of the app: open the window on a page, hide the tray panel, quit. Implemented by
/// <see cref="AppHost"/>; snapshots run without one.</summary>
public interface IShell
{
    void ShowMainWindow(AppSection? section = null, DiscoveredPrinter? setup = null);
    void HideFlyout();
    void Quit();
    void AddWidget(UI.Widgets.WidgetSize size, string? serial);
}

public static class Shell
{
    public static IShell? Current { get; set; }

    public static void ShowMainWindow(AppSection? section = null, DiscoveredPrinter? setup = null)
    {
        if (section is { } s) Navigation.Shared.Section = s;
        if (setup is not null) Navigation.Shared.SetupCandidate = setup;
        Current?.ShowMainWindow(section, setup);
    }

    /// <summary>Opens the setup form to add another printer.</summary>
    public static void AddPrinter()
    {
        Navigation.Shared.AddingPrinter = true;
        Current?.ShowMainWindow(AppSection.Overview);
    }

    internal static async Task OpenCrealityPrintAsync(bool showDialogOnError = false)
    {
        try { await CrealityPrintLauncher.OpenAsync(); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            var message = "Could not open Creality Print: " + e.Message;
            if (showDialogOnError)
                MessageBox.Show(L10n.T(message), L10n.T("Open Creality Print"), MessageBoxButton.OK, MessageBoxImage.Warning);
            else
                PrinterStore.Shared.ShowToast(message, true);
        }
    }

    public static void HideFlyout() => Current?.HideFlyout();
    public static void Quit() => Current?.Quit();
    public static void AddWidget(UI.Widgets.WidgetSize size, string? serial = null) => Current?.AddWidget(size, serial);
}
