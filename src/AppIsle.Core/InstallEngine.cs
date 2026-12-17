using System.ComponentModel;

namespace AppIsle.Core;

public interface IInstallRuntime : IDisposable
{
    bool ReusedDownload=>false;
    Task<List<Entry>> Inventory();
    Task Download(CancellationToken token);
    Task<int> Launch();
}

public static class InstallEngine
{
    // Commit the locked path and each irreversible transition before starting external work.
    public static async Task<InstallRecord> Run(InstallTicket ticket,Preferences state,InstallRecord? pending,
        IInstallRuntime runtime,Func<InstallRecord,bool> commit,CancellationToken token,IInstallProbe? probe=null)
    {
        var job=ticket.Begin(pending);
        async Task CheckFresh()
        {
            var apps=await runtime.Inventory();
            token.ThrowIfCancellationRequested();
            ticket.Check(state,apps.Any(a=>InstallJournal.Identify(a)==ticket.Product));
        }
        await CheckFresh();
        if(!commit(job))throw new InvalidOperationException("无法保存计划，已停止安装。");
        try
        {
            await runtime.Download(token);
            await CheckFresh();
            var ready=job with {Status=InstallStatus.Installing,InstallerStarted=DateTimeOffset.Now,
                ReusedDownload=runtime.ReusedDownload,Message="安装包校验通过，正在按锁定路径安装。"};
            if(!commit(ready))return SmartInstall.End(job,InstallStatus.Failed,"无法保存安装状态，安装器未启动。");
            job=ready;
            var trace=probe!=null && state.RecordInstallChanges ?
                await Task.Run(()=>InstallTrace.Begin(ready,probe)) : null;
            if(probe!=null)ticket.Check(state,false);
            int exit=await runtime.Launch();
            job=job with {Status=InstallStatus.Verifying,ExitCode=exit,VerifyingAt=DateTimeOffset.Now,Message="正在读取 Windows 登记信息并核对主程序位置。"};
            commit(job);
            for(int attempt=0;;attempt++)
            {
                if(attempt>0)await Task.Delay(800*attempt);
                var result=SmartInstall.Inspect(job,await runtime.Inventory());
                if(exit!=0 || result.Status!=InstallStatus.NeedsReview || attempt>=3)
                    return trace!=null && state.RecordInstallChanges ? await trace.Finish(result) : result;
            }
        }
        catch(OperationCanceledException) when(job.Status==InstallStatus.Downloading)
        {
            return token.IsCancellationRequested ? SmartInstall.End(job,InstallStatus.Cancelled,"已取消下载，安装器未启动。")
                : SmartInstall.End(job,InstallStatus.Failed,"下载安装包超时，请检查网络后重试。");
        }
        catch(Win32Exception ex) when(ex.NativeErrorCode==1223)
        {
            return SmartInstall.End(job,InstallStatus.Cancelled,"已取消 Windows 授权，安装器未启动。");
        }
        catch(Exception ex)
        {
            if(job.Status==InstallStatus.Verifying)return SmartInstall.End(job,InstallStatus.NeedsReview,
                "安装器已退出，但读取安装信息失败，请稍后重新核对。");
            if(job.Status==InstallStatus.Installing && ex is not Win32Exception)
                return SmartInstall.End(job,InstallStatus.NeedsReview,"无法确认安装进程的完成状态，请检查安装位置。");
            string message=ex switch
            {
                HttpRequestException=>"无法下载官方安装包，请检查网络后重试。",
                InvalidDataException or InvalidOperationException=>ex.Message,
                Win32Exception w=>$"Windows 未能启动安装器，错误代码 {w.NativeErrorCode}。",
                _=>"请检查目录权限、可用空间和安装包来源。"
            };
            return SmartInstall.End(job,InstallStatus.Failed,message);
        }
    }
}
