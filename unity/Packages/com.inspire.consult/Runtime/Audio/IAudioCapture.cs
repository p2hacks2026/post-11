using System;

namespace Inspire.Consult.Audio
{
    public interface IAudioCapture : IDisposable
    {
        bool IsCapturing { get; }
        event Action<byte[]> OnAudioChunk;
        event Action<string> OnCaptureUnavailable;

        void StartCapture();
        void StopCapture();
        void Tick();
    }
}
