using System;
using System.Collections;
using System.Collections.Generic;
using Inspire.Consult.Audio;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.UI;
using TMPro;
using UnityEngine;

namespace Inspire.Consult
{
    public enum ConsultInferenceMode
    {
        PcGateway = 0,
        Fake = 1
    }

    public enum ConsultAudioInputMode
    {
        Microphone = 0,
        WavFile = 1
    }

    public sealed class ConsultController : MonoBehaviour, IDisplayFrameTracker
    {
        [Header("Inference")]
        [SerializeField] private ConsultInferenceMode _inferenceMode = ConsultInferenceMode.PcGateway;
        [SerializeField] private string _gatewayUrl = PcGatewayInference.DefaultGatewayUrl;

        [Header("Session")]
        [TextArea(2, 4)]
        [SerializeField] private string _workContext = string.Empty;
        [SerializeField] private bool _grantConsentOnStart;
        [SerializeField] private bool _debugEnabled;

        [Header("Audio Input")]
        [SerializeField] private ConsultAudioInputMode _audioInputMode = ConsultAudioInputMode.Microphone;
        [SerializeField] private string _microphoneDeviceName = string.Empty;
        [SerializeField] private string _wavFilePath = string.Empty;
        [SerializeField] private bool _loopWav;

        [Header("Timeouts (ms)")]
        [SerializeField] private int _transcribeDeadlineMs = ConsultConfig.DefaultTranscribeDeadlineMs;
        [SerializeField] private int _generateDeadlineMs = ConsultConfig.DefaultGenerateDeadlineMs;
        [SerializeField] private int _noResponseTimeoutMs = ConsultConfig.DefaultNoResponseTimeoutMs;
        [SerializeField] private int _pingIntervalMs = ConsultConfig.DefaultPingIntervalMs;

        [Header("Views")]
        [SerializeField] private ConsultPanelView _panelView;
        [SerializeField] private ConsultButtonView _buttonView;
        [SerializeField] private TMP_FontAsset _overrideFont;

        [Header("Fake Inference Settings")]
        [SerializeField] private double _fakeReadyDelayMs = 50;
        [SerializeField] private double _fakeTranscribeDelayMs = 250;
        [SerializeField] private double _fakeGenerateDelayMs = 400;
        [SerializeField] private List<FakeConsultScriptTurn> _fakeScript = new List<FakeConsultScriptTurn>();

        private IConsultClock _clock;
        private ConsultConfig _config;
        private IConsultInference _inference;
        private IConsultInference _customInference;
        private IAudioCapture _audioCapture;
        private IAudioCapture _customAudioCapture;
        private ConsultStateMachine _stateMachine;
        private bool _initialized;

        public ConsultState CurrentState => _stateMachine != null ? _stateMachine.State : ConsultState.Idle;
        public string CurrentSessionId => _stateMachine != null ? _stateMachine.SessionId : string.Empty;
        public bool HasActiveJob => _stateMachine != null && !string.IsNullOrEmpty(_stateMachine.ActiveJobId);
        public double LastRttMs => _stateMachine != null ? _stateMachine.LastRttMs : 0;
        public bool MicConsent => _stateMachine != null && _stateMachine.MicConsent;
        public bool SendToPcConsent => _stateMachine != null && _stateMachine.SendToPcConsent;
        public bool HasFullConsent => _stateMachine != null && _stateMachine.HasFullConsent;
        public ConsultInferenceMode InferenceMode => _inferenceMode;
        public string GatewayUrl => _gatewayUrl;
        public bool DebugEnabled => _config != null ? _config.DebugEnabled : _debugEnabled;
        public ConsultDebugSnapshot LatestDebugSnapshot => _stateMachine != null ? _stateMachine.LatestDebugSnapshot : ConsultDebugSnapshot.Empty;

        public event Action<ConsultViewModel> OnViewModelChanged;
        public event Action<ConsultTurnMetrics> OnTurnMetricsRecorded;
        public event Action<int, string> OnTranscriptIntentObserved;
        /// <summary>発話を文字にして返事を作り始めたとき（ターン番号, 発話の文）。</summary>
        public event Action<int, string> OnUtteranceAccepted;
        /// <summary>返事が届いたとき（ターン番号, 返事の文）。</summary>
        public event Action<int, string> OnReplyReceived;
        /// <summary>返事を作っている途中でユーザーが話し始め、その返事を取りやめたとき（ターン番号）。</summary>
        public event Action<int> OnGenerateInterrupted;
        public event Action<ConsultDebugSnapshot> OnDebugSnapshotChanged;

        private void Awake()
        {
            InitializeRuntime();
        }

        private void OnEnable()
        {
            SubscribeViews();
            if (_initialized && _stateMachine != null)
            {
                ApplyViewModel(_stateMachine.GetViewModel());
                SyncDebugToPanelView();
            }
        }

        private void OnDisable()
        {
            UnsubscribeViews();
            if (_initialized && _stateMachine != null)
            {
                _stateMachine.CloseConsult();
            }
        }

        private void Update()
        {
            if (!_initialized)
            {
                return;
            }

            _audioCapture?.Tick();
            _stateMachine?.Tick();
        }

        private void OnDestroy()
        {
            TeardownRuntime(disposeCustom: true);
        }

        public void OpenConsult()
        {
            EnsureInitialized();
            _stateMachine.OpenConsult();
        }

        public void CloseConsult()
        {
            if (!_initialized)
            {
                return;
            }

            _stateMachine.CloseConsult();
        }

        public void GrantConsent()
        {
            GrantConsent(mic: true, sendToPc: true);
        }

        public void GrantConsent(bool mic, bool sendToPc)
        {
            EnsureInitialized();
            _stateMachine.GrantConsent(mic, sendToPc);
        }

        public void RevokeConsent()
        {
            if (!_initialized)
            {
                return;
            }

            _stateMachine.RevokeConsent();
        }

        public void SetWorkContext(string workContext)
        {
            _workContext = workContext ?? string.Empty;
            if (_config != null)
            {
                _config.WorkContext = _workContext;
            }
        }

        public void SetDebugEnabled(bool enabled)
        {
            _debugEnabled = enabled;
            if (_config != null)
            {
                _config.DebugEnabled = enabled;
            }

            SyncDebugToPanelView();
        }

        public void SetFontAsset(TMP_FontAsset font)
        {
            _overrideFont = font;
            ApplyFontToViews();
        }

        public void SetGatewayUrl(string gatewayUrl)
        {
            _gatewayUrl = string.IsNullOrWhiteSpace(gatewayUrl)
                ? PcGatewayInference.DefaultGatewayUrl
                : gatewayUrl.Trim();
            if (_initialized && _customInference == null && _inferenceMode == ConsultInferenceMode.PcGateway)
            {
                RebuildRuntimePreservingConsent();
            }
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

        public void SetInference(IConsultInference customInference)
        {
            if (!_initialized)
            {
                if (ReferenceEquals(_customInference, customInference))
                {
                    return;
                }

                var previous = _customInference;
                _customInference = customInference;
                previous?.Dispose();
                return;
            }

            if (ReferenceEquals(_inference, customInference))
            {
                _customInference = customInference;
                return;
            }

            _customInference = customInference;
            RebuildRuntimePreservingConsent();
        }

        public void SetInferenceMode(ConsultInferenceMode mode)
        {
            if (!_initialized)
            {
                _inferenceMode = mode;
                var previous = _customInference;
                _customInference = null;
                previous?.Dispose();
                return;
            }

            if (_inferenceMode == mode && _customInference == null)
            {
                return;
            }

            _customInference = null;
            _inferenceMode = mode;
            RebuildRuntimePreservingConsent();
        }

        private void RebuildRuntimePreservingConsent()
        {
            var prevMic = MicConsent;
            var prevSend = SendToPcConsent;
            TeardownRuntime();
            InitializeRuntime();
            if (prevMic || prevSend)
            {
                _stateMachine.SetConsent(prevMic, prevSend);
            }
        }

        public void BindViews(ConsultPanelView panelView, ConsultButtonView buttonView, TMP_FontAsset font = null)
        {
            UnsubscribeViews();
            _panelView = panelView;
            _buttonView = buttonView;
            if (font != null)
            {
                _overrideFont = font;
            }

            ApplyFontToViews();
            if (isActiveAndEnabled)
            {
                SubscribeViews();
            }

            if (_stateMachine != null)
            {
                ApplyViewModel(_stateMachine.GetViewModel());
            }

            SyncDebugToPanelView();
        }

        public void ConfigureForHarness(
            ConsultInferenceMode inferenceMode,
            string gatewayUrl,
            ConsultAudioInputMode audioMode,
            bool grantConsentOnStart = false)
        {
            _inferenceMode = inferenceMode;
            _gatewayUrl = string.IsNullOrWhiteSpace(gatewayUrl) ? PcGatewayInference.DefaultGatewayUrl : gatewayUrl;
            _audioInputMode = audioMode;
            _grantConsentOnStart = grantConsentOnStart;
        }

        void IDisplayFrameTracker.WaitForDisplayComplete(Action onDisplayed)
        {
            if (!isActiveAndEnabled)
            {
                onDisplayed?.Invoke();
                return;
            }

            StartCoroutine(WaitForEndOfFrameCoroutine(onDisplayed));
        }

        private IEnumerator WaitForEndOfFrameCoroutine(Action onDisplayed)
        {
            yield return new WaitForEndOfFrame();
            onDisplayed?.Invoke();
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

            _clock = new SystemConsultClock();
            _config = new ConsultConfig
            {
                TranscribeDeadlineMs = Math.Max(500, _transcribeDeadlineMs),
                GenerateDeadlineMs = Math.Max(500, _generateDeadlineMs),
                NoResponseTimeoutMs = Math.Max(1000, _noResponseTimeoutMs),
                PingIntervalMs = Math.Max(1000, _pingIntervalMs),
                WorkContext = _workContext,
                DebugEnabled = _debugEnabled
            };

            _inference = _customInference ?? CreateInference();
            AttachAudioCapture(_customAudioCapture ?? CreateAudioCapture());

            _stateMachine = new ConsultStateMachine(_inference, _clock, _config, this);
            _stateMachine.OnViewChanged += HandleViewChanged;
            _stateMachine.OnStartAudioCaptureRequested += HandleStartAudioCapture;
            _stateMachine.OnStopAudioCaptureRequested += HandleStopAudioCapture;
            _stateMachine.OnTurnMetricsRecorded += HandleTurnMetricsRecorded;
            _stateMachine.OnTranscriptIntentObserved += HandleTranscriptIntentObserved;
            _stateMachine.OnUtteranceAccepted += HandleUtteranceAccepted;
            _stateMachine.OnReplyReceived += HandleReplyReceived;
            _stateMachine.OnGenerateInterrupted += HandleGenerateInterrupted;
            _stateMachine.OnDebugSnapshotChanged += HandleDebugSnapshotChanged;

            if (_grantConsentOnStart)
            {
                _stateMachine.GrantConsent(mic: true, sendToPc: true);
            }

            _initialized = true;
            ApplyFontToViews();
            ApplyViewModel(_stateMachine.GetViewModel());
            SyncDebugToPanelView();
        }

        private void TeardownRuntime(bool disposeCustom = false)
        {
            if (!_initialized)
            {
                if (disposeCustom)
                {
                    _customAudioCapture?.Dispose();
                    _customAudioCapture = null;
                    _customInference?.Dispose();
                    _customInference = null;
                }
                return;
            }

            _initialized = false;

            if (_stateMachine != null)
            {
                _stateMachine.OnViewChanged -= HandleViewChanged;
                _stateMachine.OnStartAudioCaptureRequested -= HandleStartAudioCapture;
                _stateMachine.OnTurnMetricsRecorded -= HandleTurnMetricsRecorded;
                _stateMachine.OnTranscriptIntentObserved -= HandleTranscriptIntentObserved;
                _stateMachine.OnUtteranceAccepted -= HandleUtteranceAccepted;
                _stateMachine.OnReplyReceived -= HandleReplyReceived;
                _stateMachine.OnGenerateInterrupted -= HandleGenerateInterrupted;
                _stateMachine.OnDebugSnapshotChanged -= HandleDebugSnapshotChanged;
                _stateMachine.Dispose();
                _stateMachine.OnStopAudioCaptureRequested -= HandleStopAudioCapture;
                _stateMachine = null;
            }

            var shouldDisposeAudio = disposeCustom || !ReferenceEquals(_audioCapture, _customAudioCapture);
            ReleaseActiveAudioCapture(shouldDisposeAudio);

            var shouldDisposeInference = disposeCustom || !ReferenceEquals(_inference, _customInference);
            ReleaseActiveInference(shouldDisposeInference);

            if (disposeCustom)
            {
                _customAudioCapture = null;
                _customInference = null;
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

        private void ReleaseActiveInference(bool disposeInstance)
        {
            var target = _inference;
            _inference = null;
            if (disposeInstance && target != null)
            {
                target.Dispose();
            }
        }

        private IConsultInference CreateInference()
        {
            if (_inferenceMode == ConsultInferenceMode.Fake)
            {
                var fake = new FakeConsultInference(
                    _clock,
                    _fakeScript != null && _fakeScript.Count > 0 ? _fakeScript : null)
                {
                    ReadyDelayMs = _fakeReadyDelayMs,
                    TranscribeDelayMs = _fakeTranscribeDelayMs,
                    GenerateDelayMs = _fakeGenerateDelayMs,
                    AutoSimulateSpeech = true
                };
                return fake;
            }

            return new PcGatewayInference(_gatewayUrl, _clock);
        }

        private IAudioCapture CreateAudioCapture()
        {
            if (_audioInputMode == ConsultAudioInputMode.WavFile)
            {
                return new WavFileCapture(_wavFilePath, _loopWav, _clock);
            }

            return new MicrophoneCapture(_microphoneDeviceName);
        }

        private void SubscribeViews()
        {
            if (_buttonView != null)
            {
                _buttonView.OnClicked += OpenConsult;
            }

            if (_panelView != null)
            {
                _panelView.OnCloseClicked += CloseConsult;
                _panelView.OnConsentClicked += GrantConsent;
            }
        }

        private void UnsubscribeViews()
        {
            if (_buttonView != null)
            {
                _buttonView.OnClicked -= OpenConsult;
            }

            if (_panelView != null)
            {
                _panelView.OnCloseClicked -= CloseConsult;
                _panelView.OnConsentClicked -= GrantConsent;
            }
        }

        private void ApplyFontToViews()
        {
            if (_overrideFont == null)
            {
                return;
            }

            if (_panelView != null)
            {
                _panelView.SetFontAsset(_overrideFont);
            }

            if (_buttonView != null)
            {
                _buttonView.SetFontAsset(_overrideFont);
            }
        }

        private void HandleAudioChunk(byte[] pcm16LeMono16k)
        {
            _stateMachine?.PushAudioChunk(pcm16LeMono16k);
        }

        private void HandleAudioCaptureUnavailable(string reason)
        {
            _stateMachine?.NotifyAudioCaptureUnavailable(reason);
        }

        private void HandleStartAudioCapture()
        {
            _audioCapture?.StartCapture();
        }

        private void HandleStopAudioCapture()
        {
            _audioCapture?.StopCapture();
        }

        private void HandleViewChanged(ConsultViewModel viewModel)
        {
            ApplyViewModel(viewModel);
            OnViewModelChanged?.Invoke(viewModel);
        }

        private void ApplyViewModel(ConsultViewModel viewModel)
        {
            if (_panelView != null)
            {
                _panelView.ApplyViewModel(viewModel);
            }

            if (_buttonView != null)
            {
                _buttonView.SetVisible(viewModel.IsButtonVisible);
            }
        }

        private void HandleTurnMetricsRecorded(ConsultTurnMetrics metrics)
        {
            if (metrics == null)
            {
                return;
            }

            Debug.Log(metrics.ToSingleLineLog());
            OnTurnMetricsRecorded?.Invoke(metrics);
        }

        private void HandleTranscriptIntentObserved(int turnId, string intent)
        {
            OnTranscriptIntentObserved?.Invoke(turnId, intent);
        }

        private void HandleUtteranceAccepted(int turnId, string utterance)
        {
            InvokeIsolated(() => OnUtteranceAccepted?.Invoke(turnId, utterance));
        }

        private void HandleReplyReceived(int turnId, string reply)
        {
            InvokeIsolated(() => OnReplyReceived?.Invoke(turnId, reply));
        }

        private void HandleGenerateInterrupted(int turnId)
        {
            InvokeIsolated(() => OnGenerateInterrupted?.Invoke(turnId));
        }

        /// <summary>
        /// 状態遷移の途中で呼ばれる通知を外へ流す。受け取る側（チャットの見た目など）が例外を投げても、
        /// 遷移が途中で止まらない（期限が消えたまま Generating に残るなど）よう、ここで受け止める。
        /// </summary>
        private void InvokeIsolated(Action notify)
        {
            try
            {
                notify();
            }
            catch (Exception exception)
            {
                Debug.LogException(exception, this);
            }
        }

        private void HandleDebugSnapshotChanged(ConsultDebugSnapshot snapshot)
        {
            if (_panelView != null)
            {
                _panelView.ApplyDebugSnapshot(snapshot);
            }

            OnDebugSnapshotChanged?.Invoke(snapshot);
        }

        private void SyncDebugToPanelView()
        {
            if (_panelView == null)
            {
                return;
            }

            _panelView.SetDebugFeatureEnabled(DebugEnabled);
            _panelView.ApplyDebugSnapshot(LatestDebugSnapshot);
        }
    }
}
