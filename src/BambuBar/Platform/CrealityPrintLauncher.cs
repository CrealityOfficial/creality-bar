using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using BambuBar.Services;

namespace BambuBar.Platform;

internal static class CrealityPrintLauncher
{
    private const string ManualLaunchKey = "crealityPrintManualLaunch";
    private const string MonitorLaunchesKey = "crealityPrintMonitorLaunches";
    private static readonly int SessionId = GetCurrentSessionId();
    private static bool _opening;
    private static int _observing;
    private static long _lastObservedTick;

    internal sealed record ManualLaunch(string Path, DateTime StartedUtc);
    private sealed record ProcessIdentity(int Id, DateTime StartedUtc);
    private sealed record RunningPrint(string Path, ProcessIdentity Identity);

    // AppHost calls this while Monitor is in the tray as well as when its window is visible.
    internal static void ObserveManualStarts() => RememberManualStart(FindRunning());

    internal static void ObserveManualStartsAsync()
    {
        var now = Environment.TickCount64;
        if (now - Volatile.Read(ref _lastObservedTick) < 5000) return;
        if (Interlocked.Exchange(ref _observing, 1) != 0) return;
        Volatile.Write(ref _lastObservedTick, now);
        _ = Task.Run(() =>
        {
            try { ObserveManualStarts(); }
            finally { Volatile.Write(ref _observing, 0); }
        });
    }

    internal static async Task OpenAsync()
    {
        if (_opening) return;
        _opening = true;
        try
        {
            var shellLaunch = await Task.Run(CrealityPrintInstallations.FindLastShellLaunch);
            RememberManualStart(FindRunning(), shellLaunch);

            var manual = SettingsStore.Shared.Get<ManualLaunch>(ManualLaunchKey);
            var path = CrealityPrintInstallations.IsAvailable(manual?.Path)
                ? manual!.Path
                : await Task.Run(CrealityPrintInstallations.FindHighestVersion);
            if (path is null) return;

            if (await ActivateRunningAsync(path)) return;

            // Launch the executable directly so Explorer doesn't register the click as a manual launch.
            using var process = Process.Start(new ProcessStartInfo(path)
            {
                UseShellExecute = false,
                WorkingDirectory = Path.GetDirectoryName(path)!
            });
            if (process is null) return;

            try
            {
                var activeIds = FindRunning().Select(p => p.Identity).ToHashSet();
                var previous = SettingsStore.Shared.Get<ProcessIdentity[]>(MonitorLaunchesKey) ?? [];
                var identity = new ProcessIdentity(process.Id, process.StartTime.ToUniversalTime());
                SettingsStore.Shared.SetObject(MonitorLaunchesKey, previous.Where(activeIds.Contains).Append(identity).ToArray());
            }
            catch (Exception e) when (e is InvalidOperationException or Win32Exception)
            {
                // A short-lived process may have exited before its creation time could be read.
            }
        }
        finally
        {
            _opening = false;
        }
    }

    private static void RememberManualStart(RunningPrint[] running, ManualLaunch? shellLaunch = null)
    {
        if (running.Length == 0 && shellLaunch is null) return;
        var settings = SettingsStore.Shared;
        var saved = settings.Get<ManualLaunch>(ManualLaunchKey);
        var fromMonitor = settings.Get<ProcessIdentity[]>(MonitorLaunchesKey) ?? [];
        var newestExternal = running.Where(p => !fromMonitor.Contains(p.Identity)).MaxBy(p => p.Identity.StartedUtc);
        var newest = shellLaunch;
        if (newestExternal is not null && (newest is null || newestExternal.Identity.StartedUtc > newest.StartedUtc))
            newest = new ManualLaunch(newestExternal.Path, newestExternal.Identity.StartedUtc);

        if (newest is not null && (saved is null || newest.StartedUtc > saved.StartedUtc))
            settings.SetObject(ManualLaunchKey, newest);
    }

    private static async Task<bool> ActivateRunningAsync(string path)
    {
        for (var attempt = 0; attempt < 10; attempt++)
        {
            var running = FindRunning().Where(p => StringComparer.OrdinalIgnoreCase.Equals(p.Path, path)).ToArray();
            if (running.Length == 0) return false;

            foreach (var instance in running)
            {
                try
                {
                    using var process = Process.GetProcessById(instance.Identity.Id);
                    if (process.StartTime.ToUniversalTime() != instance.Identity.StartedUtc) continue;
                    var window = process.MainWindowHandle;
                    if (window == IntPtr.Zero) continue;

                    if (Native.IsIconic(window)) Native.ShowWindowAsync(window, Native.SW_RESTORE);
                    if (!Native.SetForegroundWindow(window)) Native.FlashWindow(window, true);
                    return true;
                }
                catch (Exception e) when (e is ArgumentException or InvalidOperationException or Win32Exception)
                {
                    // A process may exit while its window is being located.
                }
            }

            await Task.Delay(150);
        }
        // A running instance may still be starting; leave it to finish opening its window.
        return true;
    }

    private static int GetCurrentSessionId()
    {
        using var process = Process.GetCurrentProcess();
        return process.SessionId;
    }

    private static RunningPrint[] FindRunning()
    {
        List<RunningPrint> running = [];
        foreach (var process in Process.GetProcessesByName(CrealityPrintInstallations.ProcessName))
        {
            using (process)
            {
                try
                {
                    if (process.SessionId == SessionId && process.MainModule?.FileName is { } path)
                    {
                        var identity = new ProcessIdentity(process.Id, process.StartTime.ToUniversalTime());
                        running.Add(new RunningPrint(path, identity));
                    }
                }
                catch (Exception e) when (e is InvalidOperationException or Win32Exception or NotSupportedException)
                {
                    // The process may have exited, or Windows may restrict access to it.
                }
            }
        }
        return [.. running];
    }
}
