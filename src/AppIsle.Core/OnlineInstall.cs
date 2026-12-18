namespace AppIsle.Core;

public static class OnlineInstall
{
    // An ID association is explicit. A textual match never substitutes for one of our installer recipes.
    static readonly Dictionary<string,string> Ids=new()
    {
        ["Git"]="Git.Git", ["7-Zip"]="7zip.7zip", ["Python"]="Python.Python.3.14",
        ["VSCode"]="Microsoft.VisualStudioCode", ["SumatraPDF"]="SumatraPDF.SumatraPDF",
        ["Chrome"]="Google.Chrome", ["Edge"]="Microsoft.Edge", ["Firefox"]="Mozilla.Firefox",
        ["Brave"]="Brave.Brave", ["Everything"]="voidtools.Everything", ["WeChat"]="Tencent.WeChat",
        ["QQ"]="Tencent.QQ", ["VLC"]="VideoLAN.VLC", ["NodeJS"]="OpenJS.NodeJS.LTS",
        ["PowerToys"]="Microsoft.PowerToys", ["PeaZip"]="Giorgiotani.Peazip", ["ShareX"]="ShareX.ShareX",
        ["Notion"]="Notion.Notion", ["Steam"]="Valve.Steam", ["Obsidian"]="Obsidian.Obsidian",
        ["PowerShell"]="Microsoft.PowerShell", ["GitHubDesktop"]="GitHub.GitHubDesktop",
        ["LibreOffice"]="TheDocumentFoundation.LibreOffice", ["Go"]="GoLang.Go", ["Figma"]="Figma.Figma",
        ["HandBrake"]="HandBrake.HandBrake", ["GIMP"]="GIMP.GIMP.3", ["OBS"]="OBSProject.OBSStudio",
        ["Zotero"]="DigitalScholar.Zotero", ["Thunderbird"]="Mozilla.Thunderbird", ["Krita"]="KDE.Krita",
        ["Audacity"]="Audacity.Audacity", ["Inkscape"]="Inkscape.Inkscape", ["Kdenlive"]="KDE.Kdenlive",
        ["SublimeText"]="SublimeHQ.SublimeText.4", ["AndroidStudio"]="Google.AndroidStudio"
    };

    public static string? Id(Product product)=>Ids.GetValueOrDefault(product.Folder);
    public static Product ProductFor(PackageDetails package)=>Catalog.All.FirstOrDefault(p=>Id(p)==package.Hit.Id)
        ??package.ToProduct();

    public static bool Matches(string name,Installation record)
    {
        var title=record.Name.Trim();
        if(title.Equals(name,StringComparison.OrdinalIgnoreCase))return true;
        if(!title.StartsWith(name+" ",StringComparison.OrdinalIgnoreCase))return false;
        var suffix=title[(name.Length+1)..];
        return System.Text.RegularExpressions.Regex.IsMatch(suffix,
            @"^(?:(?:version |v)?\d+(?:\.\d+){0,5} ?)?(?:\((?:x64|x86|ARM64|64-bit|32-bit|User|System)\))?$",
            System.Text.RegularExpressions.RegexOptions.IgnoreCase);
    }

    public static InstallRecord Create(Product product,PackageDetails package,InstallPath path,InstallRecord? pending)
    {
        if(!package.CanInstall || product.Folder!=ProductFor(package).Folder || InstallerCatalog.Find(product.Folder)!=null)
            throw new InvalidOperationException("软件来源与安装规则不匹配。");
        if(path.Path==null)throw new InvalidOperationException("请先设置有效的目标路径。");
        if(pending!=null && (pending.ProductId!=product.Folder || pending.Status!=InstallStatus.Pending ||
            !string.Equals(pending.PlannedPath,path.Path,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("请先处理原有安装计划。");
        InstallTicket.CheckFolder(path.Path);
        var task=InstallJournal.Create(product,path,[]);
        return task with {Id=pending?.Id??task.Id,Created=pending?.Created??task.Created,
            Started=DateTimeOffset.Now,Status=InstallStatus.Installing,PackageId=package.Hit.Id,PackageName=package.Hit.Name,
            InstallerFamily=package.Family,
            InstallerVersion=package.Hit.Version,PackageHash=package.Digest,Platform=OnlineCatalog.ArchitectureName,
            Publisher=package.Publisher,Message="WinGet 正在校验下载并按指定目录安装，请保持归屿打开。"};
    }

    internal static Installation? Registration(InstallRecord task,IEnumerable<Entry> entries)
    {
        var product=Catalog.ById(task.ProductId);
        bool known=product!=null && Id(product)==task.PackageId;
        var matches=entries.Where(e=>e.Install!=null && (Matches(task.PackageName!,e.Install) ||
            known && InstallJournal.Identify(e)==product)).Select(e=>e.Install!)
            .DistinctBy(r=>r.Id,StringComparer.OrdinalIgnoreCase).Take(2).ToList();
        return matches.Count==1 ? matches[0] : null;
    }

    internal static string? MainProgram(InstallRecord task)=>task.PackageId=="SublimeHQ.SublimeText.4" ? "sublime_text.exe" : null;

    internal static bool HasProgram(InstallRecord task,string path)
    {
        if(MainProgram(task) is { } exe)return SmartInstall.HasProgram(path,exe);
        if(!InstallTicket.IsDirectPath(path))return false;
        try
        {
            return new DirectoryInfo(path).EnumerateFiles("*.exe").Any(f=>f.Length>0 &&
                !f.Name.StartsWith("unins",StringComparison.OrdinalIgnoreCase) &&
                !f.Attributes.HasFlag(FileAttributes.ReparsePoint));
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){return false;}
    }

    public static InstallRecord Inspect(InstallRecord task,IEnumerable<Entry> entries)
    {
        if(task.Status is not (InstallStatus.Verifying or InstallStatus.NeedsReview) || task.PackageName==null)return task;
        var record=Registration(task,entries);
        string? location=record?.Location;
        // Some installers only write DisplayIcon. Never infer a parent from an arbitrary
        // nested icon, an uninstaller, or a different copy of the same program.
        if(location==null && record?.Icon is { } icon && task.PlannedPath is { } plan &&
            string.Equals(Path.GetDirectoryName(icon),Path.TrimEndingDirectorySeparator(plan),StringComparison.OrdinalIgnoreCase) &&
            (MainProgram(task) is { } exe ? Path.GetFileName(icon).Equals(exe,StringComparison.OrdinalIgnoreCase) :
                !string.IsNullOrWhiteSpace(record.Version) && !string.IsNullOrWhiteSpace(record.Publisher)) &&
            HasRegisteredExecutable(plan,icon))location=plan;
        var next=task with {ActualPath=location,Version=record?.Version,Registered=record?.Installed,
            Publisher=record?.Publisher??task.Publisher,RegistrationId=record?.Id,RegisteredName=record?.Name};
        if(task.ExitCode is 1602 or 1223)return SmartInstall.End(next,InstallStatus.Cancelled,"已取消安装。");
        if(task.ExitCode is not (0 or null))return SmartInstall.End(next,InstallStatus.Failed,
            $"WinGet 未完成安装（0x{task.ExitCode:X8}），请检查是否已安装、需要许可或缺少依赖。");
        if(record is {InferredLocation:true} && (!string.Equals(task.Publisher,record.Publisher,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(task.InstallerVersion,record.Version,StringComparison.OrdinalIgnoreCase)))
            return SmartInstall.End(next with {Publisher=task.Publisher},InstallStatus.NeedsReview,"启动位置已找到，但发布者或版本与安装包不一致，请手动核对。");
        if(next.PathMatches==false)return SmartInstall.End(next,InstallStatus.Mismatch,"系统登记位置与指定路径不同，未移动或删除文件。");
        bool verified=task.ExitCode==0 && next.PathMatches==true &&
            (HasProgram(task,next.ActualPath!) || MainProgram(task)==null && HasRegisteredExecutable(next.ActualPath!,record?.Icon));
        return verified ? SmartInstall.End(next,InstallStatus.Verified,"已核对系统安装位置和目录中的程序文件。") :
            SmartInstall.End(next,InstallStatus.NeedsReview,"无法同时确认安装结果、登记位置和程序文件，请手动核对。");
    }

    // Some programs keep their main executable below bin/<architecture>. Follow only
    // the registered EXE inside the exact location, without walking unrelated folders.
    static bool HasRegisteredExecutable(string path,string? icon)
    {
        if(icon==null || !Path.IsPathFullyQualified(icon) || !icon.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
            Path.GetFileName(icon).StartsWith("unins",StringComparison.OrdinalIgnoreCase) ||
            !InstallChanges.Segment(Path.GetFileName(icon)))return false;
        try
        {
            string file=Path.GetFullPath(icon);
            return file.Equals(icon,StringComparison.OrdinalIgnoreCase) &&
                file.StartsWith(Path.TrimEndingDirectorySeparator(path)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)
                && SmartInstall.HasProgram(Path.GetDirectoryName(file)!,Path.GetFileName(file));
        }
        catch(Exception ex) when(ex is ArgumentException or IOException or NotSupportedException){return false;}
    }
}
