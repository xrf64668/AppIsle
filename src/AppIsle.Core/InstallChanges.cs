using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace AppIsle.Core;

public enum TraceArea { Program, Local, Roaming, Common, UserKey, Machine64, Machine32 }
public sealed record TraceRoot(TraceArea Area,string Name);
public sealed record TraceFolder(TraceRoot Root,long Created);
public sealed record TraceFile(TraceArea Area,string Relative,long Size,long Modified,string? Digest);
public sealed record TraceKey(TraceRoot Root,string Subkey,long Written,bool Added);
public sealed record ChangeList(TraceFile[] Files,TraceFolder[] Folders,TraceKey[] Keys)
{
    // A per-user folder may appear only on first launch. Keep absence distinct from an observed write.
    public TraceRoot[] MissingFolders {get;init;}=[];
}

// Only the bounded, app-specific difference is persisted. Removing the history row also forgets the list.
public sealed record InstallChanges(int FileCount,int FolderCount,int KeyCount,bool Partial,byte[] Data)
{
    public long RegistrationStamp {get;init;}

    public bool StillRegistered(string id,IInstallProbe probe)
    {
        try {return RegistrationStamp>0 && RegistrationStamp==probe.Registration(id);}
        catch(Exception){return false;}
    }
    const int MaxRaw=2*1024*1024;
    const int MaxCompressed=256*1024;
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;

    public static InstallChanges Pack(ChangeList list,bool partial)
    {
        var bytes=JsonSerializer.SerializeToUtf8Bytes(list);
        using var output=new MemoryStream();
        using(var compressor=new BrotliStream(output,CompressionLevel.Fastest,true))compressor.Write(bytes);
        if(bytes.Length>MaxRaw || output.Length>MaxCompressed)
        {
            if(list.Files.Length>0)return Pack(list with {Files=list.Files.Take(list.Files.Length/2).ToArray()},true);
            throw new InvalidDataException();
        }
        return new(list.Files.Length,list.Folders.Length,list.Keys.Length,partial,output.ToArray());
    }

    public ChangeList? Read()
    {
        try
        {
            if(Data is not {Length:>0 and <=MaxCompressed})return null;
            using var stream=new BrotliStream(new MemoryStream(Data),CompressionMode.Decompress);
            using var output=new MemoryStream();
            var buffer=new byte[16384];
            int n;
            while((n=stream.Read(buffer))>0)
            {
                if(output.Length+n>MaxRaw)return null;
                output.Write(buffer,0,n);
            }
            var list=JsonSerializer.Deserialize<ChangeList>(output.ToArray());
            return list?.Files?.Length==FileCount && list.Folders?.Length==FolderCount && list.Keys?.Length==KeyCount &&
                list.MissingFolders!=null && list.Files.All(f=>f?.Relative!=null) &&
                list.Keys.All(k=>k?.Root?.Name!=null && k.Subkey!=null) && list.Folders.All(f=>f?.Root?.Name!=null) &&
                list.MissingFolders.All(r=>r?.Name!=null)
                ? list : null;
        }
        catch(Exception){return null;}
    }

    public static InstallRecord? Match(Installation app,IEnumerable<InstallRecord> history)
    {
        if(app.PackageFamily!=null || string.IsNullOrWhiteSpace(app.Publisher) || string.IsNullOrWhiteSpace(app.Version))return null;
        var latest=history.Where(x=>Same.Equals(x.RegistrationId,app.Id))
            .OrderByDescending(x=>x.Started??x.Created).FirstOrDefault();
        if(latest is not {Changes:not null,Status:InstallStatus.Verified,ExitCode:0,PathMatches:true} ||
            !Same.Equals(latest.RegisteredName,app.Name) || !Same.Equals(latest.Version,app.Version) ||
            !Same.Equals(latest.Publisher,app.Publisher) || latest.Registered!=app.Installed)return null;
        var location=app.Location;
        if(location==null && app.Icon is { } icon && icon.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
            !Path.GetFileName(icon).StartsWith("unins",StringComparison.OrdinalIgnoreCase))location=Path.GetDirectoryName(icon);
        if(location!=null && InstallerCatalog.Find(latest.ProductId) is { } recipe &&
            Same.Equals(Path.GetFileName(location),recipe.Executable))location=Path.GetDirectoryName(location);
        return location!=null && Same.Equals(Path.TrimEndingDirectorySeparator(location),
            Path.TrimEndingDirectorySeparator(latest.ActualPath!)) ? latest : null;
    }

    public static bool Segment(string? name)=>name is {Length:>0 and <=220} && name==name.Trim() &&
        !name.EndsWith('.') && !name.Any(c=>char.IsControl(c) || @"\/:*?""<>|%~".Contains(c));

    static readonly string[] Shared=["Microsoft","Windows","Classes","Policies","WOW6432Node","RegisteredApplications",
        "Clients","Software","System","Temp","Packages","Programs","Common","Common Files","Applications","AppData",
        "ProgramData","Cache","Data","Google","Mozilla","Apple","Adobe","Intel","NVIDIA","AMD","Valve","Tencent","GitHub"];

    public static bool ProductSegment(string name)=>Segment(name) && name.Length is >=3 and <=100 &&
        name.Any(char.IsLetter) && !Shared.Contains(name,Same);

    internal static string Compact(string name)=>new(name.Where(char.IsLetterOrDigit).ToArray());

    public static IEnumerable<string> Names(InstallRecord job)
    {
        string? id=job.PackageId??(Catalog.ById(job.ProductId) is { } p?OnlineInstall.Id(p):null);
        string? vendor=id?.Split('.')[0];
        string? alias=job.ProductId.StartsWith("WinGet.",StringComparison.OrdinalIgnoreCase)?null:job.ProductId;
        string? package=id?.Split('.').ElementAtOrDefault(1);
        foreach(var name in new[]{job.Name,job.PackageName,alias,package}.OfType<string>().Distinct(Same))
        {
            if(!ProductSegment(name))continue;
            yield return name;
            foreach(string company in new[]{vendor,job.Publisher}.OfType<string>().Distinct(Same))
                if(Segment(company) && company.Length is >=2 and <=100 && !Same.Equals(company,name) &&
                    !new[]{"Classes","Policies","WOW6432Node","RegisteredApplications","Clients","Windows","System","Software"}.Contains(company,Same))
                    yield return company+@"\"+name;
        }
    }

    // Clean only a specific product, never a vendor root, broad alias or sibling edition.
    public static bool Exclusive(InstallRecord job,string name,IEnumerable<Entry> current)
    {
        if(!Names(job).Contains(name,Same))return false;
        var parts=name.Split('\\');
        string leaf=parts[^1];
        if(!Same.Equals(leaf,job.Name) && !Same.Equals(leaf,job.PackageName))return false;
        if(parts.Length==2 && (job.Publisher==null || !job.Publisher.StartsWith(parts[0],StringComparison.OrdinalIgnoreCase) ||
            job.Publisher.Length>parts[0].Length && char.IsLetterOrDigit(job.Publisher[parts[0].Length])))return false;
        var compact=Compact(leaf);
        return !current.Any(e=>Compact(e.Name).StartsWith(compact,StringComparison.OrdinalIgnoreCase) ||
            e.Install!=null && Compact(e.Install.Name).StartsWith(compact,StringComparison.OrdinalIgnoreCase) ||
            Same.Equals(e.Install?.Publisher,job.Publisher));
    }

    public static bool Binary(string path)=>Path.GetExtension(path).ToLowerInvariant() is ".exe" or ".dll";

    public static bool SameTree(IEnumerable<TraceKey> keys,IReadOnlyDictionary<string,long> current)
    {
        var captured=keys.ToArray();
        return captured.Length>0 && captured.Length==current.Count && captured.Any(x=>x.Subkey=="") &&
            captured.Select(x=>x.Subkey).Distinct(Same).Count()==captured.Length &&
            captured.All(x=>x.Added && x.Written>0 && current.TryGetValue(x.Subkey,out long stamp) && stamp==x.Written);
    }

    public static string? Fingerprint(FileInfo file)
    {
        if(!file.Exists || !Binary(file.Name) || file.Length is <=0 or >33554432 ||
            (file.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)return null;
        using var stream=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
        return stream.Length==file.Length ? Convert.ToHexString(SHA256.HashData(stream)) : null;
    }

    public static bool Unchanged(string target,TraceFile file)
    {
        try
        {
            if(file.Area!=TraceArea.Program || file.Digest is not {Length:64} || !Binary(file.Relative) ||
                !file.Relative.Split(Path.DirectorySeparatorChar).All(Segment))return false;
            var item=new FileInfo(Path.Combine(target,file.Relative));
            return InstallTicket.IsDirectPath(item.DirectoryName!) && item.Exists && item.Length==file.Size &&
                item.LastWriteTimeUtc.Ticks==file.Modified && Fingerprint(item)==file.Digest;
        }
        catch(Exception){return false;}
    }
}
