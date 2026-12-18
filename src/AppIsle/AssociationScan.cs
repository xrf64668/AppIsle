using AppIsle.Core;
using Microsoft.Win32;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;

namespace AppIsle;

// Re-read every link in a narrowly defined protocol registration. No arbitrary verbs,
// delegates, other values, nested commands or default application choices are eligible.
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

    static bool Exists(RegistryHive hive,RegistryView view,string container,string name)
    {
        using var root=RegistryKey.OpenBaseKey(hive,view);
        // Open the fixed Windows container read-only in the requested registry view.
        // Only the untrusted product segment must be opened without following a link.
        using var parent=root.OpenSubKey(container)??throw new IOException();
        using var key=WindowsInstallProbe.Child(parent,name,view);
        return key!=null;
    }

    internal static string? ProtocolStamp(Installation app,string name,string exe,DateTimeOffset? started)
    {
        if(started==null || !ProtocolPolicy.ProductScheme(name,app,exe))return null;
        try
        {
            const RegistryView view=RegistryView.Registry64;
            const string path=@"Software\Classes";
            if(Exists(RegistryHive.CurrentUser,view,@"Software\Microsoft\Windows\Shell\Associations\UrlAssociations",name) ||
                Exists(RegistryHive.LocalMachine,view,path,name) ||
                Exists(RegistryHive.LocalMachine,RegistryView.Registry32,path,name))return null;
            using var hive=RegistryKey.OpenBaseKey(RegistryHive.CurrentUser,view);
            using var classes=hive.OpenSubKey(path);
            using var scheme=classes==null?null:WindowsInstallProbe.Child(classes,name,view);
            if(scheme==null || scheme.ValueCount!=2 || scheme.SubKeyCount!=1 ||
                scheme.GetValueKind("URL Protocol")!=RegistryValueKind.String || scheme.GetValue("URL Protocol") is not "" ||
                scheme.GetValueKind("")!=RegistryValueKind.String || !Same.Equals(scheme.GetValue("") as string,"URL:"+name))return null;
            using var shell=WindowsInstallProbe.Child(scheme,"shell",view);
            if(shell is not {ValueCount:0,SubKeyCount:1})return null;
            using var open=WindowsInstallProbe.Child(shell,"open",view);
            if(open is not {ValueCount:0,SubKeyCount:1})return null;
            using var command=WindowsInstallProbe.Child(open,"command",view);
            if(command is not {ValueCount:1,SubKeyCount:0} || command.GetValueKind("")!=RegistryValueKind.String ||
                command.GetValue("") is not string text || !ProtocolPolicy.SimpleCommand(text,exe))return null;
            var written=new[]{scheme,shell,open,command}.Select(WindowsInstallProbe.Written).ToArray();
            if(written.Any(t=>t<started.Value.UtcDateTime.ToFileTimeUtc()))return null;
            return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('|',written)+"|"+text)));
        }
        catch(Exception){return null;}
    }

    public static AppAssociation[] Capture(Entry app,InstallRecord? record=null)
    {
        var result=new List<AppAssociation>();
        if(app.Target is not { } exe || !RuntimeCache.Executables(app).Contains(exe,Same) || !File.Exists(exe))return [];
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
                else if(key?.GetValue("URL Protocol")!=null && Owns(Handler(classes,name),exe))
                    result.Add(new(name,null){ProtocolStamp=ProtocolStamp(app.Install!,name,exe,record?.Started)});
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
        return [..result];
    }

    public static void AddOrphans(RemovalReview review,Dictionary<string,Residue> found,
        InstallRecord? record,ChangeList? changes,IReadOnlyList<Entry> entries)
    {
        if(review.Associations is not {Length:>0 and <=64} || review.Target is not { } exe ||
            !RuntimeCache.Executables(new Entry("review",review.App.Name,exe){Install=review.App}).Contains(exe,Same))return;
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
                if(association.ProtocolStamp!=null && record!=null && changes!=null &&
                    ProtocolPolicy.CanOffer(association,ProtocolStamp(review.App,name,exe,record.Started),review,record,changes,entries))
                    found[path]=new(path,ResidueKind.Protocol,"专属协议仍指向已移除的程序 · 已核对卸载前的注册信息",
                        Stamp:association.ProtocolStamp);
                else found[path]=new(path,ResidueKind.Review,reason);
            }
        }
        catch(Exception e) when(e is IOException or UnauthorizedAccessException or System.Security.SecurityException){}
    }
}
