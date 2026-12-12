namespace KomariWinLink;

/// <summary>H.264 の Annex B(NAL ごとに 00 00 01 / 00 00 00 01 の開始コードが付く並び)を読む。</summary>
static class AnnexB
{
    const int NalIdr = 5;   // キーフレーム(IDR)
    const int NalSps = 7;   // シーケンスの情報(SPS)

    /// <summary>キーフレームを含むか、SPS を含むかを調べる。</summary>
    public static void Inspect(ReadOnlySpan<byte> data, out bool hasKeyframe, out bool hasSequenceHeader)
    {
        hasKeyframe = false;
        hasSequenceHeader = false;
        for (var i = 0; i + 3 < data.Length; i++)
        {
            if (data[i] != 0 || data[i + 1] != 0 || data[i + 2] != 1)
                continue;
            var type = data[i + 3] & 0x1f;
            hasKeyframe |= type == NalIdr;
            hasSequenceHeader |= type == NalSps;
            i += 3;
        }
    }
}
