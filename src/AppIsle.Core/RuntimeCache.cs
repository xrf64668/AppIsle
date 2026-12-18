using System.Diagnostics;
using System.Text.Json.Serialization;

namespace AppIsle.Core;

// No process identifiers, user file names or file contents are persisted.
public sealed record CacheFolder(TraceRoot Root,string Kind,long Created,long Bytes,int Files)
{
    // One digest per cache, never a list of user file names or their contents.
    public string? GeneratedStamp {get;init;}
}
public sealed record CacheReport(string Id,string Name,string Version,string Publisher,long Stamp,
    DateTimeOffset Updated,long? InitialBytes,CacheFolder[] Folders,bool Partial)
{
    [JsonIgnore] public long Bytes=>Folders.Sum(f=>f.Bytes);
    [JsonIgnore] public long? Change=>Partial ? null : Bytes-InitialBytes;
    public bool Matches(Installation app)=>Id==app.Id && Stamp>0 && Name==app.Name &&
        Version==app.Version && Publisher==app.Publisher && app.PackageFamily==null;
    public bool SameSample(CacheReport previous)=>Stamp==previous.Stamp && InitialBytes==previous.InitialBytes &&
        Partial==previous.Partial && Folders.SequenceEqual(previous.Folders);
}

public static class RuntimeCache
{
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;

    static bool LocalFile(string path)
    {
        try
        {
            if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//") ||
                !Same.Equals(path,Path.GetFullPath(path)))return false;
            var windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
            return windows.Length==0 || !path.StartsWith(windows+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);
        }
        catch(Exception){return false;}
    }

    // Resolve desktop targets from the registered location or an exact registered icon path.
    // An arbitrary shortcut, an EXE name or the shell process that opened it are insufficient.
    public static IEnumerable<string> Executables(Entry entry)
    {
        if(entry.Install is not {PackageFamily:null,Removable:true,Version:{Length:>0},Publisher:{Length:>0}} app ||
           AppOrigins.Detect(entry)!=AppOrigin.Personal)yield break;
        foreach(var file in new[]{entry.Target,app.Icon}.OfType<string>().Distinct(Same))
        {
            if(!LocalFile(file) ||
                !file.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) ||
                Path.GetFileName(file).StartsWith("unins",StringComparison.OrdinalIgnoreCase))continue;
            if(app.Location is {Length:>0} root)
            {
                if(!Path.IsPathFullyQualified(root) || !Same.Equals(file,root) &&
                    !file.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,
                        StringComparison.OrdinalIgnoreCase))continue;
            }
            else if(!Same.Equals(file,app.Icon))continue;
            yield return file;
        }
    }

    public static Dictionary<string,Installation> Targets(IEnumerable<Entry> entries)=>
        entries.SelectMany(e=>Executables(e).Select(path=>(path,app:e.Install!)))
            .GroupBy(t=>t.path,Same).Where(g=>g.Select(p=>p.app.Id).Distinct(Same).Count()==1)
            .ToDictionary(g=>g.Key,g=>g.First().app,Same);

    // Re-derive the scope on every sample. Never use a saved path to decide what to enumerate.
    public static IEnumerable<TraceRoot> Roots(Installation app,InstallRecord? record)
    {
        var profile=ResidueProfile.For(app);
        if(profile!=null)
        {
            foreach(var name in profile.Local)yield return new(TraceArea.Local,name);
            foreach(var name in profile.Roaming)yield return new(TraceArea.Roaming,name);
        }
        var source=record??InstallJournal.Import(app with {Name=DesktopIdentity.ProductName(app)});
        foreach(var name in InstallChanges.Names(source))
        {
            yield return new(TraceArea.Local,name);
            yield return new(TraceArea.Roaming,name);
        }
    }

    public static CacheReport? Measure(Installation app,InstallRecord? record,CacheReport? previous,
        IInstallProbe probe,CancellationToken token,int limit=12000)
    {
        token.ThrowIfCancellationRequested();
        long stamp=probe.Registration(app.Id);
        if(stamp<=0 || app.Version==null || app.Publisher==null)return null;
        if(record?.Changes?.RegistrationStamp!=stamp)record=null;
        var watch=Stopwatch.StartNew();
        var seen=new HashSet<string>(Same);
        var folders=new List<CacheFolder>();
        bool partial=false;
        bool Stop()
        {
            token.ThrowIfCancellationRequested();
            return limit<=0 || watch.ElapsedMilliseconds>=240 || folders.Count>=48;
        }
        foreach(var root in Roots(app,record))
        {
            if(Stop()){partial=true;break;}
            try
            {
                var parent=Path.Combine(probe.Base(root.Area),root.Name);
                if(!seen.Add(parent) || InstallTrace.FolderCreated(probe,root)==0)continue;
                foreach(var kind in ResidueProfile.CacheNames)
                {
                    var path=Path.Combine(parent,kind);
                    if(Stop()){partial=true;break;}
                    if(!Directory.Exists(path))continue;
                    if(!InstallTicket.IsDirectPath(path)){partial=true;continue;}
                    var created=Directory.GetCreationTimeUtc(path).Ticks;
                    var pending=new Stack<string>();
                    pending.Push(path);
                    long bytes=0;
                    int count=0;
                    var generated=new List<string>();
                    while(pending.TryPop(out var current))
                    {
                        if(!InstallTicket.IsDirectPath(current)){partial=true;continue;}
                        foreach(var item in new DirectoryInfo(current).EnumerateFileSystemInfos())
                        {
                            if(Stop()){partial=true;break;}
                            limit--;
                            if((item.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                            {partial=true;continue;}
                            if(item is DirectoryInfo)pending.Push(item.FullName);
                            else
                            {
                                var file=(FileInfo)item;
                                bytes=checked(bytes+file.Length);
                                count++;
                                if(CacheSafety.GeneratedMetadata(path,file) is { } line)generated.Add(line);
                            }
                        }
                        if(Stop()){partial=true;break;}
                    }
                    if(!InstallTicket.IsDirectPath(path) || Directory.GetCreationTimeUtc(path).Ticks!=created)
                    {partial=true;continue;}
                    folders.Add(new(root,kind,created,bytes,count)
                        {GeneratedStamp=partial || generated.Count==0 ? null : CacheSafety.Fingerprint(generated)});
                }
            }
            catch(OperationCanceledException){throw;}
            catch(Exception){partial=true;}
        }
        if(probe.Registration(app.Id)!=stamp)return null;
        long? initial=previous?.Matches(app)==true && previous.Stamp==stamp && previous.InitialBytes!=null ?
            previous.InitialBytes : partial ? null : folders.Sum(f=>f.Bytes);
        return new(app.Id,app.Name,app.Version,app.Publisher,stamp,DateTimeOffset.Now,initial,[..folders],partial);
    }

    public static List<CacheReport> Merge(IEnumerable<CacheReport> previous,IEnumerable<CacheReport> next)=>
        next.Concat(previous).DistinctBy(c=>c.Id,Same).OrderByDescending(c=>c.Updated).Take(100).ToList();
}
