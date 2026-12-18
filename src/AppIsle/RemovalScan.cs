using AppIsle.Core;
using Microsoft.Win32;
using System.Diagnostics;
using Windows.Management.Deployment;

namespace AppIsle;

internal enum ResidueKind { Review, Cache, Settings, Binary, Installer, Protocol }
internal sealed record Residue(string Path,ResidueKind Kind,string? Evidence=null,long Created=0,long CacheCreated=0,
    long CacheWritten=0,long Bytes=0,string? Stamp=null,bool Protected=false,int Retained=0);

internal static class RemovalScan
{
    const string Uninstall=@"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    static readonly string Local=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
    static readonly string Roaming=Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);

    // Check the original installer registration directly: a missing drive or partial shell enumeration is insufficient.
    internal static bool Absent(RemovalReview review,IReadOnlyList<Entry> entries)
    {
        if(entries.Count==0 || review.StillPresent(entries))return false;
        var app=review.App;
        try
        {
            if(app.PackageFamily!=null)
                return !new PackageManager().FindPackagesForUser("",app.PackageFamily).Any();
            if(review.Target!=null && !MissingOnFixedDrive(review.Target))return false;
            if(app.Location!=null && !FixedDrive(app.Location))return false;
            var parts=app.Id.Split(':',3);
            bool user=parts is ["user",_];
            if(!user && parts is not ["machine","Registry32" or "Registry64",_])return false;
            if(parts[^1].Length==0 || parts[^1].Contains('\\'))return false;
            foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
            {
                using var root=RegistryKey.OpenBaseKey(user?RegistryHive.CurrentUser:RegistryHive.LocalMachine,view);
                using var parent=root.OpenSubKey(Uninstall);
                if(parent==null || parent.GetSubKeyNames().Contains(parts[^1],StringComparer.OrdinalIgnoreCase))return false;
            }
            return true;
        }
        catch(Exception){return false;}
    }

    static bool FixedDrive(string path)=>Path.IsPathFullyQualified(path) && char.IsAsciiLetter(path[0]) &&
        new DriveInfo(path[..3]) is { IsReady:true,DriveType:DriveType.Fixed };

    static bool MissingOnFixedDrive(string path)
    {
        if(!FixedDrive(path))return false;
        try {File.GetAttributes(path);return false;}
        catch(Exception ex) when(ex is FileNotFoundException or DirectoryNotFoundException){return true;}
    }

    static bool PlainName(string? value)=>value is {Length:>=3 and <=100} && value==value.Trim() &&
        !value.EndsWith('.') && !value.Any(c=>char.IsControl(c) || Path.GetInvalidFileNameChars().Contains(c));

    static bool Direct(string path)
    {
        if(!FixedDrive(path))return false;
        for(var item=new DirectoryInfo(path);item!=null;item=item.Parent)
            if(!item.Exists || item.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
        return true;
    }

    internal static List<Residue> Find(RemovalReview review,IReadOnlyList<Entry> entries,InstallRecord? record=null,
        Residue? selected=null,CacheReport? runtime=null)
    {
        if(!review.Reviewed || !Absent(review,entries))
            throw new InvalidOperationException("尚未确认卸载，或软件已重新安装。");
        var app=review.App;
        var profile=ResidueProfile.For(app);
        bool exclusive=!review.StaleChanges && review.InstallId==null && profile!=null && !entries.Any(e=>
            e.Install!=null && profile.MayShare(e.Install) ||
            e.CanOpen && profile.RelatedNames.Any(n=>e.Name.StartsWith(n,StringComparison.OrdinalIgnoreCase)));
        var found=new Dictionary<string,Residue>(StringComparer.OrdinalIgnoreCase);
        void Folder(string path,bool caches=false)
        {
            if(!Direct(path))return;
            found.TryAdd(path,new(path,ResidueKind.Review));
            foreach(var suffix in ResidueProfile.CacheNames)
            {
                var sub=Path.Combine(path,suffix);
                if(Direct(sub))found.TryAdd(sub,new(sub,caches && exclusive?ResidueKind.Cache:ResidueKind.Review));
            }
        }
        void Settings(string relative,bool known)
        {
            foreach(var hive in new[]{RegistryHive.CurrentUser,RegistryHive.LocalMachine})
            foreach(var view in new[]{RegistryView.Registry64,RegistryView.Registry32})
            {
                using var root=RegistryKey.OpenBaseKey(hive,view);
                using var key=root.OpenSubKey(@"Software\"+relative);
                if(key==null)continue;
                bool user=hive==RegistryHive.CurrentUser;
                string display=(user?@"HKCU\Software\":view==RegistryView.Registry64?@"HKLM\Software\":@"HKLM\SOFTWARE\WOW6432Node\")+relative;
                found.TryAdd(display,new(display,ResidueKind.Review,known && user?"应用设置 · 缺少可核对的原始清单":null));
            }
        }
        if(profile!=null)
        {
            foreach(var name in profile.Local)Folder(Path.Combine(Local,name),true);
            foreach(var name in profile.Roaming)Folder(Path.Combine(Roaming,name),true);
            foreach(var name in profile.Settings)Settings(name,true);
        }
        if(app.Location is { } location && FixedDrive(location))Folder(location);
        if(PlainName(app.PackageFamily))Folder(Path.Combine(Local,"Packages",app.PackageFamily!));
        foreach(var title in new[]{app.Name,DesktopIdentity.ProductName(app)}.Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(InstallChanges.ProductSegment))
        {
            foreach(var name in PlainName(app.Publisher)?new[]{title,Path.Combine(app.Publisher!,title)}:[title])
            {
                foreach(var root in new[]{Local,Roaming,Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)})
                    if(root.Length>0)Folder(Path.Combine(root,name));
                Settings(name,false);
            }
        }
        if(runtime!=null && (runtime.Stamp!=review.CacheStamp || !runtime.Matches(app)))runtime=null;
        var changes=record!=null && review.Tracked([record])!=null?record.Changes?.Read():null;
        if(record!=null && changes!=null)
            AddTracked(record,changes,entries,found,selected,WindowsInstallProbe.Instance,runtime);
        else record=null;
        if(selected==null || selected.Kind==ResidueKind.Installer)
        {
            foreach(var package in UpdaterResidue.Inspect(Local,app,record,entries))
            {
                var kind=package.Verified?ResidueKind.Installer:ResidueKind.Review;
                found[package.Path]=new(package.Path,kind,package.Verified?"安装期间生成 · 与原安装包 SHA-256 一致":
                    "可能为更新器安装包 · 缺少独占使用或原包校验证据",package.Created,CacheWritten:package.Modified,
                    Bytes:package.Bytes,Stamp:package.Digest);
            }
        }
        if(selected==null || selected.Kind==ResidueKind.Protocol)AssociationScan.AddOrphans(review,found,record,changes,entries);
        if(runtime!=null)
            AddRuntime(app,record,runtime,found,WindowsInstallProbe.Instance);
        foreach(var item in found.Values.Where(r=>r.Kind==ResidueKind.Cache && (selected==null || selected.Path==r.Path)).ToArray())
        {
            if(!Direct(item.Path)){found.Remove(item.Path);continue;}
            // Created is set only for an independently verified product data root in AddTracked.
            // A partial program file list says nothing about this root's own creation evidence.
            found[item.Path]=InspectCache(item,runtime,item.Created>0 && record!=null);
        }
        return found.Values.OrderByDescending(r=>r.Kind).ToList();
    }

    static CacheFolder? Sample(Residue item,CacheReport? runtime)=>
        runtime?.Folders.FirstOrDefault(f=>f.Root.Area is TraceArea.Local or TraceArea.Roaming &&
            Path.Combine(f.Root.Area==TraceArea.Local?Local:Roaming,f.Root.Name,f.Kind)
                .Equals(item.Path,StringComparison.OrdinalIgnoreCase));

    internal static Residue InspectCache(Residue item,CacheReport? runtime,bool tracked=false)
    {
        var sampled=Sample(item,runtime);
        var scan=CacheSafety.Inspect(item.Path,sample:tracked && runtime is {Partial:false}?sampled:null);
        var warning=scan.Warning;
        if(warning==null && sampled!=null && (runtime!.Partial || scan.Retained==0 &&
            (sampled.Files!=scan.Files.Count || sampled.Bytes!=scan.Bytes) ||
            sampled.Created!=Directory.GetCreationTimeUtc(item.Path).Ticks))
            warning="内容与运行记录不一致或采样不完整，已保留";
        if(warning!=null)return item with {Kind=ResidueKind.Review,Evidence=warning,Protected=true};
        return item with {CacheCreated=Directory.GetCreationTimeUtc(item.Path).Ticks,
            CacheWritten=Directory.GetLastWriteTimeUtc(item.Path).Ticks,Bytes=scan.Bytes,Stamp=scan.Stamp,Retained=scan.Retained,
            Evidence=scan.Retained==0?item.Evidence:$"仅回收与运行记录一致的 {scan.Files.Count} 个缓存文件，保留其他 {scan.Retained} 个文件及目录"};
    }

    // Runtime observations can explain an existing decision or add a review-only location.
    // They cannot by themselves authorize deletion, including when a directory was recreated.
    internal static void AddRuntime(Installation app,InstallRecord? record,CacheReport runtime,
        Dictionary<string,Residue> found,IInstallProbe probe)
    {
        var roots=RuntimeCache.Roots(app,record).ToHashSet();
        foreach(var folder in runtime.Folders)
        {
            if(!roots.Contains(folder.Root) || !ResidueProfile.CacheNames.Contains(folder.Kind))continue;
            try
            {
                var path=Path.Combine(probe.Base(folder.Root.Area),folder.Root.Name,folder.Kind);
                if(!Direct(path))continue;
                if(Directory.GetCreationTimeUtc(path).Ticks!=folder.Created)
                {
                    found[path]=new(path,ResidueKind.Review,"目录已重新创建，保留当前内容");
                    continue;
                }
                var previous=found.GetValueOrDefault(path)??new(path,ResidueKind.Review);
                var amount=folder.Bytes<1024?$"{folder.Bytes} B":Installation.FormatSize(folder.Bytes);
                string note=$"运行时记录 · {amount}"+(runtime.Partial?"（部分统计）":"");
                found[path]=previous with {Evidence=previous.Evidence==null?note:previous.Evidence+" · "+note};
            }
            catch(Exception){ /* An unreadable path adds no runtime evidence. */ }
        }
    }

    internal static void AddTracked(InstallRecord record,ChangeList changes,IReadOnlyList<Entry> entries,
        Dictionary<string,Residue> found,Residue? selected,IInstallProbe probe,CacheReport? runtime=null)
    {
        var names=InstallChanges.Names(record).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach(var folder in changes.Folders.Concat(changes.MissingFolders.Select(r=>new TraceFolder(r,0))))
        {
            var root=folder.Root;
            if(root.Area is not (TraceArea.Local or TraceArea.Roaming or TraceArea.Common) || !names.Contains(root.Name))continue;
            try
            {
                long created=InstallTrace.FolderCreated(probe,root);
                if(created<=0)continue;
                var path=Path.Combine(probe.Base(root.Area),root.Name);
                bool later=folder.Created==0;
                bool linked=later ? record.Finished is { } end && created>end.UtcTicks :
                    created==folder.Created;
                found[path]=new(path,ResidueKind.Review,later?"安装结束后出现的目录 · 保留个人数据":"安装时新增的目录 · 保留个人数据");
                bool eligible=linked && root.Area!=TraceArea.Common && InstallChanges.Exclusive(record,root.Name,entries);
                foreach(var suffix in ResidueProfile.CacheNames)
                {
                    string sub=Path.Combine(path,suffix);
                    if(!Direct(sub))continue;
                    // A single-segment directory created after installation requires
                    // a matching runtime observation as well as recorded prior absence.
                    bool observed=runtime is {Partial:false} && runtime.Folders.Any(f=>f.Root==root && f.Kind==suffix &&
                        f.Created==Directory.GetCreationTimeUtc(sub).Ticks);
                    found[sub]=eligible && (!later || root.Name.Contains('\\') || observed) ? new(sub,ResidueKind.Cache,
                        later?"安装后生成 · 产品目录与清单匹配":"位于安装时新增的应用目录",created) :
                        new(sub,ResidueKind.Review);
                }
            }
            catch(Exception){ /* A missing or inaccessible root is never a cleanup candidate. */ }
        }
        foreach(var group in changes.Keys.GroupBy(k=>k.Root))
        {
            var root=group.Key;
            if(root.Area is not (TraceArea.UserKey or TraceArea.Machine64 or TraceArea.Machine32) || !names.Contains(root.Name))continue;
            try
            {
                var current=probe.Keys(root);
                if(current.Count==0)continue;
                var path=WindowsInstallProbe.Display(root.Area,root.Name);
                bool known=record.RegisteredName!=null && ResidueProfile.For(
                    new(record.RegistrationId!,record.RegisteredName,Publisher:record.Publisher))?.Settings
                    .Contains(root.Name,StringComparer.OrdinalIgnoreCase)==true;
                bool canRemove=root.Area==TraceArea.UserKey && (root.Name.Contains('\\') || known) &&
                    InstallChanges.Exclusive(record,root.Name,entries) && InstallChanges.SameTree(group,current);
                found[path]=canRemove ? new(path,ResidueKind.Settings,"安装时新增 · 键结构与时间均未改变") :
                    new(path,ResidueKind.Review,"注册表有安装变更记录 · 归属或当前状态无法确认");
            }
            catch(Exception){ /* A failed read leaves only possible review-only matches. */ }
        }
        var target=record.ActualPath!;
        if(!Direct(target) || entries.Any(e=>e.Folder is { } path && (path.Equals(target,StringComparison.OrdinalIgnoreCase) ||
            path.StartsWith(Path.TrimEndingDirectorySeparator(target)+@"\",StringComparison.OrdinalIgnoreCase))))return;
        int shown=0;
        foreach(var file in changes.Files)
        {
            if(file.Digest==null || file.Area!=TraceArea.Program)continue;
            var path=Path.Combine(target,file.Relative);
            if(selected!=null && selected.Path!=path || !InstallChanges.Unchanged(target,file))continue;
            found[path]=new(path,ResidueKind.Binary,"安装时新增 · 大小、时间与 SHA-256 一致",Bytes:file.Size,Stamp:file.Digest);
            if(++shown>=32)break;
        }
    }

    internal static string? Clean(RemovalReview review,IReadOnlyList<Entry> fresh,Residue item,InstallRecord? record=null,
        CacheReport? runtime=null)
    {
        bool Allowed()=>Find(review,fresh,record,item,runtime).Contains(item);
        if(App.Smoke || App.TestUI || item.Kind==ResidueKind.Review || !Allowed())
            throw new InvalidOperationException("项目已变化或不允许清理。");
        if(item.Kind is ResidueKind.Binary or ResidueKind.Installer)
        {
            RecycleFiles.Send([item.Path]);
            return null;
        }
        if(item.Kind==ResidueKind.Cache)
        {
            var scan=CacheSafety.Inspect(item.Path,sample:item.Created>0 && runtime is {Partial:false}?Sample(item,runtime):null);
            if(!scan.Safe || scan.Stamp!=item.Stamp)throw new IOException("缓存内容已改变，请重新检查。");
            // A document arriving after approval must never be swept up by a recursive delete.
            RecycleFiles.Send(scan.Files);
            foreach(var empty in scan.Folders.AsEnumerable().Reverse())
                if(Direct(empty))Directory.Delete(empty,recursive:false);
            return null;
        }
        const string prefix=@"HKCU\Software\";
        if(item.Kind is not (ResidueKind.Settings or ResidueKind.Protocol) || !item.Path.StartsWith(prefix,StringComparison.Ordinal) ||
            record==null)
            throw new InvalidOperationException("不属于已确认的专属设置。");
        string folder=Directory.CreateDirectory(Path.Combine(App.DataPath,"RegistryBackups")).FullName;
        if(!Direct(folder))throw new IOException("无法确认备份目录。");
        string backup=Path.Combine(folder,$"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.reg");
        var command=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"reg.exe"))
            {UseShellExecute=false,CreateNoWindow=true,ArgumentList={"export",item.Path,backup}};
        using var export=Process.Start(command)??throw new IOException("无法启动注册表备份。");
        if(!export.WaitForExit(30000) || export.ExitCode!=0 || new FileInfo(backup).Length<32 ||
            !Allowed())throw new IOException("备份失败或软件状态改变，已保留注册表项。");
        var relative=item.Path["HKCU\\".Length..];
        if(item.Kind==ResidueKind.Protocol)
        {
            // Remove only the four verified nodes, never recursively sweep unknown children.
            foreach(string suffix in new[]{@"\shell\open\command",@"\shell\open",@"\shell",""})
                Registry.CurrentUser.DeleteSubKey(relative+suffix,true);
        }
        else Registry.CurrentUser.DeleteSubKeyTree(relative,true);
        return backup;
    }
}
