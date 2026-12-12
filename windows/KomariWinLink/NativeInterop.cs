using System.Runtime.InteropServices;
using Windows.Graphics.Capture;
using Windows.Graphics.DirectX.Direct3D11;
using WinRT;

namespace KomariWinLink;

/// <summary>
/// WinRT(Windows Graphics Capture)と Direct3D 11 の橋渡し。C# の投影に無い COM の口を、関数表を直接たどって呼ぶ。
/// IID は Windows SDK 10.0.22621 のヘッダーで確かめた値。
/// </summary>
static unsafe class NativeInterop
{
    static readonly Guid IID_IGraphicsCaptureItemInterop = new("3628E81B-3CAC-4C60-B7F4-23CE0E0C3356");
    static readonly Guid IID_IGraphicsCaptureItem = new("79C3F95B-31F7-4EC2-A464-632EF5D30760");
    static readonly Guid IID_IDirect3DDxgiInterfaceAccess = new("A9B3D012-3DF2-4EE3-B8D1-8695F457D3C1");

    const uint MONITOR_DEFAULTTOPRIMARY = 1;

    [DllImport("user32.dll")]
    static extern IntPtr MonitorFromPoint(POINT pt, uint flags);

    [DllImport("user32.dll")]
    static extern bool GetMonitorInfoW(IntPtr monitor, ref MONITORINFO info);

    [DllImport("d3d11.dll")]
    static extern int CreateDirect3D11DeviceFromDXGIDevice(IntPtr dxgiDevice, out IntPtr graphicsDevice);

    [DllImport("combase.dll")]
    static extern int WindowsCreateString([MarshalAs(UnmanagedType.LPWStr)] string source, int length, out IntPtr hstring);

    [DllImport("combase.dll")]
    static extern int WindowsDeleteString(IntPtr hstring);

    [DllImport("combase.dll")]
    static extern int RoGetActivationFactory(IntPtr activatableClassId, in Guid iid, out IntPtr factory);

    [StructLayout(LayoutKind.Sequential)]
    struct POINT
    {
        public int X;
        public int Y;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct RECT
    {
        public int Left;
        public int Top;
        public int Right;
        public int Bottom;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct MONITORINFO
    {
        public int Size;
        public RECT Monitor;
        public RECT Work;
        public uint Flags;
    }

    /// <summary>主ディスプレイ(Windows の「メイン ディスプレイ」)。</summary>
    public static IntPtr PrimaryMonitor() => MonitorFromPoint(default, MONITOR_DEFAULTTOPRIMARY);

    /// <summary>モニターの大きさ(物理ピクセル)。</summary>
    public static (int Width, int Height) MonitorSize(IntPtr monitor)
    {
        var info = new MONITORINFO { Size = sizeof(MONITORINFO) };
        if (!GetMonitorInfoW(monitor, ref info))
            throw new InvalidOperationException("GetMonitorInfo failed");
        return (info.Monitor.Right - info.Monitor.Left, info.Monitor.Bottom - info.Monitor.Top);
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
