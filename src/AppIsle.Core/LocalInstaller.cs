using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace AppIsle.Core;

// File markers are hints for the user. They never authorize launching a package.
public sealed record LocalInstaller(string Name,string Kind,long Bytes,string Digest,Product? Known)
{
    public static readonly IReadOnlyList<string> Extensions=[".exe",".msi",".msix",".msixbundle",".appx",".appxbundle",".zip"];

    public static string Identify(string extension,ReadOnlySpan<byte> prefix)
    {
        if(extension==".exe" && prefix.StartsWith("MZ"u8))
        {
            bool inno=prefix.IndexOf("Inno Setup Setup Data ("u8)>=0;
            bool nsis=prefix.IndexOf(new byte[]{0xef,0xbe,0xad,0xde,0x4e,0x75,0x6c,0x6c,0x73,0x6f,0x66,0x74,0x49,0x6e,0x73,0x74})>=0;
            if(inno!=nsis)return inno?"Inno Setup":"NSIS";
            return "Windows EXE · 安装方式未确认";
        }
        if(extension==".msi" && prefix.StartsWith(new byte[]{0xd0,0xcf,0x11,0xe0,0xa1,0xb1,0x1a,0xe1}))
            return "Windows Installer (MSI)";
        if(prefix.StartsWith("PK\u0003\u0004"u8))
        {
            if(extension==".zip")return "ZIP 压缩包";
            if(extension is ".msix" or ".msixbundle" or ".appx" or ".appxbundle")return "Windows 应用包";
        }
        return "文件格式未确认";
    }

    public static async Task<LocalInstaller> Inspect(string path,CancellationToken token)
    {
        var suffix=Path.GetExtension(path).ToLowerInvariant();
        if(!Extensions.Contains(suffix) || !Path.IsPathFullyQualified(path))
            throw new ArgumentException("请选择本机 EXE、MSI、MSIX、AppX 或 ZIP 文件。");
        var parent=DownloadHistory.ValidateFolder(Path.GetDirectoryName(path)!);
        if(InstallPaths.Child(parent,Path.GetFileName(path))!=path ||
            (File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
            throw new IOException("请选择原始文件，不能使用链接。");
        await using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,131072,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        if(stream.Length<=0)throw new InvalidDataException("文件为空。");
        var header=new byte[(int)Math.Min(stream.Length,8*1024*1024)];
        await stream.ReadExactlyAsync(header,token).ConfigureAwait(false);
        string kind=Identify(suffix,header);
        using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header);
        int length;
        while((length=await stream.ReadAsync(header,token).ConfigureAwait(false))!=0)
            hash.AppendData(header,0,length);
        string digest=Convert.ToHexString(hash.GetHashAndReset());
        var match=suffix!=".exe"?null:Catalog.All.FirstOrDefault(p=>
            InstallerCatalog.Native(p.Folder)?.For(RuntimeInformation.OSArchitecture)?.Sha256==digest);
        return new(Path.GetFileName(path),kind,stream.Length,digest,match);
    }
}
