using System.Globalization;

namespace AppIsle.Core;

public sealed record Installation(
    string Id, string Name, string? Version = null, string? Publisher = null,
    string? Location = null, string? Icon = null, long? Bytes = null, DateOnly? Installed = null,
    string? PackageFamily = null, bool Removable = true, string? Scope = null)
{
    [System.Text.Json.Serialization.JsonIgnore] public string? Uninstaller {get;init;}
    public bool InferredLocation {get;init;}

    public static DateOnly? ParseDate(string? value) =>
        DateOnly.TryParseExact(value, ["yyyyMMdd", "yyyy-MM-dd"], CultureInfo.InvariantCulture,
            DateTimeStyles.None, out var day) && day.Year >= 1980 ? day : null;

    public static long? SizeInBytes(string? kilobytes) =>
        long.TryParse(kilobytes, out var size) && size is > 0 and <= 4294967295 ? size * 1024 : null;

    public static string FormatSize(long? bytes) => bytes switch
    {
        null or <= 0 => "未提供",
        < 1048576 => $"{bytes / 1024d:0.#} KB",
        < 1073741824 => $"{bytes / 1048576d:0.#} MB",
        _ => $"{bytes / 1073741824d:0.##} GB"
    };
}

public static class Inventory
{
    static readonly StringComparer Same = StringComparer.OrdinalIgnoreCase;

    const int Corroborated=4;

    static bool Within(string file, string folder) =>
        file.StartsWith(folder.TrimEnd('\\', '/') + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);

    static int Evidence(Entry app, Installation info)
    {
        if (app.Install != null || app.Missing) return 0;
        var sameName = Same.Equals(DesktopIdentity.Title(info.Name), DesktopIdentity.Title(app.Name));
        if (app.Target is { } target)
        {
            if(info.Location!=null && !Within(target,info.Location) && !Same.Equals(target,info.Location))return 0;
            if (info.Icon != null && Same.Equals(target, info.Icon) &&
                target.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)) return sameName ? 6 : 5;
            if (info.Location != null)
            {
                if (sameName || !app.Manual && Same.Equals(DesktopIdentity.ProductName(info),DesktopIdentity.Title(app.Name)) &&
                    Same.Equals(Path.GetFileNameWithoutExtension(target),DesktopIdentity.ProductName(info))) return 3;
                if (app.Product is { } known && Catalog.ForName(DesktopIdentity.Title(info.Name)) == known) return 2;
            }
            else if(DesktopIdentity.Corroborates(app,info))return Corroborated;
            else if(info.Uninstaller!=null || info.Icon!=null)return 0;
        }
        // A user's arbitrary EXE must never acquire another program's uninstall identity by name.
        return sameName && !app.Manual ? 1 : 0;
    }

    public static List<Entry> Merge(IEnumerable<Entry> launchers, IEnumerable<Installation> desktop)
    {
        var apps = launchers.DistinctBy(a => a.Key, Same).ToList();
        var records = desktop.DistinctBy(i => i.Id, Same).ToList();
        // Match only unambiguous pairs. Keep legacy shell keys for layouts and user assignments.
        var claims = new List<(int App, Installation Record, int Score)>();
        for (int index = 0; index < apps.Count; index++)
        {
            var candidates = records.Select(info => (Record: info, Score: Evidence(apps[index], info)))
                .Where(item => item.Score > 0).OrderByDescending(item => item.Score).Take(2).ToArray();
            if (candidates.Length == 0 || candidates.Length > 1 && candidates[0].Score == candidates[1].Score) continue;
            claims.Add((index, candidates[0].Record, candidates[0].Score));
        }

        var used = new HashSet<string>(Same);
        foreach (var set in claims.GroupBy(c => c.Record.Id, Same))
        {
            var best = set.OrderByDescending(c => c.Score).ThenBy(c => apps[c.App].Manual).ToArray();
            if (best.Length > 1 && best[0].Score == best[1].Score &&
                apps[best[0].App].Manual == apps[best[1].App].Manual) continue;
            var match = best[0];
            if(match.Score==Corroborated)
            {
                var root=Path.GetDirectoryName(apps[match.App].Target!);
                if(records.Any(other=>other.Id!=match.Record.Id && (Same.Equals(other.Location,root) ||
                    Same.Equals(Path.GetDirectoryName(other.Uninstaller),root) ||
                    Same.Equals(Path.GetDirectoryName(other.Icon),root))))continue;
            }
            var record=match.Score==Corroborated ? match.Record with
                {Location=Path.GetDirectoryName(apps[match.App].Target!),InferredLocation=true} : match.Record;
            apps[match.App] = apps[match.App] with { Install = record };
            used.Add(match.Record.Id);
        }
        foreach (var record in records.Where(r => !used.Contains(r.Id)))
            apps.Add(new Entry("install:" + record.Id, record.Name, null, record.Icon)
                { Install = record, InstallOnly = true });
        return apps;
    }
}

public enum AppScope { All, Installed, Launchable }
public enum AppOrder { Default, Name, Installed, LastLaunch, Size, Frequency }
public enum AppStatus { All, Ungrouped, Recent, Inactive, Missing, Pinned, RecordOnly }

public sealed record LibraryQuery(AppScope Scope = AppScope.All, AppOrder Order = AppOrder.Default,
    string? Source = null, string? Drive = null, AppStatus Status = AppStatus.All, AppOrigin? Origin=null)
{
    public bool Filtered => Source != null || Drive != null || Status != AppStatus.All || Scope != AppScope.All;

    public List<Entry> Apply(IEnumerable<Entry> entries, Preferences state, string? group, string query,
        DateTimeOffset now)
    {
        var cutoff = now.AddDays(-30);
        var visible = entries.Where(a =>
            (group == null || state.Group(a) == group) && state.Matches(a, query) &&
            (Origin==null || state.Origin(a)==Origin) &&
            (Scope != AppScope.Installed || a.Install != null) &&
            (Scope != AppScope.Launchable || a.CanOpen) &&
            (Source == null || (Source == "手动添加" ? a.Manual : a.Source == Source)) &&
            (Drive == null || Drive == a.Drive) &&
            (Status switch
            {
                AppStatus.Ungrouped => state.Group(a) == "未分组",
                AppStatus.Recent => a.Install?.Installed >= DateOnly.FromDateTime(cutoff.LocalDateTime)
                    && a.Install?.Installed <= DateOnly.FromDateTime(now.LocalDateTime),
                AppStatus.Inactive => state.LastLaunch.TryGetValue(a.Key, out var last) && last <= cutoff,
                AppStatus.Missing => a.Missing,
                AppStatus.Pinned => state.Spaces.Any(w => w.Tiles.Any(t => t.Key == a.Key)),
                AppStatus.RecordOnly => a.InstallOnly,
                _ => true
            }));
        return (Order switch
        {
            AppOrder.Name => visible.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase),
            AppOrder.Installed => visible.OrderByDescending(a => a.Install?.Installed).ThenBy(a => a.Name),
            AppOrder.LastLaunch => visible.OrderByDescending(a => state.LastLaunch.GetValueOrDefault(a.Key)).ThenBy(a => a.Name),
            AppOrder.Size => visible.OrderByDescending(a => a.Install?.Bytes).ThenBy(a => a.Name),
            AppOrder.Frequency => visible.OrderByDescending(a => state.Launches.GetValueOrDefault(a.Key)).ThenBy(a => a.Name),
            _ => visible
        }).ToList();
    }
}

public sealed class LibrarySelection
{
    public HashSet<string> Keys { get; } = new();
    string? anchor;

    public void Clear() { Keys.Clear(); anchor = null; }
    public void All(List<Entry> rows)
    {
        Clear();
        Keys.UnionWith(rows.Select(a => a.Key));
        anchor = rows.FirstOrDefault()?.Key;
    }

    public void Select(List<Entry> rows, Entry entry, bool range, bool additive, string? previous)
    {
        int start = rows.FindIndex(a => a.Key == (anchor ?? previous));
        int end = rows.FindIndex(a => a.Key == entry.Key);
        if (end < 0) return;
        if (range && start >= 0)
        {
            anchor = rows[start].Key;
            if (!additive) Keys.Clear();
            for (int i = Math.Min(start, end); i <= Math.Max(start, end); i++) Keys.Add(rows[i].Key);
        }
        else
        {
            anchor = entry.Key;
            if (!Keys.Add(entry.Key)) Keys.Remove(entry.Key);
        }
    }
}

public static class LibraryExport
{
    static string Field(string? text)
    {
        string value = (text ?? "").Replace('\r', ' ').Replace('\n', ' ').Replace('\t',' ');
        if (value.TrimStart() is [ '=' or '+' or '-' or '@', .. ]) value = "'" + value;
        return "\"" + value.Replace("\"", "\"\"") + "\"";
    }

    public static IEnumerable<string> Csv(IEnumerable<Entry> apps, Preferences state)
    {
        yield return "应用名称,版本,发布者,类型,分组,安装或维护日期,估算大小（字节）,可启动";
        foreach (var app in apps)
        {
            var info = app.Install;
            string?[] fields = [app.Name, app.Version, app.Publisher, app.Source, state.Group(app),
                info?.Installed?.ToString("yyyy-MM-dd"), info?.Bytes?.ToString(), app.CanOpen ? "是" : "否"];
            yield return string.Join(",", fields.Select(Field));
        }
    }
}
