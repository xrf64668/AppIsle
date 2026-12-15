using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace AppIsle.Core;

public sealed record Entry(string Key, string Name, string? Target, string? IconPath = null, bool Manual = false)
{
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
    public required string Name { get; init; }
    public List<Tile> Tiles { get; set; } = [];

    public Tile Pin(string key)
    {
        var existing = Tiles.FirstOrDefault(t => t.Key == key);
        if (existing != null) return existing;
        var created = new Tile { Key = key, Color = Tiles.Count % 6 };
        Tiles.Add(created);
        return created;
    }

    public bool Move(string key, int destination)
    {
        int from = Tiles.FindIndex(t => t.Key == key);
        if (from < 0 || destination < 0 || destination >= Tiles.Count || from == destination) return false;
        var tile = Tiles[from];
        Tiles.RemoveAt(from);
        Tiles.Insert(destination, tile);
        return true;
    }
}

public sealed class Preferences
{
    public List<string> Groups { get; set; } = ["办公学习", "影音娱乐", "设计创作", "开发工具"];
    public Dictionary<string, string> Assignments { get; set; } = [];
    public Dictionary<string, int> Launches { get; set; } = [];
    public List<Workspace> Spaces { get; set; } = [];
    public List<string> Shortcuts { get; set; } = [];
    public int SpaceIndex { get; set; }
    public int View { get; set; }
    public bool RecordLaunches { get; set; } = true;
    public string InstallRoot { get; set; } = "";
    public string Theme { get; set; } = "浅色";
    public bool CheckUpdates { get; set; } = true;

    public string Group(Entry app) => Assignments.GetValueOrDefault(app.Key, app.SuggestedGroup);

    public void Record(Entry app)
    {
        if (RecordLaunches) Launches[app.Key] = Launches.GetValueOrDefault(app.Key) + 1;
    }

    public IEnumerable<Entry> Frequent(IEnumerable<Entry> entries) =>
        entries.Where(a => Launches.ContainsKey(a.Key)).OrderByDescending(a => Launches[a.Key])
               .ThenBy(a => a.Name).Take(5);

    public bool Matches(Entry app, string search) =>
        string.Join(" ", app.Name, app.ShortName, Group(app), app.Product?.Terms)
            .Contains(search.Trim(), StringComparison.OrdinalIgnoreCase);

    public void SeedSpaces(IReadOnlyList<Entry> apps)
    {
        if (Spaces.Count > 0 || apps.Count == 0) return;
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

// Each write replaces one small, versioned snapshot in a SQLite transaction.
public sealed class LibraryStore(string file)
{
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
        return cmd.ExecuteScalar() is string state
            ? JsonSerializer.Deserialize<Preferences>(state) ?? throw new InvalidDataException()
            : new Preferences();
    }

    public void Save(Preferences state)
    {
        using var db = Open();
        using var cmd = db.CreateCommand();
        cmd.CommandText = "INSERT OR REPLACE INTO settings(id,state) VALUES(1,$state)";
        cmd.Parameters.AddWithValue("$state", JsonSerializer.Serialize(state));
        cmd.ExecuteNonQuery();
    }
}

public readonly record struct Cell(int X, int Y, int Width, int Height);
public static class TileGrid
{
    public static IEnumerable<Cell> Pack(IEnumerable<TileSize> sizes, int columns)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(columns, 2);
        HashSet<(int x, int y)> used = [];
        foreach (var size in sizes)
        {
            var width = Math.Min(columns, size switch { TileSize.Small => 1, TileSize.Medium => 2, _ => 4 });
            var height = size switch { TileSize.Small => 1, TileSize.Large => 4, _ => 2 };
            for (int i = 0; ; i++)
            {
                var (x,y) = (i % columns, i / columns);
                if (x + width > columns) continue;
                var cells = (from dx in Enumerable.Range(x, width)
                             from dy in Enumerable.Range(y, height)
                             select (dx,dy)).ToArray();
                if (cells.Any(used.Contains)) continue;
                used.UnionWith(cells);
                yield return new Cell(x, y, width, height);
                break;
            }
        }
    }
}
