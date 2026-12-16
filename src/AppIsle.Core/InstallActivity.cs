namespace AppIsle.Core;

// An observation describes work in progress. Only the install engine can confirm an exit code.
public enum InstallActivity { Preparing, Writing, ProgramPresent, Registered, DifferentFolder, Finishing }

public static class InstallMonitor
{
    public static IEnumerable<(string Title,string Duration)> Timings(InstallRecord job)
    {
        if(job.Started is not { } start || job.VerifyingAt is not { } check || job.Finished is not { } finish ||
            finish<check || check<start)return [];
        static string Seconds(TimeSpan time)=>time.TotalSeconds<0.1?"< 0.1 秒":$"{time.TotalSeconds:0.#} 秒";
        List<(string,string)> times=[];
        if(job.InstallerStarted is { } launch && launch>=start && launch<=check)
        {
            times.Add((job.ReusedDownload?"复用本地包并校验":"准备、下载与校验",Seconds(launch-start)));
            times.Add(("安装器执行",Seconds(check-launch)));
        }
        else if(job.PackageId!=null)times.Add(("WinGet 下载与安装",Seconds(check-start)));
        times.Add(("核对位置",Seconds(finish-check)));
        return times;
    }

    public static InstallActivity Observe(InstallRecord job,Func<List<Entry>> inventory)
    {
        if(job.Status!=InstallStatus.Installing || job.PlannedPath is not { } folder ||
            !InstallTicket.IsDirectPath(folder))return InstallActivity.Preparing;
        bool program=job.PackageId!=null ? OnlineInstall.HasProgram(job,folder) :
            InstallerCatalog.Find(job.ProductId) is { } recipe && SmartInstall.HasProgram(folder,recipe.Executable);
        if(!program)
        {
            try {return Directory.EnumerateFileSystemEntries(folder).Any()?InstallActivity.Writing:InstallActivity.Preparing;}
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException){return InstallActivity.Preparing;}
        }
        var evidence=SmartInstall.Inspect(job with {Status=InstallStatus.Verifying,ExitCode=null},inventory());
        if(evidence.PathMatches==false)return InstallActivity.DifferentFolder;
        if(evidence.PathMatches==true)return InstallActivity.Registered;
        if(job.ProductId=="Git" && File.Exists(Path.Combine(folder,"etc","install-options.txt")))
            return InstallActivity.Finishing;
        return InstallActivity.ProgramPresent;
    }

    public static string DisplayTime(TimeSpan duration)
    {
        if(duration<TimeSpan.Zero)duration=TimeSpan.Zero;
        return duration.TotalHours>=1 ? $"{(int)duration.TotalHours}:{duration.Minutes:00}:{duration.Seconds:00}" :
            $"{duration.Minutes:00}:{duration.Seconds:00}";
    }

    public static string Caption(InstallActivity activity,bool online) => activity switch
    {
        InstallActivity.Writing=>"正在写入文件",
        InstallActivity.ProgramPresent=>"已检测到程序文件",
        InstallActivity.Registered=>"Windows 已登记",
        InstallActivity.Finishing=>"正在完成配置",
        InstallActivity.DifferentFolder=>"登记位置有差异",
        _=>online?"正在准备安装包":"正在启动安装器"
    };

    public static string Explanation(InstallActivity activity,bool online)=>activity switch
    {
        InstallActivity.Writing=>"目标目录中已有文件，安装器还在运行。",
        InstallActivity.ProgramPresent=>"程序文件已写入，安装器还可能在解压或写入配置。请暂时不要启动软件。",
        InstallActivity.Registered=>"已找到程序文件和系统登记。正在等待安装器退出，随后自动核对位置。",
        InstallActivity.Finishing=>"已检测到 Git 的安装选项，正在等待安装器完成后续配置。",
        InstallActivity.DifferentFolder=>"系统登记位置与计划不一致。安装器退出后会再次核对，不会移动文件。",
        _=>online?"WinGet 正在准备安装包并校验来源，请留意 Windows 授权提示。":
            "已校验安装包，等待安装器写入目标目录。请留意 Windows 授权提示。"
    };
}
