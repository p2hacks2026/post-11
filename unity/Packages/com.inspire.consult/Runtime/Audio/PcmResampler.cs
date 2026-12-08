using System;
using System.Collections.Generic;

namespace Inspire.Consult.Audio
{
    public sealed class PcmResampler
    {
        public const int TargetSampleRate = 16000;
        public const int DefaultChunkSamples = 512;
        public const int BytesPerSample = 2;

        private readonly int _targetSampleRate;
        private readonly int _chunkSamples;
        private readonly List<short> _pendingSamples = new List<short>(DefaultChunkSamples * 2);

        private double _resamplePhase;
        private float _previousMonoSample;
        private bool _hasPreviousSample;

        public PcmResampler(int targetSampleRate = TargetSampleRate, int chunkSamples = DefaultChunkSamples)
        {
            if (targetSampleRate <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(targetSampleRate));
            }

            if (chunkSamples <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(chunkSamples));
            }

            _targetSampleRate = targetSampleRate;
            _chunkSamples = chunkSamples;
        }

        public void Reset()
        {
            _pendingSamples.Clear();
            _resamplePhase = 0;
            _previousMonoSample = 0f;
            _hasPreviousSample = false;
        }

        public void PushInterleavedFloat(
            float[] interleavedSamples,
            int sampleCountPerChannel,
            int channels,
            int inputSampleRate,
            Action<byte[]> onChunkReady)
        {
            if (interleavedSamples == null || sampleCountPerChannel <= 0 || channels <= 0 || inputSampleRate <= 0)
            {
                return;
            }

            var totalNeeded = sampleCountPerChannel * channels;
            if (totalNeeded > interleavedSamples.Length)
            {
                sampleCountPerChannel = interleavedSamples.Length / channels;
                if (sampleCountPerChannel <= 0)
                {
                    return;
                }
            }

            var mono = new float[sampleCountPerChannel];
            if (channels == 1)
            {
                Array.Copy(interleavedSamples, mono, sampleCountPerChannel);
            }
            else
            {
                var invChannels = 1f / channels;
                for (var i = 0; i < sampleCountPerChannel; i++)
                {
                    var sum = 0f;
                    var baseIndex = i * channels;
                    for (var ch = 0; ch < channels; ch++)
                    {
                        sum += interleavedSamples[baseIndex + ch];
                    }

                    mono[i] = sum * invChannels;
                }
            }

            if (inputSampleRate == _targetSampleRate)
            {
                for (var i = 0; i < mono.Length; i++)
                {
                    _pendingSamples.Add(FloatToPcm16(mono[i]));
                }
            }
            else
            {
                ResampleLinear(mono, inputSampleRate);
            }

            EmitCompleteChunks(onChunkReady);
        }

        public static byte[] ConvertMonoFloatToPcm16Le(float[] monoSamples, int inputSampleRate, int targetSampleRate = TargetSampleRate)
        {
            if (monoSamples == null || monoSamples.Length == 0 || inputSampleRate <= 0 || targetSampleRate <= 0)
            {
                return Array.Empty<byte>();
            }

            if (inputSampleRate == targetSampleRate)
            {
                var direct = new byte[monoSamples.Length * BytesPerSample];
                for (var i = 0; i < monoSamples.Length; i++)
                {
                    WriteLittleEndianInt16(direct, i * BytesPerSample, FloatToPcm16(monoSamples[i]));
                }

                return direct;
            }

            var ratio = (double)inputSampleRate / targetSampleRate;
            var outCount = (int)Math.Floor(monoSamples.Length / ratio);
            if (outCount <= 0)
            {
                return Array.Empty<byte>();
            }

            var output = new byte[outCount * BytesPerSample];
            for (var i = 0; i < outCount; i++)
            {
                var srcPos = i * ratio;
                var idx0 = (int)srcPos;
                var idx1 = Math.Min(idx0 + 1, monoSamples.Length - 1);
                var frac = (float)(srcPos - idx0);
                var sample = monoSamples[idx0] + (monoSamples[idx1] - monoSamples[idx0]) * frac;
                WriteLittleEndianInt16(output, i * BytesPerSample, FloatToPcm16(sample));
            }

            return output;
        }

        private void ResampleLinear(float[] mono, int inputSampleRate)
        {
            var step = (double)inputSampleRate / _targetSampleRate;
            var pos = _resamplePhase;

            while (pos < mono.Length)
            {
                float sample;
                if (pos < 0)
                {
                    var prev = _hasPreviousSample ? _previousMonoSample : mono[0];
                    var frac = (float)(pos + 1.0);
                    sample = prev + (mono[0] - prev) * frac;
                }
                else
                {
                    var idx0 = (int)pos;
                    if (idx0 + 1 >= mono.Length)
                    {
                        break;
                    }

                    var frac = (float)(pos - idx0);
                    sample = mono[idx0] + (mono[idx0 + 1] - mono[idx0]) * frac;
                }

                _pendingSamples.Add(FloatToPcm16(sample));
                pos += step;
            }

            _previousMonoSample = mono[mono.Length - 1];
            _hasPreviousSample = true;
            _resamplePhase = pos - mono.Length;
        }

        private void EmitCompleteChunks(Action<byte[]> onChunkReady)
        {
            if (onChunkReady == null)
            {
                return;
            }

            var offset = 0;
            while (_pendingSamples.Count - offset >= _chunkSamples)
            {
                var chunk = new byte[_chunkSamples * BytesPerSample];
                for (var i = 0; i < _chunkSamples; i++)
                {
                    WriteLittleEndianInt16(chunk, i * BytesPerSample, _pendingSamples[offset + i]);
                }

                offset += _chunkSamples;
                onChunkReady(chunk);
            }

            if (offset > 0)
            {
                _pendingSamples.RemoveRange(0, offset);
            }
        }

        public static short FloatToPcm16(float value)
        {
            if (value >= 1f)
            {
                return short.MaxValue;
            }

            if (value <= -1f)
            {
                return short.MinValue;
            }

            return (short)Math.Round(value * short.MaxValue);
        }

        public static void WriteLittleEndianInt16(byte[] buffer, int offset, short value)
        {
            buffer[offset] = (byte)(value & 0xFF);
            buffer[offset + 1] = (byte)((value >> 8) & 0xFF);
        }
    }
}
