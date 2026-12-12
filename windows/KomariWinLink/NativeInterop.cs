using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace KomariWinLink;

/// <summary>モニター 1 枚。DeviceName は Windows が付ける名前(\\.\DISPLAY1 など)。</summary>
readonly record struct MonitorInfo(IntPtr Handle, string DeviceName, int Left, int Top, int Width, int Height, bool IsPrimary);

/// <summary>
/// Windows の API の呼び出し。WinRT(Windows Graphics Capture)と Direct3D 11 の橋渡し。C# の投影に無い COM の口を、関数表を直接たどって呼ぶ。
/// IID は Windows SDK 10.0.22621 のヘッダーで確かめた値。
/// </summary>
static unsafe class NativeInterop
{
    static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    const uint MONITORINFOF_PRIMARY = 1;
    static readonly IntPtr DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2 = -4;

    delegate bool MonitorEnumProc(IntPtr monitor, IntPtr hdc, IntPtr rect, IntPtr data);

    [DllImport("user32.dll")]
    static extern bool EnumDisplayMonitors(IntPtr hdc, IntPtr clip, MonitorEnumProc callback, IntPtr data);

    // 構造体はポインターで渡し、文字列の変換(マーシャリング)を通さない。DeviceName を UTF-16 のまま受け取るため。
    [DllImport("user32.dll")]
    static extern bool GetMonitorInfoW(IntPtr monitor, MONITORINFOEXW* info);

    [DllImport("user32.dll")]
    static extern bool SetProcessDpiAwarenessContext(IntPtr value);

    [DllImport("d3d11.dll")]
    static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll")]
    static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string source, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct MONITORINFOEXW
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
        public fixed char DeviceName[32];
    }

    /// <summary>
    /// モニターの位置と大きさを、拡大率で換算しない物理ピクセルで受け取るようにする。
    /// これをしないと、拡大率 150% などのモニターで並びと大きさがずれる。起動直後に 1 回呼ぶ。
    /// </summary>
    public static void UsePhysicalPixels()
    {
        if (!SetProcessDpiAwarenessContext(DPI_AWARENESS_CONTEXT_PER_MONITOR_AWARE_V2))
            Log.Write("could not switch to per-monitor DPI awareness; display positions may be off");
    }

    /// <summary>今つながっているモニターの一覧(Windows の画面の並び。左上が原点の物理ピクセル)。</summary>
    public static List<MonitorInfo> EnumerateMonitors()
    {
        var monitors = new List<MonitorInfo>();
        MonitorEnumProc callback = (monitor, _, _, _) =>
        {
            var info = new MONITORINFOEXW { Size = sizeof(MONITORINFOEXW) };
            if (GetMonitorInfoW(monitor, &info))
            {
                var rect = info.Monitor;
                monitors.Add(new MonitorInfo(monitor, new string(info.DeviceName),
                    rect.Left, rect.Top, rect.Right - rect.Left, rect.Bottom - rect.Top,
                    (info.Flags & MONITORINFOF_PRIMARY) != 0));
            }
            return true;
        };
        EnumDisplayMonitors(IntPtr.Zero, IntPtr.Zero, callback, IntPtr.Zero);
        GC.KeepAlive(callback);
        return monitors;
    }

    /// <summary>モニター 1 枚を取り込む対象にする。</summary>
    public static GraphicsCaptureItem CreateItemForMonitor(IntPtr monitor)
    {
        Marshal.ThrowExceptionForHR(WindowsCreateString("Windows.Graphics.Capture.GraphicsCaptureItem",
            "Windows.Graphics.Capture.GraphicsCaptureItem".Length, out var className));
        IntPtr interop;
        try
        {
            Marshal.ThrowExceptionForHR(RoGetActivationFactory(className, IID_IGraphicsCaptureItemInterop, out interop));
        }
        finally
        {
            WindowsDeleteString(className);
        }

        try
        {
            // IGraphicsCaptureItemInterop: [3] CreateForWindow, [4] CreateForMonitor
            var vtable = *(IntPtr**)interop;
            var createForMonitor = (delegate* unmanaged[Stdcall]<IntPtr, IntPtr, Guid*, IntPtr*, int>)vtable[4];
            var iid = IID_IGraphicsCaptureItem;
            IntPtr item;
            Marshal.ThrowExceptionForHR(createForMonitor(interop, monitor, &iid, &item));
            try
            {
                return GraphicsCaptureItem.FromAbi(item);
            }
            finally
            {
                Marshal.Release(item);
            }
        }
        finally
        {
            Marshal.Release(interop);
        }
    }

    /// <summary>Direct3D 11 のデバイスを、取り込み(WinRT)が受け取れる形にする。</summary>
    public static IDirect3DDevice CreateWinRTDevice(IntPtr dxgiDevice)
    {
        Marshal.ThrowExceptionForHR(CreateDirect3D11DeviceFromDXGIDevice(dxgiDevice, out var inspectable));
        try
        {
            return MarshalInterface<IDirect3DDevice>.FromAbi(inspectable);
        }
        finally
        {
            Marshal.Release(inspectable);
        }
    }

    /// <summary>取り込んだ 1 枚(WinRT の面)から、中身の Direct3D 11 のテクスチャを取り出す。戻り値は呼び出し側が手放す。</summary>
    public static IntPtr GetTexturePointer(IDirect3DSurface surface, Guid textureIid)
    {
        var surfacePointer = MarshalInterface<IDirect3DSurface>.FromManaged(surface);
        try
        {
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(surfacePointer, IID_IDirect3DDxgiInterfaceAccess, out var access));
            try
            {
                // IDirect3DDxgiInterfaceAccess: [3] GetInterface
                var vtable = *(IntPtr**)access;
                var getInterface = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)vtable[3];
                IntPtr texture;
                Marshal.ThrowExceptionForHR(getInterface(access, &textureIid, &texture));
                return texture;
            }
            finally
            {
                Marshal.Release(access);
            }
        }
        finally
        {
            Marshal.Release(surfacePointer);
        }
    }
}
