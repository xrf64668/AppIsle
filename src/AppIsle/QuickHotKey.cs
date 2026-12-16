using System.Runtime.InteropServices;

namespace AppIsle;

// Only subscribe our own window to the explicitly enabled key combination.
internal sealed class QuickHotKey : IDisposable
{
    const int Id=0x4149;
    const uint HotKeyMessage=0x0312, CtrlAltNoRepeat=0x4003, Space=0x20;
    readonly nint window;
    readonly Callback callback;
    readonly Action open;
    public bool Registered {get;private set;}

    delegate nint Callback(nint hwnd,uint message,nuint wParam,nint lParam,nuint subclass,nuint data);

    [DllImport("user32.dll")]
    static extern bool RegisterHotKey(nint hwnd,int id,uint modifiers,uint key);
    [DllImport("user32.dll")]
    static extern bool UnregisterHotKey(nint hwnd,int id);
    [DllImport("comctl32.dll",ExactSpelling=true)]
    static extern bool SetWindowSubclass(nint hwnd,Callback proc,nuint id,nuint data);
    [DllImport("comctl32.dll",ExactSpelling=true)]
    static extern bool RemoveWindowSubclass(nint hwnd,Callback proc,nuint id);
    [DllImport("comctl32.dll",ExactSpelling=true)]
    static extern nint DefSubclassProc(nint hwnd,uint message,nuint wParam,nint lParam);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern nint SendMessageW(nint hwnd,uint message,nuint wParam,nint lParam);

    public QuickHotKey(nint hwnd,Action action)
    {
        window=hwnd;
        open=action;
        callback=Dispatch;
    }

    public bool Enable()
    {
        if(Registered)return true;
        if(!SetWindowSubclass(window,callback,Id,0))return false;
        if(RegisterHotKey(window,Id,CtrlAltNoRepeat,Space))return Registered=true;
        RemoveWindowSubclass(window,callback,Id);
        return false;
    }

    // Optional smoke check, local to the isolated window. No synthesized keyboard input.
    internal static void CheckWindow(nint hwnd)
    {
        if(!App.Smoke)return;
        int calls=0;
        using var probe=new QuickHotKey(hwnd,()=>calls++);
        if(!probe.Enable())throw new InvalidOperationException("Quick hotkey unavailable");
        SendMessageW(hwnd,HotKeyMessage,Id,0);
        probe.Dispose();
        SendMessageW(hwnd,HotKeyMessage,Id,0);
        if(calls!=1 || !probe.Enable())throw new InvalidOperationException("Quick hotkey dispatch or release failed");
    }

    nint Dispatch(nint hwnd,uint message,nuint wParam,nint lParam,nuint subclass,nuint data)
    {
        if(Registered && message==HotKeyMessage && wParam==Id)
        {
            try {open();}catch(Exception ex){App.Log(ex);}
            return 0;
        }
        return DefSubclassProc(hwnd,message,wParam,lParam);
    }

    public void Dispose()
    {
        if(!Registered)return;
        Registered=false;
        UnregisterHotKey(window,Id);
        RemoveWindowSubclass(window,callback,Id);
    }
}
