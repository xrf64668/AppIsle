using System.Diagnostics;
using System.Security.Cryptography;

namespace AppIsle.Core;

// A short-lived snapshot. Personal file names and backup locations stay out of installation history.
public sealed record PersonalFile(string Relative,long Size,long Written,long Created);
public enum ProtectionScope { Unknown, Unresolved, Partial, CommonFiles, Compared }
public sealed record ProtectionPlan(string? Root,List<PersonalFile> Files,bool Partial)
{
    public long Bytes=>Files.Sum(f=>f.Size);
    public bool CommonFilesOnly {get;init;}
    public ProtectionScope Scope=>Root==null?ProtectionScope.Unresolved:Partial?ProtectionScope.Partial:
        CommonFilesOnly?ProtectionScope.CommonFiles:ProtectionScope.Compared;
    public bool SameAs(ProtectionPlan other)=>Root==other.Root && Partial==other.Partial &&
        CommonFilesOnly==other.CommonFilesOnly && Files.SequenceEqual(other.Files);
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

    static PersonalFile Snapshot(string root,FileInfo file)=>new(Path.GetRelativePath(root,file.FullName),
        file.Length,file.LastWriteTimeUtc.Ticks,file.CreationTimeUtc.Ticks);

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
            var baseline=changes?.Files.Where(f=>f.Area==TraceArea.Program).ToDictionary(f=>f.Relative,Same);
            complete=baseline!=null && record?.Changes?.Partial==false;
            var pending=new Queue<string>();
            pending.Enqueue(root);
            var clock=Stopwatch.StartNew();
            int visited=0;
            while(pending.TryDequeue(out var path))
            {
                if(!InstallTicket.IsDirectPath(path)){partial=true;continue;}
                foreach(var child in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    if(++visited>16000 || files.Count>=2000 || clock.ElapsedMilliseconds>3000)
                        return new(root,files,true){CommonFilesOnly=!complete};
                    if((child.Attributes&Skip)!=0 || !InstallChanges.Segment(child.Name)){partial=true;continue;}
                    if(child is DirectoryInfo){pending.Enqueue(child.FullName);continue;}
                    var file=(FileInfo)child;
                    var item=Snapshot(root,file);
                    if(baseline!=null && baseline.TryGetValue(item.Relative,out var original))
                    {
                        if(original.Size==item.Size && original.Modified==item.Written)continue;
                    }
                    else if(!complete && !Personal.Contains(file.Extension) && !file.Name.StartsWith('.') &&
                        !file.Name.StartsWith("id_",StringComparison.OrdinalIgnoreCase))continue;
                    if(!InstallChanges.Binary(file.Name))files.Add(item);
                }
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {partial=true;}
        files.Sort((a,b)=>Same.Compare(a.Relative,b.Relative));
        return new(root,files,partial){CommonFilesOnly=!complete};
    }

    // Validate the actual copies again after the user has reviewed them. Equal size and timestamps
    // alone do not protect against edits while the confirmation dialog is open.
    public static bool BackupIntact(ProtectionPlan plan,string backup)
    {
        if(plan.Root is not { } root || plan.Files.Count==0 || Within(backup,root))return false;
        foreach(var item in plan.Files)
        {
            if(!item.Relative.Split(Path.DirectorySeparatorChar).All(InstallChanges.Segment))return false;
            var file=new FileInfo(Path.Combine(root,item.Relative));
            var copy=new FileInfo(Path.Combine(backup,item.Relative));
            if(!InstallTicket.IsDirectPath(file.DirectoryName!) || !InstallTicket.IsDirectPath(copy.DirectoryName!) ||
                !file.Exists || !copy.Exists || ((file.Attributes|copy.Attributes)&Skip)!=0 ||
                Snapshot(root,file)!=item || copy.Length!=item.Size)return false;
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
            if(!segments.All(InstallChanges.Segment))throw new IOException("备份相对路径无效。");
            var file=new FileInfo(Path.Combine(root,item.Relative));
            if(!Within(file.FullName,root) || !InstallTicket.IsDirectPath(file.DirectoryName!) ||
                (file.Attributes&Skip)!=0 || Snapshot(root,file)!=item)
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
            if(Snapshot(root,file)!=item || copy.Length!=item.Size ||
                !SHA256.HashData(source).AsSpan().SequenceEqual(SHA256.HashData(copy)))
                throw new IOException("副本校验未通过，请保留原文件并重试。");
        }
        return backup;
    }
}
