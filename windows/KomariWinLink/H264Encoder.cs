using System.Diagnostics;
using System.Runtime.InteropServices;
using SharpGen.Runtime;
using Vortice.MediaFoundation;

namespace KomariWinLink;

/// <summary>
/// NV12 の 1 枚を H.264(Annex B、開始コード付き)にする。Media Foundation のエンコーダーを使い、
/// GPU のもの(ハードウェア)を先に試し、使えなければ Windows 標準のソフトウェアのものにする。
/// エンコードは専用のスレッドで行い、<see cref="LatestFrame"/> から最新の 1 枚を受け取る。
/// </summary>
sealed class H264Encoder : IDisposable
{
    // Windows SDK 10.0.22621 の mfapi.h で確かめた値
    static readonly Guid MFMediaType_Video = new("73646976-0000-0010-8000-00AA00389B71");
    static readonly Guid MFVideoFormat_NV12 = new("3231564E-0000-0010-8000-00AA00389B71");
    static readonly Guid MFVideoFormat_H264 = new("34363248-0000-0010-8000-00AA00389B71");
    static readonly Guid MF_MT_MAJOR_TYPE = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid MF_MT_SUBTYPE = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid MF_MT_FRAME_SIZE = new("1652c33d-d6b2-4012-b834-72030849a37d");
    static readonly Guid MF_MT_FRAME_RATE = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    static readonly Guid MF_MT_AVG_BITRATE = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    static readonly Guid MF_MT_INTERLACE_MODE = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    static readonly Guid MF_MT_PIXEL_ASPECT_RATIO = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    static readonly Guid MF_MT_MPEG_SEQUENCE_HEADER = new("3c036de7-3ad0-4c9e-9216-ee6d6ac21cb3");
    static readonly Guid MF_MT_MPEG2_PROFILE = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    static readonly Guid MFT_CATEGORY_VIDEO_ENCODER = new("f79eac7d-e545-4387-bdee-d647d7bde42a");

    const uint MFVideoInterlace_Progressive = 2;
    const uint eAVEncH264VProfile_High = 100;
    /// <summary>キーフレームは PICO から頼まれたときだけ出す(Mac 版と同じく、ほぼ入れない間隔にする)。</summary>
    const uint KeyframeInterval = 36000;
    /// <summary>キーフレームを頼んで出させられないエンコーダーでの間隔 [秒]。映像の止まる時間の上限になる。</summary>
    const int FallbackKeyframeSeconds = 2;
    /// <summary>画面が止まっていてもキーフレームを頼まれたら、直前の 1 枚をもう一度エンコードするまでの待ち時間。</summary>
    static readonly TimeSpan IdleResendWait = TimeSpan.FromMilliseconds(100);

    readonly IMFTransform m_Transform;
    readonly CodecApi? m_CodecApi;
    readonly bool m_CanForceKeyframe;
    readonly IMFMediaEventGenerator? m_Events;   // 非同期のエンコーダー(GPU のものに多い)のときだけ
    readonly bool m_ProvidesSamples;
    readonly int m_OutputBufferSize;
    readonly long m_FrameDuration;
    readonly LatestFrame m_Frames;
    readonly List<Thread> m_Threads = [];
    readonly Stopwatch m_Clock = Stopwatch.StartNew();
    /// <summary>非同期のエンコーダーで、入力と出力を別のスレッドから同時に呼ばないための鍵。</summary>
    readonly object m_TransformLock = new();
    /// <summary>非同期のエンコーダーが「入力をください」と言った回数のうち、まだ応えていない分。</summary>
    readonly SemaphoreSlim m_InputRequests = new(0);
    byte[] m_SequenceHeader = [];
    byte[]? m_LastFrame;
    volatile bool m_KeyframeRequested = true;
    volatile bool m_Stopping;
    int m_FailureReported;

    /// <summary>使っているエンコーダーの名前(表示用)。</summary>
    public string Name { get; }

    public bool UsesHardware { get; }

    /// <summary>1 フレーム分の H.264 ができたとき(エンコード用のスレッド上)。2 つ目はキーフレームかどうか。</summary>
    public event Action<byte[], bool>? PacketReady;

    /// <summary>エンコードが続けられなくなったとき。1 回だけ呼ばれる。</summary>
    public event Action<string>? Failed;

    public H264Encoder(int width, int height, int framesPerSecond, int bitRate, LatestFrame frames, bool allowHardware)
    {
        m_FrameDuration = TimeSpan.TicksPerSecond / framesPerSecond;
        m_Frames = frames;

        (m_Transform, m_CodecApi, var isAsync, UsesHardware, Name) =
            CreateTransform(width, height, framesPerSecond, bitRate, allowHardware);
        try
        {
            m_CanForceKeyframe = m_CodecApi?.IsSupported(CodecApi.ForceKeyFrame) ?? false;
            if (!m_CanForceKeyframe)
                Log.Write($"{Name} cannot make keyframes on request; sending one every {FallbackKeyframeSeconds} s instead");
            if (isAsync)
                m_Events = m_Transform.QueryInterface<IMFMediaEventGenerator>();

            var info = m_Transform.GetOutputStreamInfo(0);
            m_ProvidesSamples = (info.Flags & (int)(OutputStreamInfoFlags.OutputStreamProvidesSamples
                                                     | OutputStreamInfoFlags.OutputStreamCanProvideSamples)) != 0;
            m_OutputBufferSize = Math.Max(info.Size, width * height);
            ReadSequenceHeader();
        }
        catch
        {
            m_Events?.Dispose();
            m_CodecApi?.Dispose();
            m_Transform.Dispose();
            throw;
        }

        if (m_Events != null)
        {
            m_Threads.Add(new Thread(EventLoop) { IsBackground = true, Name = "encode-events" });
            m_Threads.Add(new Thread(FeedLoop) { IsBackground = true, Name = "encode-input" });
        }
        else
        {
            m_Threads.Add(new Thread(SyncLoop) { IsBackground = true, Name = "encode" });
        }
    }

    /// <summary>エンコードを始める。イベントを登録してから呼ぶ(最初のキーフレームを取りこぼさないため)。</summary>
    public void Start()
    {
        foreach (var thread in m_Threads)
            thread.Start();
    }

    /// <summary>次の 1 枚をキーフレームにする(PICO が途中から受け始めたときや、詰まりから戻るとき)。</summary>
    public void RequestKeyframe() => m_KeyframeRequested = true;

    /// <summary>使用できるエンコーダーを探して設定する。GPU が許可されていれば先に試す。</summary>
    static (IMFTransform, CodecApi?, bool IsAsync, bool UsesHardware, string Name) CreateTransform(
        int width, int height, int framesPerSecond, int bitRate, bool allowHardware)
    {
        var errors = new List<string>();
        foreach (var hardware in new[] { true, false })
        {
            if (hardware && !allowHardware)
                continue;

            var flags = hardware
                ? EnumFlag.EnumFlagHardware | EnumFlag.EnumFlagSortandfilter
                : EnumFlag.EnumFlagSyncmft | EnumFlag.EnumFlagLocalmft | EnumFlag.EnumFlagSortandfilter;
            var activates = EnumerateEncoders(flags);
            try
            {
                foreach (var activate in activates)
                {
                    var name = FriendlyName(activate);
                    IMFTransform? transform = null;
                    CodecApi? codecApi = null;
                    try
                    {
                        transform = activate.ActivateObject<IMFTransform>();
                        // 非同期のエンコーダーは、形式を決める前に「分かって使う」と伝えないと受け付けない。
                        var isAsync = UnlockIfAsync(transform);
                        // ビットレートなどは、形式を決める前に入れておくエンコーダーがある。
                        codecApi = CodecApi.From(transform.NativePointer);
                        Configure(codecApi, bitRate, framesPerSecond);
                        SetTypes(transform, width, height, framesPerSecond, bitRate);
                        // GPU の同時に使える数の上限などは、ここで初めて失敗することがある。その場合も次の候補へ進む。
                        transform.ProcessMessage(TMessageType.MessageNotifyBeginStreaming, UIntPtr.Zero);
                        transform.ProcessMessage(TMessageType.MessageNotifyStartOfStream, UIntPtr.Zero);
                        foreach (var other in errors)
                            Log.Write($"skipped encoder: {other}");
                        return (transform, codecApi, isAsync, hardware, hardware ? $"{name} (GPU)" : $"{name} (software)");
                    }
                    catch (SharpGenException e)
                    {
                        errors.Add($"{name}: {e.Message}");
                        codecApi?.Dispose();
                        transform?.Dispose();
                    }
                }
            }
            finally
            {
                foreach (var activate in activates)
                    activate.Dispose();
            }
        }
        throw new InvalidOperationException("no H.264 encoder could be used: " + string.Join("; ", errors));
    }

    static List<IMFActivate> EnumerateEncoders(EnumFlag flags)
    {
        var input = new RegisterTypeInfo { GuidMajorType = MFMediaType_Video, GuidSubtype = MFVideoFormat_NV12 };
        var output = new RegisterTypeInfo { GuidMajorType = MFMediaType_Video, GuidSubtype = MFVideoFormat_H264 };
        var result = new List<IMFActivate>();
        MediaFactory.MFTEnumEx(MFT_CATEGORY_VIDEO_ENCODER, (uint)flags, input, output, out var array, out var count);
        if (array == IntPtr.Zero)
            return result;
        for (var i = 0; i < count; i++)
            result.Add(new IMFActivate(Marshal.ReadIntPtr(array, i * IntPtr.Size)));
        Marshal.FreeCoTaskMem(array);
        return result;
    }

    static string FriendlyName(IMFActivate activate)
    {
        try
        {
            return activate.GetString(TransformAttributeKeys.MftFriendlyNameAttribute) ?? "unknown encoder";
        }
        catch (SharpGenException)
        {
            return "unknown encoder";   // 名前が登録されていないエンコーダー
        }
    }

    /// <summary>非同期のエンコーダー(GPU のものに多い)なら使えるようにして true を返す。</summary>
    static bool UnlockIfAsync(IMFTransform transform)
    {
        IMFAttributes? attributes;
        try
        {
            attributes = transform.Attributes;
        }
        catch (SharpGenException)
        {
            return false;   // 属性を持たないエンコーダーは同期のもの
        }
        using (attributes)
        {
            if (attributes == null || GetUInt32(attributes, TransformAttributeKeys.TransformAsync) == 0)
                return false;
            attributes.Set(TransformAttributeKeys.TransformAsyncUnlock, 1u);
            return true;
        }
    }

    /// <summary>遅れを小さくする設定。対応していない項目は飛ばす。</summary>
    static void Configure(CodecApi? codecApi, int bitRate, int framesPerSecond)
    {
        if (codecApi == null)
            return;
        codecApi.Set(CodecApi.RateControlMode, CodecApi.RateControlCbr);
        codecApi.Set(CodecApi.MeanBitRate, (uint)bitRate);
        codecApi.Set(CodecApi.LowLatencyMode, true);
        codecApi.Set(CodecApi.BPictureCount, 0u);
        // 頼めばキーフレームを出せるなら間隔を長くし、出せないなら短くして、詰まりや途中からの受信でも数秒で戻るようにする。
        var interval = codecApi.IsSupported(CodecApi.ForceKeyFrame)
            ? KeyframeInterval
            : (uint)(framesPerSecond * FallbackKeyframeSeconds);
        codecApi.Set(CodecApi.GopSize, interval);
    }

    /// <summary>出力(H.264)→ 入力(NV12)の順に形式を決める。エンコーダーは出力を先に決める決まり。</summary>
    static void SetTypes(IMFTransform transform, int width, int height, int framesPerSecond, int bitRate)
    {
        var frameSize = ((ulong)width << 32) | (uint)height;
        var frameRate = ((ulong)framesPerSecond << 32) | 1u;
        var squarePixels = (1ul << 32) | 1u;

        using (var output = MediaFactory.MFCreateMediaType())
        {
            output.Set(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            output.Set(MF_MT_SUBTYPE, MFVideoFormat_H264);
            output.Set(MF_MT_AVG_BITRATE, (uint)bitRate);
            output.Set(MF_MT_FRAME_SIZE, frameSize);
            output.Set(MF_MT_FRAME_RATE, frameRate);
            output.Set(MF_MT_PIXEL_ASPECT_RATIO, squarePixels);
            output.Set(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
            output.Set(MF_MT_MPEG2_PROFILE, eAVEncH264VProfile_High);
            transform.SetOutputType(0, output, 0);
        }
        using (var input = MediaFactory.MFCreateMediaType())
        {
            input.Set(MF_MT_MAJOR_TYPE, MFMediaType_Video);
            input.Set(MF_MT_SUBTYPE, MFVideoFormat_NV12);
            input.Set(MF_MT_FRAME_SIZE, frameSize);
            input.Set(MF_MT_FRAME_RATE, frameRate);
            input.Set(MF_MT_PIXEL_ASPECT_RATIO, squarePixels);
            input.Set(MF_MT_INTERLACE_MODE, MFVideoInterlace_Progressive);
            transform.SetInputType(0, input, 0);
        }
    }

    static uint GetUInt32(IMFAttributes attributes, Guid key)
    {
        try
        {
            return attributes.GetUInt32(key);
        }
        catch (SharpGenException)
        {
            return 0;   // 項目が無い
        }
    }

    /// <summary>SPS / PPS(デコーダーが途中から始めるのに要る情報)を、出力の形式から読んでおく。</summary>
    void ReadSequenceHeader()
    {
        try
        {
            using var type = m_Transform.GetOutputCurrentType(0);
            m_SequenceHeader = type.GetBlob(MF_MT_MPEG_SEQUENCE_HEADER);
        }
        catch (SharpGenException)
        {
            m_SequenceHeader = [];   // 出力の中に毎回入れてくるエンコーダーもある
        }
    }

    /// <summary>次に渡す 1 枚を待つ。画面が止まっていてもキーフレームを頼まれていれば、直前の 1 枚をもう一度使う。</summary>
    byte[]? NextFrame()
    {
        while (!m_Stopping)
        {
            var frame = m_Frames.Take(IdleResendWait);
            if (frame != null)
                return m_LastFrame = frame;
            if (m_Frames.IsClosed)
                return null;
            if (m_KeyframeRequested && m_LastFrame != null)
                return m_LastFrame;
        }
        return null;
    }

    /// <summary>同期のエンコーダー(ソフトウェア): 1 枚入れたら、出せるだけ取り出す。</summary>
    void SyncLoop()
    {
        RunGuarded(() =>
        {
            while (NextFrame() is { } frame)
            {
                Feed(frame);
                while (Drain()) { }
            }
        });
    }

    /// <summary>
    /// 非同期のエンコーダー(GPU): できあがりの知らせ(HaveOutput)を受けたらすぐ取り出す。
    /// 入力の求め(NeedInput)は数えるだけにして、画面が止まっている間も取り出しを待たせない。
    /// </summary>
    void EventLoop()
    {
        RunGuarded(() =>
        {
            while (!m_Stopping)
            {
                using var mediaEvent = m_Events!.GetEvent(0);
                switch (mediaEvent.EventType)
                {
                    case MediaEventTypes.TransformNeedInput:
                        m_InputRequests.Release();
                        break;
                    case MediaEventTypes.TransformHaveOutput:
                        lock (m_TransformLock)
                            Drain();
                        break;
                }
            }
        });
    }

    /// <summary>非同期のエンコーダー: 求められた分だけ、次の 1 枚が来たら入れる。</summary>
    void FeedLoop()
    {
        RunGuarded(() =>
        {
            while (true)
            {
                m_InputRequests.Wait();
                if (NextFrame() is not { } frame)
                    return;
                lock (m_TransformLock)
                    Feed(frame);
            }
        });
    }

    void RunGuarded(Action loop)
    {
        try
        {
            loop();
        }
        catch (SharpGenException) when (m_Stopping)
        {
            // 止めるときに MFShutdownObject で GetEvent の待ちを解いたものなど
        }
        catch (SharpGenException e)
        {
            Log.Write($"encoder failed: {e.Message}");
            if (Interlocked.Exchange(ref m_FailureReported, 1) == 0)
                Failed?.Invoke(e.Message);
        }
    }

    void Feed(byte[] frame)
    {
        if (m_KeyframeRequested)
        {
            m_KeyframeRequested = false;
            if (m_CanForceKeyframe)
                m_CodecApi!.Set(CodecApi.ForceKeyFrame, 1u);
        }

        using var buffer = MediaFactory.MFCreateMemoryBuffer(frame.Length);
        buffer.Lock(out var pointer, out _, out _);
        try
        {
            Marshal.Copy(frame, 0, pointer, frame.Length);
        }
        finally
        {
            buffer.Unlock();
        }
        buffer.CurrentLength = frame.Length;

        using var sample = MediaFactory.MFCreateSample();
        sample.AddBuffer(buffer);
        sample.SampleTime = m_Clock.Elapsed.Ticks;
        sample.SampleDuration = m_FrameDuration;
        m_Transform.ProcessInput(0, sample, 0);
    }

    /// <summary>出力を 1 つ取り出して送る。もう出せるものが無ければ false。</summary>
    bool Drain()
    {
        while (true)
        {
            IMFSample? ownSample = null;
            if (!m_ProvidesSamples)
            {
                ownSample = MediaFactory.MFCreateSample();
                using var outBuffer = MediaFactory.MFCreateMemoryBuffer(m_OutputBufferSize);
                ownSample.AddBuffer(outBuffer);
            }

            var output = new OutputDataBuffer { StreamID = 0, Sample = ownSample! };
            var result = m_Transform.ProcessOutput(ProcessOutputFlags.None, 1, ref output, out _);
            try
            {
                if (result == ResultCode.TransformNeedMoreInput)
                    return false;
                if (result == ResultCode.TransformStreamChange)
                {
                    // 出力の形式を決め直すよう頼まれた。エンコーダーが示す形式をそのまま使い、同じ出力をもう一度取りにいく
                    // (非同期のエンコーダーは、この出力について知らせを出し直さない)。
                    using var type = m_Transform.GetOutputAvailableType(0, 0);
                    m_Transform.SetOutputType(0, type, 0);
                    ReadSequenceHeader();
                    continue;
                }
                result.CheckError();

                var packet = ReadSample(output.Sample, out var isKeyframe);
                if (packet.Length > 0)
                    PacketReady?.Invoke(packet, isKeyframe);
                return true;
            }
            finally
            {
                if (output.Sample != null && output.Sample != ownSample)
                    output.Sample.Dispose();
                ownSample?.Dispose();
                output.Events?.Dispose();
            }
        }
    }

    byte[] ReadSample(IMFSample sample, out bool isKeyframe)
    {
        using var buffer = sample.ConvertToContiguousBuffer();
        buffer.Lock(out var pointer, out _, out var length);
        byte[] data;
        try
        {
            data = new byte[length];
            Marshal.Copy(pointer, data, 0, length);
        }
        finally
        {
            buffer.Unlock();
        }

        AnnexB.Inspect(data, out isKeyframe, out var hasSequenceHeader);
        // デコーダーが途中から始められるよう、キーフレームの前には SPS / PPS を必ず付ける(Mac 版と同じ)。
        if (isKeyframe && !hasSequenceHeader && m_SequenceHeader.Length > 0)
            return [.. m_SequenceHeader, .. data];
        return data;
    }

    public void Dispose()
    {
        m_Stopping = true;
        m_Frames.Close();
        m_InputRequests.Release();
        if (m_Events != null)
        {
            try
            {
                MediaFactory.MFShutdownObject(m_Transform);   // 非同期の GetEvent の待ちを解く
            }
            catch (SharpGenException e)
            {
                Log.Write($"could not shut down the encoder: {e.Message}");
            }
        }
        foreach (var thread in m_Threads)
        {
            if (thread.IsAlive)
                thread.Join();
        }
        m_Events?.Dispose();
        m_CodecApi?.Dispose();
        m_Transform.Dispose();
        m_InputRequests.Dispose();
    }
}
