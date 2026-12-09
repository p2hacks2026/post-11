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
    /// <summary>
    /// PC ゲートウェイの独り言聞き取りエンドポイント（/v1/listen）へ接続する WebSocket クライアント。
    /// PcGatewayInference とほぼ同じ作り（約 85 %）。接続・送受信を直すときは両方を直す。共通化は 12/12 の後に行う。
    /// </summary>
    public sealed class PcGatewayListenClient : IMonologueListenClient
    {
        public const string DefaultListenUrl = "ws://127.0.0.1:8765/v1/listen";
        // 16 kHz / 16 bit / mono（32,000 B/秒）で約 10 秒分の上限。
        public const int DefaultMaxAudioQueueBytes = 320000;
        private const string ListenPath = "/v1/listen";
        private const int DefaultConnectTimeoutMs = 5000;
        private const int CloseFlushTimeoutMs = 500;
        private const int ReceiveBufferSize = 4096;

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
            public readonly GatewaySendQueue SendQueue;
            private int _disposed;

            public ActiveConnection(int id, int maxAudioQueueBytes)
            {
                Id = id;
                SendQueue = new GatewaySendQueue(maxAudioQueueBytes);
            }

            public void BeginGracefulClose(int timeoutMs)
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                SendQueue.BeginGracefulClose(completeWhenDrained: true);
                try
                {
                    Cts.CancelAfter(timeoutMs);
                }
                catch (ObjectDisposedException)
                {
                }
            }

            public void TryCancel()
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    return;
                }

                try
                {
                    Cts.Cancel();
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
                TryCancel();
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

                if (Socket.State != WebSocketState.Closed && Socket.State != WebSocketState.Aborted)
                {
                    try
                    {
                        Socket.Abort();
                    }
                    catch
                    {
                    }
                }

                Socket.Dispose();
                Cts.Dispose();
                SendQueue.Dispose();
            }
        }

        private readonly string _listenUrl;
        private readonly IConsultClock _clock;
        private readonly int _connectTimeoutMs;
        private readonly int _maxAudioQueueBytes;
        private readonly ConcurrentQueue<IncomingEvent> _incomingEvents = new ConcurrentQueue<IncomingEvent>();
        private readonly GatewayConnectionTracker<ActiveConnection> _connections =
            new GatewayConnectionTracker<ActiveConnection>();

        private bool _disposed;

        public bool IsConnected => _connections.IsConnected;

        public event Action<ReadyMessage, double> OnReady;
        public event Action<HeardMessage, double> OnHeard;
        public event Action<ErrorMessage, double> OnError;
        public event Action<PongMessage, double> OnPong;
        public event Action<string> OnConnectionFailed;
        public event Action<string> OnDisconnected;

        public PcGatewayListenClient(
            string listenUrl = DefaultListenUrl,
            IConsultClock clock = null,
            int connectTimeoutMs = DefaultConnectTimeoutMs,
            int maxAudioQueueBytes = DefaultMaxAudioQueueBytes)
        {
            _listenUrl = string.IsNullOrWhiteSpace(listenUrl) ? DefaultListenUrl : listenUrl.Trim();
            _clock = clock ?? new SystemConsultClock();
            _connectTimeoutMs = connectTimeoutMs > 0 ? connectTimeoutMs : DefaultConnectTimeoutMs;
            _maxAudioQueueBytes = maxAudioQueueBytes > 0 ? maxAudioQueueBytes : DefaultMaxAudioQueueBytes;
        }

        public static string DeriveListenUrl(string consultGatewayUrl)
        {
            if (string.IsNullOrWhiteSpace(consultGatewayUrl))
            {
                return DefaultListenUrl;
            }

            if (!Uri.TryCreate(consultGatewayUrl.Trim(), UriKind.Absolute, out var uri))
            {
                return DefaultListenUrl;
            }

            var isWebSocketScheme =
                string.Equals(uri.Scheme, "ws", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(uri.Scheme, "wss", StringComparison.OrdinalIgnoreCase);
            if (!isWebSocketScheme)
            {
                return DefaultListenUrl;
            }

            var builder = new UriBuilder(uri)
            {
                Path = ListenPath,
                Query = string.Empty,
                Fragment = string.Empty
            };
            return builder.Uri.ToString();
        }

        public void Connect(HelloMessage hello)
        {
            if (_disposed)
            {
                throw new ObjectDisposedException(nameof(PcGatewayListenClient));
            }

            if (hello == null)
            {
                throw new ArgumentNullException(nameof(hello));
            }

            var helloJson = ConsultMessageSerializer.Serialize(hello);
            var helloBytes = Encoding.UTF8.GetBytes(helloJson);

            var connection = _connections.ActivateNew(
                id => new ActiveConnection(id, _maxAudioQueueBytes),
                out var previous);
            previous?.Abort();

            _ = Task.Run(() => RunConnectionAsync(connection, helloBytes));
        }

        public void SendAudio(byte[] pcm16LeMono16k)
        {
            if (pcm16LeMono16k == null || pcm16LeMono16k.Length == 0)
            {
                return;
            }

            var copy = new byte[pcm16LeMono16k.Length];
            Buffer.BlockCopy(pcm16LeMono16k, 0, copy, 0, pcm16LeMono16k.Length);

            var connection = _connections.GetActive();
            connection?.SendQueue.EnqueueAudio(copy);
        }

        public void SendPing(PingMessage message)
        {
            if (message == null)
            {
                return;
            }

            var json = ConsultMessageSerializer.Serialize(message);
            var bytes = Encoding.UTF8.GetBytes(json);
            var connection = _connections.GetActive();
            connection?.SendQueue.EnqueueControl(bytes, GatewayFrameKind.NormalControl);
        }

        public void SendBye(ByeMessage message)
        {
            if (message == null)
            {
                return;
            }

            var json = ConsultMessageSerializer.Serialize(message);
            var bytes = Encoding.UTF8.GetBytes(json);
            var connection = _connections.GetActive();
            connection?.SendQueue.EnqueueByeAndBeginClose(bytes);
        }

        public void Disconnect()
        {
            DisconnectInternal(gracefulClose: true);
        }

        public void PumpEvents()
        {
            var activeId = _connections.ActiveConnectionId;
            while (_incomingEvents.TryDequeue(out var incomingEvent))
            {
                if (incomingEvent.ConnectionId != activeId)
                {
                    continue;
                }

                incomingEvent.Dispatch?.Invoke();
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

        private void DisconnectInternal(bool gracefulClose)
        {
            var previous = _connections.DetachActive();
            if (previous == null)
            {
                return;
            }

            if (gracefulClose)
            {
                previous.BeginGracefulClose(CloseFlushTimeoutMs);
            }
            else
            {
                previous.Abort();
            }
        }

        private async Task RunConnectionAsync(ActiveConnection connection, byte[] helloBytes)
        {
            var cancellationToken = connection.Cts.Token;
            Uri uri;
            try
            {
                uri = new Uri(_listenUrl);
            }
            catch (Exception ex)
            {
                EnqueueEventIfActive(connection, () => OnConnectionFailed?.Invoke($"Invalid listen URL: {ex.Message}"));
                CleanupConnection(connection);
                return;
            }

            try
            {
                using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
                {
                    connectCts.CancelAfter(_connectTimeoutMs);
                    await connection.Socket.ConnectAsync(uri, connectCts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested && !connection.SendQueue.IsClosing)
                {
                    EnqueueEventIfActive(connection, () => OnConnectionFailed?.Invoke(ex.Message));
                }

                CleanupConnection(connection);
                return;
            }

            if (connection.SendQueue.IsClosing || !_connections.TrySetConnected(connection, true))
            {
                await TryCloseSocketGracefullyAsync(connection).ConfigureAwait(false);
                CleanupConnection(connection);
                return;
            }

            try
            {
                await connection.Socket.SendAsync(
                    new ArraySegment<byte>(helloBytes),
                    WebSocketMessageType.Text,
                    true,
                    cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                if (!cancellationToken.IsCancellationRequested && !connection.SendQueue.IsClosing)
                {
                    EnqueueEventIfActive(connection, () => OnConnectionFailed?.Invoke(ex.Message));
                }

                CleanupConnection(connection);
                return;
            }

            var sendTask = SendLoopAsync(connection, cancellationToken);
            var receiveTask = ReceiveLoopAsync(connection, cancellationToken);
            await GatewayCloseCoordinator.CoordinateShutdownAsync(
                sendTask,
                receiveTask,
                timeoutToken => Task.Delay(CloseFlushTimeoutMs, timeoutToken),
                connection.TryCancel,
                () => connection.SendQueue.IsAborted).ConfigureAwait(false);

            CleanupConnection(connection);
        }

        private async Task<bool> SendLoopAsync(ActiveConnection connection, CancellationToken cancellationToken)
        {
            try
            {
                while (!cancellationToken.IsCancellationRequested && connection.Socket.State == WebSocketState.Open)
                {
                    while (!cancellationToken.IsCancellationRequested &&
                           connection.Socket.State == WebSocketState.Open &&
                           connection.SendQueue.TryDequeue(out var frame))
                    {
                        await connection.Socket.SendAsync(
                            new ArraySegment<byte>(frame.Payload),
                            frame.MessageType,
                            true,
                            cancellationToken).ConfigureAwait(false);
                    }

                    if (connection.SendQueue.IsDrainedForClose)
                    {
                        if (!connection.SendQueue.IsAborted)
                        {
                            return await TryCloseSocketGracefullyAsync(connection).ConfigureAwait(false);
                        }

                        return false;
                    }

                    await connection.SendQueue.WaitForActivityAsync(cancellationToken).ConfigureAwait(false);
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
                if (!cancellationToken.IsCancellationRequested && !connection.SendQueue.IsClosing)
                {
                    EnqueueEventIfActive(connection, () => OnDisconnected?.Invoke(ex.Message));
                }
            }

            return false;
        }

        private static async Task<bool> TryCloseSocketGracefullyAsync(ActiveConnection connection)
        {
            if (connection.Socket.State != WebSocketState.Open)
            {
                return false;
            }

            try
            {
                using (var closeCts = new CancellationTokenSource(CloseFlushTimeoutMs))
                {
                    await connection.Socket.CloseOutputAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "closing",
                        closeCts.Token).ConfigureAwait(false);
                }

                return true;
            }
            catch
            {
                return false;
            }
        }

        private async Task ReceiveLoopAsync(ActiveConnection connection, CancellationToken cancellationToken)
        {
            var buffer = new byte[ReceiveBufferSize];
            using (var messageStream = new MemoryStream())
            {
                try
                {
                    while (!cancellationToken.IsCancellationRequested &&
                           GatewayCloseCoordinator.CanReceiveInState(connection.Socket.State))
                    {
                        var frameResult = await ReadFullMessageAsync(
                            connection.Socket,
                            buffer,
                            messageStream,
                            cancellationToken).ConfigureAwait(false);

                        if (frameResult.IsClosed)
                        {
                            if (!cancellationToken.IsCancellationRequested && !connection.SendQueue.IsClosing)
                            {
                                var closeReason = frameResult.CloseDescription ?? "closed_by_server";
                                EnqueueEventIfActive(connection, () => OnDisconnected?.Invoke(closeReason));
                            }

                            return;
                        }

                        if (frameResult.MessageType != WebSocketMessageType.Text || connection.SendQueue.IsClosing)
                        {
                            continue;
                        }

                        var receivedAtMs = _clock.NowMs;
                        var json = Encoding.UTF8.GetString(
                            messageStream.GetBuffer(),
                            0,
                            (int)messageStream.Length);

                        EnqueueEventIfActive(connection, () => DispatchDecodedMessage(json, receivedAtMs));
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
                    if (!cancellationToken.IsCancellationRequested && !connection.SendQueue.IsClosing)
                    {
                        EnqueueEventIfActive(connection, () => OnDisconnected?.Invoke(ex.Message));
                    }
                }
            }
        }

        private static async Task<ReceivedFrameResult> ReadFullMessageAsync(
            ClientWebSocket socket,
            byte[] buffer,
            MemoryStream messageStream,
            CancellationToken cancellationToken)
        {
            messageStream.SetLength(0);
            while (true)
            {
                var receiveResult = await socket.ReceiveAsync(
                    new ArraySegment<byte>(buffer),
                    cancellationToken).ConfigureAwait(false);
                if (receiveResult.MessageType == WebSocketMessageType.Close)
                {
                    return new ReceivedFrameResult(
                        true,
                        WebSocketMessageType.Close,
                        receiveResult.CloseStatusDescription);
                }

                if (receiveResult.Count > 0)
                {
                    messageStream.Write(buffer, 0, receiveResult.Count);
                }

                if (receiveResult.EndOfMessage)
                {
                    return new ReceivedFrameResult(false, receiveResult.MessageType, null);
                }
            }
        }

        private void DispatchDecodedMessage(string json, double receivedAtMs)
        {
            if (!ConsultMessageSerializer.TryDeserialize(json, out var message, out _))
            {
                return;
            }

            switch (message)
            {
                case ReadyMessage ready:
                    OnReady?.Invoke(ready, receivedAtMs);
                    break;
                case HeardMessage heard:
                    OnHeard?.Invoke(heard, receivedAtMs);
                    break;
                case ErrorMessage error:
                    OnError?.Invoke(error, receivedAtMs);
                    break;
                case PongMessage pong:
                    OnPong?.Invoke(pong, receivedAtMs);
                    break;
            }
        }

        private void EnqueueEventIfActive(ActiveConnection connection, Action action)
        {
            if (!_connections.IsActive(connection))
            {
                return;
            }

            _incomingEvents.Enqueue(new IncomingEvent(connection.Id, action));
        }

        private void CleanupConnection(ActiveConnection connection)
        {
            _connections.TryClearIfActive(connection);
            connection.Dispose();
        }
    }
}
