using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace KomariAR.Settings
{
    /// <summary>コンテキスト WebSocket の接続状態。</summary>
    public enum ContextConnectionState
    {
        Disconnected,
        Connecting,
        Connected,
        Reconnecting,
    }

    /// <summary>メッセージ送信要求の結果。</summary>
    public enum ContextSendResult
    {
        Sent,
        NotConnected,
        MessageTooLarge,
    }

    /// <summary>
    /// PC ゲートウェイの /v1/context に ClientWebSocket で接続し、
    /// 受信したメッセージを Unity メインスレッドのイベントとして配送する。
    /// Origin ヘッダーは付けない（PC 側が 1008 で切断するため）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ContextClient : MonoBehaviour
    {
        public const string DefaultEndpointUrl = "ws://127.0.0.1:8765/v1/context";

        const int k_ConnectTimeoutMs = 5000;
        const int k_CloseTimeoutMs = 500;
        const int k_ReceiveBufferBytes = 4096;
        const float k_PingIntervalSeconds = 20f;
        const float k_PongTimeoutSeconds = 10f;

        sealed class ActiveConnection : IDisposable
        {
            public readonly int Id;
            public readonly ClientWebSocket Socket = new ClientWebSocket();
            public readonly CancellationTokenSource Cts = new CancellationTokenSource();
            public readonly ConcurrentQueue<byte[]> SendQueue = new ConcurrentQueue<byte[]>();
            public readonly SemaphoreSlim SendSignal = new SemaphoreSlim(0);
            int m_Disposed;

            public ActiveConnection(int id)
            {
                Id = id;
            }

            public bool EnqueueSend(byte[] utf8Payload)
            {
                if (Volatile.Read(ref m_Disposed) != 0 || utf8Payload == null || utf8Payload.Length == 0)
                    return false;

                SendQueue.Enqueue(utf8Payload);
                try
                {
                    SendSignal.Release();
                    return true;
                }
                catch (ObjectDisposedException)
                {
                    return false;
                }
            }

            public void RequestStop()
            {
                if (Volatile.Read(ref m_Disposed) != 0)
                    return;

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
                if (Interlocked.Exchange(ref m_Disposed, 1) != 0)
                    return;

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
                    catch (Exception)
                    {
                    }
                }

                Socket.Dispose();
                Cts.Dispose();
                SendSignal.Dispose();
            }
        }

        [Header("接続先")]
        [SerializeField] string m_EndpointUrl = DefaultEndpointUrl;

        readonly ConcurrentQueue<Action> m_MainThreadActions = new ConcurrentQueue<Action>();
        readonly object m_ConnectionLock = new object();

        ActiveConnection m_ActiveConnection;
        int m_ActiveConnectionId;
        int m_NextConnectionId;
        bool m_ShouldBeConnected;
        bool m_IsAppPaused;
        int m_ReconnectFailureCount;
        float m_NextReconnectUnscaledTime;
        float m_NextPingUnscaledTime;
        bool m_AwaitingPong;
        float m_PongDeadlineUnscaledTime;

        public string EndpointUrl => string.IsNullOrWhiteSpace(m_EndpointUrl)
            ? DefaultEndpointUrl
            : m_EndpointUrl.Trim();

        public ContextConnectionState ConnectionState { get; private set; } = ContextConnectionState.Disconnected;

        /// <summary>接続失敗または切断が発生し、再接続待ちになっているか。</summary>
        public bool HasConnectionFailed { get; private set; }

        public bool IsConnected => ConnectionState == ContextConnectionState.Connected;

        public event Action<ContextConnectionState> ConnectionStateChanged;
        public event Action<ContextStateMessage> StateReceived;
        public event Action<ContextSavedMessage> SavedReceived;
        public event Action<ContextConflictMessage> ConflictReceived;
        public event Action<ContextIntegrationMessage> IntegrationReceived;
        public event Action<ContextErrorMessage> ErrorReceived;
        public event Action PongReceived;

        public void SetEndpointUrl(string url)
        {
            m_EndpointUrl = string.IsNullOrWhiteSpace(url) ? DefaultEndpointUrl : url.Trim();
        }

        /// <summary>タブ表示時に呼び出し、PC への接続を開始する。</summary>
        public void Connect()
        {
            if (m_ShouldBeConnected && ConnectionState != ContextConnectionState.Disconnected)
                return;

            m_ShouldBeConnected = true;
            m_ReconnectFailureCount = 0;
            HasConnectionFailed = false;
            m_AwaitingPong = false;

            if (!m_IsAppPaused)
                BeginConnectAttempt();
        }

        /// <summary>タブ非表示時などに呼び出し、接続と再接続待ちを止める。</summary>
        public void Disconnect()
        {
            m_ShouldBeConnected = false;
            m_ReconnectFailureCount = 0;
            HasConnectionFailed = false;
            m_AwaitingPong = false;

            StopActiveConnection();
            ClearQueuedActions();
            SetConnectionState(ContextConnectionState.Disconnected);
        }

        /// <summary>編集内容の保存（save）を送る。</summary>
        public ContextSendResult SendSave(int revision, ContextDocument document, out bool wasTruncated)
        {
            var json = ContextMessages.BuildSave(revision, document, out wasTruncated);
            return TrySendJsonDetailed(json);
        }

        /// <summary>「いますぐ整理」（integrate）を送る。</summary>
        public bool SendIntegrate()
        {
            return TrySendJsonDetailed(ContextMessages.BuildIntegrate()) == ContextSendResult.Sent;
        }

        void Update()
        {
            while (m_MainThreadActions.TryDequeue(out var action))
                action?.Invoke();

            if (!m_ShouldBeConnected || m_IsAppPaused)
                return;

            if (ConnectionState == ContextConnectionState.Connected)
            {
                if (m_AwaitingPong && Time.unscaledTime >= m_PongDeadlineUnscaledTime)
                {
                    TriggerPongTimeoutReconnect();
                    return;
                }

                if (Time.unscaledTime >= m_NextPingUnscaledTime)
                {
                    m_NextPingUnscaledTime = Time.unscaledTime + k_PingIntervalSeconds;
                    if (TrySendJsonDetailed(ContextMessages.BuildPing()) == ContextSendResult.Sent)
                    {
                        m_AwaitingPong = true;
                        m_PongDeadlineUnscaledTime = Time.unscaledTime + k_PongTimeoutSeconds;
                    }
                }
            }
            else if (ConnectionState == ContextConnectionState.Reconnecting &&
                     Time.unscaledTime >= m_NextReconnectUnscaledTime)
            {
                BeginConnectAttempt();
            }
        }

        void OnApplicationPause(bool paused)
        {
            var wasPaused = m_IsAppPaused;
            m_IsAppPaused = paused;
            if (!m_ShouldBeConnected)
                return;

            if (paused)
            {
                m_AwaitingPong = false;
                StopActiveConnection();
                ClearQueuedActions();
                SetConnectionState(ContextConnectionState.Disconnected);
            }
            else if (wasPaused)
            {
                m_ReconnectFailureCount = 0;
                HasConnectionFailed = false;
                BeginConnectAttempt();
            }
        }

        void OnDisable()
        {
            Disconnect();
        }

        void OnDestroy()
        {
            Disconnect();
        }

        void BeginConnectAttempt()
        {
            StopActiveConnection();
            m_AwaitingPong = false;

            var connectionId = Interlocked.Increment(ref m_NextConnectionId);
            var connection = new ActiveConnection(connectionId);
            lock (m_ConnectionLock)
            {
                m_ActiveConnection = connection;
                m_ActiveConnectionId = connectionId;
            }

            SetConnectionState(ContextConnectionState.Connecting);

            var endpoint = EndpointUrl;
            _ = Task.Run(() => RunConnectionAsync(connection, endpoint));
        }

        void TriggerPongTimeoutReconnect()
        {
            int timedOutId;
            ActiveConnection previous;
            lock (m_ConnectionLock)
            {
                timedOutId = m_ActiveConnectionId;
                previous = m_ActiveConnection;
            }

            m_AwaitingPong = false;
            previous?.RequestStop();
            if (timedOutId != 0)
                HandleConnectionLost(timedOutId, "PongTimeout");
        }

        ContextSendResult TrySendJsonDetailed(string json)
        {
            if (ConnectionState != ContextConnectionState.Connected || string.IsNullOrEmpty(json))
                return ContextSendResult.NotConnected;

            var payload = Encoding.UTF8.GetBytes(json);
            if (payload.Length > ContextMessages.MaxMessageBytes)
                return ContextSendResult.MessageTooLarge;

            ActiveConnection connection;
            lock (m_ConnectionLock)
            {
                connection = m_ActiveConnection;
            }

            return connection != null && connection.EnqueueSend(payload)
                ? ContextSendResult.Sent
                : ContextSendResult.NotConnected;
        }

        void StopActiveConnection()
        {
            ActiveConnection previous;
            lock (m_ConnectionLock)
            {
                previous = m_ActiveConnection;
                m_ActiveConnection = null;
                m_ActiveConnectionId = 0;
            }

            previous?.RequestStop();
        }

        async Task RunConnectionAsync(ActiveConnection connection, string endpointUrl)
        {
            var token = connection.Cts.Token;
            try
            {
                if (!Uri.TryCreate(endpointUrl, UriKind.Absolute, out var uri))
                {
                    EnqueueIfActiveId(connection.Id, () => HandleConnectionLost(connection.Id, "InvalidUri"));
                    return;
                }

                try
                {
                    using (var connectCts = CancellationTokenSource.CreateLinkedTokenSource(token))
                    {
                        connectCts.CancelAfter(k_ConnectTimeoutMs);
                        // Origin ヘッダーは設定しない（既定では送信されない）。
                        await connection.Socket.ConnectAsync(uri, connectCts.Token).ConfigureAwait(false);
                    }

                    var helloBytes = Encoding.UTF8.GetBytes(ContextMessages.BuildHello());
                    await connection.Socket.SendAsync(
                        new ArraySegment<byte>(helloBytes),
                        WebSocketMessageType.Text,
                        true,
                        token).ConfigureAwait(false);
                }
                catch (Exception ex)
                {
                    var errorType = ex.GetType().Name;
                    EnqueueIfActiveId(connection.Id, () => HandleConnectionLost(connection.Id, errorType));
                    return;
                }

                EnqueueIfActiveId(connection.Id, () => HandleConnected(connection.Id));

                var sendTask = SendLoopAsync(connection, token);
                var receiveTask = ReceiveLoopAsync(connection, token);
                await Task.WhenAny(sendTask, receiveTask).ConfigureAwait(false);

                connection.RequestStop();
                try
                {
                    await Task.WhenAll(sendTask, receiveTask).ConfigureAwait(false);
                }
                catch (Exception)
                {
                }

                await TryCloseSocketGracefullyAsync(connection.Socket).ConfigureAwait(false);
                EnqueueIfActiveId(connection.Id, () => HandleConnectionLost(connection.Id, null));
            }
            finally
            {
                CleanupConnection(connection);
            }
        }

        static async Task TryCloseSocketGracefullyAsync(ClientWebSocket socket)
        {
            if (socket.State != WebSocketState.Open && socket.State != WebSocketState.CloseReceived)
                return;

            try
            {
                using (var closeCts = new CancellationTokenSource(k_CloseTimeoutMs))
                {
                    await socket.CloseOutputAsync(
                        WebSocketCloseStatus.NormalClosure,
                        "closing",
                        closeCts.Token).ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
            }
        }

        async Task SendLoopAsync(ActiveConnection connection, CancellationToken token)
        {
            try
            {
                while (!token.IsCancellationRequested && connection.Socket.State == WebSocketState.Open)
                {
                    await connection.SendSignal.WaitAsync(token).ConfigureAwait(false);
                    while (!token.IsCancellationRequested &&
                           connection.Socket.State == WebSocketState.Open &&
                           connection.SendQueue.TryDequeue(out var payload))
                    {
                        await connection.Socket.SendAsync(
                            new ArraySegment<byte>(payload),
                            WebSocketMessageType.Text,
                            true,
                            token).ConfigureAwait(false);
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (ObjectDisposedException)
            {
            }
            catch (Exception)
            {
            }
        }

        async Task ReceiveLoopAsync(ActiveConnection connection, CancellationToken token)
        {
            var buffer = new byte[k_ReceiveBufferBytes];
            using (var messageStream = new MemoryStream())
            {
                try
                {
                    while (!token.IsCancellationRequested &&
                           (connection.Socket.State == WebSocketState.Open ||
                            connection.Socket.State == WebSocketState.CloseSent))
                    {
                        var (isClosed, isText, isOversized) = await ReadFullMessageAsync(
                            connection.Socket,
                            buffer,
                            messageStream,
                            token).ConfigureAwait(false);

                        if (isClosed)
                            return;

                        if (!isText || isOversized || messageStream.Length == 0)
                            continue;

                        var json = Encoding.UTF8.GetString(
                            messageStream.GetBuffer(),
                            0,
                            (int)messageStream.Length);

                        EnqueueIfActiveId(connection.Id, () => DispatchServerJson(connection.Id, json));
                    }
                }
                catch (OperationCanceledException)
                {
                }
                catch (ObjectDisposedException)
                {
                }
                catch (Exception)
                {
                }
            }
        }

        static async Task<(bool isClosed, bool isText, bool isOversized)> ReadFullMessageAsync(
            ClientWebSocket socket,
            byte[] buffer,
            MemoryStream messageStream,
            CancellationToken token)
        {
            messageStream.SetLength(0);
            var isOversized = false;

            while (true)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return (true, false, false);

                if (!isOversized && result.Count > 0)
                {
                    if (messageStream.Length + result.Count > ContextMessages.MaxMessageBytes)
                        isOversized = true;
                    else
                        messageStream.Write(buffer, 0, result.Count);
                }

                if (result.EndOfMessage)
                    return (false, result.MessageType == WebSocketMessageType.Text, isOversized);
            }
        }

        void HandleConnected(int connectionId)
        {
            if (!m_ShouldBeConnected || !IsActiveConnectionId(connectionId))
                return;

            // バックオフ回数は最初の state を受信した時点で戻す（直後切断での連打を防ぐ）。
            HasConnectionFailed = false;
            m_AwaitingPong = false;
            m_NextPingUnscaledTime = Time.unscaledTime + k_PingIntervalSeconds;
            SetConnectionState(ContextConnectionState.Connected);
        }

        void HandleConnectionLost(int connectionId, string diagnosticErrorType)
        {
            if (!m_ShouldBeConnected)
                return;

            lock (m_ConnectionLock)
            {
                if (m_ActiveConnectionId != connectionId)
                    return;

                m_ActiveConnectionId = 0;
                if (m_ActiveConnection != null && m_ActiveConnection.Id == connectionId)
                    m_ActiveConnection = null;
            }

            if (m_ReconnectFailureCount == 0 && !string.IsNullOrEmpty(diagnosticErrorType))
                Debug.LogWarning($"[KomariAR] ContextClient: PC への接続に失敗しました ({diagnosticErrorType})");

            var delaySeconds = ContextMessages.GetReconnectDelaySeconds(m_ReconnectFailureCount);
            m_ReconnectFailureCount++;
            HasConnectionFailed = true;
            m_AwaitingPong = false;
            m_NextReconnectUnscaledTime = Time.unscaledTime + delaySeconds;
            SetConnectionState(ContextConnectionState.Reconnecting);
        }

        void DispatchServerJson(int connectionId, string json)
        {
            if (!m_ShouldBeConnected || !IsActiveConnectionId(connectionId))
                return;

            // サーバーから何らかの応答が届いたら接続生存とみなす。
            m_AwaitingPong = false;

            if (!ContextMessages.TryParse(json, out var message))
                return;

            switch (message)
            {
                case ContextStateMessage state:
                    m_ReconnectFailureCount = 0;
                    HasConnectionFailed = false;
                    StateReceived?.Invoke(state);
                    break;
                case ContextSavedMessage saved:
                    SavedReceived?.Invoke(saved);
                    break;
                case ContextConflictMessage conflict:
                    ConflictReceived?.Invoke(conflict);
                    break;
                case ContextIntegrationMessage integration:
                    IntegrationReceived?.Invoke(integration);
                    break;
                case ContextPongMessage _:
                    PongReceived?.Invoke();
                    break;
                case ContextErrorMessage error:
                    ErrorReceived?.Invoke(error);
                    break;
            }
        }

        void SetConnectionState(ContextConnectionState nextState)
        {
            if (ConnectionState == nextState)
                return;

            ConnectionState = nextState;
            ConnectionStateChanged?.Invoke(nextState);
        }

        void EnqueueIfActiveId(int connectionId, Action action)
        {
            if (!IsActiveConnectionId(connectionId))
                return;

            m_MainThreadActions.Enqueue(action);
        }

        bool IsActiveConnectionId(int connectionId)
        {
            lock (m_ConnectionLock)
            {
                return connectionId != 0 && m_ActiveConnectionId == connectionId;
            }
        }

        void CleanupConnection(ActiveConnection connection)
        {
            lock (m_ConnectionLock)
            {
                if (ReferenceEquals(m_ActiveConnection, connection))
                    m_ActiveConnection = null;
            }

            connection.Dispose();
        }

        void ClearQueuedActions()
        {
            while (m_MainThreadActions.TryDequeue(out _))
            {
            }
        }
    }
}
