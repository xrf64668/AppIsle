using System.Runtime.InteropServices;

namespace AppIsle;

internal enum TrayAction { Open=1, Quick, Updates, Exit, Lost }

internal sealed class TrayIcon : IDisposable
{
    const uint Id=0x4154, Message=0x8000+0x41;
    readonly nint window;
    readonly Action<TrayAction> invoke;
    readonly Callback callback;
    readonly uint taskbarCreated=RegisterWindowMessageW("TaskbarCreated");
    IconData data;
    bool attached,modern;
    public bool Visible {get;private set;}

    internal TrayIcon(nint hwnd,Action<TrayAction> action)
    {
        window=hwnd;
        invoke=action;
        callback=Dispatch;
    }

    bool Add()
    {
        if(!Shell_NotifyIconW(0,ref data))return false;
        data.Version=4;
        modern=Shell_NotifyIconW(4,ref data);
        return true;
    }

    public bool Enable()
    {
        if(Visible)return true;
        data=new IconData
        {
            Size=(uint)Marshal.SizeOf<IconData>(),Window=window,Id=Id,Flags=1|2|4|0x80,
            CallbackMessage=Message,Tip="归屿 · AppIsle",Info="",Title="",
            Icon=LoadImageW(0,Path.Combine(AppContext.BaseDirectory,"Assets","AppIsle.ico"),1,32,32,0x10)
        };
        if(data.Icon==0)return false;
        attached=SetWindowSubclass(window,callback,Id,0);
        if(attached && Add())return Visible=true;
        Dispose();
        return false;
    }

    internal void CheckActivation()
    {
        if(!App.Smoke || !Visible)throw new InvalidOperationException("Expected isolated tray icon");
        SendMessageW(window,Message,modern?0:Id,modern?(nint)((Id<<16)|0x400):0x202);
    }

    void Menu(nuint coords)
    {
        nint menu=CreatePopupMenu();
        if(menu==0)return;
        try
        {
            AppendMenuW(menu,0,(uint)TrayAction.Open,"打开归屿");
            AppendMenuW(menu,0,(uint)TrayAction.Quick,"快速启动");
            AppendMenuW(menu,0,(uint)TrayAction.Updates,"软件更新");
            AppendMenuW(menu,0x800,0,null);
            AppendMenuW(menu,0,(uint)TrayAction.Exit,"退出归屿");
            int x=(short)(coords&0xffff),y=(short)((coords>>16)&0xffff);
            if(!modern || (x==-1 && y==-1))
            {
                GetCursorPos(out var point);
                x=point.X;y=point.Y;
            }
            SetForegroundWindow(window);
            uint selected=TrackPopupMenuEx(menu,0x102,x,y,window,0);
            PostMessageW(window,0,0,0);
            if(selected is >=1 and <=4)invoke((TrayAction)selected);
        }
        finally {DestroyMenu(menu);}
    }

    nint Dispatch(nint hwnd,uint message,nuint wParam,nint lParam,nuint subclass,nuint extra)
    {
        try
        {
            if(Visible && taskbarCreated!=0 && message==taskbarCreated)
            {
                // Explorer may have restarted, or only the display scale may have changed.
                if(!Shell_NotifyIconW(1,ref data) && !Add())
                {
                    Dispose();
                    invoke(TrayAction.Lost);
                }
            }
            if(Visible && message==Message)
            {
                uint code=(uint)lParam&0xffff;
                if((modern?(uint)lParam>>16:(uint)wParam)!=Id)return 0;
                if(modern?code is 0x400 or 0x401:code==0x202)invoke(TrayAction.Open);
                else if(code==(modern?0x7b:0x205))Menu(wParam);
                return 0;
            }
        }
        catch(Exception ex){App.Log(ex);}
        return DefSubclassProc(hwnd,message,wParam,lParam);
    }

    public void Dispose()
    {
        if(Visible){Visible=false;Shell_NotifyIconW(2,ref data);}
        if(attached){attached=false;RemoveWindowSubclass(window,callback,Id);}
        if(data.Icon!=0){DestroyIcon(data.Icon);data.Icon=0;}
    }

    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct IconData
    {
        public uint Size;
        public nint Window;
        public uint Id,Flags,CallbackMessage;
        public nint Icon;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=128)]public string Tip;
        public uint State,StateMask;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=256)]public string Info;
        public uint Version;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=64)]public string Title;
        public uint InfoFlags;
        public Guid Guid;
        public nint BalloonIcon;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct Point {public int X,Y;}
    delegate nint Callback(nint hwnd,uint message,nuint wParam,nint lParam,nuint subclass,nuint data);
    [DllImport("shell32.dll",ExactSpelling=true)]
    static extern bool Shell_NotifyIconW(uint command,ref IconData data);
    [DllImport("comctl32.dll",ExactSpelling=true)]
    static extern bool SetWindowSubclass(nint hwnd,Callback proc,nuint id,nuint data);
    [DllImport("comctl32.dll",ExactSpelling=true)]
    static extern bool RemoveWindowSubclass(nint hwnd,Callback proc,nuint id);
    [DllImport("comctl32.dll",ExactSpelling=true)]
    static extern nint DefSubclassProc(nint hwnd,uint message,nuint wParam,nint lParam);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern uint RegisterWindowMessageW(string name);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern nint LoadImageW(nint module,string name,uint type,int width,int height,uint flags);
    [DllImport("user32.dll")]static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")]static extern nint CreatePopupMenu();
    [DllImport("user32.dll")]static extern bool DestroyMenu(nint menu);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool AppendMenuW(nint menu,uint flags,nuint item,string? title);
    [DllImport("user32.dll")]static extern bool GetCursorPos(out Point point);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(nint hwnd);
    [DllImport("user32.dll",ExactSpelling=true)]static extern bool PostMessageW(nint hwnd,uint message,nuint wParam,nint lParam);
    [DllImport("user32.dll",ExactSpelling=true)]static extern nint SendMessageW(nint hwnd,uint message,nuint wParam,nint lParam);
    [DllImport("user32.dll")]static extern uint TrackPopupMenuEx(nint menu,uint flags,int x,int y,nint hwnd,nint options);
}
