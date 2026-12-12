// KomariWinLink: この Windows PC の画面を PICO(KomariAR アプリ)へ送る小さな常駐アプリ。
//
//  - 全モニターを Windows Graphics Capture で取り込み、H.264 にして TCP で送る
//  - 仮想ディスプレイ(Virtual Display Driver)でモニターを増やすと、拡張ディスプレイとして VR に出る
//  - 通信は mac/KomariMacLink と同じ規格なので、PICO 側はそのまま受け取れる
//  - 操作は PC のマウスとキーボードで行う(PICO 側からのクリックと、PICO からの画面の追加はまだ無い)
//
// つなぎ方: PICO を USB でつなぐ。adb reverse はこのアプリが自動で設定する。
using KomariWinLink;
using Vortice.MediaFoundation;

var adbInterval = TimeSpan.FromSeconds(4);
// モニターの増減を見る間隔。送り始められなかったモニターの再試行も兼ねる(Mac 版の再試行に相当)
var pollInterval = TimeSpan.FromSeconds(2);

NativeInterop.UsePhysicalPixels();
MediaFactory.MFStartup();

var server = new LinkServer();
var displays = new DisplayManager(server);
var warnedUnsupported = false;

server.Connected += displays.Start;
server.Disconnected += displays.Stop;
server.MessageReceived += (header, _) =>
{
    if (header.Type == Protocol.Keyframe)
    {
        displays.RequestKeyframe(header.DisplayId);
    }
    else if ((header.Type is Protocol.AddDisplay or Protocol.RemoveDisplay or Protocol.Pointer) && !warnedUnsupported)
    {
        warnedUnsupported = true;
        Log.Write("PICO asked for clicks or display changes; the Windows version does not support them yet " +
                  "(add virtual displays with Virtual Driver Control instead)");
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
using var pollTimer = new Timer(_ => displays.Poll(), null, pollInterval, pollInterval);

var quit = new ManualResetEventSlim();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    quit.Set();
};
quit.Wait();

server.Dispose();
displays.Shutdown();
MediaFactory.MFShutdown();
return 0;
