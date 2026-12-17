using AppIsle.Core;
using System.Runtime.InteropServices;

namespace AppIsle;

// Native shell batch on the STA. Queue only individual files, never their parent directory.
internal static class RecycleFiles
{
    const uint RecycleOnDelete=0x00080000, AddUndoRecord=0x20000000, WarnOnPermanentDelete=0x4000;
    static readonly Guid ShellItem=new("43826D1E-E718-42EE-BC55-A1E261C37BFE");

    internal static void Send(IReadOnlyList<string> files)
    {
        if(App.Smoke || App.TestUI)throw new InvalidOperationException();
        Queue(files,true);
    }

    internal static void TestQueue(string file)
    {
        if(!App.Smoke)throw new InvalidOperationException();
        Queue([file],false);
    }

    static void Queue(IReadOnlyList<string> files,bool perform)
    {
        var type=Type.GetTypeFromCLSID(new Guid("3AD05575-8857-4850-9277-11B85BDB8E09"),true)!;
        var operation=(IFileOperation)Activator.CreateInstance(type)!;
        try
        {
            operation.SetOperationFlags(RecycleOnDelete|AddUndoRecord|WarnOnPermanentDelete);
            foreach(var path in files)
            {
                var file=new FileInfo(path);
                if(!file.Exists || !InstallTicket.IsDirectPath(file.DirectoryName!) ||
                    (file.Attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Offline))!=0)
                    throw new IOException("文件已改变或不可用，已停止清理。");
                SHCreateItemFromParsingName(file.FullName,0,in ShellItem,out var item);
                try {operation.DeleteItem(item,0);}
                finally {Marshal.Release(item);}
            }
            if(!perform)return;
            operation.PerformOperations();
            operation.GetAnyOperationsAborted(out var aborted);
            if(aborted || files.Any(File.Exists))throw new IOException("部分文件未移入回收站，请查看复查结果。");
        }
        finally {Marshal.FinalReleaseComObject(operation);}
    }

    [DllImport("shell32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,PreserveSig=false)]
    static extern void SHCreateItemFromParsingName(string path,nint binding,in Guid iid,out nint item);

    // IFileOperation vtable from shobjidl_core.h. Unused methods reserve their native slots.
    [ComImport,Guid("947AAB5F-0A5C-4C13-B4D6-4BF7836FC9F8"),InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IFileOperation
    {
        void Advise();
        void Unadvise();
        void SetOperationFlags(uint flags);
        void SetProgressMessage();
        void SetProgressDialog();
        void SetProperties();
        void SetOwnerWindow();
        void ApplyPropertiesToItem();
        void ApplyPropertiesToItems();
        void RenameItem();
        void RenameItems();
        void MoveItem();
        void MoveItems();
        void CopyItem();
        void CopyItems();
        void DeleteItem(nint item,nint sink);
        void DeleteItems();
        void NewItem();
        void PerformOperations();
        void GetAnyOperationsAborted([MarshalAs(UnmanagedType.Bool)] out bool aborted);
    }
}
