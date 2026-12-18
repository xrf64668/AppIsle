using AppIsle.Core;
using Microsoft.Win32;
using Windows.Management.Deployment;

namespace AppIsle;

internal static class InstalledApps
{
    const string RegistryPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    public static List<Entry> Enrich(List<Entry> launchers)
    {
        var records = new List<Installation>();
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var view in new[] { RegistryView.Registry64, RegistryView.Registry32 })
        {
            try
            {
                using var root = RegistryKey.OpenBaseKey(hive, view);
                using var uninstall = root.OpenSubKey(RegistryPath, writable: false);
                if (uninstall == null) continue;
                foreach (var key in uninstall.GetSubKeyNames())
                {
                    try
                    {
                        using var item = uninstall.OpenSubKey(key, writable: false);
                        if (item == null) continue;
                        string? Read(string name)
                        {
                            var text = item.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames)
                                ?.ToString()?.Trim();
                            return string.IsNullOrWhiteSpace(text) ? null : text;
                        }
                        var name = Read("DisplayName");
                        if (name == null || Read("SystemComponent") == "1" || Read("ParentKeyName") != null ||
                            Read("ReleaseType") is "Update" or "Hotfix" or "Security Update" or "Update Rollup") continue;
                        bool currentUser = hive == RegistryHive.CurrentUser;
                        string id = currentUser ? $"user:{key}" : $"machine:{view}:{key}";
                        bool removable = Read("NoRemove") != "1" &&
                            item.GetValueNames().Contains("UninstallString", StringComparer.OrdinalIgnoreCase);
                        records.Add(new Installation(id, name, Read("DisplayVersion"), Read("Publisher"),
                            LocalPath(Read("InstallLocation")), IconPath(Read("DisplayIcon")),
                            Installation.SizeInBytes(Read("EstimatedSize")), Installation.ParseDate(Read("InstallDate")),
                            Removable: removable, Scope: currentUser ? "当前用户" : "所有用户")
                            {Uninstaller=DesktopIdentity.UninstallFile(Read("UninstallString"))});
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                        System.Security.SecurityException or ArgumentException) { }
                }
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException) { }
        }
        AttachPackages(launchers);
        var apps = Inventory.Merge(launchers, records.OrderBy(r => r.Name));
        for (int i=0; i<apps.Count; i++)
        {
            var app = apps[i];
            if (!app.CanOpen || app.Install?.PackageFamily != null ||
                app is { Version: not null, Publisher: not null } ||
                LocalPath(app.Target) is not { } file || !file.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var version = System.Diagnostics.FileVersionInfo.GetVersionInfo(file);
                apps[i] = app with { FileVersion = version.FileVersion?.Trim(), Company = version.CompanyName?.Trim() };
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or
                System.ComponentModel.Win32Exception or ArgumentException) { }
        }
        return apps;
    }

    static void AttachPackages(List<Entry> apps)
    {
        var byFamily = new Dictionary<string,List<int>>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < apps.Count; i++)
        {
            var key = apps[i].Key;
            int split = key.IndexOf('!');
            if (split < 1 || apps[i].Manual || Path.IsPathFullyQualified(key)) continue;
            string family = key[..split];
            if (!byFamily.TryGetValue(family, out var ids)) byFamily[family] = ids = [];
            ids.Add(i);
        }
        if (byFamily.Count == 0) return;
        try
        {
            var manager = new PackageManager();
            foreach (var package in manager.FindPackagesForUser(string.Empty))
            {
                try
                {
                    var family = package.Id.FamilyName;
                    if (!byFamily.TryGetValue(family, out var indexes) || package.IsFramework || package.IsResourcePackage)
                        continue;
                    var v = package.Id.Version;
                    string? location = null, publisher = null;
                    DateOnly? date = null;
                    try { location = LocalPath(package.InstalledPath); } catch (Exception) { }
                    try { publisher = package.PublisherDisplayName; } catch (Exception) { }
                    try { date = DateOnly.FromDateTime(package.InstalledDate.LocalDateTime); } catch (Exception) { }
                    bool system=false;
                    try {system=package.SignatureKind==Windows.ApplicationModel.PackageSignatureKind.System;}
                    catch(Exception){ /* Some package registrations lack signature metadata. */ }
                    foreach (int index in indexes)
                    {
                        var app = apps[index];
                        var info = new Installation(family, app.Name, $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                            publisher, location, Installed: date, PackageFamily: family, Scope: "当前用户");
                        apps[index] = app with { Install = info, SystemPackage=system };
                    }
                }
                catch (Exception) { /* A package may be removed while enumeration is in progress. */ }
            }
        }
        catch (Exception) { /* Shell launchers remain usable if deployment metadata is unavailable. */ }
    }

    static string? LocalPath(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        var path = value.Trim().Trim('"');
        if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\' ||
            path.Contains('%') || path.AsSpan(2).Contains(':')) return null;
        try
        {
            var root = new DriveInfo(path[..3]);
            if (root.DriveType != DriveType.Fixed && root.DriveType != DriveType.Removable) return null;
            return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException) { return null; }
    }

    static string? IconPath(string? raw)
    {
        if (raw == null) return null;
        int comma = raw.LastIndexOf(',');
        if (comma >= 0 && int.TryParse(raw.AsSpan(comma + 1), out _)) raw = raw[..comma];
        var path = LocalPath(raw);
        return path != null && Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".ico" or ".dll" && File.Exists(path)
            ? path : null;
    }
}
