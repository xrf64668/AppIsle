namespace AppIsle.Core;

// WinGet package IDs and Windows package names need not agree. Keep both identities.
public sealed record UpdateIdentity(string Registration,string Version,string? Location,string? Publisher,
    string? Family,string? PackageFullName)
{
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;

    public static UpdateIdentity? Parse(SoftwareUpdate item,string text)
    {
        var lines=text.Split('\n',StringSplitOptions.TrimEntries|StringSplitOptions.RemoveEmptyEntries);
        if(lines.Count(line=>Same.Equals(line,$"{item.Name} [{item.Id}]"))!=1)return null;
        string? Field(string key)
        {
            var prefix=key+": ";
            var values=lines.Where(line=>line.StartsWith(prefix,StringComparison.Ordinal)).ToArray();
            return values.Length==1?values[0][prefix.Length..]:null;
        }
        if(Field("Version")!=item.Installed || Field("Local Identifier") is not { } id ||
            lines.Count(line=>line.StartsWith("Version:",StringComparison.Ordinal))!=1 ||
            id.Any(char.IsControl))return null;
        var location=Field("Installed Location");
        if(location!=null && (!Path.IsPathFullyQualified(location) || location.StartsWith(@"\\") ||
            location.StartsWith("//") || location.Any(char.IsControl)))return null;
        var parts=id.Split('\\');
        if(parts is ["MSIX",var full] && Field("Package Family Name") is {Length:>0} family && location!=null)
        {
            var fields=full.Split('_');
            if(fields.Length!=5 || fields[1]!=item.Installed || !Same.Equals(family,fields[0]+"_"+fields[4]) ||
                !Same.Equals(Path.GetFileName(Path.TrimEndingDirectorySeparator(location)),full))return null;
            return new(family,item.Installed,location,null,family,full);
        }
        if(parts is not ["ARP","User" or "Machine","X86" or "X64" or "Arm64" or "ARM64",var key] ||
            string.IsNullOrWhiteSpace(key) || Field("Publisher") is not {Length:>0} publisher)return null;
        string registration=parts[1]=="User"?"user:"+key:
            (parts[2]=="X86"?"machine:Registry32:":"machine:Registry64:")+key;
        return new(registration,item.Installed,location,publisher,null,null);
    }

    public UpdateTarget? Resolve(IReadOnlyList<Entry> apps)
    {
        var matches=apps.Where(a=>!a.Manual && a.Install is { } app && Same.Equals(app.Id,Registration)).ToArray();
        if(matches.Length!=1 || matches[0].Install is not {Removable:true} info ||
            AppOrigins.Detect(matches[0])!=AppOrigin.Personal || info.Version!=Version ||
            !Same.Equals(info.PackageFamily,Family) || Location!=null && (info.Location==null ||
            !Same.Equals(Path.TrimEndingDirectorySeparator(Location),Path.TrimEndingDirectorySeparator(info.Location))))return null;
        if(Family!=null && PackageFullName!=null && Location!=null)
            return new(Path.TrimEndingDirectorySeparator(Location),PackageFullName);
        if(Family!=null || !Same.Equals(Publisher,info.Publisher))return null;
        var entry=matches[0];
        var file=entry.Target??info.Icon;
        if(file==null || !RuntimeCache.Executables(entry).Contains(file,Same) ||
            apps.Any(a=>a!=entry && a.Install!=null && (Same.Equals(a.Target,file) || Same.Equals(a.Install.Icon,file))))return null;
        return new(file,null);
    }
}

public sealed record UpdateTarget(string Path,string? PackageFullName)
{
    public bool Owns(string exe,string? package)
    {
        if(!System.IO.Path.IsPathFullyQualified(exe) || !exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(System.IO.Path.GetFullPath(exe),exe,StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(PackageFullName,package,StringComparison.OrdinalIgnoreCase))return false;
        return package==null?string.Equals(exe,Path,StringComparison.OrdinalIgnoreCase):
            exe.StartsWith(Path+System.IO.Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
    }
}

public sealed record UpdateProcess(int Id,long Started,string Image,string? Package);
public enum ExitChoice { Cancel, RequestClose, Recheck, Force }

public static class UpdateExit
{
    // Never extend consent to a new PID, a reused PID or an entire process tree.
    public static async Task<UpgradeResult?> Prepare(
        Func<CancellationToken,Task<UpdateProcess[]>> inspect,
        Func<UpdateProcess[],bool,Task<ExitChoice>> prompt,
        Func<UpdateProcess[],bool,CancellationToken,Task> close,
        CancellationToken token)
    {
        var active=await inspect(token);
        for(int pass=0;active.Length!=0 && pass<2;pass++)
        {
            token.ThrowIfCancellationRequested();
            var choice=await prompt(active,pass==1);
            token.ThrowIfCancellationRequested();
            if(choice==ExitChoice.Cancel || choice==ExitChoice.Force && pass==0)
                return new(false,"本次已跳过，没有启动安装器。",UpgradeState.Skipped);
            if(choice is ExitChoice.RequestClose or ExitChoice.Force)
            {
                var approved=(await inspect(token)).Intersect(active).ToArray();
                if(approved.Length>0)await close(approved,choice==ExitChoice.Force,token);
            }
            active=await inspect(token);
        }
        return active.Length==0?null:new(false,"仍有进程运行，未启动安装器。请从系统托盘完全退出后重试。",UpgradeState.Running);
    }
}
