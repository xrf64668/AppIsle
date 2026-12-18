using System.Text.RegularExpressions;

namespace AppIsle.Core;

public sealed record SoftwareUpdate(string Name,string Id,string Installed,string Available)
{
    public bool Skipped(Preferences state)=>state.SkippedUpdates.TryGetValue(Id,out var version) && version==Available;
}

public sealed record UpdateList(List<SoftwareUpdate> Items,int Excluded);
public enum UpgradeState { Review, Running, Pending, Skipped }
public sealed record UpgradeResult(bool Verified,string Message,UpgradeState State=UpgradeState.Review)
{
    public string Badge=>Verified?"已核对":State switch
    {
        UpgradeState.Running=>"请先退出",UpgradeState.Pending=>"待核对",UpgradeState.Skipped=>"本次跳过",_=>"需查看"
    };
}

public static partial class OnlineCatalog
{
    // The command is explicitly scoped to one source and uses English column headings.
    // Stop at the end of the first table: later sections can contain pinned packages.
    static string[] Table(string output,bool upgrades)
    {
        var lines=Clean(output).Split('\n').Select(s=>s.TrimEnd()).Where(s=>s.Length>0).ToArray();
        var header=Array.FindIndex(lines,s=>Regex.IsMatch(s,upgrades
            ? @"^Name\s+Id\s+Version\s+Available(\s+Source)?$"
            : @"^Name\s+Id\s+Version(\s+Available)?(\s+Source)?$"));
        if(header<0 || header+1>=lines.Length || !Regex.IsMatch(lines[header+1],@"^-{5,}$"))
        {
            if(lines.Any(s=>s is "No installed package found matching input criteria." or
                "No applicable upgrade found." or "No available upgrade found." or "0 upgrades available."))return [];
            throw new InvalidDataException("无法读取更新列表，请检查 WinGet 版本后重试。");
        }
        return lines.Skip(header+2).TakeWhile(s=>!Regex.IsMatch(s,@"^\d+ upgrades? available\b") &&
            !s.StartsWith("The following ",StringComparison.Ordinal) && !s.StartsWith("Name ",StringComparison.Ordinal)).ToArray();
    }

    // WinGet understands publisher-specific formats. For purely numeric versions also
    // reject downgrades and equivalent forms such as 2.0 and 2.0.0.
    static bool Newer(string installed,string available)
    {
        if(installed.Equals(available,StringComparison.OrdinalIgnoreCase))return false;
        var old=installed.Split('.');
        var next=available.Split('.');
        if(old.Concat(next).Any(p=>p.Length==0 || !p.All(char.IsAsciiDigit)))return true;
        for(int i=0;i<Math.Max(old.Length,next.Length);i++)
        {
            var a=old.ElementAtOrDefault(i)?.TrimStart('0')??"";
            var b=next.ElementAtOrDefault(i)?.TrimStart('0')??"";
            if(a.Length!=b.Length)return b.Length>a.Length;
            if(a!=b)return string.CompareOrdinal(b,a)>0;
        }
        return false;
    }

    static bool ValidUpdate(SoftwareUpdate item)=>IsId(item.Id) && ValidVersion(item.Installed) &&
        ValidVersion(item.Available) && Newer(item.Installed,item.Available) && item.Name.Length is >0 and <=240 &&
        !item.Name.Any(char.IsControl) && !item.Name.Contains('…') && !item.Name.EndsWith("...",StringComparison.Ordinal);

    public static UpdateList ReadUpdates(string output)
    {
        List<SoftwareUpdate> rows=[];
        int total=0;
        foreach(var line in Table(output,true))
        {
            total++;
            if(line.Length>600 || line.Contains('…') || line.Any(char.IsControl))continue;
            var match=Regex.Match(line,@"^(.+?) +(\S+) +(\S+) +(\S+?)(?: +winget)?$");
            if(!match.Success)continue;
            rows.Add(new(match.Groups[1].Value.Trim(),match.Groups[2].Value,match.Groups[3].Value,match.Groups[4].Value));
        }
        var items=rows.GroupBy(x=>x.Id,StringComparer.OrdinalIgnoreCase).Where(g=>g.Count()==1)
            .Select(g=>g.Single()).Where(ValidUpdate).ToList();
        return new(items,total-items.Count);
    }

    public static string? InstalledVersion(SoftwareUpdate item,string output)
    {
        var rows=Table(output,false);
        if(!ValidUpdate(item) || rows.Length!=1 || rows[0].Length>600)return null;
        var match=Regex.Match(rows[0],@"^.+? +"+Regex.Escape(item.Id)+@" +(\S+)(?: +\S+)?(?: +winget)?$");
        return match.Success && ValidVersion(match.Groups[1].Value)?match.Groups[1].Value:null;
    }

    public static bool VerifyVersion(SoftwareUpdate item,string output)=>InstalledVersion(item,output)==item.Available;

    static async Task<UpdateList> ListAvailable(string? id,CancellationToken token)
    {
        await CheckSource(token).ConfigureAwait(false);
        List<string> args=["list","--upgrade-available","--source","winget"];
        if(id!=null)args.AddRange(["--id",id,"--exact"]);
        var result=await Command(args,token,60).ConfigureAwait(false);
        if(result.Code!=0 && result.Code!=unchecked((int)0x8A150014))
            throw new InvalidOperationException("检查未完成，请检查网络和 WinGet 社区源。");
        return ReadUpdates(result.Output);
    }

    public static Task<UpdateList> AvailableUpdates(CancellationToken token)=>ListAvailable(null,token);

    public static string[] UpgradeArguments(SoftwareUpdate requested,UpdateList fresh)
    {
        if(!ValidUpdate(requested) || fresh.Items.Count!=1 || fresh.Excluded!=0 || fresh.Items[0]!=requested)
            throw new InvalidOperationException("本机或来源版本已变化，请重新检查。");
        return ["upgrade","--id",requested.Id,"--exact","--source","winget","--version",requested.Available,
            "--silent","--skip-dependencies"];
    }

    public static async Task<string[]?> RecheckUpgrade(SoftwareUpdate requested,CancellationToken token)
    {
        if(!ValidUpdate(requested))throw new ArgumentException("软件标识或版本无效。");
        var fresh=await ListAvailable(requested.Id,token).ConfigureAwait(false);
        if(fresh.Items.Count==0 && await ReadInstalled(requested,token).ConfigureAwait(false)==requested.Available)
            return null;
        return UpgradeArguments(requested,fresh);
    }

    public static async Task<UpdateIdentity?> LocalUpdateIdentity(SoftwareUpdate item,CancellationToken token)
    {
        if(!ValidUpdate(item))throw new ArgumentException("软件标识或版本无效。");
        await CheckSource(token).ConfigureAwait(false);
        var result=await Command(["list","--id",item.Id,"--exact","--source","winget","--details"],token)
            .ConfigureAwait(false);
        return result.Code==0?UpdateIdentity.Parse(item,Clean(result.Output)):null;
    }

    static async Task<string?> ReadInstalled(SoftwareUpdate requested,CancellationToken token)
    {
        try
        {
            var check=await Command(["list","--id",requested.Id,"--exact","--source","winget"],token)
                .ConfigureAwait(false);
            return check.Code==0?InstalledVersion(requested,check.Output):null;
        }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or TimeoutException or InvalidDataException)
        {return null;}
    }

    public static UpgradeResult Outcome(SoftwareUpdate item,int code,string? observed,bool running)
    {
        if(observed==item.Available)return new(true,$"已核对本机版本 {observed}。");
        if(code==unchecked((int)0x80073D02))
            return new(false,"Windows 提示文件正在使用中（0x80073D02）。请保存工作，完全退出应用后重试。",UpgradeState.Running);
        if(code!=0)return new(false,$"WinGet 返回 0x{code:X8}，请检查权限、许可或软件占用情况。");
        if(running)return new(false,$"{item.Name} 仍在运行。请保存工作并完全退出，再重新检查版本。",UpgradeState.Running);
        if(observed==null)return new(false,"WinGet 已结束，暂时无法读取本机版本。请先重新检查，无需重复安装。",UpgradeState.Pending);
        return new(false,$"WinGet 已结束，本机仍登记为 {observed}，尚未确认 {item.Available} 生效。请退出应用后重新检查。",UpgradeState.Pending);
    }

    public static async Task<UpgradeResult> Upgrade(SoftwareUpdate requested,CancellationToken token,
        Func<CancellationToken,Task<bool>> running)
    {
        // A staged package can register as soon as the user closes the app. Do not reinstall it.
        var args=await RecheckUpgrade(requested,token).ConfigureAwait(false);
        if(args==null)return new(true,"退出后已核对到目标版本，无需再次安装。");
        if(await running(token).ConfigureAwait(false))
            return new(false,"应用又在运行，已暂停此项。请退出应用后重试。",UpgradeState.Running);
        // Once the installer starts, stopping the queue must not interrupt it or the read-back.
        token.ThrowIfCancellationRequested();
        var run=await Command(args,CancellationToken.None,installing:true).ConfigureAwait(false);
        string? observed=null;
        foreach(int delay in new[]{0,1200,3000})
        {
            if(delay>0)await Task.Delay(delay).ConfigureAwait(false);
            observed=await ReadInstalled(requested,CancellationToken.None).ConfigureAwait(false);
            if(observed==requested.Available || run.Code!=0 || observed==null)break;
        }
        bool reopened=observed!=requested.Available && run.Code==0 && await running(CancellationToken.None).ConfigureAwait(false);
        return Outcome(requested,run.Code,observed,reopened);
    }
}
