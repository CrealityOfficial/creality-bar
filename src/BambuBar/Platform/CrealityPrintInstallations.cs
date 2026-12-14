using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Security;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;

namespace BambuBar.Platform;

internal static class CrealityPrintInstallations
{
    internal const string ProcessName = "CrealityPrint";
    private const string Executable = ProcessName + ".exe";
    private const string CurrentVersionKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\";
    private const string UserAssistKey = CurrentVersionKey + @"Explorer\UserAssist\";
    private const uint KnownFolderDontVerify = 0x4000;
    private const uint ShellLinkRawPath = 4;
    private static readonly string[] ShellHistoryKeys =
    [
        "{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}",
        "{F4E57C4B-2036-45F0-A9AB-443BCFE33D9F}"
    ];
    private static readonly Regex PrintName = new(@"^Creality\s*Print(?:$|[\s_-]*(?:\d|Alpha\b|Beta\b|Preview\b|Release\b|RC\b))", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private static readonly Regex VersionNumber = new(@"\d+(?:\.\d+){0,3}", RegexOptions.CultureInvariant);
    private static readonly Regex ExecutablePath = new(@"^\s*""?([^""]*?\\CrealityPrint\.exe)(?:""\s*|\s*)(?:,\s*-?\d+\s*)?$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    internal static bool IsAvailable(string? path) => IsCrealityPrintPath(path) && File.Exists(path);

    internal static string? FindHighestVersion()
    {
        var installations = new Dictionary<string, Version>(StringComparer.OrdinalIgnoreCase);
        void Add(string? path, string? displayVersion = null, string? displayName = null)
        {
            if (path is null || !IsAvailable(path)) return;
            var version = ReadVersion(path, displayVersion, displayName);
            if (!installations.TryGetValue(path, out var previous) || version > previous)
                installations[path] = version;
        }

        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var appPath = root.OpenSubKey(CurrentVersionKey + @"App Paths\" + Executable);
                Add(ParseExecutablePath(appPath?.GetValue(null) as string));
                using var uninstall = root.OpenSubKey(CurrentVersionKey + "Uninstall");
                foreach (var name in uninstall?.GetSubKeyNames() ?? [])
                {
                    using var entry = uninstall!.OpenSubKey(name);
                    var displayName = entry?.GetValue("DisplayName") as string;
                    if (displayName is null || !PrintName.IsMatch(displayName)) continue;

                    var version = entry!.GetValue("DisplayVersion") as string;
                    Add(ParseExecutablePath(entry.GetValue("DisplayIcon") as string), version, displayName);
                    if (entry.GetValue("InstallLocation") is string location && !string.IsNullOrWhiteSpace(location))
                        Add(Path.Combine(location.Trim().Trim('"'), Executable), version, displayName);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }
        }

        var localPrograms = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "Programs");
        var programFolders = new[]
        {
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
            localPrograms
        };
        var roots = programFolders.Where(Path.IsPathFullyQualified)
            .SelectMany(folder => new[] { folder, Path.Combine(folder, "Creality") })
            .Concat(DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed).Select(d => d.RootDirectory.FullName));
        foreach (var root in roots.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            try
            {
                if (!Directory.Exists(root)) continue;
                foreach (var dir in Directory.EnumerateDirectories(root, "Creality*"))
                    if (PrintName.IsMatch(Path.GetFileName(dir))) Add(Path.Combine(dir, Executable));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        foreach (var folder in new[] { Environment.SpecialFolder.Programs, Environment.SpecialFolder.CommonPrograms })
        {
            var root = Environment.GetFolderPath(folder);
            if (!Directory.Exists(root)) continue;
            try
            {
                var options = new EnumerationOptions { RecurseSubdirectories = true, MaxRecursionDepth = 2 };
                foreach (var link in Directory.EnumerateFiles(root, "*Creality*Print*.lnk", options))
                {
                    var name = Path.GetFileNameWithoutExtension(link);
                    if (PrintName.IsMatch(name)) Add(ReadShortcutTarget(link), displayName: name);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }

        return installations.OrderByDescending(i => i.Value)
            .ThenBy(i => i.Key, StringComparer.OrdinalIgnoreCase).Select(i => i.Key).FirstOrDefault();
    }

    // Windows Explorer keeps per-user GUI launch history, including launches made while Monitor was closed.
    internal static CrealityPrintLauncher.ManualLaunch? FindLastShellLaunch()
    {
        CrealityPrintLauncher.ManualLaunch? latest = null;
        foreach (var key in ShellHistoryKeys)
        {
            try
            {
                using var values = Registry.CurrentUser.OpenSubKey(UserAssistKey + key + @"\Count");
                if (values is null) continue;
                foreach (var name in values.GetValueNames())
                {
                    var decoded = Rot13(name);
                    var isLink = decoded.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
                    if (!decoded.EndsWith(@"\" + Executable, StringComparison.OrdinalIgnoreCase) &&
                        !(isLink && decoded.Contains("Creality", StringComparison.OrdinalIgnoreCase) &&
                            decoded.Contains("Print", StringComparison.OrdinalIgnoreCase))) continue;
                    // The Windows 10/11 UserAssist entry stores the last execution FILETIME at offset 60.
                    if (values.GetValue(name) is not byte[] { Length: 72 } data) continue;
                    var fileTime = BitConverter.ToInt64(data, 60);
                    if (fileTime <= 0 || fileTime > DateTime.UtcNow.ToFileTimeUtc()) continue;
                    var utc = DateTime.FromFileTimeUtc(fileTime);
                    if (latest is not null && latest.StartedUtc >= utc) continue;

                    var target = ExpandKnownFolder(decoded);
                    if (isLink && target is not null) target = ReadShortcutTarget(target);
                    if (target is not null && IsCrealityPrintPath(target))
                        latest = new CrealityPrintLauncher.ManualLaunch(target, utc);
                }
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or SecurityException) { }
        }
        return latest;
    }

    internal static Version ReadVersion(string path, string? displayVersion = null, string? displayName = null)
    {
        FileVersionInfo? file = null;
        try { file = FileVersionInfo.GetVersionInfo(path); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }

        var fileVersion = ParseVersion(file?.ProductVersion) ?? ParseVersion(file?.FileVersion);
        var registeredVersion = ParseVersion(displayVersion);
        var folderVersion = ParseVersion(Path.GetFileName(Path.GetDirectoryName(path)));
        var labelVersion = ParseVersion(displayName);
        // Some releases store only a build number in their executable metadata.
        return fileVersion ?? registeredVersion ?? folderVersion ?? labelVersion ?? new Version(0, 0, 0, 0);
    }

    private static Version? ParseVersion(string? value)
    {
        if (value is null || !Version.TryParse(VersionNumber.Match(value).Value, out var v)) return null;
        return new Version(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
    }

    private static string? ParseExecutablePath(string? value)
    {
        if (value is null) return null;
        var match = ExecutablePath.Match(value);
        return match.Success ? match.Groups[1].Value : null;
    }

    private static bool IsCrealityPrintPath(string? path) =>
        path is not null && Path.IsPathFullyQualified(path) &&
        string.Equals(Path.GetFileName(path), Executable, StringComparison.OrdinalIgnoreCase);

    private static string Rot13(string value) => string.Create(value.Length, value, static (result, source) =>
    {
        for (var i = 0; i < source.Length; i++)
        {
            var c = source[i];
            result[i] = c switch
            {
                >= 'a' and <= 'z' => (char)('a' + (c - 'a' + 13) % 26),
                >= 'A' and <= 'Z' => (char)('A' + (c - 'A' + 13) % 26),
                _ => c,
            };
        }
    });

    private static string? ExpandKnownFolder(string path)
    {
        if (!path.StartsWith('{')) return path;
        var closing = path.IndexOf('}');
        if (closing < 0 || !Guid.TryParse(path[..(closing + 1)], out var id)) return null;
        var result = SHGetKnownFolderPath(in id, KnownFolderDontVerify, IntPtr.Zero, out var folder);
        try { return result == 0 ? Marshal.PtrToStringUni(folder) + path[(closing + 1)..] : null; }
        finally { Marshal.FreeCoTaskMem(folder); }
    }

    private static string? ReadShortcutTarget(string path)
    {
        if (!File.Exists(path)) return null;
        object? link = null;
        try
        {
            link = new ShellLink();
            ((IPersistFile)link).Load(path, 0);
            var target = new StringBuilder(32768);
            return ((IShellLink)link).GetPath(target, target.Capacity, IntPtr.Zero, ShellLinkRawPath) == 0
                ? Environment.ExpandEnvironmentVariables(target.ToString()) : null;
        }
        catch (COMException) { return null; }
        finally { if (link is not null) Marshal.ReleaseComObject(link); }
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath(in Guid id, uint flags, IntPtr token, out IntPtr path);

    [ComImport, Guid("00021401-0000-0000-C000-000000000046")]
    private class ShellLink { }

    [ComImport, Guid("000214F9-0000-0000-C000-000000000046"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IShellLink
    {
        [PreserveSig]
        int GetPath([Out, MarshalAs(UnmanagedType.LPWStr)] StringBuilder path, int maxPath, IntPtr findData, uint flags);
    }
}
