using System.Diagnostics;
using System.Runtime.InteropServices;
using Vortice.Direct3D;
using Vortice.Direct3D11;
using Vortice.DXGI;
using Windows.Graphics;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX;

namespace KomariWinLink;

/// <summary>
/// モニター 1 枚を Windows Graphics Capture で取り込み、エンコーダーに渡せる NV12(YUV 4:2:0)にする。
/// 縮小と色の変換は GPU(Direct3D 11 のビデオプロセッサー)で行い、CPU には変換後の 1 枚だけを読み出す。
/// 取り込みは画面が変わったときだけ届くので、変換は届いたときに最大 fps 回だけ行う。
/// </summary>
sealed class ScreenCapturer : IDisposable
{
    [DllImport("winmm.dll")]
    static extern uint timeBeginPeriod(uint period);

    [DllImport("winmm.dll")]
    static extern uint timeEndPeriod(uint period);

    readonly ID3D11Device m_Device;
    readonly ID3D11DeviceContext m_Context;
    readonly ID3D11VideoDevice m_VideoDevice;
    readonly ID3D11VideoContext m_VideoContext;
    readonly ID3D11VideoProcessorEnumerator m_ProcessorEnumerator;
    readonly ID3D11VideoProcessor m_Processor;
    readonly ID3D11Texture2D m_Source;      // 取り込んだ 1 枚の写し(BGRA、モニターの大きさ)
    readonly ID3D11Texture2D m_Converted;   // 縮小・変換後(NV12、送る大きさ)
    readonly ID3D11Texture2D m_Staging;     // CPU で読むための写し
    readonly ID3D11VideoProcessorInputView m_InputView;
    readonly ID3D11VideoProcessorOutputView m_OutputView;
    readonly object m_ContextLock = new();

    readonly GraphicsCaptureItem m_Item;
    readonly Direct3D11CaptureFramePool m_FramePool;
    readonly GraphicsCaptureSession m_Session;
    readonly SizeInt32 m_SourceSize;

    readonly AutoResetEvent m_FrameArrived = new(false);
    readonly Thread m_ConvertThread;
    readonly TimeSpan m_FrameInterval;
    volatile bool m_Stopping;
    bool m_HasSource;
    int m_SizeChangeReported;

    /// <summary>送る映像の幅と高さ(偶数)。</summary>
    public int Width { get; }
    public int Height { get; }

    /// <summary>変換済みの最新の 1 枚(NV12、幅 = Width の詰めた並び)。</summary>
    public LatestFrame Frames { get; }

    /// <summary>モニターの解像度が変わり、作り直しが必要になったとき。</summary>
    public event Action? SourceSizeChanged;

    public ScreenCapturer(IntPtr monitor, int maxWidth, int framesPerSecond)
    {
        m_FrameInterval = TimeSpan.FromSeconds(1.0 / framesPerSecond);

        D3D11.D3D11CreateDevice(null, DriverType.Hardware,
            DeviceCreationFlags.BgraSupport | DeviceCreationFlags.VideoSupport,
            [FeatureLevel.Level_11_0], out m_Device!, out m_Context!).CheckError();
        // 取り込み(WinRT)も同じデバイスを別のスレッドから使うので、守りを入れる。
        using (var multithread = m_Device.QueryInterface<ID3D11Multithread>())
            multithread.SetMultithreadProtected(true);
        m_VideoDevice = m_Device.QueryInterface<ID3D11VideoDevice>();
        m_VideoContext = m_Context.QueryInterface<ID3D11VideoContext>();

        m_Item = NativeInterop.CreateItemForMonitor(monitor);
        m_SourceSize = m_Item.Size;
        (Width, Height) = OutputSize(m_SourceSize.Width, m_SourceSize.Height, maxWidth);

        m_Source = m_Device.CreateTexture2D(new Texture2DDescription(Format.B8G8R8A8_UNorm,
            (uint)m_SourceSize.Width, (uint)m_SourceSize.Height, 1, 1, BindFlags.RenderTarget | BindFlags.ShaderResource));
        m_Converted = m_Device.CreateTexture2D(new Texture2DDescription(Format.NV12,
            (uint)Width, (uint)Height, 1, 1, BindFlags.RenderTarget));
        m_Staging = m_Device.CreateTexture2D(new Texture2DDescription(Format.NV12,
            (uint)Width, (uint)Height, 1, 1, BindFlags.None, ResourceUsage.Staging, CpuAccessFlags.Read));

        var content = new VideoProcessorContentDescription
        {
            InputFrameFormat = VideoFrameFormat.Progressive,
            InputFrameRate = new Rational((uint)framesPerSecond, 1),
            InputWidth = (uint)m_SourceSize.Width,
            InputHeight = (uint)m_SourceSize.Height,
            OutputFrameRate = new Rational((uint)framesPerSecond, 1),
            OutputWidth = (uint)Width,
            OutputHeight = (uint)Height,
            Usage = VideoUsage.PlaybackNormal,
        };
        m_VideoDevice.CreateVideoProcessorEnumerator(ref content, out m_ProcessorEnumerator!).CheckError();
        m_VideoDevice.CreateVideoProcessor(m_ProcessorEnumerator, 0, out m_Processor!).CheckError();
        m_VideoDevice.CreateVideoProcessorInputView(m_Source, m_ProcessorEnumerator, new VideoProcessorInputViewDescription
        {
            ViewDimension = VideoProcessorInputViewDimension.Texture2D,
            Texture2D = new Texture2DVideoProcessorInputView { MipSlice = 0, ArraySlice = 0 },
        }, out m_InputView!).CheckError();
        m_VideoDevice.CreateVideoProcessorOutputView(m_Converted, m_ProcessorEnumerator, new VideoProcessorOutputViewDescription
        {
            ViewDimension = VideoProcessorOutputViewDimension.Texture2D,
            Texture2D = new Texture2DVideoProcessorOutputView { MipSlice = 0 },
        }, out m_OutputView!).CheckError();

        Frames = new LatestFrame(Width * Height * 3 / 2);

        using (var dxgiDevice = m_Device.QueryInterface<IDXGIDevice>())
        {
            var winrtDevice = NativeInterop.CreateWinRTDevice(dxgiDevice.NativePointer);
            m_FramePool = Direct3D11CaptureFramePool.CreateFreeThreaded(winrtDevice,
                DirectXPixelFormat.B8G8R8A8UIntNormalized, 2, m_SourceSize);
        }
        m_FramePool.FrameArrived += OnFrameArrived;
        m_Session = m_FramePool.CreateCaptureSession(m_Item);
        m_Session.IsCursorCaptureEnabled = true;
        TryHideBorder(m_Session);

        timeBeginPeriod(1);   // 変換の間隔を 1 ms 単位で守るため
        m_ConvertThread = new Thread(ConvertLoop) { IsBackground = true, Name = "convert" };
        m_ConvertThread.Start();
        m_Session.StartCapture();
    }

    /// <summary>幅を maxWidth までに縮め、H.264(4:2:0)が扱える偶数にそろえる(Mac 版と同じ決め方)。</summary>
    static (int, int) OutputSize(int width, int height, int maxWidth)
    {
        if (width > maxWidth)
        {
            height = (int)Math.Round(height * (double)maxWidth / width);
            width = maxWidth;
        }
        return (Math.Max(width & ~1, 2), Math.Max(height & ~1, 2));
    }

    /// <summary>取り込み中を示す黄色い枠を消す。Windows 11 からの機能なので、古い Windows では枠が出たままになる。</summary>
    static void TryHideBorder(GraphicsCaptureSession session)
    {
        if (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
            return;
        try
        {
            session.IsBorderRequired = false;
        }
        catch (Exception e) when (e is UnauthorizedAccessException or COMException)
        {
            Log.Write($"capture border stays on: {e.Message}");
        }
    }

    void OnFrameArrived(Direct3D11CaptureFramePool sender, object args)
    {
        using var frame = sender.TryGetNextFrame();
        if (frame == null || m_Stopping)
            return;

        if (frame.ContentSize.Width != m_SourceSize.Width || frame.ContentSize.Height != m_SourceSize.Height)
        {
            // 作り直されるまでフレームは届き続けるので、知らせるのは 1 回だけ。
            if (Interlocked.Exchange(ref m_SizeChangeReported, 1) == 0)
                SourceSizeChanged?.Invoke();
            return;
        }

        var texturePointer = NativeInterop.GetTexturePointer(frame.Surface, typeof(ID3D11Texture2D).GUID);
        using var texture = new ID3D11Texture2D(texturePointer);
        lock (m_ContextLock)
        {
            // 取り込み用の置き場はすぐ返す必要があるので、GPU 上で写しておき、変換は別のスレッドで行う。
            m_Context.CopyResource(m_Source, texture);
            m_HasSource = true;
        }
        m_FrameArrived.Set();
    }

    void ConvertLoop()
    {
        var clock = Stopwatch.StartNew();
        var lastConvert = TimeSpan.MinValue;
        while (true)
        {
            m_FrameArrived.WaitOne();
            if (m_Stopping)
                return;

            var wait = lastConvert + m_FrameInterval - clock.Elapsed;
            if (wait > TimeSpan.Zero)
                Thread.Sleep(wait);
            if (m_Stopping)
                return;
            lastConvert = clock.Elapsed;

            lock (m_ContextLock)
            {
                if (!m_HasSource)
                    continue;
                m_VideoContext.VideoProcessorBlt(m_Processor, m_OutputView, 0, 1,
                    [new VideoProcessorStream { Enable = true, InputSurface = m_InputView }]);
                m_Context.CopyResource(m_Staging, m_Converted);
                CopyStagingTo(Frames.WriteBuffer);
            }
            Frames.Publish();
        }
    }

    /// <summary>NV12 の写しを、行の余白を詰めて配列に移す(Y の面 → UV の面の順)。</summary>
    unsafe void CopyStagingTo(byte[] destination)
    {
        var mapped = m_Context.Map(m_Staging, 0, MapMode.Read, Vortice.Direct3D11.MapFlags.None);
        try
        {
            var source = (byte*)mapped.DataPointer;
            var pitch = (int)mapped.RowPitch;
            var rows = Height + Height / 2;   // Y の行のあとに、半分の高さの UV の行が続く
            fixed (byte* target = destination)
            {
                for (var row = 0; row < rows; row++)
                    Buffer.MemoryCopy(source + row * pitch, target + row * Width, Width, Width);
            }
        }
        finally
        {
            m_Context.Unmap(m_Staging, 0);
        }
    }

    public void Dispose()
    {
        m_Stopping = true;
        m_FrameArrived.Set();
        m_Session.Dispose();
        m_FramePool.Dispose();
        m_ConvertThread.Join();
        timeEndPeriod(1);
        Frames.Close();

        m_OutputView.Dispose();
        m_InputView.Dispose();
        m_Processor.Dispose();
        m_ProcessorEnumerator.Dispose();
        m_Staging.Dispose();
        m_Converted.Dispose();
        m_Source.Dispose();
        m_VideoContext.Dispose();
        m_VideoDevice.Dispose();
        m_Context.Dispose();
        m_Device.Dispose();
        m_FrameArrived.Dispose();
    }
}
