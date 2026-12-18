namespace AppIsle.Core;

// Never retain the shell command or its arguments.
public sealed record AppAssociation(string Name,string? ProgramId)
{
    public string? ProtocolStamp {get;init;}
}

// Receipts describe completed operations, not observed folders or private file names.
public sealed record CleanupReceipt(string App,DateTimeOffset When,int Completed,int Attempted,long Bytes,int RegistryBackups);

// Only a user-requested uninstall can remove pins. A failed scan by itself is never proof of removal.
public sealed record RemovalReview(Installation App,string[] Keys,string? Target,bool Unpin,bool Reviewed=false)
{
    public Guid? InstallId {get;init;}
    public bool StaleChanges {get;init;}
    public ProtectionScope Scope {get;init;}
    public string? CoverageWarning(InstallRecord? record)
    {
        if(App.PackageFamily!=null)return "仅核对应用包的已知位置，无法检查所有应用内数据。";
        if(Scope==ProtectionScope.Unresolved)return "卸载前未能确认安装目录，仅核对已知位置。";
        if(Scope==ProtectionScope.Partial)return "卸载前有位置无法读取，部分资料可能未被检查。";
        if(StaleChanges || InstallId!=null && record?.Changes?.Read()==null)return "安装清单已失效，无法完整核对原安装内容。";
        if(Scope!=ProtectionScope.Compared || record?.Changes is not {Partial:false})
            return "部分安装变更无法核对，未确认归属的项目将保留。";
        return null;
    }
    public long CacheStamp {get;init;}
    public AppAssociation[] Associations {get;init;}=[];
    public CacheReport? Runtime(Preferences state)=>state.WatchRuntimeCache && CacheStamp>0 ?
        state.CacheHistory.FirstOrDefault(c=>c.Stamp==CacheStamp && c.Matches(App)) : null;
    public InstallRecord? Tracked(IEnumerable<InstallRecord> history)=>
        InstallId!=null && InstallChanges.Match(App,history) is { } record && record.Id==InstallId ? record : null;
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    public static RemovalReview Begin(Entry app,IEnumerable<Entry> entries,bool unpin)
    {
        if(app.Install is not { Removable:true } info)throw new InvalidOperationException("没有可核对的安装记录。");
        var keys=entries.Where(e=>e.Key==app.Key ||
            (info.PackageFamily!=null && Same.Equals(e.Install?.PackageFamily,info.PackageFamily)) ||
            (app.Target!=null && Same.Equals(e.Target,app.Target)))
            .Select(e=>e.Key).Distinct(Same).ToArray();
        return new(info,keys,app.Target,unpin);
    }

    public bool StillPresent(IEnumerable<Entry> current)=>current.Any(e=>
        e.Install is { } info && (Same.Equals(info.Id,App.Id) || Same.Equals(info.Name,App.Name) ||
            App.PackageFamily!=null && Same.Equals(info.PackageFamily,App.PackageFamily)) ||
        e.CanOpen && (Keys.Contains(e.Key,Same) || Target!=null && Same.Equals(e.Target,Target)));

    public int RemovePins(Preferences state)
    {
        if(!Unpin || Reviewed)return 0;
        return state.Spaces.Sum(s=>s.Tiles.RemoveAll(t=>Keys.Contains(t.Key,Same)));
    }
}

public sealed record ResidueProfile(string[] Local,string[] Roaming,string[] Settings,string[] RelatedNames)
{
    // These are per-product roots. The publisher directory alone is never a cleanup target.
    public static ResidueProfile? For(Installation app)
    {
        if(app.PackageFamily!=null || app.Publisher==null)return null;
        bool Is(string product,params string[] publishers)=>publishers.Contains(app.Publisher,StringComparer.OrdinalIgnoreCase)
            && (app.Name.Equals(product,StringComparison.OrdinalIgnoreCase) ||
            app.Name.StartsWith(product+" (",StringComparison.OrdinalIgnoreCase) && app.Name.EndsWith(')'));
        if(Is("Microsoft Visual Studio Code","Microsoft Corporation"))
            return new([],["Code"],[@"Microsoft\VSCode"],["Microsoft Visual Studio Code","Visual Studio Code"]);
        if(Is("VLC media player","VideoLAN"))return new(["vlc"],["vlc"],[@"VideoLAN\VLC"],["VLC media player"]);
        if(Is("Sublime Text","Sublime HQ Pty Ltd"))return new(["Sublime Text"],["Sublime Text"],
            [@"Sublime HQ\Sublime Text"],["Sublime Text"]);
        if(Is("Obsidian","Obsidian","Dynalist Inc."))return new([],["obsidian"],[],["Obsidian"]);
        if(Is("Discord","Discord Inc."))return new(["Discord"],["discord"],[],["Discord"]);
        if(Is("Google Chrome","Google LLC"))return new([@"Google\Chrome\User Data\Default"],[],[],["Google Chrome"]);
        if(Is("Notepad++","Notepad++ Team","Don HO"))return new([],["Notepad++"],[@"Notepad++"],["Notepad++"]);
        if(app.Publisher.Equals("Igor Pavlov",StringComparison.OrdinalIgnoreCase) &&
            System.Text.RegularExpressions.Regex.IsMatch(app.Name,@"^7-Zip( \d+(\.\d+){0,3})?( \((x64|x86|arm64)( edition)?\))?$",
                System.Text.RegularExpressions.RegexOptions.IgnoreCase))
            return new([],["7-Zip"],["7-Zip"],["7-Zip"]);
        return null;
    }

    public bool MayShare(Installation app)=>RelatedNames.Any(name=>app.Name.StartsWith(name,StringComparison.OrdinalIgnoreCase));
    public static readonly string[] CacheNames=["Cache","Caches","Code Cache","GPUCache","CachedData","DawnCache",
        "DawnGraphiteCache","DawnWebGPUCache","GrShaderCache","ShaderCache","Crashpad"];
}
