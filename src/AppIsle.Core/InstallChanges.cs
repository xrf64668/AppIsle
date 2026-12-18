using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace AppIsle.Core;

public enum TraceArea { Program, Local, Roaming, Common, UserKey, Machine64, Machine32 }
public sealed record TraceRoot(TraceArea Area,string Name);
public sealed record TraceFolder(TraceRoot Root,long Created);
public sealed record TraceFile(TraceArea Area,string Relative,long Size,long Modified,string? Digest)
{
    // Legacy manifests only include size and last write time.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingDefault)]
    public long Created {get;init;}
}
public sealed record TraceKey(TraceRoot Root,string Subkey,long Written,bool Added);
public sealed record ChangeList(TraceFile[] Files,TraceFolder[] Folders,TraceKey[] Keys)
{
    // A per-user folder may appear only on first launch. Keep absence distinct from an observed write.
    public TraceRoot[] MissingFolders {get;init;}=[];
    public bool? ProgramComplete {get;init;}
    public string? PageDigest {get;init;}
}

// Only the bounded, app-specific difference is persisted. Removing the history row also forgets the list.
public sealed record InstallChanges(int FileCount,int FolderCount,int KeyCount,bool Partial,byte[] Data)
{
    public long RegistrationStamp {get;init;}
    // Keep the legacy envelope. Older readers reject paged receipts by total file count.
    [JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)]
    public byte[][]? Pages {get;init;}

    public bool StillRegistered(string id,IInstallProbe probe)
    {
        try {return RegistrationStamp>0 && RegistrationStamp==probe.Registration(id);}
        catch(Exception){return false;}
    }
    internal const int FileLimit=100_000;
    const int Batch=1024, MaxPage=2*1024*1024, MaxPages=256;
    const int MaxRaw=48*1024*1024,MaxCompressed=4*1024*1024;
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;

    static byte[] Compress(byte[] bytes)
    {
        using var output=new MemoryStream();
        using(var compressor=new BrotliStream(output,CompressionLevel.Fastest,true))compressor.Write(bytes);
        return output.ToArray();
    }

    static string Digest(IEnumerable<byte[]> pages)
    {
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        foreach(var page in pages)hash.AppendData(page);
        return Convert.ToHexString(hash.GetHashAndReset());
    }

    public static InstallChanges Pack(ChangeList list,bool partial)
    {
        var pages=new List<byte[]>();
        int raw=0,compressed=0,count=0;
        // Bound each serialization separately. Long relative paths shrink the current page only.
        while(count<Math.Min(list.Files.Length,FileLimit) && pages.Count<MaxPages)
        {
            int length=Math.Min(Batch,Math.Min(list.Files.Length,FileLimit)-count);
            byte[] bytes;
            while((bytes=JsonSerializer.SerializeToUtf8Bytes(list.Files.AsSpan(count,length).ToArray())).Length>MaxPage)
            {
                if(length==1)throw new InvalidDataException();
                length/=2;
            }
            var page=Compress(bytes);
            if(raw+bytes.Length>MaxRaw-MaxPage || compressed+page.Length>MaxCompressed-MaxPage/2)break;
            pages.Add(page);
            raw+=bytes.Length;
            compressed+=page.Length;
            count+=length;
        }
        if(count<list.Files.Length)
        {
            partial=true;
            if(list.Files.Skip(count).Any(f=>f.Area==TraceArea.Program))list=list with {ProgramComplete=false};
        }
        var header=JsonSerializer.SerializeToUtf8Bytes(list with {Files=[],PageDigest=pages.Count>0?Digest(pages):null});
        var data=Compress(header);
        if(header.Length>MaxPage || data.Length+compressed>MaxCompressed)throw new InvalidDataException();
        return new(count,list.Folders.Length,list.Keys.Length,partial,data)
            {Pages=pages.Count==0?null:pages.ToArray()};
    }

    static T? Decode<T>(byte[] data,ref int remaining)
    {
        using var stream=new BrotliStream(new MemoryStream(data),CompressionMode.Decompress);
        using var output=new MemoryStream();
        var buffer=new byte[16384];
        int n;
        while((n=stream.Read(buffer))>0)
        {
            remaining-=n;
            if(output.Length+n>MaxPage || remaining<0)throw new InvalidDataException();
            output.Write(buffer,0,n);
        }
        return JsonSerializer.Deserialize<T>(output.GetBuffer().AsSpan(0,(int)output.Length));
    }

    public ChangeList? Read()
    {
        try
        {
            if(Data is not {Length:>0 and <=MaxCompressed} || FileCount is <0 or >FileLimit ||
                Pages is {Length:>MaxPages} || Pages!=null && (Pages.Any(p=>p is not {Length:>0}) ||
                Pages.Sum(p=>(long)p.Length)+Data.Length>MaxCompressed))return null;
            int remaining=MaxRaw;
            var list=Decode<ChangeList>(Data,ref remaining);
            if(Pages!=null)
            {
                if(list?.Files is not {Length:0} || Digest(Pages)!=list.PageDigest)return null;
                var files=new TraceFile[FileCount];
                int offset=0;
                foreach(var page in Pages)
                {
                    var batch=Decode<TraceFile[]>(page,ref remaining);
                    if(batch is not {Length:>0 and <=Batch} || offset+batch.Length>FileCount)return null;
                    batch.CopyTo(files,offset);
                    offset+=batch.Length;
                }
                if(offset!=FileCount)return null;
                list=list with {Files=files};
            }
            else if(list?.PageDigest!=null)return null;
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

    // For enumerated files and read-only backup inputs only. These paths are never passed
    // through shell/environment expansion or used as registry or cleanup permissions.
    internal static bool FileSegment(string name)=>name.Length is >0 and <=255 && !name.EndsWith('.') &&
        !name.EndsWith(' ') && !name.Any(c=>char.IsControl(c) || @"\/:*?""<>|".Contains(c));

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
                (file.Created==0 || item.CreationTimeUtc.Ticks==file.Created) &&
                item.LastWriteTimeUtc.Ticks==file.Modified && Fingerprint(item)==file.Digest;
        }
        catch(Exception){return false;}
    }
}
