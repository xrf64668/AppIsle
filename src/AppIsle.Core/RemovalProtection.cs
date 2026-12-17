using System.Diagnostics;
using System.Security.Cryptography;

namespace AppIsle.Core;

// A short-lived snapshot. Personal file names and backup locations stay out of installation history.
public sealed record PersonalFile(string Relative,long Size,long Written,long Created);
public sealed record ProtectionPlan(string? Root,List<PersonalFile> Files,bool Partial)
{
    public long Bytes=>Files.Sum(f=>f.Size);
    public bool SameAs(ProtectionPlan other)=>Root==other.Root && Partial==other.Partial && Files.SequenceEqual(other.Files);
}

public static class RemovalProtection
{
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    const FileAttributes Skip=FileAttributes.ReparsePoint|FileAttributes.Offline;
    static readonly HashSet<string> Personal=new((".md .markdown .txt .rtf .doc .docx .odt .xls .xlsx .ppt .pptx .csv .pdf "+
        ".jpg .jpeg .png .webp .heic .gif .bmp .svg .psd .ai .fig .mov .mp4 .mp3 .wav .flac .mkv .zip .rar .7z .tar .gz "+
        ".json .xml .yaml .yml .ini .cfg .config .toml .sqlite .sqlite3 .db .mdb .sql .bak .sav .kdbx .pem .pfx .key "+
        ".canvas .base .ipynb .cs .py .java .cpp .c .h .go .rs .sln .js .ts .html .css .ps1").Split(' '),Same);

    static bool Within(string path,string root)=>Same.Equals(path,root) ||
        path.StartsWith(Path.TrimEndingDirectorySeparator(root)+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);

    static string? DedicatedRoot(Entry entry,IReadOnlyList<Entry> entries,InstallRecord? record)
    {
        if(entry.Install is not {PackageFamily:null} app || AppOrigins.Detect(entry)!=AppOrigin.Personal)return null;
        var root=record?.ActualPath??app.Location;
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
        if(record==null)
        {
            var leaf=Path.GetFileName(root);
            var exe=new[]{app.Icon,entry.Target}.FirstOrDefault(p=>p!=null && p.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
                !Path.GetFileName(p).StartsWith("unins",StringComparison.OrdinalIgnoreCase) && Within(p,root) && File.Exists(p));
            if(exe==null || !Same.Equals(leaf,app.Name) && !Same.Equals(leaf,Path.GetFileNameWithoutExtension(exe)) &&
                !Same.Equals(leaf,entry.Product?.Folder))return null;
        }
        return entries.Any(e=>e.Install is { } other && !Same.Equals(other.Id,app.Id) &&
            e.Folder is {Length:>0} path && Within(Path.TrimEndingDirectorySeparator(path),root))?null:root;
    }

    static PersonalFile Snapshot(string root,FileInfo file)=>new(Path.GetRelativePath(root,file.FullName),
        file.Length,file.LastWriteTimeUtc.Ticks,file.CreationTimeUtc.Ticks);

    public static ProtectionPlan Inspect(Entry entry,IReadOnlyList<Entry> entries,InstallRecord? record)
    {
        var files=new List<PersonalFile>();
        string? root=null;
        bool partial=false;
        try
        {
            root=DedicatedRoot(entry,entries,record);
            if(root==null)return new(null,[],true);
            var changes=record?.Changes?.Read();
            var baseline=changes?.Files.Where(f=>f.Area==TraceArea.Program).ToDictionary(f=>f.Relative,Same);
            bool complete=baseline!=null && record?.Changes?.Partial==false;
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
                        return new(root,files,true);
                    if((child.Attributes&Skip)!=0 || !InstallChanges.Segment(child.Name)){partial=true;continue;}
                    if(child is DirectoryInfo){pending.Enqueue(child.FullName);continue;}
                    var file=(FileInfo)child;
                    var item=Snapshot(root,file);
                    if(baseline!=null && baseline.TryGetValue(item.Relative,out var original))
                    {
                        if(original.Size==item.Size && original.Modified==item.Written)continue;
                    }
                    else if(!complete && !Personal.Contains(file.Extension) && file.Name!=".env")continue;
                    if(!InstallChanges.Binary(file.Name))files.Add(item);
                }
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {partial=true;}
        files.Sort((a,b)=>Same.Compare(a.Relative,b.Relative));
        return new(root,files,partial);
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
