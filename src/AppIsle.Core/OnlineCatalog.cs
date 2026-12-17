using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AppIsle.Core;

public sealed record PackageHit(string Id,string Name,string Version);

public sealed record PackageDetails(PackageHit Hit,string Publisher,Uri Homepage,Uri? License,
    string Type,Uri? Link,string? Digest,bool Downloadable)
{
    public string? Suffix=>Link is {IsAbsoluteUri:true}?Path.GetExtension(Link.AbsolutePath).ToLowerInvariant():null;
    public bool CanSave=>Downloadable && Digest!=null && Suffix is ".exe" or ".msi";
    public string DownloadName=>Hit.Id+"-"+Hit.Version+"-"+OnlineCatalog.ArchitectureName+Suffix;
    // Only allow format/suffix pairs for which WinGet supplies its own location switch.
    public string? Family=>(Type,Suffix) switch
    {
        ("inno",".exe")=>"Inno Setup", ("nullsoft",".exe")=>"NSIS",
        ("wix",".msi")=>"WiX MSI", ("msi",".msi")=>"Windows Installer",
        ("burn",".exe")=>"WiX Burn", _=>null
    };
    public bool CanInstall=>Family!=null && Digest is {Length:64} && Digest.All(char.IsAsciiHexDigit) &&
        License is {IsAbsoluteUri:true} && OnlineCatalog.Website(License.AbsoluteUri)!=null &&
        OnlineCatalog.Website(Link!.AbsoluteUri)!=null;
    public bool NeedsConsent=>CanInstall && Type!="inno";
    public string InstallAction=>NeedsConsent?"尝试按目录安装":"按目录安装";
    public string InstallHint=>this switch
    {
        {NeedsConsent:true}=>$"识别为 {Family}。可请求指定目录，安装器可能改用默认位置。",
        {CanInstall:true}=>$"已识别 {Family}，可按目录安装。",
        {Link:null}=>"未找到适用于当前系统架构的安装包，可前往项目主页查看。",
        {Digest:null}=>"缺少有效版本或 SHA-256，无法核对安装包。请到项目主页查看。",
        {Suffix:".zip"}=>"当前版本提供便携压缩包，未找到可指定目录的安装器。",
        {Family:not null,License:null}=>$"识别为 {Family}，未找到许可链接。请在安装向导中阅读并确认。",
        {Suffix:".msix" or ".msixbundle" or ".appx" or ".appxbundle"}=>"由 Windows 管理应用包位置，请使用系统安装方式。",
        {Suffix:".exe"}=>"未能确定 EXE 的目录参数，请在安装向导中选择位置。",
        _=>"此安装包尚未适配目录参数，请在安装向导中选择位置。"
    };
    public Product ToProduct()=>new(Hit.Name,Publisher,"其他",Homepage.AbsoluteUri,"WinGet."+Hit.Id);
}

public static partial class OnlineCatalog
{
    public static string ArchitectureName=>RuntimeInformation.OSArchitecture.ToString().ToLowerInvariant();
    public static bool IsId(string id)=>id.Length is >=3 and <=128 && id.Any(char.IsAsciiLetter) &&
        Regex.IsMatch(id,@"^[a-zA-Z0-9][a-zA-Z0-9+_-]*(?:\.[a-zA-Z0-9+_-]+)+\z");
    static bool ValidVersion(string value)=>value.Length is >=1 and <=100 &&
        Regex.IsMatch(value,@"^[a-zA-Z0-9][a-zA-Z0-9+._-]*\z") && !value.Equals("Unknown",StringComparison.OrdinalIgnoreCase);
    static string Clean(string value)=>Regex.Replace(value,@"\x1B\[[0-9;?]*[a-zA-Z]","").Replace('\r','\n');

    public static bool IsCommunitySource(string json)
    {
        try
        {
            using var doc=JsonDocument.Parse(json.Trim());
            var source=doc.RootElement;
            return source.GetProperty("Name").GetString()=="winget" &&
                source.GetProperty("Type").GetString()=="Microsoft.PreIndexed.Package" &&
                source.GetProperty("Identifier").GetString()=="Microsoft.Winget.Source_8wekyb3d8bbwe" &&
                source.GetProperty("Arg").GetString()?.TrimEnd('/')=="https://cdn.winget.microsoft.com/cache";
        }
        catch(Exception ex) when(ex is JsonException or KeyNotFoundException or InvalidOperationException){return false;}
    }

    public static List<PackageHit> ReadHits(string output)
    {
        var hits=new List<PackageHit>();
        bool started=false;
        foreach(var line in Clean(output).Split('\n'))
        {
            if(!started){started=line.StartsWith("-----");continue;}
            if(line.Length>500 || line.StartsWith('<'))continue;
            var row=Regex.Match(line,@"^(.+?)\s+((?=[\w+.-]*[A-Za-z])[A-Za-z0-9+_-]+(?:\.[A-Za-z0-9+_-]+)+)\s+(\S+)(?:\s|$)");
            if(!row.Success || !IsId(row.Groups[2].Value))continue;
            var name=row.Groups[1].Value.Trim();
            if(name.Length>0 && !name.Any(char.IsControl))hits.Add(new(row.Groups[2].Value,name,row.Groups[3].Value));
        }
        return hits.DistinctBy(h=>h.Id,StringComparer.OrdinalIgnoreCase).Take(15).ToList();
    }

    public static Uri? Website(string text)
    {
        if(text.Length>2048 || text.Any(c=>char.IsWhiteSpace(c) || char.IsControl(c)) ||
           !Uri.TryCreate(text,UriKind.Absolute,out var uri) || uri.Scheme!=Uri.UriSchemeHttps ||
           !uri.IsDefaultPort || uri.UserInfo.Length!=0 || uri.IsLoopback || uri.HostNameType!=UriHostNameType.Dns ||
           !uri.IdnHost.Contains('.') || uri.IdnHost.EndsWith('.') || uri.IdnHost.EndsWith(".local") ||
           uri.IdnHost.EndsWith(".localhost"))return null;
        return uri;
    }

    public static PackageDetails ReadDetails(string id,string output)
    {
        string[] lines=Clean(output).Split('\n',StringSplitOptions.RemoveEmptyEntries);
        var found=lines.FirstOrDefault(l=>l.StartsWith("Found ") && l.TrimEnd().EndsWith(" ["+id+"]",StringComparison.Ordinal));
        if(!IsId(id) || found==null)throw new InvalidDataException("未能确认软件标识。");
        string name=found[6..found.LastIndexOf(" [",StringComparison.Ordinal)].Trim();
        string Field(string label)
        {
            var values=lines.Where(l=>l.StartsWith(label+": ",StringComparison.Ordinal)).Take(2).ToList();
            return values.Count==1?values[0][(label.Length+2)..].Trim():"";
        }
        string version=Field("Version"),publisher=Field("Publisher");
        var homepage=Website(Field("Homepage"))??Website(Field("Publisher Url"));
        if(homepage==null || name.Length is 0 or >150 || publisher.Length is 0 or >200 ||
            name.Any(char.IsControl) || publisher.Any(char.IsControl))
            throw new InvalidDataException("未找到明确的 HTTPS 项目主页或发布者，请尝试另一个结果。");
        string hash=Field("  Installer SHA256");
        bool valid=Regex.IsMatch(hash,@"^[a-fA-F0-9]{64}\z") && ValidVersion(version);
        return new(new(id,name,version),publisher,homepage,Website(Field("License Url")),
            Field("  Installer Type"),Website(Field("  Installer Url")),valid?hash.ToUpperInvariant():null,
            Field("  Offline Distribution Supported")!="false");
    }

    static async Task<(int Code,string Output)> Command(IEnumerable<string> args,CancellationToken token,
        int seconds=35,bool installing=false)
    {
        string path=Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Microsoft","WindowsApps","winget.exe");
        if(!File.Exists(path))throw new InvalidOperationException("未找到 WinGet。请检查 Windows 的「应用安装程序」，仍可使用内置清单。");
        // An installer may leave descendants running. Don't wait for inherited output pipes after WinGet exits.
        var start=new ProcessStartInfo(path){UseShellExecute=false,CreateNoWindow=true,RedirectStandardOutput=!installing,
            RedirectStandardError=!installing,StandardOutputEncoding=installing?null:Encoding.UTF8,
            StandardErrorEncoding=installing?null:Encoding.UTF8};
        foreach(var arg in args.Concat(["--disable-interactivity","--output-locale","en-US"]))start.ArgumentList.Add(arg);
        token.ThrowIfCancellationRequested();
        using var child=Process.Start(start)??throw new InvalidOperationException("未能启动 WinGet。");
        if(installing)
        {
            await child.WaitForExitAsync().ConfigureAwait(false);
            return (child.ExitCode,"");
        }
        var stdout=child.StandardOutput.ReadToEndAsync();
        var stderr=child.StandardError.ReadToEndAsync();
        using var limit=CancellationTokenSource.CreateLinkedTokenSource(token);
        limit.CancelAfter(TimeSpan.FromSeconds(seconds));
        try {await child.WaitForExitAsync(limit.Token).ConfigureAwait(false);}
        catch(OperationCanceledException)
        {
            try {if(!child.HasExited)child.Kill();}catch(InvalidOperationException){}
            await child.WaitForExitAsync().ConfigureAwait(false);
            if(token.IsCancellationRequested)throw;
            throw new TimeoutException("连接软件源超时，请稍后重试。");
        }
        await stderr.ConfigureAwait(false);
        return (child.ExitCode,await stdout.ConfigureAwait(false));
    }

    static async Task CheckSource(CancellationToken token)
    {
        var result=await Command(["source","export","--name","winget"],token).ConfigureAwait(false);
        if(result.Code!=0 || !IsCommunitySource(result.Output))
            throw new InvalidOperationException("无法确认 Microsoft WinGet 社区源，请检查 WinGet 版本与默认源。");
    }

    public static (string Text,string? PreferredId) SearchTerms(string query)
    {
        query=Catalog.SearchTerm(query);
        if(query.Length is <1 or >90 || query[0]=='-' || query.Any(char.IsControl))
            throw new ArgumentException("请输入软件名称或软件包 ID。");
        var id=Catalog.ForName(query) is { } product ? OnlineInstall.Id(product) : null;
        return (id!=null && query.Any(c=>!char.IsAscii(c)) ? id : query,id);
    }

    public static async Task<List<PackageHit>> Search(string query,CancellationToken token)
    {
        var (text,preferred)=SearchTerms(query);
        await CheckSource(token).ConfigureAwait(false);
        var result=await Command(["search","--source","winget","--query",text,"--count","15"],token).ConfigureAwait(false);
        if(result.Code!=0 && !result.Output.Contains("No package found"))
            throw new InvalidOperationException("搜索未完成，请检查网络或 WinGet 服务。");
        return ReadHits(result.Output).OrderByDescending(h=>h.Id==preferred)
            .ThenByDescending(h=>h.Id.Equals(text,StringComparison.OrdinalIgnoreCase))
            .ThenByDescending(h=>h.Name.Equals(text,StringComparison.OrdinalIgnoreCase)).ToList();
    }

    // WinGet can prefer a portable ZIP even when the same release offers a full installer.
    public static PackageDetails PreferInstaller(PackageDetails original,PackageDetails candidate) =>
        !original.CanInstall && candidate.CanInstall && original.Hit==candidate.Hit &&
        original.Publisher==candidate.Publisher && original.Homepage==candidate.Homepage &&
        original.License==candidate.License ? candidate : original;

    public static async Task<PackageDetails> Details(string id,CancellationToken token)
    {
        if(!IsId(id))throw new ArgumentException("无效的软件标识。");
        await CheckSource(token).ConfigureAwait(false);
        string[] args=["show","--id",id,"--exact","--source","winget","--architecture",ArchitectureName];
        var result=await Command(args,token).ConfigureAwait(false);
        if(result.Code!=0)throw new InvalidOperationException("无法读取该软件的发行资料，请稍后重试。");
        var original=ReadDetails(id,result.Output);
        if(original.CanInstall || original.License==null || !ValidVersion(original.Hit.Version))return original;
        try
        {
            var alternate=await Command([..args,"--version",original.Hit.Version,"--installer-type","inno"],token,8)
                .ConfigureAwait(false);
            if(alternate.Code==0)return PreferInstaller(original,ReadDetails(id,alternate.Output));
        }
        catch(Exception ex) when(ex is InvalidDataException or TimeoutException){ /* Preserve the original result. */ }
        return original;
    }

    static async Task<List<string>> Pinned(PackageDetails package,CancellationToken token)
    {
        if(package!=await Details(package.Hit.Id,token).ConfigureAwait(false) || package.Digest==null)
            throw new InvalidDataException("软件源或版本已变化，请重新查询再确认。");
        List<string> args=["--id",package.Hit.Id,"--exact","--source","winget","--version",package.Hit.Version,
            "--architecture",ArchitectureName,"--skip-dependencies"];
        if(package.Family!=null)args.AddRange(["--installer-type",package.Type]);
        return args;
    }

    public static async Task<int> Install(PackageDetails package,string target,bool allowDefaultLocation,Action? beforeLaunch=null)
    {
        if(!package.CanInstall)throw new InvalidOperationException("此安装器未适配目录参数。");
        if(package.NeedsConsent && !allowDefaultLocation)
            throw new InvalidOperationException("未同意安装器可能更改目标位置，已取消安装。");
        var args=await Pinned(package,CancellationToken.None).ConfigureAwait(false);
        beforeLaunch?.Invoke();
        InstallTicket.CheckFolder(target);
        var result=await Command(["install",..args,"--location",target,
            "--silent","--no-upgrade"],CancellationToken.None,installing:true).ConfigureAwait(false);
        return result.Code;
    }

    public static async Task<string> Download(PackageDetails package,string folder,CancellationToken token)
    {
        if(!package.CanSave)throw new InvalidOperationException("未提供可独立下载的 Windows 安装包。");
        var args=await Pinned(package,token).ConfigureAwait(false);
        var directory=Directory.CreateTempSubdirectory("AppIsle-download-").FullName;
        try
        {
            var result=await Command(["download",..args,"--download-directory",directory],token,600).ConfigureAwait(false);
            if(result.Code!=0)throw new InvalidOperationException("WinGet 下载未完成，请核对平台条款、网络或前往项目主页。");
            string file=Directory.EnumerateFiles(directory,"*"+package.Suffix).Single();
            return await InstallerDownload.Save(file,folder,package.DownloadName,package.Digest!,token).ConfigureAwait(false);
        }
        finally
        {
            try
            {
                foreach(var file in Directory.EnumerateFiles(directory))File.Delete(file);
                Directory.Delete(directory);
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){}
        }
    }
}
