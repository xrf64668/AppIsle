using AppIsle.Core;
using Microsoft.Win32;
using Microsoft.VisualBasic.FileIO;
using System.Diagnostics;
using Windows.Management.Deployment;

namespace AppIsle;

internal enum ResidueKind { Review, Cache, Settings }
internal sealed record Residue(string Path,ResidueKind Kind);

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

    internal static List<Residue> Find(RemovalReview review,IReadOnlyList<Entry> entries)
    {
        if(!review.Reviewed || !Absent(review,entries))
            throw new InvalidOperationException("尚未确认卸载，或软件已重新安装。");
        var app=review.App;
        var profile=ResidueProfile.For(app);
        bool exclusive=profile!=null && !entries.Any(e=>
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
                if(Direct(sub))found[sub]=new(sub,caches && exclusive?ResidueKind.Cache:ResidueKind.Review);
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
                found.TryAdd(display,new(display,user && known && exclusive?ResidueKind.Settings:ResidueKind.Review));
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
        if(PlainName(app.Name))
        {
            foreach(var name in PlainName(app.Publisher)?new[]{app.Name,Path.Combine(app.Publisher!,app.Name)}:[app.Name])
            {
                foreach(var root in new[]{Local,Roaming,Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData)})
                    if(root.Length>0)Folder(Path.Combine(root,name));
                Settings(name,false);
            }
        }
        return found.Values.OrderByDescending(r=>r.Kind).ToList();
    }

    internal static string? Clean(RemovalReview review,IReadOnlyList<Entry> fresh,Residue item)
    {
        if(App.Smoke || App.TestUI || item.Kind==ResidueKind.Review || !Find(review,fresh).Contains(item))
            throw new InvalidOperationException("项目已变化或不允许清理。");
        if(item.Kind==ResidueKind.Cache)
        {
            // Refuse the entire subtree if any entry is inaccessible or redirected.
            var pending=new Stack<string>();
            pending.Push(item.Path);
            while(pending.TryPop(out var path))
            {
                if(!Direct(path))throw new IOException("缓存包含链接或不可用目录。");
                foreach(var child in new DirectoryInfo(path).EnumerateFileSystemInfos())
                {
                    if(child.Attributes.HasFlag(FileAttributes.ReparsePoint))throw new IOException("缓存包含链接。");
                    if(child is DirectoryInfo)pending.Push(child.FullName);
                }
            }
            if(!Direct(item.Path) || !Absent(review,fresh))throw new IOException("项目已改变。");
            FileSystem.DeleteDirectory(item.Path,UIOption.AllDialogs,RecycleOption.SendToRecycleBin,UICancelOption.ThrowException);
            return null;
        }
        const string prefix=@"HKCU\Software\";
        if(!item.Path.StartsWith(prefix,StringComparison.Ordinal) ||
            ResidueProfile.For(review.App)?.Settings.Contains(item.Path[prefix.Length..])!=true)
            throw new InvalidOperationException("不属于已确认的专属设置。");
        string folder=Directory.CreateDirectory(Path.Combine(App.DataPath,"RegistryBackups")).FullName;
        if(!Direct(folder))throw new IOException("无法确认备份目录。");
        string backup=Path.Combine(folder,$"{DateTime.Now:yyyyMMdd-HHmmss}-{Guid.NewGuid():N}.reg");
        var command=new ProcessStartInfo(Path.Combine(Environment.SystemDirectory,"reg.exe"))
            {UseShellExecute=false,CreateNoWindow=true,ArgumentList={"export",item.Path,backup}};
        using var export=Process.Start(command)??throw new IOException("无法启动注册表备份。");
        if(!export.WaitForExit(30000) || export.ExitCode!=0 || new FileInfo(backup).Length<32 ||
            !Absent(review,fresh))throw new IOException("备份失败或软件状态改变，已保留注册表项。");
        Registry.CurrentUser.DeleteSubKeyTree(item.Path["HKCU\\".Length..],true);
        return backup;
    }
}
