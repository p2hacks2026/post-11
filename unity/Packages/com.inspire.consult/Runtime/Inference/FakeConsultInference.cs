using System;
using System.Collections.Generic;
using Inspire.Consult.Core;
using Inspire.Consult.Protocol;

namespace Inspire.Consult.Inference
{
    [Serializable]
    public sealed class FakeConsultScriptTurn
    {
        public string utteranceId = "u1";
        public string transcriptText = "作業の進め方で迷っています";
        public string intent = ConsultIntents.Continue;
        public string replyText = "いま、どのあたりで手が止まってる？";
        public bool fallback;
        public string transcribeErrorCode;
        public string generateErrorCode;
        public double speechStartDelayMs = 800;
        public double speechDurationMs = 1200;
    }

    public sealed class FakeConsultInference : IConsultInference
    {
        private sealed class ScheduledAction
        {
            public readonly int ConnectionId;
            public readonly double DueAtMs;
            public readonly Action Execute;

            public ScheduledAction(int connectionId, double dueAtMs, Action execute)
            {
                ConnectionId = connectionId;
                DueAtMs = dueAtMs;
                Execute = execute;
            }
        }

        private readonly IConsultClock _clock;
        private readonly List<ScheduledAction> _scheduled = new List<ScheduledAction>();
        private readonly HashSet<string> _cancelledJobs = new HashSet<string>();
        private readonly List<ConsultMessage> _sentMessages = new List<ConsultMessage>();
        private readonly List<FakeConsultScriptTurn> _script = new List<FakeConsultScriptTurn>();

        private int _connectionId;
        private int _scriptIndex;
        private bool _isConnected;
        private bool _isClosing;
        private double _sessionStartMs;
        private bool _speechScheduledForCurrentTurn;
        private bool _debugEnabled;

        public bool IsConnected => _isConnected;
        public bool IsClosing => _isClosing;
        public IReadOnlyList<ConsultMessage> SentMessages => _sentMessages;
        public long SentAudioBytes { get; private set; }
        public int SentAudioChunks { get; private set; }

        public double ReadyDelayMs { get; set; } = 50;
        public double TranscribeDelayMs { get; set; } = 250;
        public double GenerateDelayMs { get; set; } = 400;
        public double PongDelayMs { get; set; } = 10;
        public bool AutoSimulateSpeech { get; set; } = true;
        public bool FailNextConnect { get; set; }
        public string FailConnectReason { get; set; } = "Simulated connection failure";

        public event Action<ReadyMessage, double> OnReady;
        public event Action<SpeechStartMessage, double> OnSpeechStart;
        public event Action<UtteranceFinalMessage, double> OnUtteranceFinal;
        public event Action<TranscriptMessage, double> OnTranscript;
        public event Action<ReplyMessage, double> OnReply;
        public event Action<DebugMessage, double> OnDebug;
        public event Action<ErrorMessage, double> OnError;
        public event Action<PongMessage, double> OnPong;
        public event Action<string> OnConnectionFailed;
        public event Action<string> OnDisconnected;

        public FakeConsultInference(IConsultClock clock = null, IEnumerable<FakeConsultScriptTurn> script = null)
        {
            _clock = clock ?? new SystemConsultClock();
            if (script != null)
            {
                _script.AddRange(script);
            }
            else
            {
                LoadDefaultDemoScript();
            }
        }

        public void LoadDefaultDemoScript()
        {
            _script.Clear();
            _script.Add(new FakeConsultScriptTurn
            {
                utteranceId = "u1",
                transcriptText = "何から手をつければいいか迷っています",
                intent = ConsultIntents.Continue,
                replyText = "いま一番気になっているのはどの部分？",
                speechStartDelayMs = 800,
                speechDurationMs = 1000
            });
            _script.Add(new FakeConsultScriptTurn
            {
                utteranceId = "u2",
                transcriptText = "まずは小さなプロトタイプから作ってみようかな",
                intent = ConsultIntents.Continue,
                replyText = "最初の15分で試せそうなことは何がありそう？",
                speechStartDelayMs = 1000,
                speechDurationMs = 1000
            });
            _script.Add(new FakeConsultScriptTurn
            {
                utteranceId = "u3",
                transcriptText = "ありがとう、もう大丈夫。自分でやってみる",
                intent = ConsultIntents.End,
                speechStartDelayMs = 1000,
                speechDurationMs = 900
            });
        }

        public void SetScript(IEnumerable<FakeConsultScriptTurn> turns)
        {
            _script.Clear();
            if (turns != null)
            {
                _script.AddRange(turns);
            }
        }

        public void ClearSentHistory()
        {
            _sentMessages.Clear();
            SentAudioBytes = 0;
            SentAudioChunks = 0;
        }

        public void Connect(HelloMessage hello)
        {
            if (hello == null)
            {
                throw new ArgumentNullException(nameof(hello));
            }

            _connectionId++;
            _scheduled.Clear();
            _cancelledJobs.Clear();
            _scriptIndex = 0;
            _isClosing = false;
            _speechScheduledForCurrentTurn = false;
            _debugEnabled = hello.debug;
            _sentMessages.Add(hello);

            var connId = _connectionId;

            if (FailNextConnect)
            {
                _isConnected = false;
                Schedule(connId, ReadyDelayMs, () => OnConnectionFailed?.Invoke(FailConnectReason));
                return;
            }

            if (hello.consent == null || !hello.consent.mic || !hello.consent.send_to_pc)
            {
                _isConnected = false;
                Schedule(connId, ReadyDelayMs, () =>
                {
                    OnError?.Invoke(new ErrorMessage
                    {
                        code = ConsultErrorCodes.ConsentRequired,
                        message = "consent required"
                    }, _clock.NowMs);
                    OnDisconnected?.Invoke("consent_required");
                });
                return;
            }

            _isConnected = true;
            _sessionStartMs = _clock.NowMs + ReadyDelayMs;
            Schedule(connId, ReadyDelayMs, () =>
            {
                OnReady?.Invoke(new ReadyMessage
                {
                    session_id = hello.session_id,
                    server_ms = 0
                }, _clock.NowMs);

                if (AutoSimulateSpeech)
                {
                    ScheduleNextScriptedSpeech(connId);
                }
            });
        }

        public void SendAudio(byte[] pcm16LeMono16k)
        {
            if (_isClosing || pcm16LeMono16k == null || pcm16LeMono16k.Length == 0)
            {
                return;
            }

            SentAudioChunks++;
            SentAudioBytes += pcm16LeMono16k.Length;
        }

        public void SendTranscribe(TranscribeMessage message)
        {
            if (message == null)
            {
                return;
            }

            _sentMessages.Add(message);
            var connId = _connectionId;
            var turn = GetActiveScriptTurn();
            if (turn == null)
            {
                return;
            }

            Schedule(connId, TranscribeDelayMs, () =>
            {
                if (_cancelledJobs.Contains(message.job_id))
                {
                    return;
                }

                var now = _clock.NowMs;
                if (!string.IsNullOrEmpty(turn.transcribeErrorCode))
                {
                    OnError?.Invoke(new ErrorMessage
                    {
                        job_id = message.job_id,
                        code = turn.transcribeErrorCode,
                        message = "simulated transcribe error"
                    }, now);
                    return;
                }

                var relNow = Math.Max(0, now - _sessionStartMs);
                var transcript = new TranscriptMessage
                {
                    job_id = message.job_id,
                    turn_id = message.turn_id,
                    text = turn.transcriptText,
                    intent = turn.intent,
                    timings = new TranscriptTimings
                    {
                        speech_end = Math.Max(0, relNow - TranscribeDelayMs - 500),
                        vad_end = Math.Max(0, relNow - TranscribeDelayMs - 450),
                        final = Math.Max(0, relNow - TranscribeDelayMs),
                        asr_start = Math.Max(0, relNow - TranscribeDelayMs + 10),
                        asr_end = Math.Max(0, relNow - 5),
                        sent = relNow
                    }
                };

                if (turn.intent != ConsultIntents.Continue)
                {
                    _scriptIndex++;
                    _speechScheduledForCurrentTurn = false;
                }

                OnTranscript?.Invoke(transcript, now);

                if (AutoSimulateSpeech && turn.intent == ConsultIntents.Empty)
                {
                    ScheduleNextScriptedSpeech(connId);
                }
            });
        }

        public void SendGenerate(GenerateMessage message)
        {
            if (message == null)
            {
                return;
            }

            _sentMessages.Add(message);
            var connId = _connectionId;
            var turn = GetActiveScriptTurn();
            if (turn == null)
            {
                return;
            }

            Schedule(connId, GenerateDelayMs, () =>
            {
                if (_cancelledJobs.Contains(message.job_id))
                {
                    return;
                }

                var now = _clock.NowMs;
                if (!string.IsNullOrEmpty(turn.generateErrorCode))
                {
                    OnError?.Invoke(new ErrorMessage
                    {
                        job_id = message.job_id,
                        code = turn.generateErrorCode,
                        message = "simulated generate error"
                    }, now);
                    return;
                }

                var relNow = Math.Max(0, now - _sessionStartMs);
                var replyText = turn.replyText ?? string.Empty;
                var reply = new ReplyMessage
                {
                    job_id = message.job_id,
                    turn_id = message.turn_id,
                    text = replyText,
                    fallback = turn.fallback,
                    timings = new ReplyTimings
                    {
                        llm_start = Math.Max(0, relNow - GenerateDelayMs + 10),
                        llm_end = Math.Max(0, relNow - 5),
                        sent = relNow,
                        prompt_chars = (message.context?.utterance?.Length ?? 0) + 120,
                        reply_chars = replyText.Length
                    }
                };

                _scriptIndex++;
                _speechScheduledForCurrentTurn = false;
                OnReply?.Invoke(reply, now);

                if (_debugEnabled)
                {
                    OnDebug?.Invoke(CreateFakeDebugMessage(message, replyText, turn.fallback), now);
                }

                if (AutoSimulateSpeech)
                {
                    ScheduleNextScriptedSpeech(connId);
                }
            });
        }

        public void SendCancel(CancelMessage message)
        {
            if (message == null)
            {
                return;
            }

            _sentMessages.Add(message);
            if (!string.IsNullOrEmpty(message.job_id))
            {
                _cancelledJobs.Add(message.job_id);
            }
        }

        public void SendDisplayed(DisplayedMessage message)
        {
            if (message != null)
            {
                _sentMessages.Add(message);
            }
        }

        public void SendPing(PingMessage message)
        {
            if (message == null)
            {
                return;
            }

            _sentMessages.Add(message);
            var connId = _connectionId;
            Schedule(connId, PongDelayMs, () =>
            {
                var now = _clock.NowMs;
                OnPong?.Invoke(new PongMessage
                {
                    client_ms = message.client_ms,
                    server_ms = Math.Max(0, now - _sessionStartMs)
                }, now);
            });
        }

        public void BeginClosing()
        {
            _isClosing = true;
        }

        public void SendBye(ByeMessage message)
        {
            _isClosing = true;
            if (message != null)
            {
                _sentMessages.Add(message);
            }
        }

        public void Disconnect()
        {
            _connectionId++;
            _isConnected = false;
            _isClosing = false;
            _scheduled.Clear();
            _speechScheduledForCurrentTurn = false;
        }

        public void PumpEvents()
        {
            var nowMs = _clock.NowMs;
            while (true)
            {
                var nextIndex = FindNextDueActionIndex(nowMs);
                if (nextIndex < 0)
                {
                    break;
                }

                var next = _scheduled[nextIndex];
                _scheduled.RemoveAt(nextIndex);
                if (next.ConnectionId != _connectionId)
                {
                    continue;
                }

                next.Execute?.Invoke();
            }
        }

        private int FindNextDueActionIndex(double nowMs)
        {
            var earliestIndex = -1;
            var earliestDueMs = double.MaxValue;
            for (var i = 0; i < _scheduled.Count; i++)
            {
                var item = _scheduled[i];
                if (item.DueAtMs <= nowMs && item.DueAtMs < earliestDueMs)
                {
                    earliestDueMs = item.DueAtMs;
                    earliestIndex = i;
                }
            }

            return earliestIndex;
        }

        public void SimulateDisconnect(string reason = "simulated_disconnect")
        {
            _isConnected = false;
            var connId = _connectionId;
            Schedule(connId, 0, () => OnDisconnected?.Invoke(reason));
        }

        public void EmitSpeechStart(string utteranceId, double audioMs)
        {
            OnSpeechStart?.Invoke(new SpeechStartMessage
            {
                utterance_id = utteranceId,
                audio_ms = audioMs
            }, _clock.NowMs);
        }

        public void EmitUtteranceFinal(string utteranceId, double startAudioMs, double endAudioMs)
        {
            OnUtteranceFinal?.Invoke(new UtteranceFinalMessage
            {
                utterance_id = utteranceId,
                start_audio_ms = startAudioMs,
                end_audio_ms = endAudioMs
            }, _clock.NowMs);
        }

        public void Dispose()
        {
            Disconnect();
        }

        private FakeConsultScriptTurn GetActiveScriptTurn()
        {
            if (_scriptIndex < 0 || _scriptIndex >= _script.Count)
            {
                return null;
            }

            return _script[_scriptIndex];
        }

        private void ScheduleNextScriptedSpeech(int connId)
        {
            if (_speechScheduledForCurrentTurn)
            {
                return;
            }

            var turn = GetActiveScriptTurn();
            if (turn == null)
            {
                return;
            }

            _speechScheduledForCurrentTurn = true;
            var utteranceId = string.IsNullOrEmpty(turn.utteranceId)
                ? $"u{_scriptIndex + 1}"
                : turn.utteranceId;

            var startDelay = Math.Max(0, turn.speechStartDelayMs);
            var endDelay = startDelay + Math.Max(50, turn.speechDurationMs);

            Schedule(connId, startDelay, () =>
            {
                var relStart = Math.Max(0, _clock.NowMs - _sessionStartMs);
                OnSpeechStart?.Invoke(new SpeechStartMessage
                {
                    utterance_id = utteranceId,
                    audio_ms = relStart
                }, _clock.NowMs);
            });

            Schedule(connId, endDelay, () =>
            {
                var relEnd = Math.Max(0, _clock.NowMs - _sessionStartMs);
                var relStart = Math.Max(0, relEnd - turn.speechDurationMs);
                OnUtteranceFinal?.Invoke(new UtteranceFinalMessage
                {
                    utterance_id = utteranceId,
                    start_audio_ms = relStart,
                    end_audio_ms = relEnd
                }, _clock.NowMs);
            });
        }

        private void Schedule(int connId, double delayMs, Action action)
        {
            _scheduled.Add(new ScheduledAction(connId, _clock.NowMs + Math.Max(0, delayMs), action));
        }

        private DebugMessage CreateFakeDebugMessage(GenerateMessage generate, string replyText, bool fallback)
        {
            var inputs = new List<DebugInputEntry>();
            if (generate.context?.history != null)
            {
                for (var i = 0; i < generate.context.history.Length; i++)
                {
                    var entry = generate.context.history[i];
                    if (entry != null)
                    {
                        inputs.Add(new DebugInputEntry
                        {
                            role = entry.role,
                            content = entry.text
                        });
                    }
                }
            }

            if (!string.IsNullOrEmpty(generate.context?.utterance))
            {
                inputs.Add(new DebugInputEntry
                {
                    role = ConsultRoles.User,
                    content = generate.context.utterance
                });
            }

            return new DebugMessage
            {
                job_id = generate.job_id,
                turn_id = generate.turn_id,
                input = inputs.ToArray(),
                raw_output = replyText,
                finish_reason = "stop",
                verdict = fallback ? ConsultDebugVerdicts.Fallback : ConsultDebugVerdicts.Accepted,
                reason = fallback ? "too_short" : null,
                llm_ms = GenerateDelayMs,
                cached_tokens = 0,
                has_cached_tokens = false
            };
        }
    }
}
