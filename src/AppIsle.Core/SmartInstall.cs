using System.Runtime.InteropServices;

namespace AppIsle.Core;

public sealed record InstallTicket(Product Product, Installer Recipe, Payload Payload, Architecture Arch, InstallPath Plan)
{
    public string Target=>Plan.Path!;

    public static InstallTicket Create(Product product,Preferences state,Architecture arch)
    {
        var recipe=InstallerCatalog.Find(product.Folder);
        if(recipe?.For(arch) is not { } payload || Catalog.ById(product.Folder)!=product)
            throw new InvalidOperationException("此软件或系统架构暂不支持智能安装。");
        var plan=InstallPaths.Resolve(state,product);
        if(plan.Path==null)throw new InvalidOperationException(plan.Error);
        var ticket=new InstallTicket(product,recipe,payload,arch,plan);
        ticket.Check(state,false);
        return ticket;
    }

    public void Check(Preferences state,bool alreadyInstalled)
    {
        if(alreadyInstalled)throw new InvalidOperationException("本机已登记此软件。为保护现有安装，请通过原软件更新。");
        if(InstallPaths.Resolve(state,Product)!=Plan)
            throw new InvalidOperationException("目录规则或磁盘状态已变化，请重新确认安装位置。");
        Recipe.Arguments(Target);
        CheckFolder(Target);
    }

    public static void CheckFolder(string Target)
    {
        if(!Path.IsPathFullyQualified(Target) || Target.Length>220 || Target.Contains('%') || Target.Contains('"') ||
            Target.Any(char.IsControl) || Path.GetDirectoryName(Target) is not { } parent ||
            !InstallPaths.Target(parent,Path.GetFileName(Target)).Equals(Target,StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("安装路径过长或无效，请选择较短的本机目录。");
        if(!IsDirectPath(Path.GetDirectoryName(Target)!))
            throw new InvalidOperationException("上级目录不可用或包含链接，请选择实际文件夹。");
        var windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        if(windows.Length>0 && (Target.Equals(windows,StringComparison.OrdinalIgnoreCase) ||
            Target.StartsWith(windows+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("请在 Windows 系统目录以外选择安装位置。");
        // Inspect even dangling junctions. Directory.Exists alone may silently report false.
        try
        {
            var flags=File.GetAttributes(Target);
            if(!flags.HasFlag(FileAttributes.Directory) || flags.HasFlag(FileAttributes.ReparsePoint) ||
                Directory.EnumerateFileSystemEntries(Target).Any())
                throw new InvalidOperationException("目标位置已占用或是链接，请选择全新或空的子目录。");
        }
        catch(FileNotFoundException) { }
    }

    internal static bool IsDirectPath(string path)
    {
        try
        {
            if(!Path.IsPathFullyQualified(path) || path.StartsWith(@"\\") || path.StartsWith("//"))return false;
            for(var item=new DirectoryInfo(path);item!=null;item=item.Parent)
                if(!item.Exists || item.Attributes.HasFlag(FileAttributes.ReparsePoint))return false;
            return true;
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }

    public InstallRecord Begin(InstallRecord? pending)
    {
        if(pending!=null && (pending.ProductId!=Product.Folder || pending.Status!=InstallStatus.Pending ||
            !string.Equals(Target,pending.PlannedPath,StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("原计划与当前目录不同，请先处理原计划。");
        var record=InstallJournal.Create(Product,Plan,[]);
        return record with { Id=pending?.Id??record.Id, Created=pending?.Created??record.Created,
            InstallerVersion=Recipe.Version, PackageHash=Payload.Sha256, Platform=Arch.ToString().ToLowerInvariant(),
            Started=DateTimeOffset.Now,Status=InstallStatus.Downloading, Message="正在从发布者下载并校验安装包。" };
    }
}

public static class SmartInstall
{
    public static InstallRecord End(InstallRecord task, InstallStatus result,string message) =>
        task with {Status=result,Message=message,Finished=task.Finished??DateTimeOffset.Now,Before=[]};

    public static InstallRecord Interrupted(InstallRecord task, IEnumerable<Entry> entries) => task.Status switch
    {
        InstallStatus.Downloading=>End(task,InstallStatus.Cancelled,"上次下载已中断，安装程序未启动。"),
        InstallStatus.Verifying when task.ExitCode!=null=>Inspect(task,entries) is {InProgress:false} recovered
            ? recovered : End(task,InstallStatus.NeedsReview,"无法恢复上次核对，请检查安装位置。"),
        InstallStatus.Installing or InstallStatus.Verifying=>End(task,InstallStatus.NeedsReview,
            "上次安装核对中断，请检查实际位置。归屿不会自动重跑安装程序。"),
        _=>task
    };

    static string? RegisteredPath(Installation entry, Installer recipe)
    {
        var folder=entry.Location;
        if(folder!=null && Path.GetFileName(folder).Equals(recipe.Executable,StringComparison.OrdinalIgnoreCase))
            folder=Path.GetDirectoryName(folder);
        if(folder==null && entry.Icon!=null && Path.GetFileName(entry.Icon).Equals(recipe.Executable,StringComparison.OrdinalIgnoreCase))
            folder=Path.GetDirectoryName(entry.Icon);
        return string.IsNullOrWhiteSpace(folder) || !Path.IsPathFullyQualified(folder) ? null : Path.TrimEndingDirectorySeparator(folder);
    }

    internal static bool HasProgram(string path,string exe)
    {
        try
        {
            if(!InstallTicket.IsDirectPath(path))return false;
            var file=new FileInfo(Path.Combine(path,exe));
            return file.Exists && file.Length>0 && !file.Attributes.HasFlag(FileAttributes.ReparsePoint);
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or ArgumentException){return false;}
    }

    // Record Windows evidence even when the installer failed. A return code alone is never proof of location.
    public static InstallRecord Inspect(InstallRecord task,IEnumerable<Entry> entries)
    {
        if(task.PackageId!=null)return OnlineInstall.Inspect(task,entries);
        if(task.Status is not (InstallStatus.Verifying or InstallStatus.NeedsReview) ||
           InstallerCatalog.Find(task.ProductId) is not { } recipe || task.PlannedPath==null)return task;
        var matches=entries.Where(e=>InstallJournal.Identify(e)?.Folder==task.ProductId)
            .Select(e=>e.Install!).DistinctBy(i=>i.Id,StringComparer.OrdinalIgnoreCase).Take(2).ToArray();
        var match=matches.Length==1?matches[0]:null;
        var path=match==null?null:RegisteredPath(match,recipe);
        bool executable=HasProgram(path??task.PlannedPath,recipe.Executable);
        var next=task with { ActualPath=path??(executable && match!=null?task.PlannedPath:null),
            Version=match?.Version, Publisher=match?.Publisher, Registered=match?.Installed,
            RegistrationId=match?.Id, RegisteredName=match?.Name };
        if(task.ExitCode is 1602 or 1223)return End(next,InstallStatus.Cancelled,"安装已取消，请检查是否留有部分文件。");
        if(task.ExitCode is 3010 or 1641)return End(next,InstallStatus.NeedsReview,"安装器要求重启，请在重启后检查主程序。归屿不会自动重启电脑。");
        if(task.ExitCode is not (0 or null))return End(next,InstallStatus.Failed,$"安装器返回了错误代码 {task.ExitCode}。请检查磁盘和权限。");
        if(next.PathMatches==false)
            return End(next,InstallStatus.Mismatch,"安装器登记的位置与锁定目录不同。已保留现场，未移动或删除文件。");
        if(task.ExitCode==null)
            return End(next,InstallStatus.NeedsReview,"未取得安装器退出结果。请在系统中确认安装状态。");
        if(match==null || !executable)
            return End(next,InstallStatus.NeedsReview,match==null?"未找到唯一的系统安装记录，请稍后重新核对。":
                "未能确认主程序文件或目录包含链接，请检查安装位置。");
        return End(next,InstallStatus.Verified,"已核对 Windows 登记信息和主程序文件，位置与锁定路径一致。");
    }
}
