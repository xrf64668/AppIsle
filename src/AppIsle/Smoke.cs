using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace AppIsle;

public sealed partial class MainWindow
{
    // Standalone test mode uses an isolated database and never starts an app or updater.
    async Task SmokeTest()
    {
        try
        {
            var capture = Environment.GetEnvironmentVariable("APPISLE_CAPTURE");
            async Task Capture(string name)
            {
                await Task.Delay(350);
                if (string.IsNullOrWhiteSpace(capture)) return;
                Directory.CreateDirectory(capture);
                var bitmap=new RenderTargetBitmap();
                await bitmap.RenderAsync(Root);
                var pixels=await bitmap.GetPixelsAsync();
                using var stream=new InMemoryRandomAccessStream();
                var encoder=await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId,stream);
                encoder.SetPixelData(BitmapPixelFormat.Bgra8,BitmapAlphaMode.Premultiplied,(uint)bitmap.PixelWidth,
                    (uint)bitmap.PixelHeight,96,96,pixels.ToArray());
                await encoder.FlushAsync();
                stream.Seek(0);
                using var file=File.Create(Path.Combine(capture,name+".png"));
                await stream.AsStreamForRead().CopyToAsync(file);
            }
            await Capture("library");
            State.View=2; editing=true; Render();
            await Capture("tiles");
            if (tileDrag is { } drag && Space.Tiles.Count >= 3)
            {
                var initial = Space.Tiles.ToArray();
                int from = Math.Clamp(initial.Length / 2, 0, initial.Length - 3);
                var to = from + 2;
                drag.Begin(from, drag.CenterOf(from));
                var point = drag.CenterOf(to);
                drag.Move(new(point.X - 12, point.Y - 14));
                await Capture("drag");
                if (!Space.Tiles.SequenceEqual(initial)) throw new InvalidOperationException("Preview persisted too early");
                drag.Cancel();
                await Task.Delay(400);
                if (!Space.Tiles.SequenceEqual(initial) || tileDrag == null || tileDrag == drag)
                    throw new InvalidOperationException("Drag cancellation failed");
                editing = false;
                RenderContent(false);
                drag = tileDrag ?? throw new InvalidOperationException("Missing normal tile view");
                drag.Begin(from, drag.CenterOf(from));
                drag.Move(drag.CenterOf(to));
                drag.End(true);
                await Task.Delay(400);
                if (Space.Tiles[to] != initial[from] || tileDrag == drag || store.Load().Spaces[State.SpaceIndex].Tiles[to].Key != initial[from].Key)
                    throw new InvalidOperationException("Drop failed");
            }
            State.View=1; Render();
            await Task.Delay(150);
            Search.Text="火狐";
            Navigate("找软件");
            if(Query!="火狐" || Page.Children.Count!=1)throw new InvalidOperationException("Library search handoff failed");
            Search.Text="vscode";
            Traverse(-1);
            if(Query!="火狐" || !IsLibrary)throw new InvalidOperationException("Back search failed");
            Traverse(1);
            if(Query!="vscode" || CurrentPage!="找软件" || Page.Children.Count!=1)throw new InvalidOperationException("Forward search failed");
            Search.Text="解压文件";
            await Capture("search");
            if(Page.Children.Count<2)throw new InvalidOperationException("Search failed");
            Navigate("安装管理");
            await Task.Delay(150);
            Navigate("环境变量"); await Task.Delay(150);
            Navigate("目录整理"); await Task.Delay(150);
            Navigate("设置"); State.Theme="深色"; SetTheme();
            await Capture("settings");
            File.WriteAllText(Path.Combine(App.DataPath,"smoke.txt"),$"Apps={model.Apps.Count}; Icons={icons.Count}; OK");
        }
        catch(Exception ex){App.Log(ex);Environment.ExitCode=2;}
        finally{Close();}
    }
}
