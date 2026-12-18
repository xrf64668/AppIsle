using System.Diagnostics;

namespace AppIsle.Core;

// Missing and unreadable must be different. A failed probe never means "absent before installation".
public interface IInstallProbe
{
    string Base(TraceArea area);
    Dictionary<string,long> Keys(TraceRoot root);
    long Registration(string id);
}

public sealed class InstallTrace
{
    readonly IInstallProbe probe;
    readonly InstallRecord job;
    readonly Dictionary<TraceRoot,Dictionary<string,long>> keys=[];
    readonly List<TraceRoot> absent=[];
    bool partial;

    InstallTrace(InstallRecord job,IInstallProbe probe)
    {
        this.probe=probe;
        this.job=job;
        var clock=Stopwatch.StartNew();
        foreach(string name in InstallChanges.Names(job))
        foreach(var area in Enum.GetValues<TraceArea>())
        {
            if(clock.ElapsedMilliseconds>800){partial=true;return;}
            var root=new TraceRoot(area,name);
            try
            {
                if(area>=TraceArea.UserKey)keys.Add(root,probe.Keys(root));
                else if(area!=TraceArea.Program && FolderCreated(probe,root)==0)absent.Add(root);
            }
            catch(Exception){partial=true;}
        }
    }

    public static InstallTrace? Begin(InstallRecord job,IInstallProbe probe)
    {
        try
        {
            if(job.Status!=InstallStatus.Installing || job.PlannedPath==null)return null;
            InstallTicket.CheckFolder(job.PlannedPath);
            return new(job,probe);
        }
        catch(Exception){return null;}
    }

    public static long FolderCreated(IInstallProbe probe,TraceRoot root)
    {
        string path=probe.Base(root.Area);
        if(!InstallTicket.IsDirectPath(path))throw new IOException();
        foreach(var segment in root.Name.Split('\\'))
        {
            if(!InstallChanges.Segment(segment))throw new IOException();
            path=Path.Combine(path,segment);
            try
            {
                var attributes=File.GetAttributes(path);
                if((attributes & (FileAttributes.Directory|FileAttributes.ReparsePoint))!=FileAttributes.Directory)
                    throw new IOException();
            }
            catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){return 0;}
        }
        return Directory.GetCreationTimeUtc(path).Ticks;
    }

    public Task<InstallRecord> Finish(InstallRecord result)=>Task.Run(()=>
    {
        if(result.Id!=job.Id || result.ProductId!=job.ProductId || result.PlannedPath!=job.PlannedPath ||
            result is not {Status:InstallStatus.Verified,PathMatches:true,ExitCode:0,RegistrationId:not null} ||
            !InstallTicket.IsDirectPath(result.ActualPath!))return result;
        try
        {
            long stamp=0;
            try {stamp=probe.Registration(result.RegistrationId);}catch(Exception){partial=true;}
            if(stamp<=0)partial=true;
            return result with {Changes=Capture() with {RegistrationStamp=stamp}};
        }
        catch(Exception){return result with {Message=result.Message+" 未能保存安装变更。"};}
    });

    InstallChanges Capture()
    {
        var clock=Stopwatch.StartNew();
        var changed=new List<TraceKey>();
        var folders=new List<TraceFolder>();
        var missing=new List<TraceRoot>();
        var files=new List<TraceFile>();
        foreach(var (root,before) in keys)
        {
            if(clock.ElapsedMilliseconds>800){partial=true;break;}
            try
            {
                var after=probe.Keys(root);
                var delta=after.Where(pair=>!before.TryGetValue(pair.Key,out var stamp) || pair.Value!=stamp)
                    .Select(pair=>new TraceKey(root,pair.Key,pair.Value,!before.ContainsKey(pair.Key))).ToList();
                if(changed.Count+delta.Count<=256)changed.AddRange(delta);
                else partial=true;
            }
            catch(Exception){partial=true;}
        }
        foreach(var root in absent)
        {
            try
            {
                long created=FolderCreated(probe,root);
                if(created>0)folders.Add(new(root,created));
                else if(root.Area is TraceArea.Local or TraceArea.Roaming)missing.Add(root);
            }
            catch(Exception){partial=true;}
        }
        // Registry/data probes have independent coverage. A denied HKLM key must not downgrade
        // an otherwise complete comparison of the dedicated program directory.
        var filesClock=Stopwatch.StartNew();
        int characters=0,hashes=0,visited=0;
        long budget=64*1024*1024;
        bool Collect(TraceArea area,string folder,string origin)
        {
            bool complete=true;
            var pending=new Queue<string>();
            pending.Enqueue(folder);
            while(pending.TryDequeue(out var path))
            {
                if(filesClock.ElapsedMilliseconds>12_000)return false;
                try
                {
                    if(!InstallTicket.IsDirectPath(path)){complete=false;continue;}
                    foreach(var item in new DirectoryInfo(path).EnumerateFileSystemInfos())
                    {
                        if(++visited>150_000 || files.Count>=InstallChanges.FileLimit ||
                            characters>10_000_000 || filesClock.ElapsedMilliseconds>12_000)return false;
                        if(!InstallChanges.FileSegment(item.Name) ||
                            (item.Attributes & (FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                        {complete=false;continue;}
                        if(item is DirectoryInfo){pending.Enqueue(item.FullName);continue;}
                        var file=(FileInfo)item;
                        var relative=Path.GetRelativePath(origin,file.FullName);
                        characters+=relative.Length;
                        string? digest=null;
                        if(area==TraceArea.Program && InstallChanges.Binary(relative) && file.Length<=budget &&
                            file.Length<=33554432 && hashes<96 && filesClock.ElapsedMilliseconds<1200)
                        {
                            budget-=file.Length;
                            hashes++;
                            try {digest=InstallChanges.Fingerprint(file);}catch(Exception){partial=true;}
                        }
                        files.Add(new(area,relative,file.Length,file.LastWriteTimeUtc.Ticks,digest)
                            {Created=file.CreationTimeUtc.Ticks});
                    }
                }
                catch(Exception){complete=false;}
            }
            return complete;
        }
        bool programComplete=Collect(TraceArea.Program,job.PlannedPath!,job.PlannedPath!);
        partial|=!programComplete;
        foreach(var folder in folders)
        {
            try
            {
                var origin=probe.Base(folder.Root.Area);
                partial|=!Collect(folder.Root.Area,Path.Combine(origin,folder.Root.Name),origin);
            }
            catch(Exception){partial=true;}
        }
        return InstallChanges.Pack(new([..files],[..folders],[..changed])
            {MissingFolders=[..missing],ProgramComplete=programComplete},partial);
    }
}
