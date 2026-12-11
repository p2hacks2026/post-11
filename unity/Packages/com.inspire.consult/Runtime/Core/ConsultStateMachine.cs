using System;
using System.Collections.Generic;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;

namespace Inspire.Consult.Core
{
    public sealed class ConsultStateMachine : IDisposable
    {
        private readonly IConsultInference _inference;
        private readonly IConsultClock _clock;
        private readonly IDisplayFrameTracker _displayTracker;
        private readonly ConsultConfig _config;
        private readonly Func<string> _sessionIdFactory;

        private readonly List<ConsultHistoryEntry> _history = new List<ConsultHistoryEntry>();
        private readonly List<string> _pendingUtteranceIds = new List<string>();
        private readonly Queue<byte[]> _preReadyAudioBuffer = new Queue<byte[]>();

        private int _preReadyAudioBytes;
        private int _jobSequence;
        private bool _isReady;
        private bool _isSpeaking;
        private bool _disposed;

        private string _currentTurnUtteranceText;
        private TranscriptTimings _lastTranscriptTimings;
        private double _lastRttMs;
        private string _lastGenerateJobId = string.Empty;
        private int _lastGenerateTurnId;
        private ConsultDebugSnapshot _latestDebugSnapshot = ConsultDebugSnapshot.Empty;

        private double? _noResponseDeadlineMs;
        private double? _jobDeadlineMs;
        private double? _nextPingAtMs;

        private string _mainText = string.Empty;
        private string _statusText = string.Empty;
        private Action _pendingEndFinalize;

        public ConsultState State { get; private set; } = ConsultState.Idle;
        public string SessionId { get; private set; } = string.Empty;
        public int CurrentTurnId { get; private set; }
        public string ActiveJobId { get; private set; } = string.Empty;

        public bool MicConsent { get; private set; }
        public bool SendToPcConsent { get; private set; }
        public bool HasFullConsent => MicConsent && SendToPcConsent;
        public double LastRttMs => _lastRttMs;
        public IReadOnlyList<ConsultHistoryEntry> History => _history;
        public ConsultDebugSnapshot LatestDebugSnapshot => _latestDebugSnapshot;

        public event Action<ConsultViewModel> OnViewChanged;
        public event Action OnStartAudioCaptureRequested;
        public event Action OnStopAudioCaptureRequested;
        public event Action<ConsultTurnMetrics> OnTurnMetricsRecorded;
        public event Action<int, string> OnTranscriptIntentObserved;
        /// <summary>発話を文字にして返事を作り始めたとき（ターン番号, 発話の文）。</summary>
        public event Action<int, string> OnUtteranceAccepted;
        /// <summary>返事が届いたとき（ターン番号, 返事の文）。</summary>
        public event Action<int, string> OnReplyReceived;
        /// <summary>返事を作っている途中でユーザーが話し始め、その返事を取りやめたとき（ターン番号）。</summary>
        public event Action<int> OnGenerateInterrupted;
        public event Action<ConsultDebugSnapshot> OnDebugSnapshotChanged;

        public ConsultStateMachine(
            IConsultInference inference,
            IConsultClock clock = null,
            ConsultConfig config = null,
            IDisplayFrameTracker displayTracker = null,
            Func<string> sessionIdFactory = null)
        {
            _inference = inference ?? throw new ArgumentNullException(nameof(inference));
            _clock = clock ?? new SystemConsultClock();
            _config = config ?? new ConsultConfig();
            _displayTracker = displayTracker ?? new ImmediateDisplayFrameTracker();
            _sessionIdFactory = sessionIdFactory ?? (() => Guid.NewGuid().ToString("D"));

            SubscribeInference();
        }

        public ConsultViewModel GetViewModel()
        {
            var isPanelVisible = State != ConsultState.Idle;
            var isButtonVisible = State == ConsultState.Idle;
            var isConsentPromptVisible = State == ConsultState.WaitingConsent;

            return new ConsultViewModel(
                State,
                isPanelVisible,
                isButtonVisible,
                isConsentPromptVisible,
                _mainText,
                _statusText);
        }

        public void GrantConsent(bool mic = true, bool sendToPc = true)
        {
            SetConsent(mic, sendToPc);
        }

        public void SetConsent(bool mic, bool sendToPc)
        {
            MicConsent = mic;
            SendToPcConsent = sendToPc;

            if (!HasFullConsent)
            {
                if (State != ConsultState.Idle && State != ConsultState.WaitingConsent)
                {
                    CloseSession(ConsultByeReasons.UserClosed, sendByeIfConnected: true);
                }
                return;
            }

            if (State == ConsultState.WaitingConsent)
            {
                BeginSession();
            }
        }

        public void RevokeConsent()
        {
            MicConsent = false;
            SendToPcConsent = false;
            FlushPendingEndFinalize();

            if (State != ConsultState.Idle)
            {
                var shouldSendBye = IsConnectedOrConnectingState(State);
                CloseSession(ConsultByeReasons.UserClosed, sendByeIfConnected: shouldSendBye);
            }
        }

        public void OpenConsult()
        {
            FlushPendingEndFinalize();

            if (State != ConsultState.Idle)
            {
                return;
            }

            if (!HasFullConsent)
            {
                State = ConsultState.WaitingConsent;
                _mainText = ConsultTexts.Greeting;
                _statusText = ConsultTexts.StatusConsentRequired;
                NotifyViewChanged();
                return;
            }

            BeginSession();
        }

        public void CloseConsult()
        {
            FlushPendingEndFinalize();

            if (State == ConsultState.Idle)
            {
                return;
            }

            var shouldSendBye = IsConnectedOrConnectingState(State);
            CloseSession(ConsultByeReasons.UserClosed, sendByeIfConnected: shouldSendBye);
        }

        public void NotifyAudioCaptureUnavailable(string reason = null)
        {
            FlushPendingEndFinalize();

            if (!IsConnectedOrConnectingState(State))
            {
                return;
            }

            EnterMicrophoneUnavailable();
        }

        public void PushAudioChunk(byte[] pcm16LeMono16k)
        {
            if (pcm16LeMono16k == null || pcm16LeMono16k.Length == 0)
            {
                return;
            }

            if (!HasFullConsent || !IsConnectedOrConnectingState(State))
            {
                return;
            }

            if (!_isReady)
            {
                BufferPreReadyAudio(pcm16LeMono16k);
                return;
            }

            _inference.SendAudio(pcm16LeMono16k);
        }

        public void Tick()
        {
            _inference.PumpEvents();

            var now = _clock.NowMs;

            if (_isReady &&
                _nextPingAtMs.HasValue &&
                now >= _nextPingAtMs.Value &&
                IsActiveSessionState(State))
            {
                SendPing(now);
            }

            if (State == ConsultState.Listening &&
                !_isSpeaking &&
                _noResponseDeadlineMs.HasValue &&
                now >= _noResponseDeadlineMs.Value)
            {
                CloseSession(ConsultByeReasons.NoResponse, sendByeIfConnected: true);
                return;
            }

            if ((State == ConsultState.Transcribing || State == ConsultState.Generating) &&
                _jobDeadlineMs.HasValue &&
                now >= _jobDeadlineMs.Value)
            {
                HandleClientDeadlineExceeded();
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            FlushPendingEndFinalize();
            if (State != ConsultState.Idle)
            {
                CloseSession(ConsultByeReasons.UserClosed, sendByeIfConnected: IsConnectedOrConnectingState(State));
            }

            UnsubscribeInference();
        }

        private void BeginSession()
        {
            ClearTransientState();
            ClearDebugSnapshot();
            _history.Clear();

            SessionId = _sessionIdFactory();
            CurrentTurnId = 1;
            _jobSequence = 0;
            _lastRttMs = 0;

            State = ConsultState.Greeting;
            _mainText = ConsultTexts.Greeting;
            _statusText = ConsultTexts.StatusConnecting;
            NotifyViewChanged();

            var hello = new HelloMessage
            {
                v = ConsultConfig.ProtocolVersion,
                session_id = SessionId,
                consent = new ConsentPayload
                {
                    mic = MicConsent,
                    send_to_pc = SendToPcConsent
                },
                sample_rate = ConsultConfig.SampleRate,
                work_context = _config.GetSanitizedWorkContext(),
                debug = _config.DebugEnabled
            };

            _inference.Connect(hello);

            if (State != ConsultState.Greeting)
            {
                return;
            }

            OnStartAudioCaptureRequested?.Invoke();
        }

        private void HandleReady(ReadyMessage message, double receivedAtMs)
        {
            if (message == null ||
                State != ConsultState.Greeting ||
                !string.Equals(message.session_id, SessionId, StringComparison.Ordinal))
            {
                return;
            }

            _isReady = true;
            FlushPreReadyAudio();
            SendPing(_clock.NowMs);
            EnterListening(restartNoResponseTimer: true);
        }

        private void HandleSpeechStart(SpeechStartMessage message, double receivedAtMs)
        {
            if (message == null)
            {
                return;
            }

            if (State == ConsultState.Listening)
            {
                _isSpeaking = true;
                _noResponseDeadlineMs = null;
                return;
            }

            if (State == ConsultState.Transcribing || State == ConsultState.Generating)
            {
                var wasGenerating = State == ConsultState.Generating;
                if (!string.IsNullOrEmpty(ActiveJobId))
                {
                    _inference.SendCancel(new CancelMessage { job_id = ActiveJobId });
                }

                ActiveJobId = string.Empty;
                _jobDeadlineMs = null;
                _isSpeaking = true;
                _noResponseDeadlineMs = null;
                State = ConsultState.Listening;
                _statusText = ConsultTexts.StatusListening;
                if (wasGenerating)
                {
                    OnGenerateInterrupted?.Invoke(CurrentTurnId);
                }

                NotifyViewChanged();
            }
        }

        private void HandleUtteranceFinal(UtteranceFinalMessage message, double receivedAtMs)
        {
            if (message == null || State != ConsultState.Listening)
            {
                return;
            }

            _isSpeaking = false;
            _noResponseDeadlineMs = null;

            if (!string.IsNullOrEmpty(message.utterance_id) &&
                !_pendingUtteranceIds.Contains(message.utterance_id))
            {
                _pendingUtteranceIds.Add(message.utterance_id);
            }

            ActiveJobId = AllocateJobId();
            State = ConsultState.Transcribing;
            _statusText = ConsultTexts.StatusThinking;
            _jobDeadlineMs = _clock.NowMs + _config.TranscribeDeadlineMs + ConsultConfig.ClientDeadlineGraceMs;
            NotifyViewChanged();

            _inference.SendTranscribe(new TranscribeMessage
            {
                job_id = ActiveJobId,
                turn_id = CurrentTurnId,
                utterance_ids = _pendingUtteranceIds.ToArray(),
                deadline_ms = _config.TranscribeDeadlineMs
            });
        }

        private void HandleTranscript(TranscriptMessage message, double receivedAtMs)
        {
            var isExpectedTranscript =
                message != null &&
                State == ConsultState.Transcribing &&
                message.turn_id == CurrentTurnId &&
                string.Equals(message.job_id, ActiveJobId, StringComparison.Ordinal);

            if (!isExpectedTranscript)
            {
                return;
            }

            ActiveJobId = string.Empty;
            _jobDeadlineMs = null;
            _lastTranscriptTimings = message.timings;
            _lastGenerateJobId = string.Empty;
            _lastGenerateTurnId = 0;
            UpdateDebugSnapshot(ConsultDebugSnapshot.FromTranscript(message));
            OnTranscriptIntentObserved?.Invoke(message.turn_id, message.intent ?? string.Empty);

            switch (message.intent)
            {
                case ConsultIntents.End:
                    HandleEndIntent(message, receivedAtMs);
                    break;
                case ConsultIntents.Empty:
                    ResetTurnAndReturnToListening();
                    break;
                case ConsultIntents.Continue:
                    StartGenerate(message.text ?? string.Empty);
                    break;
                default:
                    ResetTurnAndReturnToListening(ConsultTexts.TimeoutOrErrorRetry);
                    break;
            }
        }

        private void HandleEndIntent(TranscriptMessage message, double receivedAtMs)
        {
            var closingSessionId = SessionId;
            var jobId = message.job_id;
            var turnId = message.turn_id;
            var timings = message.timings;
            var rtt = _lastRttMs;

            OnStopAudioCaptureRequested?.Invoke();
            _inference.BeginClosing();
            ClearTransientState();
            ClearDebugSnapshot();
            _history.Clear();
            SessionId = string.Empty;
            CurrentTurnId = 0;
            State = ConsultState.Idle;
            _mainText = string.Empty;
            _statusText = string.Empty;
            NotifyViewChanged();

            var finalized = false;
            void FinalizeEnd()
            {
                if (finalized)
                {
                    return;
                }

                finalized = true;
                _pendingEndFinalize = null;

                var elapsedMs = Math.Max(0L, (long)Math.Round(_clock.NowMs - receivedAtMs));
                var rttRoundedMs = Math.Max(0L, (long)Math.Round(rtt));
                _inference.SendDisplayed(new DisplayedMessage
                {
                    job_id = jobId,
                    turn_id = turnId,
                    received_to_displayed_ms = elapsedMs,
                    rtt_ms = rttRoundedMs
                });

                var metrics = ConsultTurnMetrics.Create(
                    closingSessionId,
                    turnId,
                    ConsultIntents.End,
                    fallback: false,
                    transcriptTimings: timings,
                    replyTimings: null,
                    rttMs: rtt,
                    receivedToDisplayedMs: elapsedMs);

                OnTurnMetricsRecorded?.Invoke(metrics);

                _inference.SendBye(new ByeMessage { reason = ConsultByeReasons.UserEnded });
                _inference.Disconnect();
            }

            _pendingEndFinalize = FinalizeEnd;
            _displayTracker.WaitForDisplayComplete(FinalizeEnd);
        }

        private void StartGenerate(string utteranceText)
        {
            _currentTurnUtteranceText = utteranceText;
            ActiveJobId = AllocateJobId();
            _lastGenerateJobId = ActiveJobId;
            _lastGenerateTurnId = CurrentTurnId;
            State = ConsultState.Generating;
            _statusText = ConsultTexts.StatusThinking;
            _jobDeadlineMs = _clock.NowMs + _config.GenerateDeadlineMs + ConsultConfig.ClientDeadlineGraceMs;
            NotifyViewChanged();
            OnUtteranceAccepted?.Invoke(CurrentTurnId, utteranceText);

            _inference.SendGenerate(new GenerateMessage
            {
                job_id = ActiveJobId,
                turn_id = CurrentTurnId,
                deadline_ms = _config.GenerateDeadlineMs,
                context = new GenerateContext
                {
                    work_context = _config.GetSanitizedWorkContext(),
                    history = _history.ToArray(),
                    utterance = _currentTurnUtteranceText
                }
            });
        }

        private void HandleReply(ReplyMessage message, double receivedAtMs)
        {
            var isExpectedReply =
                message != null &&
                State == ConsultState.Generating &&
                message.turn_id == CurrentTurnId &&
                string.Equals(message.job_id, ActiveJobId, StringComparison.Ordinal);

            if (!isExpectedReply)
            {
                return;
            }

            ActiveJobId = string.Empty;
            _jobDeadlineMs = null;

            var replyText = message.text ?? string.Empty;
            AppendHistory(ConsultRoles.User, _currentTurnUtteranceText ?? string.Empty);
            AppendHistory(ConsultRoles.Assistant, replyText);

            var sessionId = SessionId;
            var jobId = message.job_id;
            var turnId = message.turn_id;
            var transcriptTimings = _lastTranscriptTimings;
            var replyTimings = message.timings;
            var fallback = message.fallback;

            _pendingUtteranceIds.Clear();
            _currentTurnUtteranceText = null;
            _lastTranscriptTimings = null;
            CurrentTurnId++;

            _mainText = replyText;
            if (replyTimings != null && _latestDebugSnapshot.HasTurn && _latestDebugSnapshot.TurnId == turnId)
            {
                var fallbackLlmMs = Math.Max(0.0, replyTimings.llm_end - replyTimings.llm_start);
                UpdateDebugSnapshot(_latestDebugSnapshot.WithFallbackLlmMs(fallbackLlmMs));
            }

            OnReplyReceived?.Invoke(turnId, replyText);
            EnterListening(restartNoResponseTimer: true);

            _displayTracker.WaitForDisplayComplete(() =>
            {
                if (State == ConsultState.Idle ||
                    !string.Equals(SessionId, sessionId, StringComparison.Ordinal))
                {
                    return;
                }

                var elapsedMs = Math.Max(0L, (long)Math.Round(_clock.NowMs - receivedAtMs));
                var latestRttMs = _lastRttMs;
                var rttRoundedMs = Math.Max(0L, (long)Math.Round(latestRttMs));
                _inference.SendDisplayed(new DisplayedMessage
                {
                    job_id = jobId,
                    turn_id = turnId,
                    received_to_displayed_ms = elapsedMs,
                    rtt_ms = rttRoundedMs
                });

                var metrics = ConsultTurnMetrics.Create(
                    sessionId,
                    turnId,
                    ConsultIntents.Continue,
                    fallback,
                    transcriptTimings,
                    replyTimings,
                    latestRttMs,
                    elapsedMs);
                if (_latestDebugSnapshot.HasTurn && _latestDebugSnapshot.TurnId == turnId)
                {
                    UpdateDebugSnapshot(_latestDebugSnapshot.WithTotalMs(metrics.TotalMs));
                }

                OnTurnMetricsRecorded?.Invoke(metrics);
            });
        }

        private void HandleDebug(DebugMessage message, double receivedAtMs)
        {
            if (message == null || State == ConsultState.Idle)
            {
                return;
            }

            var matchesJob = !string.IsNullOrEmpty(_lastGenerateJobId) &&
                             !string.IsNullOrEmpty(message.job_id) &&
                             string.Equals(message.job_id, _lastGenerateJobId, StringComparison.Ordinal);
            var matchesTurn = string.IsNullOrEmpty(message.job_id) &&
                              _lastGenerateTurnId > 0 &&
                              message.turn_id == _lastGenerateTurnId;

            if (!matchesJob && !matchesTurn)
            {
                return;
            }

            UpdateDebugSnapshot(_latestDebugSnapshot.WithDebugMessage(message));
        }

        private void HandleError(ErrorMessage message, double receivedAtMs)
        {
            if (message == null)
            {
                return;
            }

            if (State == ConsultState.Greeting)
            {
                EnterConnectionFailed();
                return;
            }

            if (State != ConsultState.Transcribing && State != ConsultState.Generating)
            {
                return;
            }

            if (!string.IsNullOrEmpty(message.job_id) &&
                !string.Equals(message.job_id, ActiveJobId, StringComparison.Ordinal))
            {
                return;
            }

            ResetTurnAndReturnToListening(ConsultTexts.TimeoutOrErrorRetry);
        }

        private void HandlePong(PongMessage message, double receivedAtMs)
        {
            if (message == null || !IsActiveSessionState(State))
            {
                return;
            }

            _lastRttMs = Math.Max(0, receivedAtMs - message.client_ms);
        }

        private void HandleConnectionFailed(string reason)
        {
            if (State == ConsultState.Greeting)
            {
                EnterConnectionFailed();
                return;
            }

            if (IsActiveSessionState(State))
            {
                CloseSession(ConsultByeReasons.Error, sendByeIfConnected: false);
            }
        }

        private void HandleDisconnected(string reason)
        {
            if (State == ConsultState.Greeting)
            {
                EnterConnectionFailed();
                return;
            }

            if (IsActiveSessionState(State))
            {
                CloseSession(ConsultByeReasons.Error, sendByeIfConnected: false);
            }
        }

        private void HandleClientDeadlineExceeded()
        {
            if (!string.IsNullOrEmpty(ActiveJobId))
            {
                _inference.SendCancel(new CancelMessage { job_id = ActiveJobId });
            }

            ResetTurnAndReturnToListening(ConsultTexts.TimeoutOrErrorRetry);
        }

        private void ResetTurnAndReturnToListening(string mainTextOverride = null)
        {
            ActiveJobId = string.Empty;
            _jobDeadlineMs = null;
            _pendingUtteranceIds.Clear();
            _currentTurnUtteranceText = null;
            _lastTranscriptTimings = null;
            _lastGenerateJobId = string.Empty;
            _lastGenerateTurnId = 0;
            CurrentTurnId++;

            if (mainTextOverride != null)
            {
                _mainText = mainTextOverride;
            }

            EnterListening(restartNoResponseTimer: true);
        }

        private void EnterListening(bool restartNoResponseTimer)
        {
            State = ConsultState.Listening;
            _isSpeaking = false;
            _statusText = ConsultTexts.StatusListening;
            _noResponseDeadlineMs = restartNoResponseTimer
                ? _clock.NowMs + _config.NoResponseTimeoutMs
                : (double?)null;
            NotifyViewChanged();
        }

        private void EnterConnectionFailed()
        {
            OnStopAudioCaptureRequested?.Invoke();
            ClearTransientState();
            _history.Clear();
            _inference.Disconnect();

            SessionId = string.Empty;
            CurrentTurnId = 0;
            State = ConsultState.ConnectionFailed;
            _mainText = ConsultTexts.ConnectionFailed;
            _statusText = string.Empty;
            NotifyViewChanged();
        }

        private void EnterMicrophoneUnavailable()
        {
            OnStopAudioCaptureRequested?.Invoke();
            ClearTransientState();
            _history.Clear();
            _inference.SendBye(new ByeMessage { reason = ConsultByeReasons.Error });
            _inference.Disconnect();

            SessionId = string.Empty;
            CurrentTurnId = 0;
            State = ConsultState.MicrophoneUnavailable;
            _mainText = ConsultTexts.MicrophoneUnavailable;
            _statusText = string.Empty;
            NotifyViewChanged();
        }

        private void CloseSession(string byeReason, bool sendByeIfConnected)
        {
            OnStopAudioCaptureRequested?.Invoke();
            ClearTransientState();
            ClearDebugSnapshot();
            _history.Clear();

            if (sendByeIfConnected)
            {
                _inference.SendBye(new ByeMessage { reason = byeReason });
                _inference.Disconnect();
            }
            else if (_inference.IsConnected)
            {
                _inference.Disconnect();
            }

            SessionId = string.Empty;
            CurrentTurnId = 0;
            State = ConsultState.Idle;
            _mainText = string.Empty;
            _statusText = string.Empty;
            NotifyViewChanged();
        }

        private void FlushPendingEndFinalize()
        {
            _pendingEndFinalize?.Invoke();
        }

        private void SendPing(double nowMs)
        {
            _inference.SendPing(new PingMessage
            {
                client_ms = (long)Math.Round(nowMs)
            });
            _nextPingAtMs = nowMs + _config.PingIntervalMs;
        }

        private void BufferPreReadyAudio(byte[] pcm)
        {
            var copy = new byte[pcm.Length];
            Buffer.BlockCopy(pcm, 0, copy, 0, pcm.Length);
            _preReadyAudioBuffer.Enqueue(copy);
            _preReadyAudioBytes += copy.Length;

            while (_preReadyAudioBytes > ConsultConfig.MaxPreReadyAudioBytes && _preReadyAudioBuffer.Count > 1)
            {
                var dropped = _preReadyAudioBuffer.Dequeue();
                _preReadyAudioBytes -= dropped.Length;
            }
        }

        private void FlushPreReadyAudio()
        {
            while (_preReadyAudioBuffer.Count > 0)
            {
                _inference.SendAudio(_preReadyAudioBuffer.Dequeue());
            }

            _preReadyAudioBytes = 0;
        }

        private void AppendHistory(string role, string text)
        {
            _history.Add(new ConsultHistoryEntry
            {
                role = role,
                text = text ?? string.Empty
            });

            while (_history.Count > ConsultConfig.MaxHistoryEntries)
            {
                _history.RemoveAt(0);
            }
        }

        private void ClearTransientState()
        {
            ActiveJobId = string.Empty;
            _pendingUtteranceIds.Clear();
            _preReadyAudioBuffer.Clear();
            _preReadyAudioBytes = 0;
            _isReady = false;
            _isSpeaking = false;
            _currentTurnUtteranceText = null;
            _lastTranscriptTimings = null;
            _noResponseDeadlineMs = null;
            _jobDeadlineMs = null;
            _nextPingAtMs = null;
            _lastGenerateJobId = string.Empty;
            _lastGenerateTurnId = 0;
        }

        private void ClearDebugSnapshot()
        {
            UpdateDebugSnapshot(ConsultDebugSnapshot.Empty);
        }

        private void UpdateDebugSnapshot(ConsultDebugSnapshot snapshot)
        {
            _latestDebugSnapshot = snapshot ?? ConsultDebugSnapshot.Empty;
            OnDebugSnapshotChanged?.Invoke(_latestDebugSnapshot);
        }

        private string AllocateJobId()
        {
            _jobSequence++;
            return $"j{_jobSequence}";
        }

        private void NotifyViewChanged()
        {
            OnViewChanged?.Invoke(GetViewModel());
        }

        private static bool IsActiveSessionState(ConsultState state)
        {
            return state == ConsultState.Listening ||
                   state == ConsultState.Transcribing ||
                   state == ConsultState.Generating;
        }

        private static bool IsConnectedOrConnectingState(ConsultState state)
        {
            return state == ConsultState.Greeting || IsActiveSessionState(state);
        }

        private void SubscribeInference()
        {
            _inference.OnReady += HandleReady;
            _inference.OnSpeechStart += HandleSpeechStart;
            _inference.OnUtteranceFinal += HandleUtteranceFinal;
            _inference.OnTranscript += HandleTranscript;
            _inference.OnReply += HandleReply;
            _inference.OnDebug += HandleDebug;
            _inference.OnError += HandleError;
            _inference.OnPong += HandlePong;
            _inference.OnConnectionFailed += HandleConnectionFailed;
            _inference.OnDisconnected += HandleDisconnected;
        }

        private void UnsubscribeInference()
        {
            _inference.OnReady -= HandleReady;
            _inference.OnSpeechStart -= HandleSpeechStart;
            _inference.OnUtteranceFinal -= HandleUtteranceFinal;
            _inference.OnTranscript -= HandleTranscript;
            _inference.OnReply -= HandleReply;
            _inference.OnDebug -= HandleDebug;
            _inference.OnError -= HandleError;
            _inference.OnPong -= HandlePong;
            _inference.OnConnectionFailed -= HandleConnectionFailed;
            _inference.OnDisconnected -= HandleDisconnected;
        }
    }
}
