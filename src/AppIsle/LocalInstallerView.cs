using AppIsle.Core;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using System.Text.RegularExpressions;
using Windows.ApplicationModel.DataTransfer;
using Windows.Storage;
using Windows.Storage.Pickers;

namespace AppIsle;

public sealed partial class MainWindow
{
    DownloadRecord? pickedInstaller;

    bool CanInspect=>CurrentPage=="安装管理" && transfer==null && !SetupBusy && !updating;

    void SetupInstallerDrop()
    {
        Root.AllowDrop=true;
        Root.DragOver+=(_,e)=>
        {
            if(!CanInspect || !e.DataView.Contains(StandardDataFormats.StorageItems))return;
            e.AcceptedOperation=DataPackageOperation.Copy;
            e.DragUIOverride.Caption="识别安装包，不运行文件";
            e.Handled=true;
        };
        Root.Drop+=async (_,e)=>
        {
            if(!CanInspect || !e.DataView.Contains(StandardDataFormats.StorageItems))return;
            e.Handled=true;
            var deferral=e.GetDeferral();
            string? path=null;
            try
            {
                var files=await e.DataView.GetStorageItemsAsync();
                if(files.Count==1 && files[0] is StorageFile file)path=file.Path;
            }
            catch(Exception){Notify("无法读取拖入的文件，请通过按钮选择。",true);}
            finally {deferral.Complete();}
            if(string.IsNullOrEmpty(path)){Notify("请一次拖入一个本机安装包。");return;}
            await InspectInstaller(path);
        };
    }

    async Task PickInstaller()
    {
        if(!CanInspect){Notify("请等待当前任务完成。");return;}
        try
        {
            var picker=new FileOpenPicker();
            WinRT.Interop.InitializeWithWindow.Initialize(picker,WinRT.Interop.WindowNative.GetWindowHandle(this));
            foreach(var suffix in LocalInstaller.Extensions)picker.FileTypeFilter.Add(suffix);
            if(await picker.PickSingleFileAsync() is { } file)await InspectInstaller(file.Path);
        }
        catch(Exception ex){Notify("无法选择安装包。"+ex.Message,true);}
    }

    async Task InspectInstaller(string path)
    {
        if(!CanInspect)return;
        using var cancel=new CancellationTokenSource();
        try
        {
            transfer=cancel;
            transferTitle="正在本机识别格式并计算 SHA-256";
            RenderContent(false);
            LocalInstaller item;
            try {item=await Task.Run(()=>LocalInstaller.Inspect(path,cancel.Token),cancel.Token);}
            finally {transfer=null;RenderContent(false);}
            if(cancel.IsCancellationRequested || !CanInspect)return;
            var matched=sources.Values.FirstOrDefault(p=>p.Digest==item.Digest &&
                p.Suffix==Path.GetExtension(item.Name).ToLowerInvariant());
            var known=item.Known??(matched==null?null:OnlineInstall.ProductFor(matched));
            var body=new StackPanel{Spacing=10};
            body.Children.Add(Text(item.Name,15,true));
            string size=item.Bytes<1024?$"{item.Bytes} B":Installation.FormatSize(item.Bytes);
            body.Children.Add(Text(item.Kind+"  ·  "+size,14,true,Blue));
            var hash=Text("SHA-256  "+item.Digest,12,false,Muted);
            hash.IsTextSelectionEnabled=true;body.Children.Add(hash);
            if(known!=null)
            {
                body.Children.Add(Text(known.Name,17,true));
                body.Children.Add(Text(item.Known!=null
                    ?"文件摘要与当前架构的内置安装包一致。确认安装时会再次校验，原文件保持不变。"
                    :"文件摘要与本次查询的 WinGet 条目一致。安装时由 WinGet 重新下载和校验。",14));
                if(!await Confirm("识别本地安装包",body,"查看安装计划"))return;
                if(item.Known!=null)
                {
                    var recipe=InstallerCatalog.Native(item.Known.Folder)!;
                    var local=DownloadHistory.Saved(item.Known,path,null,recipe);
                    if(local.Sha256!=item.Digest)throw new InvalidDataException("软件版本已更新，请重新识别。");
                    pickedInstaller=local;
                }
                PlanFor(known);
                return;
            }
            body.Children.Add(Text("格式仅供参考，无法确认文件来源。归屿不会运行或上传这个文件。可用软件名称查找官方版本。",14));
            string name=Regex.Split(Path.GetFileNameWithoutExtension(item.Name),
                @"(?i)[\s._-]*(?:setup|installer|install|build|x64|arm64|v?\d+\.)")[0].Trim();
            var input=new TextBox{PlaceholderText="软件名称",Text=name,MaxLength=90};
            body.Children.Add(input);
            if(!await Confirm("识别本地安装包",body,"去找软件"))return;
            Navigate("找软件");
            Search.Text=input.Text.Trim();
            Search.Focus(FocusState.Programmatic);
        }
        catch(OperationCanceledException){Notify("已取消识别。");}
        catch(Exception ex){Notify("无法识别安装包。"+ex.Message,true);}
    }
}
