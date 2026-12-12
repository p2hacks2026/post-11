using System.Runtime.InteropServices;

namespace KomariWinLink;

/// <summary>
/// エンコーダーの細かな設定(ICodecAPI)。Vortice に無いので、関数表を直接たどって SetValue だけを呼ぶ。
/// GUID は Windows SDK 10.0.22621 の codecapi.h で確かめた値。
/// </summary>
sealed unsafe class CodecApi : IDisposable
{
    static readonly Guid IID_ICodecAPI = new("901db4c7-31ce-41a2-85dc-8fa0bf41b8da");

    public static readonly Guid RateControlMode = new("1c0608e9-370c-4710-8a58-cb6181c42423");
    public static readonly Guid MeanBitRate = new("f7222374-2144-4815-b550-a37f8e12ee52");
    public static readonly Guid LowLatencyMode = new("9c27891a-ed7a-40e1-88e8-b22727a024ee");
    public static readonly Guid GopSize = new("95f31b26-95a4-41aa-9303-246a7fc6eef1");
    public static readonly Guid BPictureCount = new("8d390aac-dc5c-4200-b57f-814d04babab2");
    public static readonly Guid ForceKeyFrame = new("398c1b98-8353-475a-9ef2-8f265d260345");

    /// <summary>eAVEncCommonRateControlMode_CBR</summary>
    public const uint RateControlCbr = 0;

    const ushort VT_BOOL = 11;
    const ushort VT_UI4 = 19;

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    struct Variant
    {
        [FieldOffset(0)] public ushort Type;
        [FieldOffset(8)] public uint UInt32;
        [FieldOffset(8)] public short Bool;
    }

    IntPtr m_Pointer;

    CodecApi(IntPtr pointer) => m_Pointer = pointer;

    /// <summary>エンコーダーが ICodecAPI を持っていれば取り出す。無ければ null。</summary>
    public static CodecApi? From(IntPtr transform)
    {
        return Marshal.QueryInterface(transform, IID_ICodecAPI, out var pointer) >= 0 ? new CodecApi(pointer) : null;
    }

    /// <summary>エンコーダーがその項目に対応しているか。</summary>
    public bool IsSupported(Guid api)
    {
        // ICodecAPI: [3] IsSupported(const GUID*)。対応していれば S_OK(0)
        var vtable = *(IntPtr**)m_Pointer;
        var isSupported = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, int>)vtable[3];
        return isSupported(m_Pointer, &api) == 0;
    }

    /// <summary>値を設定する。エンコーダーが対応していない項目なら false(止めずに続ける)。</summary>
    public bool Set(Guid api, uint value) => SetValue(api, new Variant { Type = VT_UI4, UInt32 = value });

    public bool Set(Guid api, bool value) => SetValue(api, new Variant { Type = VT_BOOL, Bool = value ? (short)-1 : (short)0 });

    bool SetValue(Guid api, Variant value)
    {
        // ICodecAPI: [3] IsSupported ... [9] SetValue(const GUID*, VARIANT*)
        var vtable = *(IntPtr**)m_Pointer;
        var setValue = (delegate* unmanaged[Stdcall]<IntPtr, Guid*, Variant*, int>)vtable[9];
        return setValue(m_Pointer, &api, &value) >= 0;
    }

    public void Dispose()
    {
        if (m_Pointer == IntPtr.Zero)
            return;
        Marshal.Release(m_Pointer);
        m_Pointer = IntPtr.Zero;
    }
}
