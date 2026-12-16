namespace AppIsle.Core;

public sealed record Product(string Name, string Terms, string Group, string Url, string Folder, params string[] Aliases)
{
    public Uri Site { get; } = new(Url);
    public bool Matches(string text) => Matches(text, Group);
    internal bool Matches(string text, string group) =>
        SearchText.Matches(text, Name, Terms, group, Site.Host, Folder, string.Join(" ", Aliases), SearchText.LocalTerms(Name));
}

internal static class SearchText
{
    // Match punctuation and spacing variants only for search, never for assigning publisher links.
    static string Compact(string text) => new(text.Where(char.IsLetterOrDigit).ToArray());

    internal static bool Matches(string input, params string[] fields)
    {
        var query = input.Trim();
        if (query.Length == 0) return true;
        var normalized = Compact(query);
        return fields.Any(field => field.Contains(query, StringComparison.OrdinalIgnoreCase) ||
            (normalized.Length > 0 && Compact(field).Contains(normalized, StringComparison.OrdinalIgnoreCase)));
    }

    internal static string LocalTerms(string name) => name.ToLowerInvariant() switch
    {
        "微信" => "wx weixin wechat",
        "firefox" => "huohu",
        "计算器" or "calculator" => "计算器 calculator jisuanqi jsq",
        "记事本" or "notepad" => "记事本 notepad jishiben jsb",
        "画图" or "paint" => "画图 paint huatu",
        "终端" or "terminal" or "windows terminal" => "终端 terminal zhongduan",
        _ => ""
    };
}

public static class Catalog
{
    // Only curated HTTPS publisher pages. Never infer destinations from local shortcut names.
    public static IReadOnlyList<Product> All { get; } = [
        new("7-Zip","压缩和解压文件 ZIP RAR", "办公学习","https://www.7-zip.org/", "7-Zip","7-Zip File Manager"),
        new("PeaZip","压缩和解压文件 ZIP RAR", "办公学习","https://peazip.github.io/", "PeaZip"),
        new("微信","聊天 通讯 传文件","办公学习","https://weixin.qq.com/","WeChat","WeChat","Weixin"),
        new("QQ","聊天 通讯 传文件","办公学习","https://im.qq.com/","QQ"),
        new("Microsoft Edge","浏览器 上网","办公学习","https://www.microsoft.com/edge/download","Edge","Edge"),
        new("Google Chrome","谷歌浏览器 上网","办公学习","https://www.google.com/chrome/","Chrome","Chrome"),
        new("Firefox","火狐浏览器 上网","办公学习","https://www.mozilla.org/firefox/","Firefox","Mozilla Firefox"),
        new("Visual Studio Code","写代码 编程 编辑器","开发工具","https://code.visualstudio.com/download","VSCode","VS Code","VSCode"),
        new("Git","版本控制 代码管理","开发工具","https://git-scm.com/downloads/win","Git","Git Bash","Git GUI","Git CMD"),
        new("Python","脚本 编程","开发工具","https://www.python.org/downloads/windows/","Python"),
        new("Node.js","JavaScript 开发 运行环境","开发工具","https://nodejs.org/en/download","NodeJS"),
        new("PowerToys","窗口布局 效率工具","开发工具","https://learn.microsoft.com/windows/powertoys/","PowerToys","Microsoft PowerToys"),
        new("GitHub Desktop","版本控制 代码仓库","开发工具","https://desktop.github.com/","GitHubDesktop"),
        new("Obsidian","笔记 写作 知识库","办公学习","https://obsidian.md/download","Obsidian"),
        new("Notion","笔记 协作 文档","办公学习","https://www.notion.com/desktop","Notion"),
        new("Figma","界面设计 原型","设计创作","https://www.figma.com/downloads/","Figma"),
        new("Blender","建模 动画 渲染 3D","设计创作","https://www.blender.org/download/","Blender"),
        new("Krita","绘画 插画 画图","设计创作","https://krita.org/","Krita"),
        new("VLC","看视频 播放器 影音","影音娱乐","https://www.videolan.org/vlc/","VLC","VLC media player"),
        new("网易云音乐","听歌 播放音乐","影音娱乐","https://music.163.com/#/download","CloudMusic","CloudMusic"),
        new("Spotify","听歌 播放音乐","影音娱乐","https://www.spotify.com/download/windows/","Spotify","Spotify Music"),
        new("Steam","游戏","影音娱乐","https://store.steampowered.com/about/","Steam")
    ];

    public static Product? ForName(string name) => All.FirstOrDefault(p =>
        p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
        p.Aliases.Contains(name, StringComparer.OrdinalIgnoreCase));

    public static string Plan(string root, Product product)
    {
        if (!Path.IsPathFullyQualified(root) || !Path.Exists(root) || !Directory.Exists(root))
            throw new DirectoryNotFoundException("请先选择现有的应用目录。");
        return Path.Combine(root, product.Folder);
    }
}
