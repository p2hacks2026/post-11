using System;
using System.IO;
using Inspire.Consult.Core;
using UnityEngine;

namespace Inspire.Consult.Audio
{
    public sealed class WavFileCapture : IAudioCapture
    {
        private const int ChunkBytes = PcmResampler.DefaultChunkSamples * PcmResampler.BytesPerSample;
        private const double BytesPerMs = (PcmResampler.TargetSampleRate * PcmResampler.BytesPerSample) / 1000.0;

        private readonly string _filePath;
        private readonly bool _loop;
        private readonly IConsultClock _clock;

        private byte[] _pcmBytes;
        private int _byteCursor;
        private double _startTimeMs;
        private long _totalBytesSent;
        private bool _isCapturing;

        public bool IsCapturing => _isCapturing;
        public event Action<byte[]> OnAudioChunk;
        public event Action<string> OnCaptureUnavailable;

        public WavFileCapture(string filePath, bool loop = false, IConsultClock clock = null)
        {
            _filePath = filePath ?? string.Empty;
            _loop = loop;
            _clock = clock ?? new SystemConsultClock();
        }

        public void StartCapture()
        {
            if (_isCapturing)
            {
                return;
            }

            if (string.IsNullOrWhiteSpace(_filePath) || !File.Exists(_filePath))
            {
                Debug.LogWarning("[InspireConsult] WAV file path is missing or does not exist.");
                OnCaptureUnavailable?.Invoke("wav_file_not_found");
                return;
            }

            try
            {
                var raw = File.ReadAllBytes(_filePath);
                _pcmBytes = WavPcmDecoder.DecodeToPcm16LeMono16k(raw);
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[InspireConsult] Failed to decode WAV file: {ex.Message}");
                _pcmBytes = null;
                OnCaptureUnavailable?.Invoke("wav_decode_failed");
                return;
            }

            if (_pcmBytes == null || _pcmBytes.Length == 0)
            {
                OnCaptureUnavailable?.Invoke("wav_empty");
                return;
            }

            _byteCursor = 0;
            _totalBytesSent = 0;
            _startTimeMs = _clock.NowMs;
            _isCapturing = true;
        }

        public void StopCapture()
        {
            _isCapturing = false;
            _pcmBytes = null;
            _byteCursor = 0;
            _totalBytesSent = 0;
        }

        public void Tick()
        {
            if (!_isCapturing || _pcmBytes == null || _pcmBytes.Length == 0)
            {
                return;
            }

            var elapsedMs = Math.Max(0, _clock.NowMs - _startTimeMs);
            var targetTotalBytes = (long)(elapsedMs * BytesPerMs);

            while (_isCapturing && _totalBytesSent + ChunkBytes <= targetTotalBytes)
            {
                var chunk = ReadNextChunk();
                if (chunk == null)
                {
                    _isCapturing = false;
                    break;
                }

                _totalBytesSent += chunk.Length;
                OnAudioChunk?.Invoke(chunk);
            }
        }

        public void Dispose()
        {
            StopCapture();
        }

        private byte[] ReadNextChunk()
        {
            if (_byteCursor >= _pcmBytes.Length)
            {
                if (!_loop)
                {
                    return null;
                }

                _byteCursor = 0;
            }

            var remaining = _pcmBytes.Length - _byteCursor;
            if (remaining >= ChunkBytes)
            {
                var chunk = new byte[ChunkBytes];
                Buffer.BlockCopy(_pcmBytes, _byteCursor, chunk, 0, ChunkBytes);
                _byteCursor += ChunkBytes;
                return chunk;
            }

            if (_loop)
            {
                var chunk = new byte[ChunkBytes];
                var written = 0;
                while (written < ChunkBytes)
                {
                    var available = _pcmBytes.Length - _byteCursor;
                    var toCopy = Math.Min(ChunkBytes - written, available);
                    Buffer.BlockCopy(_pcmBytes, _byteCursor, chunk, written, toCopy);
                    written += toCopy;
                    _byteCursor += toCopy;
                    if (_byteCursor >= _pcmBytes.Length)
                    {
                        _byteCursor = 0;
                    }
                }

                return chunk;
            }

            var tail = new byte[remaining];
            Buffer.BlockCopy(_pcmBytes, _byteCursor, tail, 0, remaining);
            _byteCursor = _pcmBytes.Length;
            return tail;
        }
    }
}
