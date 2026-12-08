using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using Inspire.Consult.Core;
using Inspire.Consult.Protocol;

namespace Inspire.Consult.Inference
{
    public sealed class PcGatewayInference : IConsultInference
    {
        public const string DefaultGatewayUrl = "ws://127.0.0.1:8765/v1/consult";
        private const int DefaultConnectTimeoutMs = 5000;
        private const int CloseFlushTimeoutMs = 500;
        private const int ReceiveBufferSize = 8192;

        private readonly struct IncomingEvent
        {
            public readonly int ConnectionId;
            public readonly Action Dispatch;

            public IncomingEvent(int connectionId, Action dispatch)
            {
                ConnectionId = connectionId;
                Dispatch = dispatch;
            }
        }

        private readonly struct ReceivedFrameResult
        {
            public readonly bool IsClosed;
            public readonly WebSocketMessageType MessageType;
            public readonly string CloseDescription;

            public ReceivedFrameResult(bool isClosed, WebSocketMessageType messageType, string closeDescription)
            {
                IsClosed = isClosed;
                MessageType = messageType;
                CloseDescription = closeDescription;
            }
        }

        private sealed class ActiveConnection : IDisposable
        {
            public readonly int Id;
            public readonly ClientWebSocket Socket = new ClientWebSocket();
            public readonly CancellationTokenSource Cts = new CancellationTokenSource();
            public readonly GatewaySendQueue SendQueue = new GatewaySendQueue();
            private int _disposed;

            public ActiveConnection(int id)
            {
                Id = id;
            }

            public void BeginGracefulClose(int timeoutMs)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                SendQueue.BeginGracefulClose();
                try
                {
                    Cts.CancelAfter(timeoutMs);
                }
                catch (ObjectDisposedException)
                {
                }
            }

            public void Abort()
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                SendQueue.Abort();
                try
                {
                    Cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }
            }

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposed, 1) != 0)
                {
                    return;
                }

                SendQueue.Abort();
                try
                {
                    Cts.Cancel();
                }
                catch (ObjectDisposedException)
                {
                }

                try
                {
                    Socket.Abort();
                }
                catch
                {
                }

                Socket.Dispose();
                Cts.Dispose();
                SendQueue.Dispose();
            }
        }

        private readonly string _gatewayUrl;
        private readonly IConsultClock _clock;
        private readonly int _connectTimeoutMs;
        private readonly ConcurrentQueue<IncomingEvent> _incomingEvents = new ConcurrentQueue<IncomingEvent>();
        private readonly object _connectionLock = new object();

        private ActiveConnection _connection;
        private int _activeConnectionId;
        private bool _isConnected;
        private bool _disposed;

        public bool IsConnected
        {
            get
            {
                lock (_connectionLock)
                {
                    return _isConnected;
                }
            }
        }

        public event Action<ReadyMessage, double> OnReady;
        public event Action<SpeechStartMessage, double> OnSpeechStart;
        public event Action<UtteranceFinalMessage, double> OnUtteranceFinal;
        public event Action<TranscriptMessage, double> OnTranscript;
        public event Action<ReplyMessage, double> OnReply;
        public event Action<ErrorMessage, double> OnError;
        public event Action<PongMessage, double> OnPong;
        public event Action<string> OnConnectionFailed;
        public event Action<string> OnDisconnected;

        public PcGatewayInference(
            string gatewayUrl = DefaultGatewayUrl,
            IConsultClock clock = null,
            int connectTimeoutMs = DefaultConnectTimeoutMs)
        {
            _gatewayUrl = string.IsNullOrWhiteSpace(gatewayUrl) ? DefaultGatewayUrl : gatewayUrl.Trim();
            _clock = clock ?? new SystemConsultClock();
            _connectTimeoutMs = connectTimeoutMs > 0 ? connectTimeoutMs : DefaultConnectTimeoutMs;
        }

        public void Connect(HelloMessage hello)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(PcGatewayInference));
            }

            if (hello == null)
            {
                throw new ArgumentNullException(nameof(hello));
            }

            DisconnectInternal(gracefulClose: false);

            var helloJson = ConsultMessageSerializer.Serialize(hello);
            var helloBytes = Encoding.UTF8.GetBytes(helloJson);

            ActiveConnection conn;
            lock (_connectionLock)
            {
                var id = Interlocked.Increment(ref _activeConnectionId);
                conn = new ActiveConnection(id);
                _connection = conn;
                _isConnected = false;
            }

            _ = Task.Run(() => RunConnectionAsync(conn, helloBytes));
        }

        public void SendAudio(byte[] pcm16LeMono16k)
        {
            if (pcm16LeMono16k == null || pcm16LeMono16k.Length == 0)
            {
                return;
            }

            var copy = new byte[pcm16LeMono16k.Length];
            Buffer.BlockCopy(pcm16LeMono16k, 0, copy, 0, pcm16LeMono16k.Length);

            var conn = GetActiveConnection();
            conn?.SendQueue.EnqueueAudio(copy);
        }

        public void SendTranscribe(TranscribeMessage message) => EnqueueControlJson(message, GatewayFrameKind.NormalControl);
        public void SendGenerate(GenerateMessage message) => EnqueueControlJson(message, GatewayFrameKind.NormalControl);
        public void SendCancel(CancelMessage message) => EnqueueControlJson(message, GatewayFrameKind.NormalControl);
        public void SendDisplayed(DisplayedMessage message) => EnqueueControlJson(message, GatewayFrameKind.ClosingControl);
        public void SendPing(PingMessage message) => EnqueueControlJson(message, GatewayFrameKind.NormalControl);
        public void SendBye(ByeMessage message)
        {
            if (message == null)
            {
                return;
            }

            var json = ConsultMessageSerializer.Serialize(message);
            var bytes = Encoding.UTF8.GetBytes(json);
            var conn = GetActiveConnection();
            conn?.SendQueue.EnqueueByeAndBeginClose(bytes);
        }

        public void Disconnect()
        {
            DisconnectInternal(gracefulClose: true);
        }

        public void PumpEvents()
        {
            var activeId = Volatile.Read(ref _activeConnectionId);
            while (_incomingEvents.TryDequeue(out var evt))
            {
                if (evt.ConnectionId != activeId)
                {
                    continue;
                }

                evt.Dispatch?.Invoke();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DisconnectInternal(gracefulClose: false);
        }

        private void EnqueueControlJson(ConsultMessage message, GatewayFrameKind kind)
        {
            if (message == null)
            {
                return;
            }

            var json = ConsultMessageSerializer.Serialize(message);
            var bytes = Encoding.UTF8.GetBytes(json);
            var conn = GetActiveConnection();
            conn?.SendQueue.EnqueueControl(bytes, kind);
        }

        private ActiveConnection GetActiveConnection()
        {
            lock (_connectionLock)
            {
                return _connection;
            }
        }

        private bool IsActiveConnection(ActiveConnection conn)
        {
            lock (_connectionLock)
            {
                return ReferenceEquals(_connection, conn);
            }
        }

        private bool TrySetConnectedIfActive(ActiveConnection conn, bool isConnected)
        {
            lock (_connectionLock)
            {
                if (!ReferenceEquals(_connection, conn))
                {
                    return false;
                }

                _isConnected = isConnected;
                return true;
            }
        }

        private void DisconnectInternal(bool gracefulClose)
        {
            ActiveConnection old;
            lock (_connectionLock)
            {
                Interlocked.Increment(ref _activeConnectionId);
                old = _connection;
                _connection = null;
                _isConnected = false;
            }

            if (old == null)
            {
                return;
            }

            if (gracefulClose)
            {
                old.BeginGracefulClose(CloseFlushTimeoutMs);
            }
            else
            {
                old.Abort();
            }
        }

        private async Task RunConnectionAsync(ActiveConnection conn, byte[] helloBytes)
        {
            var ct = conn.Cts.Token;
            Uri uri;
            try
            {
                uri = new Uri(_gatewayUrl);
            }
            catch (Exception ex)
            {
                EnqueueEventIfActive(conn, () => OnConnectionFailed?.Invoke($"Invalid gateway URL: {ex.Message}"));
                CleanupConnection(conn);
                return;
            }

            try
            {
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct))
                {
                    connectCts.CancelAfter(_connectTimeoutMs);
                    await conn.Socket.ConnectAsync(uri, connectCts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested && !conn.SendQueue.IsClosing)
                {
                    EnqueueEventIfActive(conn, () => OnConnectionFailed?.Invoke(ex.Message));
                }

                CleanupConnection(conn);
                return;
            }

            if (conn.SendQueue.IsClosing || !TrySetConnectedIfActive(conn, true))
            {
                await TryCloseSocketGracefullyAsync(conn).ConfigureAwait(false);
                CleanupConnection(conn);
                return;
            }

            try
            {
                await conn.Socket.SendAsync(
                    new ArraySegment<byte>(helloBytes),
                    WebSocketMessageType.Text,
                    true,
                    ct).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested && !conn.SendQueue.IsClosing)
                {
                    EnqueueEventIfActive(conn, () => OnConnectionFailed?.Invoke(ex.Message));
                }

                CleanupConnection(conn);
                return;
            }

            var sendTask = SendLoopAsync(conn, ct);
            var receiveTask = ReceiveLoopAsync(conn, ct);
            await Task.WhenAny(sendTask, receiveTask).ConfigureAwait(false);

            // Stop the sibling loop once either send (including graceful close) or receive finishes.
            try
            {
                conn.Cts.Cancel();
            }
            catch (ObjectDisposedException)
            {
            }

            try
            {
                await Task.WhenAll(sendTask, receiveTask).ConfigureAwait(false);
            }
            catch
            {
                // Individual loops handle and report errors when appropriate.
            }

            CleanupConnection(conn);
        }

        private async Task SendLoopAsync(ActiveConnection conn, CancellationToken ct)
        {
            try
            {
                while (!ct.IsCancellationRequested && conn.Socket.State == WebSocketState.Open)
                {
                    while (!ct.IsCancellationRequested &&
                           conn.Socket.State == WebSocketState.Open &&
                           conn.SendQueue.TryDequeue(out var frame))
                    {
                        await conn.Socket.SendAsync(
                            new ArraySegment<byte>(frame.Payload),
                            frame.MessageType,
                            true,
                            ct).ConfigureAwait(false);
                    }

                    if (conn.SendQueue.IsDrainedForClose)
                    {
                        if (!conn.SendQueue.IsAborted)
                        {
                            await TryCloseSocketGracefullyAsync(conn).ConfigureAwait(false);
                        }

                        return;
                    }

                    await conn.SendQueue.WaitForActivityAsync(ct).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception ex)
            {
                if (!ct.IsCancellationRequested && !conn.SendQueue.IsClosing)
                {
                    EnqueueEventIfActive(conn, () => OnDisconnected?.Invoke(ex.Message));
                }
            }
        }

        private static async Task TryCloseSocketGracefullyAsync(ActiveConnection conn)
        {
            if (conn.Socket.State != WebSocketState.Open)
            {
                return;
            }

            try
            {
                using (var closeCts = new CancellationTokenSource(CloseFlushTimeoutMs))
                {
                    await conn.Socket.CloseOutputAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "closing",
                        closeCts.Token).ConfigureAwait(false);
                }
            }
            catch
            {
                // Best-effort close; CleanupConnection aborts and disposes.
            }
        }

        private async Task ReceiveLoopAsync(ActiveConnection conn, CancellationToken ct)
        {
            var buffer = new byte[ReceiveBufferSize];
            using (var messageStream = new MemoryStream())
            {
                try
                {
                    while (!ct.IsCancellationRequested && conn.Socket.State == WebSocketState.Open)
                    {
                        var frameResult = await ReadFullMessageAsync(conn.Socket, buffer, messageStream, ct)
                            .ConfigureAwait(false);

                        if (frameResult.IsClosed)
                        {
                            if (!ct.IsCancellationRequested && !conn.SendQueue.IsClosing)
                            {
                                var closeReason = frameResult.CloseDescription ?? "closed_by_server";
                                EnqueueEventIfActive(conn, () => OnDisconnected?.Invoke(closeReason));
                            }

                            return;
                        }

                        if (frameResult.MessageType != WebSocketMessageType.Text)
                        {
                            continue;
                        }

                        // Capture receive time on the socket thread so frame-queue delay is included in displayed metrics.
                        var receivedAtMs = _clock.NowMs;
                        var json = Encoding.UTF8.GetString(
                            messageStream.GetBuffer(),
                            0,
                            (int)messageStream.Length);

                        // Deserialize via JsonUtility on the main thread inside PumpEvents.
                        EnqueueEventIfActive(conn, () => DispatchDecodedMessage(json, receivedAtMs));
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                catch (Exception ex)
                {
                    if (!ct.IsCancellationRequested && !conn.SendQueue.IsClosing)
                    {
                        EnqueueEventIfActive(conn, () => OnDisconnected?.Invoke(ex.Message));
                    }
                }
            }
        }

        private static async Task<ReceivedFrameResult> ReadFullMessageAsync(
            ClientWebSocket socket,
            byte[] buffer,
            MemoryStream messageStream,
            CancellationToken ct)
        {
            messageStream.SetLength(0);
            while (true)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), ct).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                {
                    return new ReceivedFrameResult(true, WebSocketMessageType.Close, result.CloseStatusDescription);
                }

                if (result.Count > 0)
                {
                    messageStream.Write(buffer, 0, result.Count);
                }

                if (result.EndOfMessage)
                {
                    return new ReceivedFrameResult(false, result.MessageType, null);
                }
            }
        }

        private void DispatchDecodedMessage(string json, double receivedAtMs)
        {
            if (!ConsultMessageSerializer.TryDeserialize(json, out var msg, out _))
            {
                return;
            }

            switch (msg)
            {
                case ReadyMessage ready:
                    OnReady?.Invoke(ready, receivedAtMs);
                    break;
                case SpeechStartMessage speechStart:
                    OnSpeechStart?.Invoke(speechStart, receivedAtMs);
                    break;
                case UtteranceFinalMessage utteranceFinal:
                    OnUtteranceFinal?.Invoke(utteranceFinal, receivedAtMs);
                    break;
                case TranscriptMessage transcript:
                    OnTranscript?.Invoke(transcript, receivedAtMs);
                    break;
                case ReplyMessage reply:
                    OnReply?.Invoke(reply, receivedAtMs);
                    break;
                case ErrorMessage error:
                    OnError?.Invoke(error, receivedAtMs);
                    break;
                case PongMessage pong:
                    OnPong?.Invoke(pong, receivedAtMs);
                    break;
            }
        }

        private void EnqueueEventIfActive(ActiveConnection conn, Action action)
        {
            if (!IsActiveConnection(conn))
            {
                return;
            }

            _incomingEvents.Enqueue(new IncomingEvent(conn.Id, action));
        }

        private void CleanupConnection(ActiveConnection conn)
        {
            lock (_connectionLock)
            {
                if (ReferenceEquals(_connection, conn))
                {
                    _connection = null;
                    _isConnected = false;
                }
            }

            conn.Dispose();
        }
    }
}
