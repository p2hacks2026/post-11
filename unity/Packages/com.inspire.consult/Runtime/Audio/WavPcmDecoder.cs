using System;
using System.IO;
using System.Text;

namespace Inspire.Consult.Audio
{
    public static class WavPcmDecoder
    {
        private const ushort FormatPcm = 1;
        private const ushort FormatIeeeFloat = 3;

        public static byte[] DecodeToPcm16LeMono16k(byte[] wavBytes)
        {
            if (wavBytes == null || wavBytes.Length < 44)
            {
                throw new FormatException("WAV data is too short.");
            }

            using (var stream = new MemoryStream(wavBytes, writable: false))
            using (var reader = new BinaryReader(stream, Encoding.ASCII))
            {
                var riff = new string(reader.ReadChars(4));
                if (!string.Equals(riff, "RIFF", StringComparison.Ordinal))
                {
                    throw new FormatException("Missing RIFF header.");
                }

                reader.ReadUInt32(); // file size
                var wave = new string(reader.ReadChars(4));
                if (!string.Equals(wave, "WAVE", StringComparison.Ordinal))
                {
                    throw new FormatException("Missing WAVE header.");
                }

                ushort audioFormat = 0;
                ushort channels = 0;
                int sampleRate = 0;
                ushort bitsPerSample = 0;
                byte[] dataBytes = null;
                var hasFmt = false;

                while (stream.Position + 8 <= stream.Length)
                {
                    var chunkId = new string(reader.ReadChars(4));
                    var chunkSize = reader.ReadUInt32();
                    var nextPos = stream.Position + chunkSize + (chunkSize % 2);

                    if (chunkSize > stream.Length - stream.Position)
                    {
                        throw new FormatException($"WAV chunk '{chunkId}' exceeds file size.");
                    }

                    if (string.Equals(chunkId, "fmt ", StringComparison.Ordinal))
                    {
                        if (chunkSize < 16)
                        {
                            throw new FormatException("WAV fmt chunk is too short.");
                        }

                        audioFormat = reader.ReadUInt16();
                        channels = reader.ReadUInt16();
                        sampleRate = (int)reader.ReadUInt32();
                        reader.ReadUInt32(); // byte rate
                        reader.ReadUInt16(); // block align
                        bitsPerSample = reader.ReadUInt16();
                        hasFmt = true;
                    }
                    else if (string.Equals(chunkId, "data", StringComparison.Ordinal))
                    {
                        dataBytes = reader.ReadBytes((int)chunkSize);
                    }

                    stream.Position = Math.Min(nextPos, stream.Length);
                }

                if (!hasFmt || dataBytes == null)
                {
                    throw new FormatException("WAV file is missing fmt or data chunk.");
                }

                if (channels == 0 || sampleRate <= 0)
                {
                    throw new FormatException("Invalid WAV channel count or sample rate.");
                }

                var monoFloat = DecodeSamplesToMonoFloat(dataBytes, audioFormat, channels, bitsPerSample);
                return PcmResampler.ConvertMonoFloatToPcm16Le(monoFloat, sampleRate, PcmResampler.TargetSampleRate);
            }
        }

        private static float[] DecodeSamplesToMonoFloat(
            byte[] dataBytes,
            ushort audioFormat,
            ushort channels,
            ushort bitsPerSample)
        {
            var bytesPerSample = bitsPerSample / 8;
            if (bytesPerSample <= 0 || bitsPerSample % 8 != 0)
            {
                throw new FormatException($"Unsupported WAV bit depth: {bitsPerSample}.");
            }

            var frameBytes = bytesPerSample * channels;
            var frameCount = dataBytes.Length / frameBytes;
            var mono = new float[frameCount];
            var invChannels = 1f / channels;

            for (var frame = 0; frame < frameCount; frame++)
            {
                var sum = 0f;
                var frameOffset = frame * frameBytes;

                for (var ch = 0; ch < channels; ch++)
                {
                    var sampleOffset = frameOffset + ch * bytesPerSample;
                    sum += ReadSampleAsFloat(dataBytes, sampleOffset, audioFormat, bitsPerSample);
                }

                mono[frame] = sum * invChannels;
            }

            return mono;
        }

        private static float ReadSampleAsFloat(byte[] data, int offset, ushort audioFormat, ushort bitsPerSample)
        {
            if (audioFormat == FormatPcm)
            {
                switch (bitsPerSample)
                {
                    case 8:
                        return (data[offset] - 128) / 128f;
                    case 16:
                        var s16 = (short)(data[offset] | (data[offset + 1] << 8));
                        return s16 / 32768f;
                    case 24:
                        var s24 = data[offset] | (data[offset + 1] << 8) | (data[offset + 2] << 16);
                        if ((s24 & 0x800000) != 0)
                        {
                            s24 |= unchecked((int)0xFF000000);
                        }
                        return s24 / 8388608f;
                    case 32:
                        var s32 = BitConverter.ToInt32(data, offset);
                        return s32 / 2147483648f;
                }
            }
            else if (audioFormat == FormatIeeeFloat && bitsPerSample == 32)
            {
                return BitConverter.ToSingle(data, offset);
            }

            throw new FormatException($"Unsupported WAV format={audioFormat}, bits={bitsPerSample}.");
        }
    }
}
