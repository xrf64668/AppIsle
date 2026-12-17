using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AppIsle.Core;

public sealed record Entry(string Key, string Name, string? Target, string? IconPath = null, bool Manual = false)
{
    public string? FileVersion { get; init; }
    public string? Company { get; init; }
    public string? Version => Install?.Version ?? FileVersion;
    public string? Publisher => Install?.Publisher ?? Company;
    public Installation? Install { get; init; }
    public bool InstallOnly { get; init; }
    public bool Missing { get; init; }
    public bool CanOpen => !InstallOnly && !Missing;
    public string? Folder => Install?.Location ?? (Target == null ? null : Path.GetDirectoryName(Target));
    public string? Drive => Folder is { Length: > 1 } path && path[1] == ':' ? path[..2].ToUpperInvariant() : null;
    public string Source => Install?.PackageFamily != null ? "Windows 应用包" :
        Install != null ? "桌面软件" : Manual ? "手动添加" : "系统入口";
    public Product? Product => Catalog.ForName(Name);
    public string SuggestedGroup => Product?.Group ?? Name switch
    {
        "记事本" or "Notepad" or "计算器" or "Calculator" or "便笺" or "Word" or "Excel" or "PowerPoint" => "办公学习",
        "照片" or "Photos" or "媒体播放器" or "Media Player" or "Xbox" => "影音娱乐",
        "画图" or "Paint" or "截图工具" or "Snipping Tool" or "Photoshop" => "设计创作",
        "终端" or "Terminal" or "Windows Terminal" or "Windows PowerShell" => "开发工具",
        _ => "未分组"
    };
    public string ShortName => Product?.Name switch
    {
        "Visual Studio Code" => "VS Code",
        "7-Zip" => "7-Zip",
        "Microsoft Edge" => "Edge",
        "Google Chrome" => "Chrome",
        _ => Name
    };
}

public enum TileSize { Small, Medium, Wide, Large }
public sealed class Tile
{
    public required string Key { get; init; }
    public TileSize Size { get; set; } = TileSize.Medium;
    public int Color { get; set; }
    public bool Label { get; set; } = true;
}

public sealed class Workspace
{
    public required string Name { get; set; }
    public List<Tile> Tiles { get; set; } = [];

    public Tile Pin(string key)
    {
        var existing = Tiles.FirstOrDefault(t => t.Key == key);
        if (existing != null) return existing;
        var created = new Tile { Key = key, Color = Tiles.Count % 6 };
        Tiles.Add(created);
        return created;
    }

    // Reorder only the slots in the filtered view. Hidden pins retain their positions.
    public bool MoveVisible(string key, string target, IReadOnlyList<Tile> visible)
    {
        if (key == target) return false;
        var included = visible.ToHashSet();
        var slots = Enumerable.Range(0, Tiles.Count).Where(i => included.Contains(Tiles[i])).ToArray();
        if (slots.Length != visible.Count) return false;
        int from = Array.FindIndex(slots, i => Tiles[i].Key == key);
        int to = Array.FindIndex(slots, i => Tiles[i].Key == target);
        if (from < 0 || to < 0) return false;
        var tile = Tiles[slots[from]];
        int step = Math.Sign(to - from);
        for (int i = from; i != to; i += step) Tiles[slots[i]] = Tiles[slots[i + step]];
        Tiles[slots[to]] = tile;
        return true;
    }

    public bool Move(string key, int destination) =>
        destination >= 0 && destination < Tiles.Count && MoveVisible(key, Tiles[destination].Key, Tiles);
}

public sealed class Preferences
{
    static readonly string[] Defaults = ["办公学习", "影音娱乐", "设计创作", "开发工具"];
    public List<string> Groups { get; set; } = [.. Defaults];
    public Dictionary<string, int> GroupColors { get; set; } = [];
    public Dictionary<string, string> SuggestedGroups { get; set; } = [];
    public Dictionary<string, string> Assignments { get; set; } = [];
    public Dictionary<string, int> Launches { get; set; } = [];
    public Dictionary<string, DateTimeOffset> LastLaunch { get; set; } = [];
    public List<Workspace> Spaces { get; set; } = [];
    public List<string> Shortcuts { get; set; } = [];
    public int SpaceIndex { get; set; }
    public int View { get; set; }
    public bool RecordLaunches { get; set; } = true;
    public string InstallRoot { get; set; } = "";
    public Dictionary<string,string> CategoryRoots { get; set; } = [];
    public Dictionary<string,ProductRule> ProductRules { get; set; } = [];
    public Dictionary<string,string> PackageCategories { get; set; } = [];
    public List<InstallRecord> InstallHistory { get; set; } = [];
    public List<DownloadRecord> Downloads { get; set; } = [];
    public string DownloadFolder { get; set; } = "";
    public HashSet<string> SavedProducts { get; set; } = [];
    public string Theme { get; set; } = "浅色";
    public bool CheckUpdates { get; set; } = true;
    public bool QuickHotKey { get; set; }
    public bool KeepInTray { get; set; }
    public Dictionary<string,string> SkippedUpdates { get; set; } = [];

    public string Group(Entry app)
    {
        var suggested = app.SuggestedGroup;
        return Assignments.GetValueOrDefault(app.Key, SuggestedGroups.GetValueOrDefault(suggested, suggested));
    }

    public int GroupColor(string name) => GroupColors.GetValueOrDefault(name, Math.Max(0, Groups.IndexOf(name))) % 6;

    public bool MoveGroup(string name, int delta)
    {
        int from = Groups.IndexOf(name), to = from + delta;
        if (from < 0 || to < 0 || to >= Groups.Count || from == to) return false;
        foreach (var group in Groups) GroupColors.TryAdd(group, GroupColor(group));
        Groups.RemoveAt(from);
        Groups.Insert(to, name);
        return true;
    }

    public bool ChangeGroup(string original, string? replacement)
    {
        int index = Groups.IndexOf(original);
        if (index < 0 || (replacement != null && (string.IsNullOrWhiteSpace(replacement) ||
            replacement == "未分组" || Groups.Any(g => g != original && g.Equals(replacement, StringComparison.OrdinalIgnoreCase)))))
            return false;

        foreach (var group in Groups) GroupColors.TryAdd(group, GroupColor(group));
        int tint = GroupColors[original];
        GroupColors.Remove(original);
        if (replacement == null) Groups.RemoveAt(index);
        else
        {
            Groups[index] = replacement;
            GroupColors[replacement] = tint;
        }

        string next = replacement ?? "未分组";
        foreach (var key in Assignments.Where(a => a.Value == original).Select(a => a.Key).ToArray())
            Assignments[key] = next;
        // Map original built-in categories directly, including apps discovered after a rename.
        foreach (var category in Defaults)
            if (SuggestedGroups.GetValueOrDefault(category, category) == original) SuggestedGroups[category] = next;
        return true;
    }

    public bool RemoveSpace(Workspace space)
    {
        if (Spaces.Count <= 1 || !Spaces.Contains(space)) return false;
        var selected = Spaces[SpaceIndex];
        Spaces.Remove(space);
        SpaceIndex = selected == space ? Math.Min(SpaceIndex, Spaces.Count - 1) : Spaces.IndexOf(selected);
        return true;
    }

    public void Record(Entry app)
    {
        if (!RecordLaunches || !app.CanOpen) return;
        Launches[app.Key] = Launches.GetValueOrDefault(app.Key) + 1;
        LastLaunch[app.Key] = DateTimeOffset.UtcNow;
    }

    public void SetRecording(bool enabled)
    {
        RecordLaunches = enabled;
        if (!enabled) { Launches.Clear(); LastLaunch.Clear(); }
    }

    public IEnumerable<Entry> Frequent(IEnumerable<Entry> entries) =>
        entries.Where(a => a.CanOpen && Launches.ContainsKey(a.Key)).OrderByDescending(a => Launches[a.Key])
               .ThenBy(a => a.Name).Take(5);

    public bool Matches(Entry app, string search)
    {
        if (string.IsNullOrWhiteSpace(search)) return true;
        var group = Group(app);
        return SearchText.Matches(search, app.Name, app.ShortName, group, SearchText.LocalTerms(app.Name),
            app.Install?.Name ?? "", app.Publisher ?? "", app.Version ?? "") ||
            app.Product?.Matches(search, group) == true;
    }

    public void SeedSpaces(IReadOnlyList<Entry> apps)
    {
        if (Spaces.Count > 0) return;
        apps = apps.Where(a => a.CanOpen).ToList();
        if (apps.Count == 0) return;
        foreach (var name in new[] { "日常", "工作", "娱乐" })
        {
            var space = new Workspace { Name = name };
            var candidates = apps.Where(a => name switch {
                "工作" => Group(a) is "办公学习" or "开发工具" or "设计创作",
                "娱乐" => Group(a) == "影音娱乐",
                _ => Group(a) != "未分组"
            });
            var initial = candidates.Take(9).ToList();
            if (name == "日常" && initial.Count < 5)
                initial = initial.Concat(apps).DistinctBy(a => a.Key).Take(9).ToList();
            foreach (var item in initial) space.Pin(item.Key);
            if (space.Tiles.Count > 0) space.Tiles[0].Size = TileSize.Wide;
            Spaces.Add(space);
        }
    }
}

public sealed class LayoutConflictException() : InvalidOperationException("布局已在其他窗口更改。");

// Compare the exact original JSON in the same statement as each write, including legacy layouts.
public sealed class LibraryStore(string file)
{
    private string? snapshot;

    private SqliteConnection Open()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        var db = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = file, Pooling = false }.ToString());
        db.Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "CREATE TABLE IF NOT EXISTS settings(id INTEGER PRIMARY KEY, state TEXT NOT NULL)";
        cmd.ExecuteNonQuery();
        return db;
    }

    public Preferences Load()
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "SELECT state FROM settings WHERE id=1";
        var raw = cmd.ExecuteScalar() as string;
        var state = raw == null ? new Preferences() :
            JsonSerializer.Deserialize<Preferences>(raw) ?? throw new InvalidDataException();
        snapshot = raw;
        return state;
    }

    public void Save(Preferences state)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        var next = JsonSerializer.Serialize(state);
        cmd.CommandText = snapshot == null
            ? "INSERT OR IGNORE INTO settings(id,state) VALUES(1,$state)"
            : "UPDATE settings SET state=$state WHERE id=1 AND state=$previous";
        if (snapshot != null) cmd.Parameters.AddWithValue("$previous", snapshot);
        cmd.Parameters.AddWithValue("$state", next);
        if (cmd.ExecuteNonQuery() != 1) throw new LayoutConflictException();
        snapshot = next;
    }
}

public readonly record struct Cell(int X, int Y, int Width, int Height);
public static class TileGrid
{
    public static IEnumerable<Cell> Pack(IEnumerable<TileSize> sizes, int columns)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 2);
        // Each shape can resume at its previous first fit. Occupied cells never become free.
        var rows = new List<bool[]>();
        var next = new Dictionary<TileSize, int>();
        foreach (var size in sizes)
        {
            var width = Math.Min(columns, size switch { TileSize.Small => 1, TileSize.Medium => 2, _ => 4 });
            var height = size switch { TileSize.Small => 1, TileSize.Large => 4, _ => 2 };
            for (int i = next.GetValueOrDefault(size); ; i++)
            {
                var (x, y) = (i % columns, i / columns);
                if (x + width > columns) continue;
                while (rows.Count < y + height) rows.Add(new bool[columns]);
                bool available = true;
                for (int row = y; row < y + height && available; row++)
                    available = !rows[row].AsSpan(x, width).Contains(true);
                if (!available) continue;
                for (int row = y; row < y + height; row++)
                    rows[row].AsSpan(x, width).Fill(true);
                next[size] = i + width;
                yield return new Cell(x, y, width, height);
                break;
            }
        }
    }
}
