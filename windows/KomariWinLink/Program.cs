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
// 送り始められなかったとき・止まったときに、つながっている間は作り直しを試す間隔(Mac 版の再試行に相当)
var retryInterval = TimeSpan.FromSeconds(2);

MediaFactory.MFStartup();

var server = new LinkServer();
var streamLock = new object();
DisplayStream? stream = null;
string? lastStartError = null;
var warnedUnsupported = false;

void StartStream()
{
    lock (streamLock)
    {
        DisposeStream();
        try
        {
            var created = new DisplayStream(MainDisplayId, NativeInterop.PrimaryMonitor(), server);
            created.RestartNeeded += reason => ThreadPool.QueueUserWorkItem(_ => RestartStream(created, reason));
            created.Start();
            stream = created;
            lastStartError = null;
            Log.Write($"display {MainDisplayId}: sending {created.Width}x{created.Height} with {created.EncoderName}");
        }
        catch (Exception e)
        {
            // 同じ失敗を再試行のたびに出さない。
            if (e.Message != lastStartError)
                Log.Write($"could not start sending the screen (retrying every {retryInterval.TotalSeconds:0} s): {e.Message}");
            lastStartError = e.Message;
        }
        SendDisplayList();
    }
}

void RestartStream(DisplayStream which, string reason)
{
    lock (streamLock)
    {
        // すでに作り直したあとの古い知らせは無視する。
        if (stream != which || !server.IsConnected)
            return;
        Log.Write($"{reason}; restarting");
        StartStream();
    }
}

// 送り始められていない間、作り直しを試す。
void RetryIfStopped()
{
    lock (streamLock)
    {
        if (stream == null && server.IsConnected)
            StartStream();
    }
}

void StopStream()
{
    lock (streamLock)
    {
        // 切断の知らせより先に新しい PICO がつながっていたら、その PICO 用の送信を止めない。
        if (server.IsConnected)
            return;
        DisposeStream();
    }
}

void DisposeStream()
{
    stream?.Dispose();
    stream = null;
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
using var retryTimer = new Timer(_ => RetryIfStopped(), null, retryInterval, retryInterval);

var quit = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    quit.Set();
};
quit.Wait();

server.Dispose();
lock (streamLock)
    DisposeStream();
MediaFactory.MFShutdown();
return 0;
