using System.Diagnostics;
using System.Security.Cryptography;

namespace AppIsle.Core;

// A short-lived snapshot. Personal file names and backup locations stay out of installation history.
public sealed record PersonalFile(string Relative,long Size,long Written,long Created)
{
    public bool Uncertain {get;init;}
}
public enum ProtectionScope { Unknown, Unresolved, Partial, CommonFiles, Compared }
public sealed record ProtectionPlan(string? Root,List<PersonalFile> Files,bool Partial)
{
    public long Bytes=>Files.Sum(f=>f.Size);
    public bool IncompleteBaseline {get;init;}
    public int UncertainCount=>Files.Count(f=>f.Uncertain);
    public ProtectionScope Scope=>Root==null?ProtectionScope.Unresolved:Partial?ProtectionScope.Partial:
        IncompleteBaseline?ProtectionScope.CommonFiles:ProtectionScope.Compared;
    public bool SameAs(ProtectionPlan other)=>Root==other.Root && Partial==other.Partial &&
        IncompleteBaseline==other.IncompleteBaseline && Files.SequenceEqual(other.Files);
}

public static class RemovalProtection
{
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    const FileAttributes Skip=FileAttributes.ReparsePoint|FileAttributes.Offline;
    static readonly HashSet<string> Personal=new((".md .markdown .txt .rtf .doc .docx .odt .xls .xlsx .ppt .pptx .csv .pdf "+
        ".jpg .jpeg .png .webp .heic .gif .bmp .svg .psd .ai .fig .mov .mp4 .mp3 .wav .flac .mkv .zip .rar .7z .tar .gz "+
        ".json .xml .yaml .yml .ini .cfg .config .toml .sqlite .sqlite3 .db .mdb .sql .bak .sav .kdbx .pem .pfx .key "+
        ".canvas .base .ipynb .cs .py .java .cpp .c .h .go .rs .sln .js .ts .html .css .ps1 "+
        ".bru .http .rest .env .lock .properties .code-workspace .csproj .vue .tsx .jsx .php .rb .swift .kt "+
        ".db3 .sqlitedb .jsonl .db-wal .sqlite-wal .db-shm .sqlite-shm .p12 .ovpn .gpg .epub .odg .ods .odp").Split(' '),Same);

    static bool Within(string path,string root)=>Same.Equals(path,root) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);

    public static string? ExpectedProgram(Entry entry)
    {
        if(entry.Install is not {PackageFamily:null} info)return null;
        if(entry.Target is { } target)
        {
            var leaf=Path.GetFileName(target);
            return leaf.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) && InstallChanges.Segment(leaf) &&
                !leaf.StartsWith("unins",StringComparison.OrdinalIgnoreCase)?leaf:null;
        }
        var name=DesktopIdentity.ProductName(info);
        return InstallChanges.ProductSegment(name)?name+".exe":null;
    }

    static string? DedicatedRoot(Entry entry,IReadOnlyList<Entry> entries,InstallRecord? record,string? selected)
    {
        if(entry.Install is not {PackageFamily:null} app || AppOrigins.Detect(entry)!=AppOrigin.Personal)return null;
        var root=record?.ActualPath??app.Location;
        if(selected!=null)
        {
            // Manual selection is for read-only inspection and copying only. Never use it to authorize cleanup.
            if(root!=null && !Same.Equals(Path.TrimEndingDirectorySeparator(root),selected))return null;
            root=selected;
        }
        if(root==null && app.Icon is { } icon && icon.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
            !Path.GetFileName(icon).StartsWith("unins",StringComparison.OrdinalIgnoreCase) &&
            (entry.Target==null || Same.Equals(icon,entry.Target)))root=Path.GetDirectoryName(icon);
        if(string.IsNullOrWhiteSpace(root) || !Path.IsPathFullyQualified(root))return null;
        root=Path.TrimEndingDirectorySeparator(root);
        if(!Same.Equals(root,Path.GetFullPath(root)) || Path.GetDirectoryName(root)==null ||
            !InstallTicket.IsDirectPath(root) || OperatingSystem.IsWindows() && new DriveInfo(root[..3]).DriveType!=DriveType.Fixed)return null;
        foreach(var known in new[]{Environment.SpecialFolder.UserProfile,Environment.SpecialFolder.LocalApplicationData,
            Environment.SpecialFolder.ApplicationData,Environment.SpecialFolder.CommonApplicationData,Environment.SpecialFolder.Windows,
            Environment.SpecialFolder.ProgramFiles,Environment.SpecialFolder.ProgramFilesX86,Environment.SpecialFolder.DesktopDirectory,
            Environment.SpecialFolder.MyDocuments,Environment.SpecialFolder.MyPictures,Environment.SpecialFolder.MyMusic,Environment.SpecialFolder.MyVideos})
        {
            var folder=Environment.GetFolderPath(known);
            if(folder.Length>0 && (Within(folder,root) || known==Environment.SpecialFolder.Windows && Within(root,folder)))return null;
        }
        if(selected!=null)
        {
            var name=DesktopIdentity.ProductName(app);
            if(ExpectedProgram(entry) is not { } filename)return null;
            var main=Path.Combine(root,filename);
            if(!File.Exists(main) || (File.GetAttributes(main)&Skip)!=0 ||
                entry.Target!=null && !Same.Equals(entry.Target,main) ||
                entry.Target==null && !Same.Equals(name,Path.GetFileName(root)) && app.Uninstaller==null ||
                entry.Target==null && app.Icon!=null && !Same.Equals(Path.GetDirectoryName(app.Icon),root) ||
                app.Uninstaller!=null && !Same.Equals(Path.GetDirectoryName(app.Uninstaller),root))return null;
        }
        else if(record==null)
        {
            var leaf=Path.GetFileName(root);
            var exe=new[]{app.Icon,entry.Target}.FirstOrDefault(p=>p!=null && p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(p).StartsWith("unins",StringComparison.OrdinalIgnoreCase) && Within(p,root) && File.Exists(p) &&
                InstallTicket.IsDirectPath(Path.GetDirectoryName(p)!) && (File.GetAttributes(p)&Skip)==0);
            if(exe==null || !Same.Equals(leaf,app.Name) && !Same.Equals(leaf,Path.GetFileNameWithoutExtension(exe)) &&
                !Same.Equals(leaf,entry.Product?.Folder))return null;
        }
        return entries.Any(e=>e.Install is { } other && !Same.Equals(other.Id,app.Id) &&
            new[]{e.Folder,other.Uninstaller,other.Icon}.OfType<string>()
                .Any(path=>path.Length>0 && Within(Path.TrimEndingDirectorySeparator(path),root)))?null:root;
    }

    static PersonalFile Snapshot(string root,FileInfo file,bool uncertain=false)=>new(Path.GetRelativePath(root,file.FullName),
        file.Length,file.LastWriteTimeUtc.Ticks,file.CreationTimeUtc.Ticks){Uncertain=uncertain};

    public static ProtectionPlan Inspect(Entry entry,IReadOnlyList<Entry> entries,InstallRecord? record,string? selected=null)
    {
        var files=new List<PersonalFile>();
        string? root=null;
        bool partial=false,complete=false;
        try
        {
            root=DedicatedRoot(entry,entries,record,selected);
            if(root==null)return new(null,[],true);
            var changes=selected==null?record?.Changes?.Read():null;
            var baseline=changes==null?null:new Dictionary<string,TraceFile>(Same);
            if(changes!=null)
            {
                foreach(var file in changes.Files.Where(f=>f.Area==TraceArea.Program))
                {
                    if(baseline!.TryAdd(file.Relative,file))continue;
                    // A case-sensitive tree or corrupt manifest cannot prove a unique match.
                    baseline=null;
                    break;
                }
            }
            complete=baseline!=null && (changes!.ProgramComplete??(record?.Changes?.Partial==false));
            var pending=new Queue<string>();
            pending.Enqueue(root);
            var clock=Stopwatch.StartNew();
            int visited=0;
            while(pending.TryDequeue(out var path))
            {
                if(clock.ElapsedMilliseconds>15_000){partial=true;break;}
                if(!InstallTicket.IsDirectPath(path)){partial=true;continue;}
                try
                {
                    foreach(var child in new DirectoryInfo(path).EnumerateFileSystemInfos())
                    {
                        if(++visited>200_000 || files.Count>=InstallChanges.FileLimit || clock.ElapsedMilliseconds>15_000)
                        {
                            partial=true;
                            pending.Clear();
                            break;
                        }
                        if((child.Attributes&Skip)!=0 || !InstallChanges.FileSegment(child.Name)){partial=true;continue;}
                        if(child is DirectoryInfo){pending.Enqueue(child.FullName);continue;}
                        var file=(FileInfo)child;
                        if(InstallChanges.Binary(file.Name))continue;
                        var item=Snapshot(root,file);
                        if(baseline!=null && baseline.TryGetValue(item.Relative,out var original))
                        {
                            if(original.Size==item.Size && original.Modified==item.Written &&
                                (original.Created==0 || original.Created==item.Created))continue;
                        }
                        else if(!complete && !(record?.Finished is { } end && item.Created>end.UtcTicks))
                        {
                            // Missing from a partial receipt is inconclusive. Never drop an unknown
                            // extension or extensionless file just because it may be a bundled resource.
                            item=item with {Uncertain=true};
                        }
                        files.Add(item);
                    }
                }
                catch(Exception e) when(e is IOException or UnauthorizedAccessException){partial=true;}
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {partial=true;}
        int Priority(PersonalFile file)=>!file.Uncertain?0:Personal.Contains(Path.GetExtension(file.Relative))?1:2;
        var ordered=files.OrderBy(Priority).ThenBy(f=>f.Relative,Same).ToList();
        return new(root,ordered,partial){IncompleteBaseline=!complete};
    }

    // Validate the actual copies again after the user has reviewed them. Equal size and timestamps
    // alone do not protect against edits while the confirmation dialog is open.
    public static bool BackupIntact(ProtectionPlan plan,string backup)
    {
        if(plan.Root is not { } root || plan.Files.Count==0 || Within(backup,root))return false;
        foreach(var item in plan.Files)
        {
            if(!item.Relative.Split(Path.DirectorySeparatorChar).All(InstallChanges.FileSegment))return false;
            var file=new FileInfo(Path.Combine(root,item.Relative));
            var copy=new FileInfo(Path.Combine(backup,item.Relative));
            if(!InstallTicket.IsDirectPath(file.DirectoryName!) || !InstallTicket.IsDirectPath(copy.DirectoryName!) ||
                !file.Exists || !copy.Exists || ((file.Attributes|copy.Attributes)&Skip)!=0 ||
                Snapshot(root,file,item.Uncertain)!=item || copy.Length!=item.Size)return false;
            using var source=File.OpenRead(file.FullName);
            using var saved=File.OpenRead(copy.FullName);
            if(!SHA256.HashData(source).AsSpan().SequenceEqual(SHA256.HashData(saved)))return false;
        }
        return true;
    }

    public static string Backup(ProtectionPlan plan,string destination)
    {
        var root=plan.Root;
        var parent=DownloadHistory.ValidateFolder(destination);
        if(root==null || plan.Files.Count==0 || !InstallTicket.IsDirectPath(root) || Within(parent,root))
            throw new IOException("请在安装目录外选择备份位置。");
        var backup=Path.Combine(parent,$"AppIsle-{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}");
        foreach(var item in plan.Files)
        {
            var segments=item.Relative.Split(Path.DirectorySeparatorChar);
            if(!segments.All(InstallChanges.FileSegment))throw new IOException("备份相对路径无效。");
            var file=new FileInfo(Path.Combine(root,item.Relative));
            if(!Within(file.FullName,root) || !InstallTicket.IsDirectPath(file.DirectoryName!) ||
                (file.Attributes&Skip)!=0 || Snapshot(root,file,item.Uncertain)!=item)
                throw new IOException("文件状态已改变，请重新检查。");
            var output=Path.Combine(backup,item.Relative);
            var folder=Path.GetDirectoryName(output)!;
            Directory.CreateDirectory(folder);
            if(!InstallTicket.IsDirectPath(folder))throw new IOException("备份目录已改变。");
            using var source=new FileStream(file.FullName,FileMode.Open,FileAccess.Read,FileShare.Read);
            using var copy=new FileStream(output,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None);
            source.CopyTo(copy);
            copy.Flush(true);
            copy.Position=source.Position=0;
            file.Refresh();
            if(Snapshot(root,file,item.Uncertain)!=item || copy.Length!=item.Size ||
                !SHA256.HashData(source).AsSpan().SequenceEqual(SHA256.HashData(copy)))
                throw new IOException("副本校验未通过，请保留原文件并重试。");
        }
        return backup;
    }
}
