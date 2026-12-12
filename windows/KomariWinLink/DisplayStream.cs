namespace KomariWinLink;

/// <summary>1 枚のディスプレイ: 取り込み → H.264 → PICO へ送る。</summary>
sealed class DisplayStream : IDisposable
{
    const int MaxCaptureWidth = 1920;   // これより広いディスプレイは縮めて送る(Mac 版と同じ)
    const int FramesPerSecond = 60;
    const int MaxBitRate = 24_000_000;

    readonly ScreenCapturer m_Capturer;
    readonly H264Encoder m_Encoder;

    public uint DisplayId { get; }
    /// <summary>送っているモニター。</summary>
    public MonitorInfo Monitor { get; }
    public int Width => m_Capturer.Width;
    public int Height => m_Capturer.Height;
    public string EncoderName => m_Encoder.Name;

    /// <summary>作り直しが必要になった理由と、GPU エンコーダーの失敗かどうかを通知する。</summary>
    public event Action<string, bool>? RestartNeeded;

    public DisplayStream(uint displayId, MonitorInfo monitor, LinkServer server, bool allowHardwareEncoder)
    {
        DisplayId = displayId;
        Monitor = monitor;
        m_Capturer = new ScreenCapturer(monitor.Handle, MaxCaptureWidth, FramesPerSecond);
        try
        {
            var bitRate = Math.Min(Width * Height * 8, MaxBitRate);   // Mac 版と同じ決め方
            m_Encoder = new H264Encoder(Width, Height, FramesPerSecond, bitRate, m_Capturer.Frames, allowHardwareEncoder);
        }
        catch
        {
            m_Capturer.Dispose();
            throw;
        }
        m_Encoder.PacketReady += (packet, isKeyframe) =>
            server.SendVideo(DisplayId, packet, isKeyframe, m_Encoder.RequestKeyframe);
        m_Encoder.Failed += reason => RestartNeeded?.Invoke($"encoder failed: {reason}", m_Encoder.UsesHardware);
        m_Capturer.RestartNeeded += reason => RestartNeeded?.Invoke(reason, false);
    }

    /// <summary>送り始める。<see cref="RestartNeeded"/> を登録してから呼ぶ。</summary>
    public void Start()
    {
        m_Encoder.Start();
        m_Capturer.Start();
    }

    public void RequestKeyframe() => m_Encoder.RequestKeyframe();

    public void Dispose()
    {
        // 取り込みを先に止めると、エンコーダーの待ちも解ける。
        m_Capturer.Dispose();
        m_Encoder.Dispose();
    }
}
