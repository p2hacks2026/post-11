using System;
using System.Collections.Generic;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;

namespace Inspire.Consult.Inference
{
    public enum GatewayFrameKind
    {
        Audio = 0,
        NormalControl = 1,
        ClosingControl = 2
    }

    public readonly struct GatewayOutgoingFrame
    {
        public WebSocketMessageType MessageType { get; }
        public GatewayFrameKind Kind { get; }
        public byte[] Payload { get; }

        public GatewayOutgoingFrame(WebSocketMessageType messageType, GatewayFrameKind kind, byte[] payload)
        {
            MessageType = messageType;
            Kind = kind;
            Payload = payload ?? Array.Empty<byte>();
        }
    }

    /// <summary>
    /// Thread-safe outgoing frame queue for a single WebSocket send loop.
    /// When graceful closing begins, queued audio and non-closing control frames are discarded immediately
    /// and only closing control frames (displayed, bye) drain in FIFO order.
    /// </summary>
    public sealed class GatewaySendQueue : IDisposable
    {
        private readonly object _gate = new object();
        private readonly Queue<GatewayOutgoingFrame> _controlQueue = new Queue<GatewayOutgoingFrame>();
        private readonly Queue<GatewayOutgoingFrame> _audioQueue = new Queue<GatewayOutgoingFrame>();
        private readonly SemaphoreSlim _signal = new SemaphoreSlim(0);
        private readonly int _maxAudioQueueBytes;

        private int _queuedAudioBytes;
        private bool _isClosing;
        private bool _completeWhenDrained;
        private bool _isAborted;
        private bool _disposed;

        public GatewaySendQueue(int maxAudioQueueBytes = 0)
        {
            _maxAudioQueueBytes = maxAudioQueueBytes > 0 ? maxAudioQueueBytes : 0;
        }

        public bool IsClosing
        {
            get
            {
                lock (_gate)
                {
                    return _isClosing;
                }
            }
        }

        public bool IsAborted
        {
            get
            {
                lock (_gate)
                {
                    return _isAborted;
                }
            }
        }

        public bool IsDrainedForClose
        {
            get
            {
                lock (_gate)
                {
                    return _isAborted || (_isClosing && _completeWhenDrained && _controlQueue.Count == 0);
                }
            }
        }

        public bool EnqueueAudio(byte[] pcmPayload)
        {
            if (pcmPayload == null || pcmPayload.Length == 0)
            {
                return false;
            }

            lock (_gate)
            {
                if (_disposed || _isClosing || _isAborted)
                {
                    return false;
                }

                _audioQueue.Enqueue(new GatewayOutgoingFrame(
                    WebSocketMessageType.Binary,
                    GatewayFrameKind.Audio,
                    pcmPayload));
                _queuedAudioBytes += pcmPayload.Length;
                TrimAudioQueueToMaxBytesUnsafe();

                ReleaseSignalUnsafe();
                return true;
            }
        }

        public bool EnqueueControl(byte[] utf8JsonPayload, GatewayFrameKind kind = GatewayFrameKind.NormalControl)
        {
            if (utf8JsonPayload == null || utf8JsonPayload.Length == 0)
            {
                return false;
            }

            if (kind == GatewayFrameKind.Audio)
            {
                throw new ArgumentException("Use EnqueueAudio for audio frames.", nameof(kind));
            }

            lock (_gate)
            {
                if (_disposed || _isAborted)
                {
                    return false;
                }

                if (_isClosing && kind != GatewayFrameKind.ClosingControl)
                {
                    return false;
                }

                _controlQueue.Enqueue(new GatewayOutgoingFrame(
                    WebSocketMessageType.Text,
                    kind,
                    utf8JsonPayload));
                ReleaseSignalUnsafe();
                return true;
            }
        }

        public void BeginGracefulClose(bool completeWhenDrained = true)
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                var becameClosing = !_isClosing;
                var becameComplete = completeWhenDrained && !_completeWhenDrained;
                if (!becameClosing && !becameComplete)
                {
                    return;
                }

                if (becameClosing)
                {
                    TransitionToGracefulCloseUnsafe();
                }

                if (becameComplete)
                {
                    _completeWhenDrained = true;
                }

                ReleaseSignalUnsafe();
            }
        }

        public bool EnqueueByeAndBeginClose(byte[] utf8JsonPayload)
        {
            if (utf8JsonPayload == null || utf8JsonPayload.Length == 0)
            {
                BeginGracefulClose(completeWhenDrained: true);
                return false;
            }

            lock (_gate)
            {
                if (_disposed || _isAborted)
                {
                    return false;
                }

                TransitionToGracefulCloseUnsafe();
                _completeWhenDrained = true;
                _controlQueue.Enqueue(new GatewayOutgoingFrame(
                    WebSocketMessageType.Text,
                    GatewayFrameKind.ClosingControl,
                    utf8JsonPayload));
                ReleaseSignalUnsafe();
                return true;
            }
        }

        private void TransitionToGracefulCloseUnsafe()
        {
            _isClosing = true;
            _audioQueue.Clear();
            _queuedAudioBytes = 0;

            if (_controlQueue.Count == 0)
            {
                return;
            }

            var preserved = new Queue<GatewayOutgoingFrame>(_controlQueue.Count);
            while (_controlQueue.Count > 0)
            {
                var frame = _controlQueue.Dequeue();
                if (frame.Kind == GatewayFrameKind.ClosingControl)
                {
                    preserved.Enqueue(frame);
                }
            }

            while (preserved.Count > 0)
            {
                _controlQueue.Enqueue(preserved.Dequeue());
            }
        }

        public void Abort()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _isAborted = true;
                _isClosing = true;
                _completeWhenDrained = true;
                _audioQueue.Clear();
                _queuedAudioBytes = 0;
                _controlQueue.Clear();
                ReleaseSignalUnsafe();
            }
        }

        public bool TryDequeue(out GatewayOutgoingFrame frame)
        {
            lock (_gate)
            {
                if (_isAborted)
                {
                    frame = default;
                    return false;
                }

                if (_controlQueue.Count > 0)
                {
                    frame = _controlQueue.Dequeue();
                    return true;
                }

                if (!_isClosing && _audioQueue.Count > 0)
                {
                    frame = _audioQueue.Dequeue();
                    _queuedAudioBytes = Math.Max(0, _queuedAudioBytes - frame.Payload.Length);
                    return true;
                }

                frame = default;
                return false;
            }
        }

        public Task WaitForActivityAsync(CancellationToken cancellationToken)
        {
            lock (_gate)
            {
                if (_disposed ||
                    _isAborted ||
                    _controlQueue.Count > 0 ||
                    (!_isClosing && _audioQueue.Count > 0) ||
                    (_isClosing && _completeWhenDrained))
                {
                    return Task.CompletedTask;
                }
            }

            return _signal.WaitAsync(cancellationToken);
        }

        public void Dispose()
        {
            lock (_gate)
            {
                if (_disposed)
                {
                    return;
                }

                _disposed = true;
                _isAborted = true;
                _isClosing = true;
                _completeWhenDrained = true;
                _audioQueue.Clear();
                _queuedAudioBytes = 0;
                _controlQueue.Clear();
            }

            _signal.Dispose();
        }

        private void TrimAudioQueueToMaxBytesUnsafe()
        {
            if (_maxAudioQueueBytes <= 0)
            {
                return;
            }

            while (_queuedAudioBytes > _maxAudioQueueBytes && _audioQueue.Count > 1)
            {
                var dropped = _audioQueue.Dequeue();
                _queuedAudioBytes -= dropped.Payload.Length;
            }
        }

        private void ReleaseSignalUnsafe()
        {
            if (_disposed)
            {
                return;
            }

            try
            {
                if (_signal.CurrentCount == 0)
                {
                    _signal.Release();
                }
            }
            catch (ObjectDisposedException)
            {
            }
        }
    }
}
