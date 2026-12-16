namespace AppIsle.Core;

public sealed record Product(string Name, string Terms, string Group, string Url, string Folder, params string[] Aliases)
{
    public Uri Site { get; } = new(Url);
    public string DirectoryName => Folder.StartsWith("WinGet.",StringComparison.Ordinal) ? Folder.Split('.')[^1] : Folder;
    public string Category => Folder switch
    {
        "WeChat" or "QQ" or "Teams" or "TencentMeeting" or "Feishu" or "DingTalk" or "Thunderbird" => "沟通协作",
        "Edge" or "Chrome" or "Firefox" or "Brave" => "浏览器",
        "7-Zip" or "PeaZip" or "PowerToys" or "Everything" or "ShareX" => "实用工具",
        "Python" or "NodeJS" or "dotnet" or "Java" or "Go" or "Rust" => "开发环境",
        _ => Group
    };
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
        var normalized = query.Contains('+') || query.Contains('#') ? "" : Compact(query);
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
        new("Firefox","火狐浏览器 上网","办公学习","https://www.firefox.com/","Firefox","Mozilla Firefox"),
        new("Visual Studio Code","写代码 编程 编辑器","开发工具","https://code.visualstudio.com/download","VSCode","VS Code","VSCode","Microsoft Visual Studio Code"),
        new("Git","版本控制 代码管理","开发工具","https://gitforwindows.org/","Git","Git Bash","Git GUI","Git CMD","Git for Windows"),
        new("Python","脚本 编程","开发工具","https://www.python.org/downloads/windows/","Python"),
        new("Node.js","JavaScript 开发 运行环境","开发工具","https://nodejs.org/en/download","NodeJS"),
        new("PowerToys","窗口布局 效率工具","开发工具","https://learn.microsoft.com/windows/powertoys/","PowerToys","Microsoft PowerToys"),
        new("GitHub Desktop","版本控制 代码仓库","开发工具","https://github.com/apps/desktop","GitHubDesktop"),
        new("Obsidian","笔记 写作 知识库","办公学习","https://obsidian.md/download","Obsidian"),
        new("Notion","笔记 协作 文档","办公学习","https://www.notion.com/desktop","Notion"),
        new("Figma","界面设计 原型","设计创作","https://www.figma.com/downloads/","Figma"),
        new("Blender","建模 动画 渲染 3D","设计创作","https://www.blender.org/download/","Blender"),
        new("Krita","绘画 插画 画图","设计创作","https://krita.org/","Krita"),
        new("VLC","看视频 播放器 影音","影音娱乐","https://www.videolan.org/vlc/","VLC","VLC media player"),
        new("网易云音乐","听歌 播放音乐","影音娱乐","https://music.163.com/#/download","CloudMusic","CloudMusic"),
        new("Spotify","听歌 播放音乐","影音娱乐","https://www.spotify.com/download/windows/","Spotify","Spotify Music"),
        new("Steam","游戏","影音娱乐","https://store.steampowered.com/about/","Steam"),
        new("LibreOffice","办公套件 · 文档 表格 演示 Word Excel PPT","办公学习","https://www.libreoffice.org/download/","LibreOffice"),
        new("WPS Office","金山办公 · 文档 表格 演示 PDF","办公学习","https://www.wps.cn/","WPS","WPS"),
        new("SumatraPDF","轻量阅读 · PDF 电子书 EPUB","办公学习","https://www.sumatrapdfreader.org/download-free-pdf-viewer","SumatraPDF","Sumatra PDF"),
        new("Zotero","论文管理 · 参考文献 引用","办公学习","https://www.zotero.org/download/","Zotero"),
        new("Microsoft Teams","团队聊天 · 在线会议 协作","办公学习","https://www.microsoft.com/microsoft-teams/download-app","Teams","Teams"),
        new("腾讯会议","视频会议 · 远程协作 屏幕共享","办公学习","https://meeting.tencent.com/download/","TencentMeeting","Tencent Meeting"),
        new("飞书","团队沟通 · 在线文档 日历","办公学习","https://www.feishu.cn/download","Feishu","Feishu"),
        new("钉钉","团队沟通 · 考勤 在线会议","办公学习","https://www.dingtalk.com/download","DingTalk","DingTalk"),
        new("Thunderbird","电子邮件 · 邮箱 日历","办公学习","https://www.thunderbird.net/","Thunderbird","Mozilla Thunderbird"),
        new("Brave","浏览器 · 上网 隐私浏览","办公学习","https://brave.com/download/","Brave","Brave Browser"),
        new("Everything","本地搜索 · 快速查找文件","办公学习","https://www.voidtools.com/downloads/","Everything"),
        new("ShareX","截图 · 录屏 屏幕捕获","办公学习","https://getsharex.com/downloads","ShareX"),
        new("PowerShell","命令行 · 脚本 自动化","开发工具","https://learn.microsoft.com/powershell/scripting/install/install-powershell-on-windows","PowerShell"),
        new(".NET SDK","微软开发环境 · C# CSharp dotnet","开发工具","https://dotnet.microsoft.com/download","dotnet","Microsoft .NET SDK"),
        new("Eclipse Temurin","Java 开发环境 · OpenJDK JDK","开发工具","https://adoptium.net/temurin/releases/","Java","Eclipse Temurin JDK"),
        new("Go","编程语言 · Golang 开发环境","开发工具","https://go.dev/dl/","Go","Go Programming Language"),
        new("Rust","编程语言 · Rustup Cargo 开发环境","开发工具","https://rustup.rs/","Rust","Rustup"),
        new("Visual Studio","集成开发环境 · C++ C# IDE","开发工具","https://visualstudio.microsoft.com/downloads/","VisualStudio"),
        new("IntelliJ IDEA","代码编辑器 · Java Kotlin IDE","开发工具","https://www.jetbrains.com/idea/download/","IntelliJIDEA"),
        new("PyCharm","代码编辑器 · Python IDE","开发工具","https://www.jetbrains.com/pycharm/download/","PyCharm"),
        new("Sublime Text","文本编辑 · 写代码","开发工具","https://www.sublimetext.com/download","SublimeText"),
        new("Android Studio","安卓应用开发 · Kotlin IDE","开发工具","https://developer.android.com/studio","AndroidStudio"),
        new("GIMP","修图 · 图像编辑 照片处理","设计创作","https://www.gimp.org/downloads/","GIMP"),
        new("Inkscape","矢量绘图 · SVG 插画","设计创作","https://inkscape.org/release/","Inkscape"),
        new("OBS Studio","录屏 · 直播 视频录制","影音娱乐","https://obsproject.com/download","OBS","OBS Studio (64bit)"),
        new("Audacity","录音 · 音频剪辑 音乐编辑","影音娱乐","https://www.audacityteam.org/download/windows/","Audacity"),
        new("HandBrake","视频转码 · 压缩视频","影音娱乐","https://handbrake.fr/downloads.php","HandBrake"),
        new("Kdenlive","视频剪辑 · 剪视频","影音娱乐","https://kdenlive.org/download/","Kdenlive")
    ];

    public static IReadOnlyList<string> Categories { get; } =
        ["办公学习", "沟通协作", "浏览器", "实用工具", "开发工具", "开发环境", "设计创作", "影音娱乐"];

    public static Product? ById(string id) => All.FirstOrDefault(p=>p.Folder==id);

    // Search aliases must not change local application detection or installation identity.
    public static string SearchTerm(string query)
    {
        var input = query.Trim();
        foreach(var suffix in new[]{"官方网站下载","官方下载安装","官网下载","官方下载","官方网站","官网","下载"})
            if(input.Length > suffix.Length && input.EndsWith(suffix,StringComparison.Ordinal))
            { input = input[..^suffix.Length].TrimEnd(); break; }
        return input.ToLowerInvariant() switch
        {
            "谷歌" or "谷歌浏览器" or "chrome浏览器" => "Google Chrome",
            "火狐" or "火狐浏览器" or "huohu" => "Firefox",
            "微软浏览器" or "微软edge" or "edge浏览器" => "Microsoft Edge",
            "微信电脑版" or "电脑版微信" or "微信pc版" => "微信",
            "腾讯qq" or "qq电脑版" => "QQ",
            "7zip" => "7-Zip",
            "vs code" or "vscode" => "Visual Studio Code",
            _ => input
        };
    }

    public static IEnumerable<Product> Search(string query, string? category = null)
    {
        var input = SearchTerm(query);
        var exact = ForName(input);
        var words = input.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries);
        bool Match(Product p, string term) => p.Matches(term,p.Category);
        return All.Where(p => (category == null || p.Category == category) &&
            (Match(p, input) || words.All(word => Match(p, word))))
            .OrderBy(p => input.Length == 0 ? 0 :
                p == exact || p.Folder.Equals(input, StringComparison.OrdinalIgnoreCase) ? 0 :
                p.Name.StartsWith(input, StringComparison.OrdinalIgnoreCase) ? 1 :
                p.Name.Contains(input, StringComparison.OrdinalIgnoreCase) ? 2 : 3);
    }

    public static Product? ForName(string name) => All.FirstOrDefault(p =>
        p.Name.Equals(name, StringComparison.OrdinalIgnoreCase) ||
        p.Aliases.Contains(name, StringComparer.OrdinalIgnoreCase));

    public static string Plan(string root, Product product) => InstallPaths.Target(root, product.Folder);
}
