using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AppIsle.Core;

public sealed record CacheInspection(string? Stamp,long Bytes,List<string> Files,List<string> Folders,string? Warning)
{
    public bool Safe=>Stamp!=null && Warning==null;
}

// Only recognized cache layouts qualify. A name, a cache size or an extension is not proof of ownership.
public static class CacheSafety
{
    static readonly Regex Block=new(@"^(?:data_[0-3]|f_[0-9a-f]{6,8}|[0-9a-f]{16}_[0-2s])\z",
        RegexOptions.CultureInvariant|RegexOptions.IgnoreCase);
    static bool KnownDirectory(string relative)=>relative is "Cache_Data" or "No_Vary_Search" or "js" or "wasm" or
        "index-dir" or "Cache_Data/index-dir" or "js/index-dir" or "wasm/index-dir";
    static bool Generated(string folder,string name)
    {
        if(folder=="No_Vary_Search")return name is "journal.baj" or "snapshot.baf";
        if(folder.EndsWith("index-dir",StringComparison.Ordinal))return name=="the-real-index";
        return name=="index" || Block.IsMatch(name);
    }

    public static CacheInspection Inspect(string path,int limit=12000)
    {
        CacheInspection Protect(string reason)=>new(null,0,[],[],reason);
        try
        {
            if(!ResidueProfile.CacheNames.Contains(Path.GetFileName(path)) || !InstallTicket.IsDirectPath(path))
                return Protect("目录身份不明，已保留");
            var pending=new Queue<string>();
            var files=new List<string>();
            var folders=new List<string>();
            var indexed=new HashSet<string>(StringComparer.Ordinal);
            var blocks=new HashSet<string>(StringComparer.Ordinal);
            var metadata=new List<string>();
            long bytes=0;
            var clock=Stopwatch.StartNew();
            pending.Enqueue(path);
            while(pending.TryDequeue(out var current))
            {
                if(!InstallTicket.IsDirectPath(current))return Protect("目录不可用或包含链接");
                var parent=current==path?"":Path.GetRelativePath(path,current).Replace('\\','/');
                folders.Add(current);
                var folder=new DirectoryInfo(current);
                metadata.Add($"D|{parent}|{folder.CreationTimeUtc.Ticks}|{folder.LastWriteTimeUtc.Ticks}");
                foreach(var item in folder.EnumerateFileSystemInfos())
                {
                    if(--limit<0 || clock.ElapsedMilliseconds>1500)return Protect("检查未完成，已保留整个目录");
                    if((item.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                        return Protect("含链接或离线项目，已保留");
                    if(item is DirectoryInfo)
                    {
                        if(!KnownDirectory(Path.GetRelativePath(path,item.FullName).Replace('\\','/')))
                            return Protect("含未知子目录，可能存有个人资料");
                        pending.Enqueue(item.FullName);
                        continue;
                    }
                    if(!Generated(parent,item.Name))return Protect("含文档或无法识别的文件，已保护整个目录");
                    if(item.Name=="index")indexed.Add(parent);
                    else if(item.Name=="the-real-index")blocks.Add(Path.GetDirectoryName(parent)??"");
                    else if(parent!="No_Vary_Search")blocks.Add(parent);
                    var file=(FileInfo)item;
                    files.Add(file.FullName);
                    bytes=checked(bytes+file.Length);
                    metadata.Add($"F|{parent}/{file.Name}|{file.Length}|{file.CreationTimeUtc.Ticks}|{file.LastWriteTimeUtc.Ticks}");
                }
            }
            if(files.Count==0)return Protect("空目录，无需清理");
            if(blocks.Count==0 || !blocks.SetEquals(indexed))return Protect("无法确认缓存索引与数据文件的对应关系");
            metadata.Sort(StringComparer.Ordinal);
            string stamp=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',metadata))));
            return new(stamp,bytes,files,folders,null);
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {return Protect("无法核对全部内容，已保留");}
    }
}
