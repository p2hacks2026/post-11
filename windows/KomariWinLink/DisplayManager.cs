using System.Text.Json;

namespace KomariWinLink;

/// <summary>
/// PICO がつながっている間、Windows のモニターをすべて送る。モニター 1 枚ごとに <see cref="DisplayStream"/> を 1 つ持つ。
/// 仮想ディスプレイ(Virtual Display Driver など)で増えたモニターも、本物と同じように送る。
/// モニターの増減と並びの変化は、定期的に一覧を見比べて見つける(<see cref="Poll"/>)。
/// </summary>
sealed class DisplayManager
{
    readonly LinkServer m_Server;
    readonly object m_Lock = new();
    readonly Dictionary<uint, DisplayStream> m_Streams = [];
    /// <summary>モニターごとの直前の失敗。同じ失敗を再試行のたびに出さないため。</summary>
    readonly Dictionary<string, string> m_LastErrors = [];
    /// <summary>ディスプレイごとの直前の作り直しの時刻と、次に作ってよい時刻。</summary>
    readonly Dictionary<uint, DateTime> m_LastRestart = [];
    readonly Dictionary<uint, DateTime> m_RetryAfter = [];
    /// <summary>実行中に GPU エンコードが失敗した画面。送信アプリを起動し直すまでソフトウェアを使う。</summary>
    readonly HashSet<uint> m_SoftwareOnlyDisplays = [];
    bool m_Active;
    /// <summary>前回見たモニターの構成(ハンドル・位置・大きさ・主画面)。</summary>
    HashSet<MonitorInfo> m_Layout = [];

    /// <summary>この間に 2 回作り直したら、次は <see cref="RestartBackoff"/> 待つ。</summary>
    static readonly TimeSpan RapidRestartWindow = TimeSpan.FromSeconds(10);
    static readonly TimeSpan RestartBackoff = TimeSpan.FromSeconds(3);

    public DisplayManager(LinkServer server) => m_Server = server;

    /// <summary>PICO がつながった。送り始め、一覧を送る。</summary>
    public void Start()
    {
        lock (m_Lock)
        {
            m_Active = true;
            DisposeAll();
            Refresh(sendList: true);
        }
    }

    /// <summary>PICO が切れた。送るのをやめる。</summary>
    public void Stop()
    {
        lock (m_Lock)
        {
            // 切断の知らせより先に新しい PICO がつながっていたら、その PICO 用の送信を止めない。
            if (m_Server.IsConnected)
                return;
            m_Active = false;
            DisposeAll();
        }
    }

    /// <summary>
    /// モニターの増減・並びの変化を見て、送るものを合わせる。送り始められなかったモニターはここで作り直しを試す。
    /// つながっている間、定期的に呼ぶ。
    /// </summary>
    public void Poll()
    {
        lock (m_Lock)
        {
            if (m_Active)
                Refresh(sendList: false);
        }
    }

    public void RequestKeyframe(uint displayId)
    {
        lock (m_Lock)
        {
            if (m_Streams.TryGetValue(displayId, out var stream))
                stream.RequestKeyframe();
        }
    }

    /// <summary>アプリを終えるとき。</summary>
    public void Shutdown()
    {
        lock (m_Lock)
        {
            m_Active = false;
            DisposeAll();
        }
    }

    void Restart(DisplayStream which, string reason, bool hardwareEncoderFailed)
    {
        lock (m_Lock)
        {
            var id = which.DisplayId;
            // すでに作り直したあとの古い知らせは無視する。
            if (!m_Active || !m_Streams.TryGetValue(id, out var current) || current != which)
                return;
            if (hardwareEncoderFailed)
                m_SoftwareOnlyDisplays.Add(id);
            var restartMessage = hardwareEncoderFailed ? "restarting with software encoding" : "restarting";
            Log.Write($"display {id}: {reason}; {restartMessage}");
            m_Streams.Remove(id);
            which.Dispose();

            // ソフトウェアへの切り替えはすぐ行う。同じ方式の再試行が続くときは間を空ける。
            var now = DateTime.UtcNow;
            if (!hardwareEncoderFailed && m_LastRestart.TryGetValue(id, out var last) && now - last < RapidRestartWindow)
                m_RetryAfter[id] = now + RestartBackoff;
            m_LastRestart[id] = now;

            Refresh(sendList: false);
            // モニターが外れた・待ちに入ったときは、PICO 側の窓も消す。作り直せたときは Refresh が一覧を送っている。
            if (!m_Streams.ContainsKey(id))
                SendDisplayList();
        }
    }

    void Refresh(bool sendList)
    {
        var monitors = new Dictionary<uint, MonitorInfo>();
        foreach (var monitor in NativeInterop.EnumerateMonitors())
            monitors.TryAdd(DisplayIdOf(monitor), monitor);
        var changed = sendList;

        // 構成が少しでも変わったら全部作り直す。モニターをつなぐと Windows が構成を組み直し、
        // 変わっていないように見えるモニターの取り込みも、知らせなしに止まることがある。
        var layout = monitors.Values.ToHashSet();
        if (!layout.SetEquals(m_Layout))
        {
            m_Layout = layout;
            foreach (var stream in m_Streams.Values)
                stream.Dispose();
            m_Streams.Clear();
            changed = true;
        }

        // 増えたモニター(と、前回送り始められなかったモニター)を送り始める。
        foreach (var (id, monitor) in monitors)
        {
            if (m_Streams.ContainsKey(id))
                continue;
            if (TryStart(id, monitor) is { } stream)
            {
                m_Streams[id] = stream;
                changed = true;
            }
        }

        if (changed)
            SendDisplayList();
    }

    DisplayStream? TryStart(uint id, MonitorInfo monitor)
    {
        if (m_RetryAfter.TryGetValue(id, out var retryAfter) && DateTime.UtcNow < retryAfter)
            return null;
        try
        {
            var stream = new DisplayStream(id, monitor, m_Server, allowHardwareEncoder: !m_SoftwareOnlyDisplays.Contains(id));
            try
            {
                stream.RestartNeeded += (reason, hardwareEncoderFailed) =>
                    ThreadPool.QueueUserWorkItem(_ => Restart(stream, reason, hardwareEncoderFailed));
                stream.Start();
            }
            catch
            {
                stream.Dispose();
                throw;
            }
            m_LastErrors.Remove(monitor.DeviceName);
            Log.Write($"display {id} ({monitor.DeviceName}{(monitor.IsPrimary ? ", main" : "")}): " +
                      $"sending {stream.Width}x{stream.Height} with {stream.EncoderName}");
            return stream;
        }
        catch (Exception e)
        {
            if (!m_LastErrors.TryGetValue(monitor.DeviceName, out var last) || last != e.Message)
                Log.Write($"display {id} ({monitor.DeviceName}): could not start sending (will retry): {e.Message}");
            m_LastErrors[monitor.DeviceName] = e.Message;
            return null;
        }
    }

    /// <summary>
    /// 画面 ID。Windows のデバイス名の番号(\\.\DISPLAY3 → 3)を使い、つなぎ直しても同じモニターは同じ ID になるようにする。
    /// </summary>
    static uint DisplayIdOf(MonitorInfo monitor)
    {
        var name = monitor.DeviceName;
        var digits = name.Length;
        while (digits > 0 && char.IsAsciiDigit(name[digits - 1]))
            digits--;
        if (digits < name.Length && uint.TryParse(name.AsSpan(digits), out var number) && number > 0)
            return number;

        // 番号の無い名前は、名前から決まる値にする。PICO 側は int で読むので 31 ビットに収め、
        // 0 は「全体あて」に使うので避ける。
        var hash = 2166136261u;
        foreach (var c in name)
            hash = (hash ^ c) * 16777619u;
        hash &= 0x7fffffff;
        return hash == 0 ? 1 : hash;
    }

    void SendDisplayList()
    {
        var displays = m_Streams.Values
            .OrderBy(s => s.DisplayId)
            .Select(s => new
            {
                id = s.DisplayId,
                name = s.Monitor.IsPrimary ? "Windows" : $"Display {s.DisplayId}",
                w = s.Width,
                h = s.Height,
                // PICO から消せないので、仮想ディスプレイも false にする(窓を閉じると隠すだけになる)。
                isVirtual = false,
                isMain = s.Monitor.IsPrimary,
                // Windows の並び(物理ピクセル、左上が原点)。PICO 側の最初の置き場所を決めるのに使う。
                x = s.Monitor.Left,
                y = s.Monitor.Top,
            })
            .ToArray();
        var json = JsonSerializer.SerializeToUtf8Bytes(new
        {
            displays,
            screenAccess = displays.Length > 0,
            // Windows 版は、PICO 側からのクリックと仮想ディスプレイの追加にまだ対応していない。
            canClick = false,
            canAdd = false,
        });
        m_Server.Send(Protocol.Displays, 0, 0, json);
    }

    void DisposeAll()
    {
        foreach (var stream in m_Streams.Values)
            stream.Dispose();
        m_Streams.Clear();
        m_LastErrors.Clear();
        m_LastRestart.Clear();
        m_RetryAfter.Clear();
    }
}
