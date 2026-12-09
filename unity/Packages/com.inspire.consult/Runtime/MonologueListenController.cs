using System;
using Inspire.Consult.Audio;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;
using UnityEngine;

namespace Inspire.Consult
{
    /// <summary>
    /// 独り言の聞き取り（/v1/listen）を Unity のライフサイクル上で駆動するコンポーネント。
    /// 既存の MicrophoneCapture と PcGatewayListenClient をつなぎ、同意と再接続・一時停止を管理する。
    /// </summary>
    public sealed class MonologueListenController : MonoBehaviour
    {
        [Header("Listen Gateway")]
        [SerializeField] private string _listenUrl = PcGatewayListenClient.DefaultListenUrl;

        [Header("Audio Input")]
        [SerializeField] private string _microphoneDeviceName = string.Empty;

        [Header("Timers (ms)")]
        [SerializeField] private int _reconnectIntervalMs = MonologueListenSession.DefaultReconnectIntervalMs;
        [SerializeField] private int _pingIntervalMs = MonologueListenSession.DefaultPingIntervalMs;

        private IConsultClock _clock;
        private IConsultClock _customClock;
        private IMonologueListenClient _client;
        private IMonologueListenClient _customClient;
        private IAudioCapture _audioCapture;
        private IAudioCapture _customAudioCapture;
        private MonologueListenSession _session;
        private bool _initialized;

        public MonologueListenState CurrentState => _session != null ? _session.State : MonologueListenState.Stopped;
        public MonologueListenSnapshot CurrentSnapshot => _session != null
            ? _session.GetSnapshot()
            : new MonologueListenSnapshot(MonologueListenState.Stopped, false, false, false, false, 0, 0, null, string.Empty);
        public string CurrentSessionId => _session != null ? _session.SessionId : string.Empty;
        public string ListenUrl => _listenUrl;
        public bool HasFullConsent => _session != null && _session.HasFullConsent;
        public bool IsUserRecordingEnabled => _session != null && _session.IsUserRecordingEnabled;
        public bool IsPausedForExternalMic => _session != null && _session.IsPausedForExternalMic;
        public bool IsConnectionError => _session != null && _session.IsConnectionError;
        public bool IsMicrophoneUnavailable => _session != null && _session.IsMicrophoneUnavailable;
        public bool HasAudio => _session != null && _session.HasAudio;
        public int PendingCount => _session != null ? _session.PendingCount : 0;
        public int LastHeardChars => _session != null ? _session.LastHeardChars : 0;
        public double? LastHeardAtMs => _session != null ? _session.LastHeardAtMs : (double?)null;

        public event Action<MonologueListenSnapshot> OnSnapshotChanged;

        private void Awake()
        {
            InitializeRuntime();
        }

        private void OnDisable()
        {
            if (_initialized && _session != null)
            {
                _session.StopListening(ConsultByeReasons.UserClosed);
            }
        }

        private void OnApplicationPause(bool paused)
        {
            if (!_initialized || _session == null)
            {
                return;
            }

            _session.SetExternalMicBusy(
                MonologueListenSession.AppPauseMicHolderKey,
                paused,
                preserveExternalRecording: false);
        }

        private void Update()
        {
            Tick();
        }

        private void OnDestroy()
        {
            TeardownRuntime(disposeCustom: true);
        }

        public void Tick()
        {
            if (!_initialized)
            {
                return;
            }

            _audioCapture?.Tick();
            _session?.Tick();
        }

        public void GrantConsent()
        {
            EnsureInitialized();
            _session.GrantConsent();
        }

        public void SetConsent(bool mic, bool sendToPc)
        {
            EnsureInitialized();
            _session.SetConsent(mic, sendToPc);
        }

        public void RevokeConsent()
        {
            if (!_initialized)
            {
                return;
            }

            _session.RevokeConsent();
        }

        public bool StartListening()
        {
            EnsureInitialized();
            return _session.StartListening();
        }

        public void StopListening()
        {
            if (!_initialized)
            {
                return;
            }

            _session.StopListening(ConsultByeReasons.UserClosed);
        }

        public void SetExternalMicBusy(string holderKey, bool isBusy, bool preserveExternalRecording = false)
        {
            EnsureInitialized();
            _session.SetExternalMicBusy(holderKey, isBusy, preserveExternalRecording);
        }

        public void SetListenUrl(string listenUrl)
        {
            var resolved = string.IsNullOrWhiteSpace(listenUrl)
                ? PcGatewayListenClient.DefaultListenUrl
                : listenUrl.Trim();
            if (string.Equals(_listenUrl, resolved, StringComparison.Ordinal))
            {
                return;
            }

            _listenUrl = resolved;
            if (_initialized && _customClient == null)
            {
                RebuildRuntimePreservingState();
            }
        }

        public void SetClock(IConsultClock customClock)
        {
            if (ReferenceEquals(_customClock, customClock))
            {
                return;
            }

            _customClock = customClock;
            if (_initialized)
            {
                RebuildRuntimePreservingState();
            }
        }

        public void SetClient(IMonologueListenClient customClient)
        {
            if (!_initialized)
            {
                if (ReferenceEquals(_customClient, customClient))
                {
                    return;
                }

                var previous = _customClient;
                _customClient = customClient;
                previous?.Dispose();
                return;
            }

            if (ReferenceEquals(_client, customClient))
            {
                _customClient = customClient;
                return;
            }

            _customClient = customClient;
            RebuildRuntimePreservingState();
        }

        public void SetAudioCapture(IAudioCapture customAudioCapture)
        {
            if (!_initialized)
            {
                if (ReferenceEquals(_customAudioCapture, customAudioCapture))
                {
                    return;
                }

                var previous = _customAudioCapture;
                _customAudioCapture = customAudioCapture;
                previous?.Dispose();
                return;
            }

            if (ReferenceEquals(_audioCapture, customAudioCapture))
            {
                _customAudioCapture = customAudioCapture;
                return;
            }

            ReleaseActiveAudioCapture(disposeInstance: true);
            _customAudioCapture = customAudioCapture;
            AttachAudioCapture(_customAudioCapture ?? CreateAudioCapture());
        }

        private void EnsureInitialized()
        {
            if (!_initialized)
            {
                InitializeRuntime();
            }
        }

        private void InitializeRuntime()
        {
            if (_initialized)
            {
                return;
            }

            _clock = _customClock ?? new SystemConsultClock();
            _client = _customClient ?? new PcGatewayListenClient(_listenUrl, _clock);
            AttachAudioCapture(_customAudioCapture ?? CreateAudioCapture());

            var effectivePingIntervalMs = Math.Max(1000, _pingIntervalMs);
            _session = new MonologueListenSession(
                _client,
                _clock,
                reconnectIntervalMs: Math.Max(500, _reconnectIntervalMs),
                pingIntervalMs: effectivePingIntervalMs,
                pongTimeoutMs: MonologueListenSession.ComputeDefaultPongTimeoutMs(effectivePingIntervalMs));
            _session.OnSnapshotChanged += HandleSnapshotChanged;
            _session.OnStartAudioCaptureRequested += HandleStartAudioCapture;
            _session.OnStopAudioCaptureRequested += HandleStopAudioCapture;

            _initialized = true;
        }

        private void RebuildRuntimePreservingState()
        {
            var hadMicConsent = _session != null && _session.MicConsent;
            var hadSendToPcConsent = _session != null && _session.SendToPcConsent;
            var wasRecordingEnabled = _session != null && _session.IsUserRecordingEnabled;
            var externalMicHolders = _session != null
                ? _session.CopyExternalMicHolders()
                : Array.Empty<string>();

            TeardownRuntime(disposeCustom: false);
            InitializeRuntime();
            _session.RestoreRuntimeState(
                hadMicConsent,
                hadSendToPcConsent,
                wasRecordingEnabled,
                externalMicHolders);
        }

        private void TeardownRuntime(bool disposeCustom)
        {
            if (!_initialized)
            {
                if (disposeCustom)
                {
                    _customAudioCapture?.Dispose();
                    _customAudioCapture = null;
                    _customClient?.Dispose();
                    _customClient = null;
                }

                return;
            }

            _initialized = false;

            if (_session != null)
            {
                _session.OnSnapshotChanged -= HandleSnapshotChanged;
                _session.OnStartAudioCaptureRequested -= HandleStartAudioCapture;
                _session.Dispose();
                _session.OnStopAudioCaptureRequested -= HandleStopAudioCapture;
                _session = null;
            }

            var shouldDisposeAudio = disposeCustom || !ReferenceEquals(_audioCapture, _customAudioCapture);
            ReleaseActiveAudioCapture(shouldDisposeAudio);

            var shouldDisposeClient = disposeCustom || !ReferenceEquals(_client, _customClient);
            ReleaseActiveClient(shouldDisposeClient);

            if (disposeCustom)
            {
                _customAudioCapture = null;
                _customClient = null;
                _customClock = null;
            }
        }

        private void AttachAudioCapture(IAudioCapture capture)
        {
            _audioCapture = capture;
            if (_audioCapture != null)
            {
                _audioCapture.OnAudioChunk += HandleAudioChunk;
                _audioCapture.OnCaptureUnavailable += HandleAudioCaptureUnavailable;
            }
        }

        private void ReleaseActiveAudioCapture(bool disposeInstance)
        {
            var target = _audioCapture;
            _audioCapture = null;
            if (target == null)
            {
                return;
            }

            target.OnAudioChunk -= HandleAudioChunk;
            target.OnCaptureUnavailable -= HandleAudioCaptureUnavailable;
            if (target.IsCapturing)
            {
                target.StopCapture();
            }

            if (disposeInstance)
            {
                target.Dispose();
            }
        }

        private void ReleaseActiveClient(bool disposeInstance)
        {
            var target = _client;
            _client = null;
            if (disposeInstance && target != null)
            {
                target.Dispose();
            }
        }

        private IAudioCapture CreateAudioCapture()
        {
            return new MicrophoneCapture(_microphoneDeviceName);
        }

        private void HandleAudioChunk(byte[] pcm16LeMono16k)
        {
            _session?.PushAudioChunk(pcm16LeMono16k);
        }

        private void HandleAudioCaptureUnavailable(string reason)
        {
            _session?.NotifyAudioCaptureUnavailable(reason);
        }

        private void HandleStartAudioCapture()
        {
            _audioCapture?.StartCapture();
        }

        private void HandleStopAudioCapture(bool preserveExternalRecording)
        {
            if (preserveExternalRecording && _audioCapture is IMicrophoneYieldable yieldable)
            {
                yieldable.StopCapturePreservingExternalRecording();
                return;
            }

            _audioCapture?.StopCapture();
        }

        private void HandleSnapshotChanged(MonologueListenSnapshot snapshot)
        {
            OnSnapshotChanged?.Invoke(snapshot);
        }
    }
}
