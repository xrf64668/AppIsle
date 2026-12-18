using AppIsle.Core;
using Microsoft.Win32.SafeHandles;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;

namespace AppIsle;

internal static class UpdateProcesses
{
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetPackageFullName(SafeProcessHandle process,ref uint length,StringBuilder name);
    [DllImport("kernel32.dll",CharSet=CharSet.Unicode)]
    static extern bool QueryFullProcessImageName(SafeProcessHandle process,uint flags,StringBuilder name,ref uint length);
    [DllImport("kernel32.dll")]
    static extern SafeProcessHandle OpenProcess(uint rights,bool inherit,int id);
    [DllImport("advapi32.dll")]
    static extern bool OpenProcessToken(SafeProcessHandle process,uint rights,out SafeAccessTokenHandle token);

    static readonly int Session=CurrentSession();
    static readonly SecurityIdentifier? Owner=CurrentUser();

    static int CurrentSession()
    {
        using var process=Process.GetCurrentProcess();
        return process.SessionId;
    }

    static SecurityIdentifier? CurrentUser()
    {
        using var user=WindowsIdentity.GetCurrent();
        return user.User;
    }

    static UpdateProcess? Identify(Process process,SafeProcessHandle handle,UpdateTarget target)
    {
        if(handle.IsInvalid || process.Id==Environment.ProcessId || process.SessionId!=Session)return null;
        var path=new StringBuilder(1024);
        uint count=(uint)path.Capacity;
        if(!QueryFullProcessImageName(handle,0,path,ref count))return null;
        var image=path.ToString();
        if(target.PackageFullName==null && !target.Owns(image,null))return null;
        var full=new StringBuilder(256);
        uint length=(uint)full.Capacity;
        const int NoPackage=15700;
        int status=GetPackageFullName(handle,ref length,full);
        if(status!=0 && status!=NoPackage)return null;
        string? package=status==0?full.ToString():null;
        if(!target.Owns(image,package) || string.Equals(image,Environment.ProcessPath,StringComparison.OrdinalIgnoreCase) ||
            Owner==null || !OpenProcessToken(handle,8,out var token))return null;
        using(token)
        using(var user=new WindowsIdentity(token.DangerousGetHandle()))
            if(user.User is not { } sid || !Owner.Equals(sid))return null;
        return new(process.Id,process.StartTime.ToUniversalTime().Ticks,image,package);
    }

    public static Task<UpdateProcess[]> Running(UpdateTarget target,CancellationToken token)=>Task.Run(()=>
    {
        var processes=Process.GetProcesses();
        var active=new List<UpdateProcess>();
        try
        {
            foreach(var p in processes)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    if(p.SessionId!=Session || p.Id==Environment.ProcessId)continue;
                    using var handle=OpenProcess(0x1000,false,p.Id); // PROCESS_QUERY_LIMITED_INFORMATION
                    if(Identify(p,handle,target) is { } item)active.Add(item);
                }
                catch(Exception ex) when(ex is InvalidOperationException or System.ComponentModel.Win32Exception or
                    ArgumentException or UnauthorizedAccessException) { /* inaccessible or already exited */ }
            }
        }
        finally {foreach(var p in processes)p.Dispose();}
        return active.ToArray();
    },token);

    public static async Task Close(UpdateTarget target,UpdateProcess[] approved,bool force,CancellationToken token)
    {
        if(App.Smoke || App.TestUI)throw new InvalidOperationException("测试模式不能关闭应用。");
        await Task.Run(()=>
        {
            foreach(var item in approved)
            {
                token.ThrowIfCancellationRequested();
                try
                {
                    using var process=Process.GetProcessById(item.Id);
                    // Pin a handle before rechecking the exact process the user saw.
                    if(Identify(process,process.SafeHandle,target)!=item || process.HasExited)continue;
                    if(force)process.Kill(entireProcessTree:false);
                    else process.CloseMainWindow();
                }
                catch(Exception ex) when(ex is ArgumentException or InvalidOperationException or
                    System.ComponentModel.Win32Exception or UnauthorizedAccessException) { /* re-check below */ }
            }
        },token);
        for(int attempt=0;attempt<(force?6:16);attempt++)
        {
            await Task.Delay(300,token);
            if(!(await Running(target,token)).Intersect(approved).Any())break;
        }
    }
}
