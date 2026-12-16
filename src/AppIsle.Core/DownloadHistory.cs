namespace AppIsle.Core;

public enum DownloadCheck { Match, Mismatch, Missing, Unavailable }

public sealed record DownloadRecord(Guid Id,string ProductId,string? PackageId,string Name,string Version,
    string Architecture,string Host,string FilePath,long Bytes,string Sha256,DateTimeOffset SavedAt,
    DownloadCheck? LastCheck=null,DateTimeOffset? CheckedAt=null);

public static class DownloadHistory
{
    public const int Limit=100;

    public static List<DownloadRecord> Add(IEnumerable<DownloadRecord> history,DownloadRecord item) =>
        history.Where(d=>d.Id!=item.Id && !string.Equals(d.FilePath,item.FilePath,StringComparison.OrdinalIgnoreCase))
            .Prepend(item).Take(Limit).ToList();

    public static string ValidateFolder(string folder)
    {
        var parent=InstallPaths.ValidateRoot(folder);
        if(!InstallTicket.IsDirectPath(parent))throw new IOException("请直接选择本机文件夹，不能使用链接或重定向目录。");
        return parent;
    }

    public static bool Occupied(string folder,string name)
    {
        var target=InstallPaths.Child(ValidateFolder(folder),name);
        return File.Exists(target) || Directory.Exists(target);
    }

    // A path read from the local database may now be a link, another file or a disconnected disk.
    public static string LocalFile(string path)
    {
        if(string.IsNullOrWhiteSpace(path) || !Path.IsPathFullyQualified(path) ||
            Path.GetExtension(path).ToLowerInvariant() is not (".msi" or ".exe"))
            throw new ArgumentException("找不到有效的本地安装包路径。");
        string parent=ValidateFolder(Path.GetDirectoryName(path)!);
        if(InstallPaths.Child(parent,Path.GetFileName(path))!=path ||
            (File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new IOException("原位置已改变，无法确认安装包。");
        return path;
    }

    public static DownloadRecord Saved(Product product,string file,PackageDetails? package,Installer? native)
    {
        var payload=native?.For(System.Runtime.InteropServices.RuntimeInformation.OSArchitecture);
        if(package!=null ? !package.CanSave || OnlineInstall.ProductFor(package).Folder!=product.Folder
                         : payload==null || native!.ProductId!=product.Folder)
            throw new InvalidDataException("无法确认下载来源。");
        return new(Guid.NewGuid(),product.Folder,package?.Hit.Id,package?.Hit.Name??product.Name,
            package?.Hit.Version??native!.Version,OnlineCatalog.ArchitectureName,
            (package?.Link??new Uri(payload!.Url)).IdnHost,LocalFile(file),new FileInfo(file).Length,
            package?.Digest??payload!.Sha256,DateTimeOffset.Now);
    }

    public static async Task<DownloadCheck> Check(DownloadRecord item,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        try
        {
            if(item.Sha256 is not { Length:64 } || !item.Sha256.All(char.IsAsciiHexDigit))return DownloadCheck.Unavailable;
            await using var file=new FileStream(LocalFile(item.FilePath),FileMode.Open,FileAccess.Read,
                FileShare.Read,81920,FileOptions.Asynchronous|FileOptions.SequentialScan);
            await InstallerDownload.Verify(file,item.Sha256,token).ConfigureAwait(false);
            return DownloadCheck.Match;
        }
        catch(InvalidDataException){return DownloadCheck.Mismatch;}
        catch(FileNotFoundException){return DownloadCheck.Missing;}
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return DownloadCheck.Unavailable;
        }
    }
}
