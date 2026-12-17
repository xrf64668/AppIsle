using AppIsle.Core;
using Microsoft.Win32;
using System.Diagnostics;

namespace AppIsle;

// Observe current-user associations before uninstall. Never execute or modify a shell command.
internal static class AssociationScan
{
    static readonly StringComparer Same=StringComparer.OrdinalIgnoreCase;
    static bool Valid(string name)=>InstallChanges.Segment(name) && name.Length<=128;
    static string? Handler(RegistryKey classes,string name)
    {
        using var key=classes.OpenSubKey(name+@"\shell\open\command");
        return (key?.GetValue("") as string)?.Trim();
    }
    static bool Owns(string? command,string exe)=>command!=null &&
        (Same.Equals(command,'"'+exe+'"') || command.StartsWith('"'+exe+"\" ",StringComparison.OrdinalIgnoreCase) ||
         Same.Equals(command,exe) || command.StartsWith(exe+" ",StringComparison.OrdinalIgnoreCase));

    public static AppAssociation[] Capture(Entry app)
    {
        var result=new List<AppAssociation>();
        if(app.Install is not {PackageFamily:null,Icon:{ } exe} || !Same.Equals(exe,app.Target) ||
            !exe.EndsWith(".exe",StringComparison.OrdinalIgnoreCase) || !File.Exists(exe))return [];
        try
        {
            using var classes=Registry.CurrentUser.OpenSubKey(@"Software\Classes");
            if(classes==null)return [];
            var watch=Stopwatch.StartNew();
            foreach(var name in classes.GetSubKeyNames())
            {
                if(watch.ElapsedMilliseconds>900 || result.Count>=64)break;
                if(!Valid(name))continue;
                using var key=classes.OpenSubKey(name);
                if(name.StartsWith('.'))
                {
                    if(key?.GetValue("") is string id && Valid(id) && Owns(Handler(classes,id),exe))
                        result.Add(new(name,id));
                }
                else if(key?.GetValue("URL Protocol")!=null && Owns(Handler(classes,name),exe))result.Add(new(name,null));
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        return [..result];
    }

    public static void AddOrphans(RemovalReview review,Dictionary<string,Residue> found)
    {
        if(review.Associations is not {Length:>0 and <=64} || review.Target is not { } exe ||
            !Same.Equals(review.App.Icon,exe))return;
        try
        {
            using var classes=Registry.CurrentUser.OpenSubKey(@"Software\Classes");
            if(classes==null)return;
            foreach(var association in review.Associations)
            {
                if(association?.Name is not { } name || !Valid(name))continue;
                using var key=classes.OpenSubKey(name);
                if(key==null)continue;
                string reason;
                if(association.ProgramId is { } id)
                {
                    if(!name.StartsWith('.') || !Valid(id) || !Same.Equals(key.GetValue("") as string,id))continue;
                    var current=Handler(Registry.ClassesRoot,id);
                    if(current!=null && !Owns(current,exe))continue;
                    reason="原文件关联可能已失效 · 请在 Windows 默认应用中核对";
                }
                else
                {
                    if(key.GetValue("URL Protocol")==null || !Owns(Handler(classes,name),exe))continue;
                    reason="协议仍指向已卸载的程序 · 仅供核对";
                }
                var path=@"HKCU\Software\Classes\"+name;
                found[path]=new(path,ResidueKind.Review,reason);
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
    }
}
