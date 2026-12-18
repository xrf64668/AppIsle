using System.Security.Cryptography;

namespace AppIsle.Core;

public sealed record UpdaterPackage(string Path,long Bytes,long Created,long Modified,string? Digest)
{
    public bool Verified=>Digest!=null;
}

public static class UpdaterResidue
{
    // Never include the Downloads folder, arbitrary EXEs or an entire updater directory.
    public static IEnumerable<UpdaterPackage> Inspect(string local,Installation app,InstallRecord? record,
        IReadOnlyList<Entry> entries,bool verify=true)
    {
        if(app.PackageFamily!=null || !InstallTicket.IsDirectPath(local))yield break;
        var source=record??InstallJournal.Import(app with {Name=DesktopIdentity.ProductName(app)});
        // Keep the source name for the exclusivity check. Slug variants only locate candidates.
        var names=InstallChanges.Names(source).Where(n=>!n.Contains('\\')).Take(4)
            .SelectMany(n=>new[]{n,InstallChanges.Compact(n),n.Replace(' ','-').Replace('.','-')}
                .Where(InstallChanges.ProductSegment).Select(alias=>(Original:n,Alias:alias)))
            .GroupBy(pair=>pair.Alias,StringComparer.OrdinalIgnoreCase);
        foreach(var group in names)
        {
            var folder=Path.Combine(local,group.Key+"-updater");
            if(!InstallTicket.IsDirectPath(folder))continue;
            var file=new FileInfo(Path.Combine(folder,"installer.exe"));
            UpdaterPackage candidate;
            try
            {
                if(!file.Exists || (file.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)continue;
                candidate=new(file.FullName,file.Length,file.CreationTimeUtc.Ticks,file.LastWriteTimeUtc.Ticks,null);
                if(verify && record is {Status:InstallStatus.Verified,PathMatches:true,ExitCode:0,PackageHash:{Length:64} hash,
                    Started:{ } start,Finished:{ } end} && file.CreationTimeUtc>=start.UtcDateTime &&
                    file.CreationTimeUtc<=end.UtcDateTime && file.Length is >0 and <=1073741824 &&
                    group.Any(pair=>InstallChanges.Exclusive(record,pair.Original,entries)))
                {
                    using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
                    var digest=Convert.ToHexString(SHA256.HashData(stream));
                    if(digest.Equals(hash,StringComparison.OrdinalIgnoreCase) && stream.Length==candidate.Bytes)
                        candidate=candidate with {Digest=digest};
                }
            }
            catch(Exception e) when(e is IOException or UnauthorizedAccessException){continue;}
            yield return candidate;
        }
    }
}
