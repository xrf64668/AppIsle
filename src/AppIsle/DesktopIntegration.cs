using AppIsle.Core;
using Microsoft.Win32;
using System.Runtime.InteropServices;

namespace AppIsle;

// Current-user entries are the source of truth. Never recreate an entry the user removed in Windows.
internal static class DesktopIntegration
{
    const string Run=@"Software\Microsoft\Windows\CurrentVersion\Run";
    const string Value="AppIsle";
    const string Verb="使用归屿安装";
    static string Executable=>Environment.ProcessPath??throw new InvalidOperationException("无法识别归屿程序路径。");
    static string MenuKey(string ext)=>@"Software\Classes\SystemFileAssociations\"+ext+@"\shell\AppIsle.Install";
    static bool Same(object? actual,string expected)=>actual is string text &&
        string.Equals(text,expected,StringComparison.OrdinalIgnoreCase);
    static string Icon=>$"\"{Executable}\",0";
    public static bool Login
    {
        get
        {
            using var key=Registry.CurrentUser.OpenSubKey(Run);
            return Same(key?.GetValue(Value,null,RegistryValueOptions.DoNotExpandEnvironmentNames),DesktopLaunch.LoginCommand(Executable));
        }
    }

    public static void SetLogin(bool enable)
    {
        if(App.Smoke || App.TestUI)throw new InvalidOperationException("测试模式已禁用登录设置。");
        var command=DesktopLaunch.LoginCommand(Executable);
        using var key=Registry.CurrentUser.CreateSubKey(Run);
        var existing=key.GetValue(Value,null,RegistryValueOptions.DoNotExpandEnvironmentNames);
        if(existing!=null && !Same(existing,command))
            throw new InvalidOperationException("登录启动项已由其他位置占用，请先在原版本关闭。");
        if(!enable){if(existing!=null)key.DeleteValue(Value,false);return;}
        if(command.Length>260)throw new InvalidOperationException("归屿所在路径太长，无法注册登录启动。");
        key.SetValue(Value,command,RegistryValueKind.String);
    }

    static bool Owns(RegistryKey key)
    {
        using var child=key.OpenSubKey("command");
        return Same(key.GetValue("MUIVerb"),Verb) && Same(key.GetValue("Icon"),Icon) &&
            Same(key.GetValue("MultiSelectModel"),"Single") && key.ValueCount==3 && key.SubKeyCount==1 &&
            child is {ValueCount:1,SubKeyCount:0} && Same(child.GetValue(""),DesktopLaunch.MenuCommand(Executable));
    }

    public static int MenuCount=>LocalInstaller.Extensions.Count(ext=>
    {
        using var key=Registry.CurrentUser.OpenSubKey(MenuKey(ext));
        return key!=null && Owns(key);
    });

    static void Remove(string path,bool rollback=false)
    {
        using(var key=Registry.CurrentUser.OpenSubKey(path,true))
        {
            if(key==null || (!rollback && !Owns(key)))return;
            using(var child=key.OpenSubKey("command",true))
            {
                if(child!=null)
                {
                    if(Same(child.GetValue(""),DesktopLaunch.MenuCommand(Executable)))child.DeleteValue("",false);
                    if(child.ValueCount!=0 || child.SubKeyCount!=0)return;
                }
            }
            key.DeleteSubKey("command",false);
            if(Same(key.GetValue("MUIVerb"),Verb))key.DeleteValue("MUIVerb",false);
            if(Same(key.GetValue("Icon"),Icon))key.DeleteValue("Icon",false);
            if(Same(key.GetValue("MultiSelectModel"),"Single"))key.DeleteValue("MultiSelectModel",false);
            if(key.ValueCount!=0 || key.SubKeyCount!=0)return;
        }
        Registry.CurrentUser.DeleteSubKey(path,false);
    }

    public static void SetMenu(bool enable)
    {
        if(App.Smoke || App.TestUI)throw new InvalidOperationException("测试模式已禁用菜单注册。");
        var added=new List<string>();
        try
        {
            foreach(var ext in LocalInstaller.Extensions)
            {
                var path=MenuKey(ext);
                if(!enable){Remove(path);continue;}
                using var existing=Registry.CurrentUser.OpenSubKey(path);
                if(existing!=null)
                {
                    if(!Owns(existing))throw new InvalidOperationException("该菜单已由其他位置占用，请先在原版本关闭。");
                    continue;
                }
                using var key=Registry.CurrentUser.CreateSubKey(path);
                if(key.ValueCount!=0 || key.SubKeyCount!=0)throw new IOException("菜单项目已变化，请重试。");
                added.Add(path);
                key.SetValue("MUIVerb",Verb);
                key.SetValue("Icon",Icon);
                key.SetValue("MultiSelectModel","Single");
                using var command=key.CreateSubKey("command");
                command.SetValue("",DesktopLaunch.MenuCommand(Executable));
            }
        }
        catch
        {
            foreach(var path in added)
                try {Remove(path,rollback:true);}catch(Exception){ /* Keep trying the other extensions. */ }
            throw;
        }
        finally {SHChangeNotify(0x08000000,0,0,0);}
    }

    public static void Uninstall()
    {
        try {if(Login)SetLogin(false);}catch(Exception){ /* Never prevent uninstall. */ }
        try {if(MenuCount>0)SetMenu(false);}catch(Exception){ }
    }

    [DllImport("shell32.dll")]
    static extern void SHChangeNotify(int change,uint flags,nint first,nint second);
}
