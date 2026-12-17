using AppIsle.Core;
using System.IO.Pipes;
using System.Text;

namespace AppIsle;

// Share only a bounded local file name with the same user's running window.
internal static class InstallerActivation
{
    const PipeOptions Options=PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly;
    static readonly UTF8Encoding Utf8=new(false,true);

    public static async Task<bool> Send(string channel,string path)
    {
        if(!DesktopLaunch.IsInstallerPath(path))return false;
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var token=timeout.Token;
        try
        {
            await using var pipe=new NamedPipeClientStream(".",channel,PipeDirection.InOut,Options);
            await pipe.ConnectAsync(token).ConfigureAwait(false);
            var bytes=Utf8.GetBytes(path);
            await pipe.WriteAsync(BitConverter.GetBytes(bytes.Length),token).ConfigureAwait(false);
            await pipe.WriteAsync(bytes,token).ConfigureAwait(false);
            var reply=new byte[1];
            await pipe.ReadExactlyAsync(reply,token).ConfigureAwait(false);
            return reply[0]==1;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or OperationCanceledException or ArgumentException)
        {return false;}
    }

    public static async Task Listen(string channel,Func<string,bool> receive,CancellationToken stop)
    {
        while(!stop.IsCancellationRequested)
        {
            try
            {
                await using var pipe=new NamedPipeServerStream(channel,PipeDirection.InOut,1,PipeTransmissionMode.Byte,Options);
                await pipe.WaitForConnectionAsync(stop).ConfigureAwait(false);
                using var limit=CancellationTokenSource.CreateLinkedTokenSource(stop);
                limit.CancelAfter(TimeSpan.FromSeconds(3));
                byte[] length=new byte[4];
                await pipe.ReadExactlyAsync(length,limit.Token).ConfigureAwait(false);
                int size=BitConverter.ToInt32(length);
                if(size is <4 or >96000)continue;
                byte[] data=new byte[size];
                await pipe.ReadExactlyAsync(data,limit.Token).ConfigureAwait(false);
                var path=Utf8.GetString(data);
                if(DesktopLaunch.IsInstallerPath(path) && receive(path))
                    await pipe.WriteAsync(new byte[]{1},limit.Token).ConfigureAwait(false);
            }
            catch(OperationCanceledException){ }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ArgumentException)
            {
                if(!stop.IsCancellationRequested)await Task.Delay(250).ConfigureAwait(false);
            }
        }
    }
}
