using System;
using System.Collections.Generic;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;

namespace Inspire.Consult.Core
{
    /// <summary>
    /// 独り言の継続聞き取り（/v1/listen）の状態遷移・再接続・外部マイク排他を管理する状態機械。
    /// 同意がそろっているときだけ接続し、ready を受け取る前の音声は送らない。
    /// </summary>
    public sealed class MonologueListenSession : IDisposable
    {
        public const int DefaultReconnectIntervalMs = 5000;
        public const int DefaultPingIntervalMs = 10000;
        public const int DefaultReadyTimeoutMs = 5000;
        public const int DefaultPongTimeoutMs = 25000;
        public const int DefaultAudioStallTimeoutMs = 5000;
        public const int DefaultFirstAudioTimeoutMs = 10000;
        private const int PongTimeoutMarginMs = 5000;
        public const string ConsultMicHolderKey = "consult";
        public const string VoiceInputMicHolderKey = "voice_input";
        public const string AppPauseMicHolderKey = "app_pause";

        private readonly IMonologueListenClient _client;
        private readonly IConsultClock _clock;
        private readonly Func<string> _sessionIdFactory;
        private readonly int _reconnectIntervalMs;
        private readonly int _pingIntervalMs;
        private readonly int _readyTimeoutMs;
        private readonly int _pongTimeoutMs;
        private readonly int _audioStallTimeoutMs;
        private readonly int _firstAudioTimeoutMs;
        private readonly HashSet<string> _externalMicHolders = new HashSet<string>(StringComparer.Ordinal);

        private bool _isReady;
        private bool _disposed;
        private double? _nextReconnectAtMs;
        private double? _nextPingAtMs;
        private double? _connectStartedAtMs;
        private double? _readyAtMs;
        private double? _lastPongOrReadyAtMs;
        private double? _lastAudioAtMs;

        public MonologueListenState State { get; private set; } = MonologueListenState.Stopped;
        public string SessionId { get; private set; } = string.Empty;
        public bool MicConsent { get; private set; }
        public bool SendToPcConsent { get; private set; }
        public bool HasFullConsent => MicConsent && SendToPcConsent;
        public bool IsUserRecordingEnabled { get; private set; }
        public bool IsPausedForExternalMic => _externalMicHolders.Count > 0;
        public bool IsConnectionError { get; private set; }
        public bool IsMicrophoneUnavailable { get; private set; }
        public bool HasAudio { get; private set; }
        public int PendingCount { get; private set; }
        public int LastHeardChars { get; private set; }
        public double? LastHeardAtMs { get; private set; }
        public double LastRttMs { get; private set; }
        public string LastErrorCode { get; private set; } = string.Empty;

        public event Action<MonologueListenSnapshot> OnSnapshotChanged;
        public event Action OnStartAudioCaptureRequested;
        public event Action<bool> OnStopAudioCaptureRequested;

        public MonologueListenSession(
            IMonologueListenClient client,
            IConsultClock clock = null,
            Func<string> sessionIdFactory = null,
            int reconnectIntervalMs = DefaultReconnectIntervalMs,
            int pingIntervalMs = DefaultPingIntervalMs,
            int readyTimeoutMs = DefaultReadyTimeoutMs,
            int pongTimeoutMs = 0,
            int audioStallTimeoutMs = DefaultAudioStallTimeoutMs,
            int firstAudioTimeoutMs = DefaultFirstAudioTimeoutMs)
        {
            _client = client ?? throw new ArgumentNullException(nameof(client));
            _clock = clock ?? new SystemConsultClock();
            _sessionIdFactory = sessionIdFactory ?? (() => Guid.NewGuid().ToString("D"));
            _reconnectIntervalMs = reconnectIntervalMs > 0 ? reconnectIntervalMs : DefaultReconnectIntervalMs;
            _pingIntervalMs = pingIntervalMs > 0 ? pingIntervalMs : DefaultPingIntervalMs;
            _readyTimeoutMs = readyTimeoutMs > 0 ? readyTimeoutMs : DefaultReadyTimeoutMs;
            _pongTimeoutMs = pongTimeoutMs > 0
                ? pongTimeoutMs
                : ComputeDefaultPongTimeoutMs(_pingIntervalMs);
            _audioStallTimeoutMs = audioStallTimeoutMs > 0 ? audioStallTimeoutMs : DefaultAudioStallTimeoutMs;
            _firstAudioTimeoutMs = firstAudioTimeoutMs > 0 ? firstAudioTimeoutMs : DefaultFirstAudioTimeoutMs;

            SubscribeClient();
        }

        public static int ComputeDefaultPongTimeoutMs(int pingIntervalMs)
        {
            var effectivePingIntervalMs = pingIntervalMs > 0 ? pingIntervalMs : DefaultPingIntervalMs;
            var computedTimeoutMs = (long)effectivePingIntervalMs * 2L + PongTimeoutMarginMs;
            if (computedTimeoutMs < DefaultPongTimeoutMs)
            {
                return DefaultPongTimeoutMs;
            }

            return computedTimeoutMs > int.MaxValue ? int.MaxValue : (int)computedTimeoutMs;
        }

        public MonologueListenSnapshot GetSnapshot()
        {
            return new MonologueListenSnapshot(
                State,
                IsUserRecordingEnabled,
                IsPausedForExternalMic,
                IsConnectionError,
                IsMicrophoneUnavailable,
                PendingCount,
                LastHeardChars,
                LastHeardAtMs,
                LastErrorCode,
                HasAudio);
        }

        public void GrantConsent()
        {
            SetConsent(mic: true, sendToPc: true);
        }

        public void SetConsent(bool mic, bool sendToPc)
        {
            MicConsent = mic;
            SendToPcConsent = sendToPc;

            if (!HasFullConsent && (IsUserRecordingEnabled || State != MonologueListenState.Stopped))
            {
                StopListening(ConsultByeReasons.UserClosed);
            }
        }

        public void RevokeConsent()
        {
            SetConsent(mic: false, sendToPc: false);
        }

        public bool StartListening()
        {
            if (_disposed || !HasFullConsent)
            {
                return false;
            }

            if (IsUserRecordingEnabled)
            {
                if (State == MonologueListenState.Stopped && !IsPausedForExternalMic)
                {
                    BeginConnect(clearConnectionError: true);
                }

                return true;
            }

            IsUserRecordingEnabled = true;
            IsMicrophoneUnavailable = false;
            IsConnectionError = false;
            LastErrorCode = string.Empty;

            if (IsPausedForExternalMic)
            {
                NotifySnapshotChanged();
                return true;
            }

            BeginConnect(clearConnectionError: true);
            return true;
        }

        public void StopListening(string byeReason = ConsultByeReasons.UserClosed)
        {
            var shouldNotify =
                IsUserRecordingEnabled ||
                State != MonologueListenState.Stopped ||
                IsConnectionError ||
                IsMicrophoneUnavailable ||
                PendingCount != 0 ||
                LastHeardChars != 0 ||
                LastHeardAtMs.HasValue;

            IsUserRecordingEnabled = false;
            IsConnectionError = false;
            _nextReconnectAtMs = null;
            ResetHeardStats();

            CloseActiveConnection(
                sendBye: IsSocketActiveState(State),
                byeReason: byeReason,
                preserveExternalRecording: false);
            State = MonologueListenState.Stopped;

            if (shouldNotify)
            {
                NotifySnapshotChanged();
            }
        }

        public void SetExternalMicBusy(string holderKey, bool isBusy, bool preserveExternalRecording = false)
        {
            if (_disposed || string.IsNullOrWhiteSpace(holderKey))
            {
                return;
            }

            if (isBusy)
            {
                var added = _externalMicHolders.Add(holderKey);
                if (State != MonologueListenState.Stopped)
                {
                    _nextReconnectAtMs = null;
                    CloseActiveConnection(
                        sendBye: IsSocketActiveState(State),
                        byeReason: ConsultByeReasons.UserClosed,
                        preserveExternalRecording: preserveExternalRecording);
                    State = MonologueListenState.Stopped;
                    NotifySnapshotChanged();
                }
                else if (added)
                {
                    NotifySnapshotChanged();
                }

                return;
            }

            var removed = _externalMicHolders.Remove(holderKey);
            if (!IsPausedForExternalMic && IsUserRecordingEnabled && State == MonologueListenState.Stopped)
            {
                BeginConnect(clearConnectionError: true);
                return;
            }

            if (removed)
            {
                NotifySnapshotChanged();
            }
        }

        public void PushAudioChunk(byte[] pcm16LeMono16k)
        {
            if (pcm16LeMono16k == null || pcm16LeMono16k.Length == 0)
            {
                return;
            }

            // 仕様 §11: ready を受け取る前の音声は送らない。
            if (!HasFullConsent || State != MonologueListenState.Recording || !_isReady)
            {
                return;
            }

            var isFirstAudioChunk = !HasAudio;
            HasAudio = true;
            _lastAudioAtMs = _clock.NowMs;
            _client.SendAudio(pcm16LeMono16k);
            if (isFirstAudioChunk)
            {
                NotifySnapshotChanged();
            }
        }

        public void NotifyAudioCaptureUnavailable(string reason = null)
        {
            if (!IsSocketActiveState(State))
            {
                return;
            }

            IsUserRecordingEnabled = false;
            IsMicrophoneUnavailable = true;
            IsConnectionError = false;
            LastErrorCode = string.IsNullOrEmpty(reason) ? "microphone_unavailable" : reason;
            _nextReconnectAtMs = null;

            CloseActiveConnection(
                sendBye: true,
                byeReason: ConsultByeReasons.Error,
                preserveExternalRecording: false);
            State = MonologueListenState.Stopped;
            NotifySnapshotChanged();
        }

        public void Tick()
        {
            if (_disposed)
            {
                return;
            }

            _client.PumpEvents();

            var nowMs = _clock.NowMs;
            if (IsReadyTimedOut(nowMs))
            {
                TransitionToReconnectOrStopped();
                return;
            }

            if (State == MonologueListenState.Recording && _isReady)
            {
                if (IsFirstAudioTimedOut(nowMs))
                {
                    NotifyAudioCaptureUnavailable("first_audio_timeout");
                    return;
                }

                if (IsPongTimedOut(nowMs) || IsAudioStalled(nowMs))
                {
                    TransitionToReconnectOrStopped();
                    return;
                }

                if (_nextPingAtMs.HasValue && nowMs >= _nextPingAtMs.Value)
                {
                    SendPing(nowMs);
                }
            }

            if (State == MonologueListenState.ReconnectWait &&
                IsUserRecordingEnabled &&
                !IsPausedForExternalMic &&
                _nextReconnectAtMs.HasValue &&
                nowMs >= _nextReconnectAtMs.Value)
            {
                BeginConnect(clearConnectionError: false);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _nextReconnectAtMs = null;
            IsUserRecordingEnabled = false;
            CloseActiveConnection(
                sendBye: IsSocketActiveState(State),
                byeReason: ConsultByeReasons.UserClosed,
                preserveExternalRecording: false);
            State = MonologueListenState.Stopped;
            UnsubscribeClient();
        }

        internal string[] CopyExternalMicHolders()
        {
            if (_externalMicHolders.Count == 0)
            {
                return Array.Empty<string>();
            }

            var holders = new string[_externalMicHolders.Count];
            _externalMicHolders.CopyTo(holders);
            return holders;
        }

        internal void RestoreRuntimeState(
            bool micConsent,
            bool sendToPcConsent,
            bool isUserRecordingEnabled,
            IReadOnlyCollection<string> externalMicHolders)
        {
            if (_disposed)
            {
                return;
            }

            MicConsent = micConsent;
            SendToPcConsent = sendToPcConsent;
            AddExternalMicHolders(externalMicHolders);

            if (isUserRecordingEnabled && HasFullConsent)
            {
                IsUserRecordingEnabled = true;
                if (!IsPausedForExternalMic)
                {
                    BeginConnect(clearConnectionError: true);
                    return;
                }
            }

            NotifySnapshotChanged();
        }

        private void AddExternalMicHolders(IReadOnlyCollection<string> externalMicHolders)
        {
            if (externalMicHolders == null)
            {
                return;
            }

            foreach (var holderKey in externalMicHolders)
            {
                if (!string.IsNullOrWhiteSpace(holderKey))
                {
                    _externalMicHolders.Add(holderKey);
                }
            }
        }

        private void BeginConnect(bool clearConnectionError)
        {
            _nextReconnectAtMs = null;
            _nextPingAtMs = null;
            _connectStartedAtMs = _clock.NowMs;
            _readyAtMs = null;
            _lastPongOrReadyAtMs = null;
            _lastAudioAtMs = null;
            _isReady = false;
            HasAudio = false;
            SessionId = _sessionIdFactory();
            if (clearConnectionError)
            {
                IsConnectionError = false;
            }

            State = MonologueListenState.Connecting;

            var hello = new HelloMessage
            {
                v = ConsultConfig.ProtocolVersion,
                session_id = SessionId,
                consent = new ConsentPayload
                {
                    mic = MicConsent,
                    send_to_pc = SendToPcConsent
                },
                sample_rate = ConsultConfig.SampleRate
            };

            _client.Connect(hello);
            NotifySnapshotChanged();
        }

        private void HandleReady(ReadyMessage message, double receivedAtMs)
        {
            if (message == null ||
                State != MonologueListenState.Connecting ||
                !string.Equals(message.session_id, SessionId, StringComparison.Ordinal))
            {
                return;
            }

            var nowMs = _clock.NowMs;
            _isReady = true;
            HasAudio = false;
            _connectStartedAtMs = null;
            _readyAtMs = nowMs;
            _lastPongOrReadyAtMs = nowMs;
            _lastAudioAtMs = null;
            IsConnectionError = false;
            LastErrorCode = string.Empty;
            State = MonologueListenState.Recording;
            SendPing(nowMs);
            OnStartAudioCaptureRequested?.Invoke();
            NotifySnapshotChanged();
        }

        private void HandleHeard(HeardMessage message, double receivedAtMs)
        {
            if (message == null || State != MonologueListenState.Recording)
            {
                return;
            }

            PendingCount = Math.Max(0, message.pending);
            LastHeardChars = Math.Max(0, message.chars);
            LastHeardAtMs = receivedAtMs;
            NotifySnapshotChanged();
        }

        private void HandlePong(PongMessage message, double receivedAtMs)
        {
            if (message == null || !IsSocketActiveState(State))
            {
                return;
            }

            _lastPongOrReadyAtMs = _clock.NowMs;
            LastRttMs = Math.Max(0, receivedAtMs - message.client_ms);
        }

        private void HandleError(ErrorMessage message, double receivedAtMs)
        {
            if (message == null || !IsSocketActiveState(State))
            {
                return;
            }

            LastErrorCode = message.code ?? string.Empty;
            if (!IsFatalErrorCode(message.code))
            {
                TransitionToReconnectOrStopped();
                return;
            }

            IsUserRecordingEnabled = false;
            IsConnectionError = false;
            _nextReconnectAtMs = null;
            CloseActiveConnection(sendBye: false, byeReason: null, preserveExternalRecording: false);
            State = MonologueListenState.Stopped;
            NotifySnapshotChanged();
        }

        private void HandleConnectionFailed(string reason)
        {
            HandleTransportInterrupted();
        }

        private void HandleDisconnected(string reason)
        {
            HandleTransportInterrupted();
        }

        private void HandleTransportInterrupted()
        {
            if (!IsSocketActiveState(State))
            {
                return;
            }

            TransitionToReconnectOrStopped();
        }

        private void TransitionToReconnectOrStopped()
        {
            if (IsUserRecordingEnabled && !IsPausedForExternalMic)
            {
                EnterReconnectWait();
                return;
            }

            CloseActiveConnection(sendBye: false, byeReason: null, preserveExternalRecording: false);
            State = MonologueListenState.Stopped;
            NotifySnapshotChanged();
        }

        private bool IsReadyTimedOut(double nowMs)
        {
            return State == MonologueListenState.Connecting &&
                   _connectStartedAtMs.HasValue &&
                   nowMs - _connectStartedAtMs.Value >= _readyTimeoutMs;
        }

        private bool IsFirstAudioTimedOut(double nowMs)
        {
            return !HasAudio &&
                   _readyAtMs.HasValue &&
                   nowMs - _readyAtMs.Value >= _firstAudioTimeoutMs;
        }

        private bool IsPongTimedOut(double nowMs)
        {
            return _lastPongOrReadyAtMs.HasValue &&
                   nowMs - _lastPongOrReadyAtMs.Value >= _pongTimeoutMs;
        }

        private bool IsAudioStalled(double nowMs)
        {
            return HasAudio &&
                   _lastAudioAtMs.HasValue &&
                   nowMs - _lastAudioAtMs.Value >= _audioStallTimeoutMs;
        }

        private void ResetHeardStats()
        {
            PendingCount = 0;
            LastHeardChars = 0;
            LastHeardAtMs = null;
        }

        private static bool IsFatalErrorCode(string errorCode)
        {
            return string.Equals(errorCode, ConsultErrorCodes.ConsentRequired, StringComparison.Ordinal) ||
                   string.Equals(errorCode, ConsultErrorCodes.BadRequest, StringComparison.Ordinal);
        }

        private void EnterReconnectWait()
        {
            CloseActiveConnection(sendBye: false, byeReason: null, preserveExternalRecording: false);
            IsConnectionError = true;
            State = MonologueListenState.ReconnectWait;
            _nextReconnectAtMs = _clock.NowMs + _reconnectIntervalMs;
            NotifySnapshotChanged();
        }

        private void CloseActiveConnection(bool sendBye, string byeReason, bool preserveExternalRecording)
        {
            OnStopAudioCaptureRequested?.Invoke(preserveExternalRecording);
            _isReady = false;
            HasAudio = false;
            _nextPingAtMs = null;
            _connectStartedAtMs = null;
            _readyAtMs = null;
            _lastPongOrReadyAtMs = null;
            _lastAudioAtMs = null;
            SessionId = string.Empty;

            if (sendBye)
            {
                _client.SendBye(new ByeMessage
                {
                    reason = string.IsNullOrEmpty(byeReason) ? ConsultByeReasons.UserClosed : byeReason
                });
                _client.Disconnect();
            }
            else if (_client.IsConnected)
            {
                _client.Disconnect();
            }
        }

        private void SendPing(double nowMs)
        {
            _client.SendPing(new PingMessage
            {
                client_ms = (long)Math.Round(nowMs)
            });
            _nextPingAtMs = nowMs + _pingIntervalMs;
        }

        private void NotifySnapshotChanged()
        {
            var handlers = OnSnapshotChanged;
            if (handlers == null)
            {
                return;
            }

            var snapshot = GetSnapshot();
            foreach (var handler in handlers.GetInvocationList())
            {
                try
                {
                    ((Action<MonologueListenSnapshot>)handler)(snapshot);
                }
                catch (Exception ex)
                {
                    UnityEngine.Debug.LogException(ex);
                }
            }
        }

        private static bool IsSocketActiveState(MonologueListenState state)
        {
            return state == MonologueListenState.Connecting || state == MonologueListenState.Recording;
        }

        private void SubscribeClient()
        {
            _client.OnReady += HandleReady;
            _client.OnHeard += HandleHeard;
            _client.OnError += HandleError;
            _client.OnPong += HandlePong;
            _client.OnConnectionFailed += HandleConnectionFailed;
            _client.OnDisconnected += HandleDisconnected;
        }

        private void UnsubscribeClient()
        {
            _client.OnReady -= HandleReady;
            _client.OnHeard -= HandleHeard;
            _client.OnError -= HandleError;
            _client.OnPong -= HandlePong;
            _client.OnConnectionFailed -= HandleConnectionFailed;
            _client.OnDisconnected -= HandleDisconnected;
        }
    }
}
