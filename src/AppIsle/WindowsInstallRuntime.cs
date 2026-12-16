using AppIsle.Core;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AppIsle;

internal sealed class WindowsInstallRuntime(InstallTicket ticket,IProgress<int> progress,DownloadRecord? cached) : IInstallRuntime
{
    InstallerDownload? download;
    public bool ReusedDownload {get;private set;}

    public Task<List<Entry>> Inventory()=>ShellLibrary.OnSta(()=>InstalledApps.Enrich([]));

    public async Task Download(CancellationToken token)
    {
        if(App.Smoke || App.TestUI)throw new InvalidOperationException("测试模式禁止安装。");
        // Git may fall back to its per-user directory when the chosen path is unwritable.
        if(ticket.Recipe.ProductId=="Git")
        {
            var folder=Directory.Exists(ticket.Target)?ticket.Target:Path.GetDirectoryName(ticket.Target)!;
            var probe=Path.Combine(folder,".appisle-"+Guid.NewGuid().ToString("N")+".tmp");
            using var test=new FileStream(probe,FileMode.CreateNew,FileAccess.Write,FileShare.None,1,FileOptions.DeleteOnClose);
        }
        if(cached!=null)download=await InstallerDownload.TryReuse(ticket,cached,token);
        ReusedDownload=download!=null;
        download??=await InstallerDownload.Prepare(ticket.Recipe,ticket.Payload,progress,token);
    }

    public async Task<int> Launch()
    {
        if(App.Smoke || App.TestUI || download==null || ticket.Arch!=RuntimeInformation.OSArchitecture ||
           InstallerCatalog.Native(ticket.Product.Folder)!=ticket.Recipe || ticket.Recipe.For(ticket.Arch)!=ticket.Payload)
            throw new InvalidOperationException("安装包未通过校验。");
        var start=new ProcessStartInfo(download.FileName)
        {
            WorkingDirectory=Path.GetDirectoryName(download.FileName)!,
            UseShellExecute=ticket.Recipe.Machine,
            Arguments=ticket.Recipe.Arguments(ticket.Target)
        };
        if(ticket.Recipe.Machine)start.Verb="runas";
        using var process=await Task.Run(()=>Process.Start(start))??throw new InvalidOperationException("未取得安装进程。");
        await process.WaitForExitAsync();
        return process.ExitCode;
    }

    public void Dispose()=>download?.Dispose();
}
