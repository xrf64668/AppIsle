using System.Text.RegularExpressions;

namespace AppIsle.Core;

public sealed record SoftwareUpdate(string Name,string Id,string Installed,string Available)
{
    public bool Skipped(Preferences state)=>state.SkippedUpdates.TryGetValue(Id,out var version) && version==Available;
}

public sealed record UpdateList(List<SoftwareUpdate> Items,int Excluded);
public sealed record UpgradeResult(bool Verified,string Message);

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

    static bool ValidUpdate(SoftwareUpdate item)=>IsId(item.Id) && ValidVersion(item.Installed) &&
        ValidVersion(item.Available) && item.Installed!=item.Available && item.Name.Length is >0 and <=240 &&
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

    public static bool VerifyVersion(SoftwareUpdate item,string output)
    {
        var rows=Table(output,false);
        if(!ValidUpdate(item) || rows.Length!=1 || rows[0].Length>600)return false;
        var match=Regex.Match(rows[0],@"^.+? +"+Regex.Escape(item.Id)+@" +(\S+)(?: +\S+)?(?: +winget)?$");
        return match.Success && match.Groups[1].Value==item.Available;
    }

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

    public static async Task<string[]> RecheckUpgrade(SoftwareUpdate requested,CancellationToken token)
    {
        if(!ValidUpdate(requested))throw new ArgumentException("软件标识或版本无效。");
        var fresh=await ListAvailable(requested.Id,token).ConfigureAwait(false);
        return UpgradeArguments(requested,fresh);
    }

    public static async Task<UpgradeResult> Upgrade(SoftwareUpdate requested,CancellationToken token)
    {
        var args=await RecheckUpgrade(requested,token).ConfigureAwait(false);
        // Once the installer starts, stopping the queue must not interrupt it or the read-back.
        token.ThrowIfCancellationRequested();
        var run=await Command(args,CancellationToken.None,installing:true).ConfigureAwait(false);
        if(run.Code!=0)return new(false,$"WinGet 返回 0x{run.Code:X8}，请检查权限、许可或软件占用情况。");
        try
        {
            var check=await Command(["list","--id",requested.Id,"--exact","--source","winget"],CancellationToken.None)
                .ConfigureAwait(false);
            if(check.Code==0 && VerifyVersion(requested,check.Output))return new(true,"已核对新版本");
        }
        catch(Exception ex) when(ex is IOException or InvalidOperationException or TimeoutException or InvalidDataException){ }
        return new(false,"安装器已结束，暂未核对到目标版本。请稍后重新检查。");
    }
}
