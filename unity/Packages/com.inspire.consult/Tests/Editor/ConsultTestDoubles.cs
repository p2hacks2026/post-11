using System;
using System.Collections.Generic;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;

namespace Inspire.Consult.Tests.Editor
{
    internal sealed class FakeClock : IConsultClock
    {
        public double NowMs { get; private set; }

        public FakeClock(double initialMs = 1000)
        {
            NowMs = initialMs;
        }

        public void Advance(double deltaMs)
        {
            NowMs += deltaMs;
        }
    }

    internal sealed class ManualDisplayFrameTracker : IDisplayFrameTracker
    {
        private readonly Queue<Action> _pending = new Queue<Action>();

        public int PendingCount => _pending.Count;

        public void WaitForDisplayComplete(Action onDisplayed)
        {
            _pending.Enqueue(onDisplayed);
        }

        public void CompleteNext()
        {
            if (_pending.Count > 0)
            {
                _pending.Dequeue()?.Invoke();
            }
        }

        public void CompleteAll()
        {
            while (_pending.Count > 0)
            {
                _pending.Dequeue()?.Invoke();
            }
        }
    }

    internal sealed class RecordingInference : IConsultInference
    {
        public bool IsConnected { get; private set; }
        public List<ConsultMessage> SentMessages { get; } = new List<ConsultMessage>();
        public List<byte[]> SentAudioChunks { get; } = new List<byte[]>();
        public List<string> ClosingOperations { get; } = new List<string>();
        public int BeginClosingCount { get; private set; }
        public int DisconnectCount { get; private set; }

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

        public void Connect(HelloMessage hello)
        {
            IsConnected = true;
            SentMessages.Add(hello);
        }

        public void SendAudio(byte[] pcm16LeMono16k)
        {
            SentAudioChunks.Add(pcm16LeMono16k);
        }

        public void SendTranscribe(TranscribeMessage message) => SentMessages.Add(message);
        public void SendGenerate(GenerateMessage message) => SentMessages.Add(message);
        public void SendCancel(CancelMessage message) => SentMessages.Add(message);
        public void SendDisplayed(DisplayedMessage message)
        {
            ClosingOperations.Add("Displayed");
            SentMessages.Add(message);
        }

        public void SendPing(PingMessage message) => SentMessages.Add(message);

        public void BeginClosing()
        {
            BeginClosingCount++;
            ClosingOperations.Add("BeginClosing");
        }

        public void SendBye(ByeMessage message)
        {
            ClosingOperations.Add("Bye");
            SentMessages.Add(message);
        }

        public void Disconnect()
        {
            IsConnected = false;
            DisconnectCount++;
            ClosingOperations.Add("Disconnect");
        }

        public void PumpEvents()
        {
        }

        public void Dispose()
        {
            IsConnected = false;
        }

        public void RaiseReady(string sessionId, double receivedAtMs, double serverMs = 0)
        {
            OnReady?.Invoke(new ReadyMessage { session_id = sessionId, server_ms = serverMs }, receivedAtMs);
        }

        public void RaiseSpeechStart(string utteranceId, double audioMs, double receivedAtMs)
        {
            OnSpeechStart?.Invoke(new SpeechStartMessage { utterance_id = utteranceId, audio_ms = audioMs }, receivedAtMs);
        }

        public void RaiseUtteranceFinal(string utteranceId, double startMs, double endMs, double receivedAtMs)
        {
            OnUtteranceFinal?.Invoke(new UtteranceFinalMessage
            {
                utterance_id = utteranceId,
                start_audio_ms = startMs,
                end_audio_ms = endMs
            }, receivedAtMs);
        }

        public void RaiseTranscript(
            string jobId,
            int turnId,
            string text,
            string intent,
            double receivedAtMs,
            TranscriptTimings timings = null)
        {
            OnTranscript?.Invoke(new TranscriptMessage
            {
                job_id = jobId,
                turn_id = turnId,
                text = text,
                intent = intent,
                timings = timings ?? new TranscriptTimings
                {
                    speech_end = 1000,
                    vad_end = 1100,
                    final = 1500,
                    asr_start = 1510,
                    asr_end = 1900,
                    sent = 1905
                }
            }, receivedAtMs);
        }

        public void RaiseReply(
            string jobId,
            int turnId,
            string text,
            bool fallback,
            double receivedAtMs,
            ReplyTimings timings = null)
        {
            OnReply?.Invoke(new ReplyMessage
            {
                job_id = jobId,
                turn_id = turnId,
                text = text,
                fallback = fallback,
                timings = timings ?? new ReplyTimings
                {
                    llm_start = 1910,
                    llm_end = 2400,
                    sent = 2405,
                    prompt_chars = 180,
                    reply_chars = text?.Length ?? 0
                }
            }, receivedAtMs);
        }

        public void RaiseDebug(DebugMessage message, double receivedAtMs)
        {
            OnDebug?.Invoke(message, receivedAtMs);
        }

        public void RaiseError(string code, string message, double receivedAtMs, string jobId = null)
        {
            OnError?.Invoke(new ErrorMessage
            {
                job_id = jobId,
                code = code,
                message = message
            }, receivedAtMs);
        }

        public void RaisePong(double clientMs, double serverMs, double receivedAtMs)
        {
            OnPong?.Invoke(new PongMessage
            {
                client_ms = clientMs,
                server_ms = serverMs
            }, receivedAtMs);
        }

        public void RaiseConnectionFailed(string reason = "connection_refused")
        {
            IsConnected = false;
            OnConnectionFailed?.Invoke(reason);
        }

        public void RaiseDisconnected(string reason = "socket_closed")
        {
            IsConnected = false;
            OnDisconnected?.Invoke(reason);
        }
    }
}
