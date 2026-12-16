using System.Net;
using System.Security.Cryptography;

namespace AppIsle.Core;

// Keep a read lock from the final digest check until the installer exits.
public sealed class InstallerDownload : IDisposable
{
    internal static readonly string UserAgent="AppIsle/"+typeof(InstallerDownload).Assembly.GetName().Version!.ToString(2);
    const int Limit=300*1024*1024;
    static readonly HttpClient Client=new(new HttpClientHandler { AllowAutoRedirect=false, UseCookies=false })
        { Timeout=Timeout.InfiniteTimeSpan };
    readonly FileStream locked;
    public string FileName=>locked.Name;
    InstallerDownload(FileStream file)=>locked=file;

    public static bool Matches(DownloadRecord item,InstallTicket ticket) =>
        item.ProductId==ticket.Recipe.ProductId && item.Version==ticket.Recipe.Version &&
        item.Architecture==ticket.Arch.ToString().ToLowerInvariant() && item.Bytes is >0 and <=Limit &&
        item.FilePath.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) &&
        item.LastCheck is null or DownloadCheck.Match &&
        string.Equals(item.Sha256,ticket.Payload.Sha256,StringComparison.OrdinalIgnoreCase);

    // History is only a hint. Copy into a clean working directory, check the current recipe's
    // digest on the exact copy, and retain the read lock. Never execute anything from Downloads.
    public static async Task<InstallerDownload?> TryReuse(InstallTicket ticket,DownloadRecord item,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if(!Matches(item,ticket) || InstallerCatalog.Find(ticket.Product.Folder)!=ticket.Recipe ||
            ticket.Recipe.For(ticket.Arch)!=ticket.Payload)return null;
        var directory=Directory.CreateTempSubdirectory("AppIsle-setup-").FullName;
        string file=Path.Combine(directory,"setup.exe");
        FileStream? handle=null;
        bool ready=false;
        try
        {
            await Task.Run(()=>
            {
                var source=DownloadHistory.LocalFile(item.FilePath);
                using var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read);
                if(input.Length!=item.Bytes)throw new InvalidDataException();
                File.Copy(source,file,false);
                if(File.GetAttributes(file).HasFlag(FileAttributes.ReadOnly))
                    File.SetAttributes(file,File.GetAttributes(file)&~FileAttributes.ReadOnly);
            },token).ConfigureAwait(false);
            handle=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,81920,true);
            await Verify(handle,ticket.Payload.Sha256,token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            ready=true;
            return new(handle);
        }
        catch(Exception ex) when(ex is InvalidDataException or IOException or UnauthorizedAccessException or ArgumentException)
        {return null;}
        finally
        {
            if(!ready){handle?.Dispose();Cleanup(file);}
        }
    }

    public static async Task<InstallerDownload> Prepare(Installer recipe, Payload payload,
        IProgress<int>? progress, CancellationToken token)
    {
        if(InstallerCatalog.Find(recipe.ProductId)!=recipe || (payload!=recipe.X64 && payload!=recipe.Arm64))
            throw new ArgumentException("未知的安装包。");
        using var timeout=CancellationTokenSource.CreateLinkedTokenSource(token);
        timeout.CancelAfter(TimeSpan.FromMinutes(10));
        var directory=Directory.CreateTempSubdirectory("AppIsle-setup-").FullName;
        string file=Path.Combine(directory,"setup.exe");
        FileStream? handle=null;
        try
        {
            await Fetch(recipe,payload,file,progress,timeout.Token).ConfigureAwait(false);
            handle=new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read,81920,true);
            await Verify(handle,payload.Sha256,timeout.Token).ConfigureAwait(false);
            return new(handle);
        }
        catch
        {
            handle?.Dispose();
            Cleanup(file);
            throw;
        }
    }

    public static async Task Verify(Stream input,string digest,CancellationToken token)
    {
        var actual=await SHA256.HashDataAsync(input,token).ConfigureAwait(false);
        if(!CryptographicOperations.FixedTimeEquals(actual,Convert.FromHexString(digest)))
            throw new InvalidDataException("安装包的 SHA-256 与预期值不一致，已阻止运行。");
    }

    public static async Task<string> Save(string source,string folder,string name,string digest,CancellationToken token)
    {
        var parent=DownloadHistory.ValidateFolder(folder);
        var destination=InstallPaths.Target(parent,name);
        string temp=Path.Combine(parent,".AppIsle-"+Guid.NewGuid().ToString("N")+".partial");
        bool created=false;
        try
        {
            await using(var input=new FileStream(source,FileMode.Open,FileAccess.Read,FileShare.Read,81920,true))
            await using(var output=new FileStream(temp,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,81920,true))
            {
                created=true;
                await input.CopyToAsync(output,token).ConfigureAwait(false);
                output.Position=0;
                await Verify(output,digest,token).ConfigureAwait(false);
            }
            if(OperatingSystem.IsWindows())
                await File.WriteAllTextAsync(temp+":Zone.Identifier","[ZoneTransfer]\r\nZoneId=3\r\n",token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            File.Move(temp,destination,overwrite:false);
            return destination;
        }
        finally {if(created && File.Exists(temp))File.Delete(temp);}
    }

    static async Task Fetch(Installer recipe, Payload payload,string file,IProgress<int>? progress,CancellationToken token)
    {
        var uri=new Uri(payload.Url);
        for(int attempt=0;attempt<4;attempt++)
        {
            if(!recipe.Allows(uri,payload))throw new InvalidDataException("安装包跳转到了未授权的下载站点。");
            using var request=new HttpRequestMessage(HttpMethod.Get,uri);
            request.Headers.UserAgent.ParseAdd(UserAgent);
            using var response=await Client.SendAsync(request,HttpCompletionOption.ResponseHeadersRead,token).ConfigureAwait(false);
            if(response.StatusCode is HttpStatusCode.Redirect or HttpStatusCode.MovedPermanently or
                HttpStatusCode.RedirectMethod or HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                var next=response.Headers.Location??throw new InvalidDataException("下载地址无效。");
                uri=new Uri(uri,next);
                continue;
            }
            response.EnsureSuccessStatusCode();
            long? size=response.Content.Headers.ContentLength;
            if(size is >Limit or 0)throw new InvalidDataException("安装包大小异常。");
            await using var input=await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
            await using var output=new FileStream(file,FileMode.CreateNew,FileAccess.Write,FileShare.None,81920,true);
            byte[] buffer=new byte[81920];
            int total=0, last=-1;
            int count;
            while((count=await input.ReadAsync(buffer,token).ConfigureAwait(false))!=0)
            {
                total+=count;
                if(total>Limit)throw new InvalidDataException("安装包过大，已停止下载。");
                await output.WriteAsync(buffer.AsMemory(0,count),token).ConfigureAwait(false);
                if(size is >0 && (int)(100L*total/size.Value)>last)
                    progress?.Report(last=(int)(100L*total/size.Value));
            }
            if(total==0 || size!=null && size!=total)throw new InvalidDataException("下载不完整，请重试。");
            return;
        }
        throw new InvalidDataException("下载地址跳转次数过多。");
    }

    static void Cleanup(string file)
    {
        try { File.Delete(file); Directory.Delete(Path.GetDirectoryName(file)!); }
        catch(IOException) { } // Do not remove other files left by a vendor.
        catch(UnauthorizedAccessException) { }
    }

    public void Dispose()
    {
        var file=FileName;
        locked.Dispose();
        Cleanup(file);
    }
}
