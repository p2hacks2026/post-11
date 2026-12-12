// KomariWinLink: この Windows PC の画面を PICO(KomariAR アプリ)へ送る小さな常駐アプリ。
//
//  - 主ディスプレイを Windows Graphics Capture で取り込み、H.264 にして TCP で送る
//  - 通信は mac/KomariMacLink と同じ規格なので、PICO 側はそのまま受け取れる
//  - 操作は PC のマウスとキーボードで行う(PICO 側からのクリックと、仮想ディスプレイの追加はまだ無い)
//
// つなぎ方: PICO を USB でつなぐ。adb reverse はこのアプリが自動で設定する。
using System.Text.Json;
using KomariWinLink;
using Vortice.MediaFoundation;

const uint MainDisplayId = 1;
var adbInterval = TimeSpan.FromSeconds(4);

MediaFactory.MFStartup();

var server = new LinkServer();
var streamLock = new object();
DisplayStream? stream = null;
var warnedUnsupported = false;

void StartStream()
{
    lock (streamLock)
    {
        stream?.Dispose();
        stream = null;
        try
        {
            stream = new DisplayStream(MainDisplayId, NativeInterop.PrimaryMonitor(), server);
            stream.SourceSizeChanged += () => ThreadPool.QueueUserWorkItem(_ => RestartStream());
            Log.Write($"display {MainDisplayId}: sending {stream.Width}x{stream.Height} with {stream.EncoderName}");
        }
        catch (Exception e)
        {
            Log.Write($"could not start sending the screen: {e.Message}");
        }
        SendDisplayList();
    }
}

void RestartStream()
{
    lock (streamLock)
    {
        if (stream == null || !server.IsConnected)
            return;
        Log.Write("the display resolution changed; restarting");
        StartStream();
    }
}

void StopStream()
{
    lock (streamLock)
    {
        stream?.Dispose();
        stream = null;
    }
}

void SendDisplayList()
{
    var displays = stream == null
        ? []
        : new[]
        {
            new
            {
                id = stream.DisplayId, name = "Windows", w = stream.Width, h = stream.Height,
                isVirtual = false, isMain = true, x = 0, y = 0,
            },
        };
    var json = JsonSerializer.SerializeToUtf8Bytes(new
    {
        displays,
        screenAccess = stream != null,
        // Windows 版は、PICO 側からのクリックと仮想ディスプレイの追加にまだ対応していない。
        canClick = false,
        canAdd = false,
    });
    server.Send(Protocol.Displays, 0, 0, json);
}

server.Connected += StartStream;
server.Disconnected += StopStream;
server.MessageReceived += (header, _) =>
{
    if (header.Type == Protocol.Keyframe)
    {
        lock (streamLock)
        {
            if (stream?.DisplayId == header.DisplayId)
                stream.RequestKeyframe();
        }
    }
    else if ((header.Type is Protocol.AddDisplay or Protocol.RemoveDisplay or Protocol.Pointer) && !warnedUnsupported)
    {
        warnedUnsupported = true;
        Log.Write("PICO asked for clicks or display changes; the Windows version does not support them yet");
    }
};

try
{
    server.Start();
}
catch (System.Net.Sockets.SocketException e)
{
    Log.Write($"could not listen on port {Protocol.Port}: {e.Message} (is KomariWinLink already running?)");
    return 1;
}
Log.Write($"waiting for PICO on port {Protocol.Port} (USB). Press Ctrl+C to quit.");

var adb = AdbReverse.FindAdb();
if (adb == null)
    Log.Write("adb was not found. Install Android SDK Platform-Tools and add it to PATH.");
using var adbTimer = new Timer(_ =>
{
    if (adb != null && !server.IsConnected)
        AdbReverse.Run(adb);
}, null, TimeSpan.Zero, adbInterval);

var quit = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    quit.Set();
};
quit.Wait();

StopStream();
server.Dispose();
MediaFactory.MFShutdown();
return 0;
