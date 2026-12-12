using System.Buffers.Binary;

namespace KomariWinLink;

/// <summary>
/// PICO(KomariAR アプリ)との通信規格。mac/KomariMacLink/main.swift と同じ形にして、PICO 側を共通にしている。
/// 1 通 = 12 バイトの頭 [種類 u8][予備 u8][フラグ u16][ディスプレイ ID u32][長さ u32] + 本体。すべてビッグエンディアン。
/// </summary>
static class Protocol
{
    public const int Port = 47800;
    public const int HeaderSize = 12;
    /// <summary>PICO から届く 1 通の上限。Mac 版と同じ。</summary>
    public const int MaxIncomingLength = 1_000_000;

    public const byte Displays = 1;        // PC → PICO: ディスプレイ一覧(JSON)
    public const byte Video = 2;           // PC → PICO: H.264(Annex B)。フラグ bit0 = キーフレーム
    public const byte AddDisplay = 16;     // PICO → PC: 仮想ディスプレイを増やす(Windows 版は未対応)
    public const byte RemoveDisplay = 17;  // PICO → PC: 仮想ディスプレイを消す(Windows 版は未対応)
    public const byte Pointer = 18;        // PICO → PC: 手でのクリック(Windows 版は未対応)
    public const byte Keyframe = 19;       // PICO → PC: キーフレームを送り直してほしい

    public static byte[] Encode(byte type, uint displayId, ushort flags, ReadOnlySpan<byte> payload)
    {
        var message = new byte[HeaderSize + payload.Length];
        message[0] = type;
        BinaryPrimitives.WriteUInt16BigEndian(message.AsSpan(2), flags);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(4), displayId);
        BinaryPrimitives.WriteUInt32BigEndian(message.AsSpan(8), (uint)payload.Length);
        payload.CopyTo(message.AsSpan(HeaderSize));
        return message;
    }

    public readonly record struct Header(byte Type, ushort Flags, uint DisplayId, int Length);

    public static Header DecodeHeader(ReadOnlySpan<byte> header) => new(
        header[0],
        BinaryPrimitives.ReadUInt16BigEndian(header[2..]),
        BinaryPrimitives.ReadUInt32BigEndian(header[4..]),
        (int)BinaryPrimitives.ReadUInt32BigEndian(header[8..]));
}
