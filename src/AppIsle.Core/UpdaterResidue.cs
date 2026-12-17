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
        var source=record??InstallJournal.Import(app);
        var names=InstallChanges.Names(source).Where(n=>!n.Contains('\\'))
            .Distinct(StringComparer.OrdinalIgnoreCase).Take(4);
        foreach(var name in names)
        {
            var folder=Path.Combine(local,name+"-updater");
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
                    InstallChanges.Exclusive(record,name,entries))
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
