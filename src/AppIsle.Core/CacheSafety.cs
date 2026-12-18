using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;

namespace AppIsle.Core;

public sealed record CacheInspection(string? Stamp,long Bytes,List<string> Files,List<string> Folders,string? Warning)
{
    public bool Safe=>Stamp!=null && Warning==null;
    public int Retained {get;init;}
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

    static string Metadata(string parent,FileInfo file)=>
        FormattableString.Invariant($"F|{parent}/{file.Name}|{file.Length}|{file.CreationTimeUtc.Ticks}|{file.LastWriteTimeUtc.Ticks}");

    internal static string? GeneratedMetadata(string root,FileInfo file)
    {
        var parent=Path.GetRelativePath(root,file.DirectoryName!).Replace('\\','/');
        if(parent==".")parent="";
        return (parent=="" || KnownDirectory(parent)) && Generated(parent,file.Name) ? Metadata(parent,file) : null;
    }

    internal static string Fingerprint(List<string> lines)
    {
        lines.Sort(StringComparer.Ordinal);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\n',lines))));
    }

    public static CacheInspection Inspect(string path,int limit=12000,CacheFolder? sample=null)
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
            var generated=new List<string>();
            int retained=0;
            if(sample!=null && (sample.Kind!=Path.GetFileName(path) ||
                sample.Created!=Directory.GetCreationTimeUtc(path).Ticks))
                return Protect("缓存目录已更换，保留当前内容");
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
                    var file=(FileInfo)item;
                    string line=Metadata(parent,file);
                    metadata.Add(line);
                    if(!Generated(parent,item.Name))
                    {
                        if(sample?.GeneratedStamp==null)return Protect("含文档或无法识别的文件，已保护整个目录");
                        retained++;
                        continue;
                    }
                    generated.Add(line);
                    if(item.Name=="index")indexed.Add(parent);
                    else if(item.Name=="the-real-index")blocks.Add(Path.GetDirectoryName(parent)??"");
                    else if(parent!="No_Vary_Search")blocks.Add(parent);
                    files.Add(file.FullName);
                    bytes=checked(bytes+file.Length);
                }
            }
            if(files.Count==0)return Protect(retained>0?"仅含无法识别的文件，已保护":"空目录，无需清理");
            if(blocks.Count==0 || !blocks.SetEquals(indexed))return Protect("无法确认缓存索引与数据文件的对应关系");
            if(sample?.GeneratedStamp is { } stamp && Fingerprint(generated)!=stamp)
                return Protect("缓存文件与运行采样不一致，已保留");
            // Mixed directories and every unrecognized file stay put. The approval fingerprint
            // includes retained files, so new arrivals invalidate the confirmation as well.
            return new(Fingerprint(metadata),bytes,files,retained>0?[]:folders,null){Retained=retained};
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException or OverflowException)
        {return Protect("无法核对全部内容，已保留");}
    }
}
