using AppIsle.Core;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using System.Runtime.InteropServices;

namespace AppIsle;

internal sealed class WindowsInstallProbe : IInstallProbe
{
    internal static readonly WindowsInstallProbe Instance=new();
    internal static string Display(TraceArea area,string relative)=>(area switch
    {
        TraceArea.Local=>@"%LOCALAPPDATA%\", TraceArea.Roaming=>@"%APPDATA%\", TraceArea.Common=>@"%PROGRAMDATA%\",
        TraceArea.UserKey=>@"HKCU\Software\", TraceArea.Machine64=>@"HKLM\Software\",
        TraceArea.Machine32=>@"HKLM\SOFTWARE\WOW6432Node\", _=>@"安装目录\"
    })+relative;
    public string Base(TraceArea area)=>Environment.GetFolderPath(area switch
    {
        TraceArea.Local=>Environment.SpecialFolder.LocalApplicationData,
        TraceArea.Roaming=>Environment.SpecialFolder.ApplicationData,
        TraceArea.Common=>Environment.SpecialFolder.CommonApplicationData,
        _=>throw new ArgumentException()
    });

    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegOpenKeyEx(SafeRegistryHandle parent,string name,uint options,int access,out SafeRegistryHandle result);
    [DllImport("advapi32.dll",CharSet=CharSet.Unicode)]
    static extern int RegQueryInfoKey(SafeRegistryHandle key,nint cls,nint length,nint reserved,nint subkeys,
        nint maxSubkey,nint maxClass,nint values,nint maxValueName,nint maxValue,nint security,out long written);

    // Open one segment at a time without following registry links. Do not read or persist value data.
    internal static RegistryKey? Child(RegistryKey parent,string name,RegistryView view)
    {
        const uint OpenLink=8;
        int status=RegOpenKeyEx(parent.Handle,name,OpenLink,0x20019|(int)view,out var handle);
        if(status==2){handle?.Dispose();return null;}
        if(status!=0){handle?.Dispose();throw new IOException();}
        var key=RegistryKey.FromHandle(handle,view);
        try
        {
            if(key.ValueCount>256 || key.GetValueNames().Contains("SymbolicLinkValue",StringComparer.OrdinalIgnoreCase))
                throw new IOException();
            return key;
        }
        catch {key.Dispose();throw;}
    }

    internal static long Written(RegistryKey item)
    {
        if(RegQueryInfoKey(item.Handle,0,0,0,0,0,0,0,0,0,0,out long stamp)!=0 || stamp<=0)
            throw new IOException();
        return stamp;
    }

    // A reinstall can retain the same product, version, location and date. Check the registration itself.
    public long Registration(string id)
    {
        var parts=id.Split(':',3);
        bool user=parts is ["user",_];
        if(!user && parts is not ["machine","Registry32" or "Registry64",_])return 0;
        if(!InstallChanges.Segment(parts[^1]))return 0;
        var view=!user && parts[1]=="Registry32"?RegistryView.Registry32:RegistryView.Registry64;
        using var hive=RegistryKey.OpenBaseKey(user?RegistryHive.CurrentUser:RegistryHive.LocalMachine,view);
        using var parent=hive.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Uninstall");
        if(parent==null)return 0;
        using var key=Child(parent,parts[^1],view);
        return key!=null?Written(key):0;
    }

    public Dictionary<string,long> Keys(TraceRoot root)
    {
        var result=new Dictionary<string,long>(StringComparer.OrdinalIgnoreCase);
        var view=root.Area==TraceArea.Machine32?RegistryView.Registry32:RegistryView.Registry64;
        var hive=root.Area==TraceArea.UserKey?RegistryHive.CurrentUser:RegistryHive.LocalMachine;
        using var baseKey=RegistryKey.OpenBaseKey(hive,view);
        using var software=baseKey.OpenSubKey("Software")??throw new IOException();
        var names=root.Name.Split('\\');
        if(names.Length>2 || !names.All(InstallChanges.Segment))throw new IOException();
        using var vendor=names.Length==2?Child(software,names[0],view):null;
        if(names.Length==2 && vendor==null)return result;
        using var key=Child(vendor??software,names[^1],view);
        if(key==null)return result;
        void Visit(RegistryKey item,string relative,int depth)
        {
            if(depth>8 || result.Count>=64 || relative.Length>240 || item.SubKeyCount>64)
                throw new IOException();
            result.Add(relative,Written(item));
            foreach(string name in item.GetSubKeyNames())
            {
                if(!InstallChanges.Segment(name))throw new IOException();
                using var sub=Child(item,name,view)??throw new IOException();
                Visit(sub,relative.Length==0?name:relative+@"\"+name,depth+1);
            }
        }
        Visit(key,"",0);
        return result;
    }
}
