namespace AppIsle.Core;

public enum AppOrigin { Personal, System, Unknown }

public static class AppOrigins
{
    // Many inbox apps are serviced through the Store. Match the family, including the publisher ID.
    static readonly HashSet<string> Inbox=new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft.WindowsCalculator_8wekyb3d8bbwe","Microsoft.WindowsNotepad_8wekyb3d8bbwe",
        "Microsoft.WindowsTerminal_8wekyb3d8bbwe","Microsoft.Paint_8wekyb3d8bbwe",
        "Microsoft.ScreenSketch_8wekyb3d8bbwe","Microsoft.Windows.Photos_8wekyb3d8bbwe",
        "Microsoft.WindowsCamera_8wekyb3d8bbwe","Microsoft.WindowsAlarms_8wekyb3d8bbwe",
        "Microsoft.WindowsSoundRecorder_8wekyb3d8bbwe","Microsoft.WindowsFeedbackHub_8wekyb3d8bbwe",
        "Microsoft.WindowsStore_8wekyb3d8bbwe","Microsoft.MicrosoftStickyNotes_8wekyb3d8bbwe",
        "Microsoft.ZuneMusic_8wekyb3d8bbwe","Microsoft.SecHealthUI_8wekyb3d8bbwe",
        "Microsoft.GetHelp_8wekyb3d8bbwe","Microsoft.WindowsMaps_8wekyb3d8bbwe",
        "MicrosoftCorporationII.QuickAssist_8wekyb3d8bbwe","Microsoft.BingWeather_8wekyb3d8bbwe",
        "Microsoft.XboxGamingOverlay_8wekyb3d8bbwe","MicrosoftWindows.Client.WebExperience_cw5n1h2txyewy",
        "Microsoft.Windows.DevHome_8wekyb3d8bbwe","Microsoft.Getstarted_8wekyb3d8bbwe",
        "Microsoft.WindowsScan_8wekyb3d8bbwe","Microsoft.YourPhone_8wekyb3d8bbwe"
    };

    public static string Label(this AppOrigin origin)=>origin switch
    {
        AppOrigin.Personal=>"自行安装",AppOrigin.System=>"系统应用",_=>"待确认"
    };

    static readonly string Windows=Environment.GetFolderPath(Environment.SpecialFolder.Windows);
    static readonly string AdminTools=Environment.GetFolderPath(Environment.SpecialFolder.CommonAdminTools);
    static bool Within(string? file,string root)=>!string.IsNullOrEmpty(file) && root.Length>0 &&
        file.StartsWith(root+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase);

    public static AppOrigin Detect(Entry entry)
    {
        var id=entry.Key;
        int separator=id.IndexOf('!');
        var family=entry.Install?.PackageFamily??(separator>0?id[..separator]:null);
        if(entry.SystemPackage || (family!=null && Inbox.Contains(family)) ||
            Within(entry.Target,Windows) || Within(entry.Install?.Location,Windows) ||
            Within(id,Windows) || Within(id,AdminTools))return AppOrigin.System;
        if(entry.Manual || entry.Install!=null || entry.Product!=null || entry.Target!=null)
            return AppOrigin.Personal;
        return AppOrigin.Unknown;
    }
}
