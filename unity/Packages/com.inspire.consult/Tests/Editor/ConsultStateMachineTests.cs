using System;
using System.Collections.Generic;
using System.Linq;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;
using Inspire.Consult.UI;
using NUnit.Framework;
using TMPro;
using UnityEngine;

namespace Inspire.Consult.Tests.Editor
{
    public sealed class ConsultStateMachineTests
    {
        private FakeClock _clock;
        private RecordingInference _inference;
        private ManualDisplayFrameTracker _displayTracker;
        private ConsultConfig _config;
        private ConsultStateMachine _sm;
        private int _sessionCounter;
        private int _micStartCount;
        private int _micStopCount;
        private List<ConsultTurnMetrics> _recordedMetrics;

        [SetUp]
        public void SetUp()
        {
            _clock = new FakeClock(1000);
            _inference = new RecordingInference();
            _displayTracker = new ManualDisplayFrameTracker();
            _config = new ConsultConfig { WorkContext = "プロトタイプ作成" };
            _sessionCounter = 0;
            _micStartCount = 0;
            _micStopCount = 0;
            _recordedMetrics = new List<ConsultTurnMetrics>();

            _sm = new ConsultStateMachine(
                _inference,
                _clock,
                _config,
                _displayTracker,
                () => $"session-{++_sessionCounter}");

            _sm.OnStartAudioCaptureRequested += () => _micStartCount++;
            _sm.OnStopAudioCaptureRequested += () => _micStopCount++;
            _sm.OnTurnMetricsRecorded += m => _recordedMetrics.Add(m);
        }

        [TearDown]
        public void TearDown()
        {
            _sm?.Dispose();
        }

        [Test]
        public void OpenConsult_ShowsGreetingImmediatelyWithoutWaitingForInference()
        {
            _sm.GrantConsent(mic: true, sendToPc: true);
            _sm.OpenConsult();

            var vm = _sm.GetViewModel();
            Assert.That(vm.State, Is.EqualTo(ConsultState.Greeting));
            Assert.That(vm.IsPanelVisible, Is.True);
            Assert.That(vm.IsButtonVisible, Is.False);
            Assert.That(vm.MainText, Is.EqualTo(ConsultTexts.Greeting));
            Assert.That(_micStartCount, Is.EqualTo(1));

            var hello = _inference.SentMessages.OfType<HelloMessage>().Single();
            Assert.That(hello.session_id, Is.EqualTo("session-1"));
            Assert.That(hello.v, Is.EqualTo(1));
            Assert.That(hello.sample_rate, Is.EqualTo(16000));
            Assert.That(hello.consent.mic, Is.True);
            Assert.That(hello.consent.send_to_pc, Is.True);
            Assert.That(hello.work_context, Is.EqualTo("プロトタイプ作成"));
        }

        [Test]
        public void AudioBeforeReady_IsBufferedAndFlushedAfterReady()
        {
            _sm.GrantConsent(mic: true, sendToPc: true);
            _sm.OpenConsult();

            var chunk1 = new byte[] { 1, 2, 3, 4 };
            var chunk2 = new byte[] { 5, 6, 7, 8 };
            _sm.PushAudioChunk(chunk1);
            _sm.PushAudioChunk(chunk2);

            Assert.That(_inference.SentAudioChunks.Count, Is.EqualTo(0));

            _inference.RaiseReady("session-1", _clock.NowMs);

            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
            Assert.That(_inference.SentAudioChunks.Count, Is.EqualTo(2));
            Assert.That(_inference.SentAudioChunks[0], Is.EqualTo(chunk1));
            Assert.That(_inference.SentAudioChunks[1], Is.EqualTo(chunk2));
            Assert.That(_inference.SentMessages.OfType<PingMessage>().Count(), Is.EqualTo(1));
        }

        [Test]
        public void ContinueFlow_GeneratesReplyDisplaysAndReturnsToListeningWithHistoryAndMetrics()
        {
            StartAndReachListening();

            _inference.RaiseSpeechStart("u1", 100, _clock.NowMs);
            _clock.Advance(500);
            _inference.RaiseUtteranceFinal("u1", 100, 600, _clock.NowMs);

            Assert.That(_sm.State, Is.EqualTo(ConsultState.Transcribing));
            Assert.That(_sm.GetViewModel().StatusText, Is.EqualTo(ConsultTexts.StatusThinking));

            var transcribe = _inference.SentMessages.OfType<TranscribeMessage>().Single();
            Assert.That(transcribe.turn_id, Is.EqualTo(1));
            Assert.That(transcribe.utterance_ids, Is.EqualTo(new[] { "u1" }));
            Assert.That(transcribe.deadline_ms, Is.EqualTo(3000));

            _clock.Advance(200);
            _inference.RaiseTranscript(transcribe.job_id, 1, "配色で迷っています", ConsultIntents.Continue, _clock.NowMs);

            Assert.That(_sm.State, Is.EqualTo(ConsultState.Generating));
            var generate = _inference.SentMessages.OfType<GenerateMessage>().Single();
            Assert.That(generate.turn_id, Is.EqualTo(1));
            Assert.That(generate.deadline_ms, Is.EqualTo(5000));
            Assert.That(generate.context.utterance, Is.EqualTo("配色で迷っています"));
            Assert.That(generate.context.work_context, Is.EqualTo("プロトタイプ作成"));
            Assert.That(generate.context.history.Length, Is.EqualTo(0));

            _clock.Advance(300);
            var replyReceivedMs = _clock.NowMs;
            _inference.RaiseReply(generate.job_id, 1, "一番伝えたい雰囲気はどれに近い？", fallback: false, replyReceivedMs);

            var vm = _sm.GetViewModel();
            Assert.That(vm.State, Is.EqualTo(ConsultState.Listening));
            Assert.That(vm.MainText, Is.EqualTo("一番伝えたい雰囲気はどれに近い？"));
            Assert.That(vm.StatusText, Is.EqualTo(ConsultTexts.StatusListening));
            Assert.That(_sm.CurrentTurnId, Is.EqualTo(2));
            Assert.That(_sm.History.Count, Is.EqualTo(2));
            Assert.That(_sm.History[0].role, Is.EqualTo(ConsultRoles.User));
            Assert.That(_sm.History[0].text, Is.EqualTo("配色で迷っています"));
            Assert.That(_sm.History[1].role, Is.EqualTo(ConsultRoles.Assistant));
            Assert.That(_sm.History[1].text, Is.EqualTo("一番伝えたい雰囲気はどれに近い？"));

            // Simulate end-of-frame display latency (16 ms)
            _clock.Advance(16);
            _displayTracker.CompleteNext();

            var displayed = _inference.SentMessages.OfType<DisplayedMessage>().Single();
            Assert.That(displayed.job_id, Is.EqualTo(generate.job_id));
            Assert.That(displayed.turn_id, Is.EqualTo(1));
            Assert.That(displayed.received_to_displayed_ms, Is.EqualTo(16));
            Assert.That(displayed.rtt_ms, Is.EqualTo(0));

            Assert.That(_recordedMetrics.Count, Is.EqualTo(1));
            var logLine = _recordedMetrics[0].ToSingleLineLog();
            Assert.That(logLine, Does.Not.Contain("配色で迷っています"));
            Assert.That(logLine, Does.Not.Contain("一番伝えたい雰囲気"));
            Assert.That(logLine, Does.Contain("session_id=session-1"));
            Assert.That(logLine, Does.Contain("turn_id=1"));
            Assert.That(logLine, Does.Contain("intent=continue"));
            Assert.That(logLine, Does.Contain("received_to_displayed_ms=16"));
        }

        [Test]
        public void History_CapsAtSixOldestFirstEntries()
        {
            StartAndReachListening();

            for (var turn = 1; turn <= 4; turn++)
            {
                _inference.RaiseUtteranceFinal($"u{turn}", 0, 100, _clock.NowMs);
                var tr = _inference.SentMessages.OfType<TranscribeMessage>().Last();
                _inference.RaiseTranscript(tr.job_id, turn, $"user-{turn}", ConsultIntents.Continue, _clock.NowMs);
                var gen = _inference.SentMessages.OfType<GenerateMessage>().Last();
                _inference.RaiseReply(gen.job_id, turn, $"assistant-{turn}", false, _clock.NowMs);
                _displayTracker.CompleteAll();
            }

            Assert.That(_sm.History.Count, Is.EqualTo(6));
            Assert.That(_sm.History[0].text, Is.EqualTo("user-2"));
            Assert.That(_sm.History[1].text, Is.EqualTo("assistant-2"));
            Assert.That(_sm.History[4].text, Is.EqualTo("user-4"));
            Assert.That(_sm.History[5].text, Is.EqualTo("assistant-4"));
        }

        [Test]
        public void EndIntent_ClosesPanelMeasuresDisplaySendsDisplayedThenByeAndDisconnects()
        {
            StartAndReachListening();

            var ping = _inference.SentMessages.OfType<PingMessage>().Single();
            _clock.Advance(22);
            _inference.RaisePong(ping.client_ms, 22, _clock.NowMs);

            _inference.RaiseUtteranceFinal("u1", 0, 500, _clock.NowMs);
            var tr = _inference.SentMessages.OfType<TranscribeMessage>().Single();

            _clock.Advance(150);
            _inference.RaiseTranscript(tr.job_id, 1, "もう大丈夫", ConsultIntents.End, _clock.NowMs);

            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));
            Assert.That(_sm.GetViewModel().IsPanelVisible, Is.False);
            Assert.That(_sm.GetViewModel().IsButtonVisible, Is.True);
            Assert.That(_micStopCount, Is.EqualTo(1));
            Assert.That(_sm.History.Count, Is.EqualTo(0));

            _clock.Advance(14);
            _displayTracker.CompleteNext();

            var displayedIdx = _inference.SentMessages.FindIndex(m => m is DisplayedMessage);
            var byeIdx = _inference.SentMessages.FindIndex(m => m is ByeMessage);
            Assert.That(displayedIdx, Is.GreaterThanOrEqualTo(0));
            Assert.That(byeIdx, Is.GreaterThan(displayedIdx));

            var displayed = (DisplayedMessage)_inference.SentMessages[displayedIdx];
            Assert.That(displayed.received_to_displayed_ms, Is.EqualTo(14));
            Assert.That(displayed.rtt_ms, Is.EqualTo(22));
            var bye = (ByeMessage)_inference.SentMessages[byeIdx];
            Assert.That(bye.reason, Is.EqualTo(ConsultByeReasons.UserEnded));
            Assert.That(_inference.DisconnectCount, Is.EqualTo(1));
            Assert.That(_recordedMetrics.Count, Is.EqualTo(1));
            Assert.That(_recordedMetrics[0].Intent, Is.EqualTo(ConsultIntents.End));
        }

        [Test]
        public void EndIntent_CallsBeginClosingImmediatelyBeforeDisplayedAndBye()
        {
            StartAndReachListening();

            _inference.RaiseUtteranceFinal("u1", 0, 500, _clock.NowMs);
            var tr = _inference.SentMessages.OfType<TranscribeMessage>().Single();

            _clock.Advance(120);
            _inference.RaiseTranscript(tr.job_id, 1, "もう大丈夫", ConsultIntents.End, _clock.NowMs);

            // Immediately on end intent (before WaitForEndOfFrame completes), mic stops and BeginClosing runs.
            Assert.That(_micStopCount, Is.EqualTo(1));
            Assert.That(_inference.BeginClosingCount, Is.EqualTo(1));
            Assert.That(_inference.SentMessages.OfType<DisplayedMessage>().Count(), Is.EqualTo(0));
            Assert.That(_inference.SentMessages.OfType<ByeMessage>().Count(), Is.EqualTo(0));
            Assert.That(_inference.DisconnectCount, Is.EqualTo(0));
            Assert.That(_inference.ClosingOperations, Is.EqualTo(new[] { "BeginClosing" }));

            _clock.Advance(16);
            _displayTracker.CompleteNext();

            Assert.That(
                _inference.ClosingOperations,
                Is.EqualTo(new[] { "BeginClosing", "Displayed", "Bye", "Disconnect" }));
        }

        [Test]
        public void EmptyIntent_KeepsCurrentMainTextAndReturnsToListening()
        {
            StartAndReachListening();

            const string previousReply = "まずは配色を2色に絞ってみよう。";
            _inference.RaiseUtteranceFinal("u1", 0, 200, _clock.NowMs);
            var tr1 = _inference.SentMessages.OfType<TranscribeMessage>().Single();
            _inference.RaiseTranscript(tr1.job_id, 1, "配色で迷っています", ConsultIntents.Continue, _clock.NowMs);
            var gen1 = _inference.SentMessages.OfType<GenerateMessage>().Single();
            _inference.RaiseReply(gen1.job_id, 1, previousReply, false, _clock.NowMs);
            _displayTracker.CompleteNext();

            Assert.That(_sm.GetViewModel().MainText, Is.EqualTo(previousReply));
            Assert.That(_sm.CurrentTurnId, Is.EqualTo(2));

            _clock.Advance(20000);
            _sm.Tick();
            _inference.RaiseUtteranceFinal("u2", 20000, 20200, _clock.NowMs);
            var tr2 = _inference.SentMessages.OfType<TranscribeMessage>().Last();
            _inference.RaiseTranscript(tr2.job_id, 2, string.Empty, ConsultIntents.Empty, _clock.NowMs);

            var vm = _sm.GetViewModel();
            Assert.That(vm.State, Is.EqualTo(ConsultState.Listening));
            Assert.That(vm.MainText, Is.EqualTo(previousReply));
            Assert.That(vm.StatusText, Is.EqualTo(ConsultTexts.StatusListening));
            Assert.That(_sm.CurrentTurnId, Is.EqualTo(3));
            Assert.That(_inference.SentMessages.OfType<GenerateMessage>().Count(), Is.EqualTo(1));

            // No-response timer is restarted from the empty transcript handling time.
            _clock.Advance(29999);
            _sm.Tick();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));

            _clock.Advance(1);
            _sm.Tick();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));
        }

        [Test]
        public void CloseConsult_WorksFromEveryState()
        {
            // 1. WaitingConsent
            _sm.OpenConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.WaitingConsent));
            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));

            // 2. Greeting
            _sm.GrantConsent(true, true);
            _sm.OpenConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Greeting));
            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));

            // 3. Listening
            StartAndReachListening();
            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));

            // 4. Transcribing
            StartAndReachListening();
            _inference.RaiseUtteranceFinal("u1", 0, 100, _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Transcribing));
            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));

            // 5. Generating
            StartAndReachListening();
            _inference.RaiseUtteranceFinal("u1", 0, 100, _clock.NowMs);
            var tr = _inference.SentMessages.OfType<TranscribeMessage>().Last();
            _inference.RaiseTranscript(tr.job_id, 1, "テスト", ConsultIntents.Continue, _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Generating));
            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));

            // 6. ConnectionFailed
            _sm.OpenConsult();
            _inference.RaiseConnectionFailed();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.ConnectionFailed));
            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));

            // 7. MicrophoneUnavailable
            _sm.OpenConsult();
            _sm.NotifyAudioCaptureUnavailable("no_microphone_device");
            Assert.That(_sm.State, Is.EqualTo(ConsultState.MicrophoneUnavailable));
            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));

            Assert.That(_inference.SentMessages.OfType<ByeMessage>().Count(b => b.reason == ConsultByeReasons.UserClosed), Is.EqualTo(4));
            Assert.That(_inference.SentMessages.OfType<ByeMessage>().Count(b => b.reason == ConsultByeReasons.Error), Is.EqualTo(1));
        }

        [Test]
        public void NoResponseFor30Seconds_ClosesWithNoResponseReason()
        {
            StartAndReachListening();

            _clock.Advance(29999);
            _sm.Tick();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));

            _clock.Advance(1);
            _sm.Tick();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));

            var bye = _inference.SentMessages.OfType<ByeMessage>().Last();
            Assert.That(bye.reason, Is.EqualTo(ConsultByeReasons.NoResponse));
            Assert.That(_micStopCount, Is.EqualTo(1));
        }

        [Test]
        public void SpeechStart_PausesNoResponseTimeoutWhileSpeaking()
        {
            StartAndReachListening();

            _clock.Advance(20000);
            _sm.Tick();
            _inference.RaiseSpeechStart("u1", 20000, _clock.NowMs);

            _clock.Advance(20000);
            _sm.Tick();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
        }

        [Test]
        public void ClientDeadlineExceeded_CancelsAndShowsFallbackForBothTranscribeAndGenerate()
        {
            StartAndReachListening();

            // Transcribe timeout: 3000 + 500 = 3500 ms
            _inference.RaiseUtteranceFinal("u1", 0, 500, _clock.NowMs);
            var tr = _inference.SentMessages.OfType<TranscribeMessage>().Single();

            _clock.Advance(3499);
            _sm.Tick();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Transcribing));

            _clock.Advance(1);
            _sm.Tick();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
            Assert.That(_sm.GetViewModel().MainText, Is.EqualTo(ConsultTexts.TimeoutOrErrorRetry));
            Assert.That(_inference.SentMessages.OfType<CancelMessage>().Last().job_id, Is.EqualTo(tr.job_id));

            // Generate timeout: 5000 + 500 = 5500 ms
            _inference.RaiseUtteranceFinal("u2", 600, 1200, _clock.NowMs);
            var tr2 = _inference.SentMessages.OfType<TranscribeMessage>().Last();
            _inference.RaiseTranscript(tr2.job_id, tr2.turn_id, "テスト", ConsultIntents.Continue, _clock.NowMs);
            var gen = _inference.SentMessages.OfType<GenerateMessage>().Single();

            _clock.Advance(5500);
            _sm.Tick();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
            Assert.That(_sm.GetViewModel().MainText, Is.EqualTo(ConsultTexts.TimeoutOrErrorRetry));
            Assert.That(_inference.SentMessages.OfType<CancelMessage>().Last().job_id, Is.EqualTo(gen.job_id));
        }

        [Test]
        public void SpeechStartDuringProcessing_CancelsJobAndMergesUtteranceIdsInSameTurn()
        {
            StartAndReachListening();

            // Barge-in during Transcribing
            _inference.RaiseUtteranceFinal("u1", 0, 400, _clock.NowMs);
            var tr1 = _inference.SentMessages.OfType<TranscribeMessage>().Last();
            Assert.That(tr1.turn_id, Is.EqualTo(1));
            Assert.That(tr1.utterance_ids, Is.EqualTo(new[] { "u1" }));

            _inference.RaiseSpeechStart("u2", 500, _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
            Assert.That(_inference.SentMessages.OfType<CancelMessage>().Last().job_id, Is.EqualTo(tr1.job_id));

            // Stale transcript from cancelled job must be ignored
            _inference.RaiseTranscript(tr1.job_id, 1, "stale", ConsultIntents.End, _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));

            _inference.RaiseUtteranceFinal("u2", 500, 900, _clock.NowMs);
            var tr2 = _inference.SentMessages.OfType<TranscribeMessage>().Last();
            Assert.That(tr2.turn_id, Is.EqualTo(1));
            Assert.That(tr2.utterance_ids, Is.EqualTo(new[] { "u1", "u2" }));

            // Continue to Generating, then barge-in during Generating
            _inference.RaiseTranscript(tr2.job_id, 1, "続きがある", ConsultIntents.Continue, _clock.NowMs);
            var gen1 = _inference.SentMessages.OfType<GenerateMessage>().Last();

            _inference.RaiseSpeechStart("u3", 1000, _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
            Assert.That(_inference.SentMessages.OfType<CancelMessage>().Last().job_id, Is.EqualTo(gen1.job_id));

            // Stale reply from cancelled generate job must be ignored
            _inference.RaiseReply(gen1.job_id, 1, "古い返信", false, _clock.NowMs);
            Assert.That(_sm.GetViewModel().MainText, Is.EqualTo(ConsultTexts.Greeting));

            _inference.RaiseUtteranceFinal("u3", 1000, 1400, _clock.NowMs);
            var tr3 = _inference.SentMessages.OfType<TranscribeMessage>().Last();
            Assert.That(tr3.turn_id, Is.EqualTo(1));
            Assert.That(tr3.utterance_ids, Is.EqualTo(new[] { "u1", "u2", "u3" }));
        }

        [Test]
        public void StaleResultsAndPostCloseResults_AreIgnored()
        {
            StartAndReachListening();

            _inference.RaiseUtteranceFinal("u1", 0, 500, _clock.NowMs);
            var tr = _inference.SentMessages.OfType<TranscribeMessage>().Single();

            // Wrong job_id / turn_id ignored
            _inference.RaiseTranscript("wrong-job", 1, "ignored", ConsultIntents.End, _clock.NowMs);
            _inference.RaiseTranscript(tr.job_id, 99, "ignored", ConsultIntents.End, _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Transcribing));

            // Close and deliver late transcript & reply -> ignored
            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));

            _inference.RaiseTranscript(tr.job_id, 1, "late", ConsultIntents.Continue, _clock.NowMs);
            _inference.RaiseReply("j99", 1, "late reply", false, _clock.NowMs);

            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));
            Assert.That(_sm.GetViewModel().IsPanelVisible, Is.False);
            Assert.That(_sm.GetViewModel().MainText, Is.EqualTo(string.Empty));
        }

        [Test]
        public void NewConsultAfterClose_UsesNewSessionId()
        {
            StartAndReachListening();
            Assert.That(_sm.SessionId, Is.EqualTo("session-1"));

            _sm.CloseConsult();
            Assert.That(_sm.SessionId, Is.EqualTo(string.Empty));

            _sm.OpenConsult();
            Assert.That(_sm.SessionId, Is.EqualTo("session-2"));

            // Stale ready from session-1 must be ignored
            _inference.RaiseReady("session-1", _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Greeting));

            _inference.RaiseReady("session-2", _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
        }

        [Test]
        public void ConnectionFailure_ShowsErrorTextAndKeepsCloseActionAvailable()
        {
            _sm.GrantConsent(true, true);
            _sm.OpenConsult();
            _inference.RaiseConnectionFailed("refused");

            var vm = _sm.GetViewModel();
            Assert.That(vm.State, Is.EqualTo(ConsultState.ConnectionFailed));
            Assert.That(vm.IsPanelVisible, Is.True);
            Assert.That(vm.MainText, Is.EqualTo(ConsultTexts.ConnectionFailed));
            Assert.That(_micStopCount, Is.EqualTo(1));

            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));
            Assert.That(_sm.GetViewModel().IsPanelVisible, Is.False);
        }

        [Test]
        public void DisconnectDuringActiveSession_ClosesToIdleAndDiscardsHistory()
        {
            StartAndReachListening();
            _inference.RaiseUtteranceFinal("u1", 0, 200, _clock.NowMs);
            var tr = _inference.SentMessages.OfType<TranscribeMessage>().Single();
            _inference.RaiseTranscript(tr.job_id, 1, "相談内容", ConsultIntents.Continue, _clock.NowMs);
            var gen = _inference.SentMessages.OfType<GenerateMessage>().Single();
            _inference.RaiseReply(gen.job_id, 1, "返信内容", false, _clock.NowMs);
            _displayTracker.CompleteAll();
            Assert.That(_sm.History.Count, Is.EqualTo(2));

            _inference.RaiseDisconnected("network_lost");

            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));
            Assert.That(_sm.History.Count, Is.EqualTo(0));
            Assert.That(_micStopCount, Is.EqualTo(1));
        }

        [Test]
        public void ConsentRules_ShowsGreetingWithoutRecordingUntilBothGrantedAndRevokeClosesImmediately()
        {
            // No consent
            _sm.OpenConsult();
            var vm = _sm.GetViewModel();
            Assert.That(vm.State, Is.EqualTo(ConsultState.WaitingConsent));
            Assert.That(vm.IsPanelVisible, Is.True);
            Assert.That(vm.IsConsentPromptVisible, Is.True);
            Assert.That(vm.MainText, Is.EqualTo(ConsultTexts.Greeting));
            Assert.That(vm.StatusText, Is.EqualTo(ConsultTexts.StatusConsentRequired));
            Assert.That(_micStartCount, Is.EqualTo(0));
            Assert.That(_inference.SentMessages.Count, Is.EqualTo(0));

            // Audio pushed without consent is dropped
            _sm.PushAudioChunk(new byte[] { 1, 2, 3, 4 });
            Assert.That(_inference.SentAudioChunks.Count, Is.EqualTo(0));

            // Only one consent is still not enough
            _sm.GrantConsent(mic: true, sendToPc: false);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.WaitingConsent));
            Assert.That(_micStartCount, Is.EqualTo(0));

            // Both granted -> connects and starts mic
            _sm.GrantConsent(mic: true, sendToPc: true);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Greeting));
            Assert.That(_micStartCount, Is.EqualTo(1));
            Assert.That(_inference.SentMessages.OfType<HelloMessage>().Count(), Is.EqualTo(1));

            _inference.RaiseReady("session-1", _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));

            // Revoke during session -> closes immediately, stops mic, clears history
            _sm.RevokeConsent();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));
            Assert.That(_sm.HasFullConsent, Is.False);
            Assert.That(_micStopCount, Is.EqualTo(1));
            Assert.That(_sm.History.Count, Is.EqualTo(0));
        }

        [Test]
        public void PeriodicPingAndPong_MeasuresRttEveryTenSeconds()
        {
            StartAndReachListening();
            Assert.That(_inference.SentMessages.OfType<PingMessage>().Count(), Is.EqualTo(1));

            var firstPing = _inference.SentMessages.OfType<PingMessage>().First();
            _clock.Advance(24);
            _inference.RaisePong(firstPing.client_ms, 24, _clock.NowMs);
            Assert.That(_sm.LastRttMs, Is.EqualTo(24).Within(0.01));

            _clock.Advance(9975);
            _sm.Tick();
            Assert.That(_inference.SentMessages.OfType<PingMessage>().Count(), Is.EqualTo(1));

            _clock.Advance(1);
            _sm.Tick();
            Assert.That(_inference.SentMessages.OfType<PingMessage>().Count(), Is.EqualTo(2));
        }

        [Test]
        public void FakeConsultInference_DrivesFullScriptDeterministicallyWithFakeClock()
        {
            var fakeClock = new FakeClock(0);
            var fakeInference = new FakeConsultInference(fakeClock, new[]
            {
                new FakeConsultScriptTurn
                {
                    utteranceId = "u1",
                    transcriptText = "方向性に悩んでいます",
                    intent = ConsultIntents.Continue,
                    replyText = "一番大事にしたい軸は何？",
                    speechStartDelayMs = 100,
                    speechDurationMs = 200
                },
                new FakeConsultScriptTurn
                {
                    utteranceId = "u2",
                    transcriptText = "ありがとう、整理できた",
                    intent = ConsultIntents.End,
                    speechStartDelayMs = 100,
                    speechDurationMs = 200
                }
            })
            {
                ReadyDelayMs = 50,
                TranscribeDelayMs = 100,
                GenerateDelayMs = 150,
                AutoSimulateSpeech = true
            };

            using (var sm = new ConsultStateMachine(fakeInference, fakeClock))
            {
                sm.GrantConsent(true, true);
                sm.OpenConsult();
                Assert.That(sm.GetViewModel().MainText, Is.EqualTo(ConsultTexts.Greeting));

                // Ready at 50ms
                fakeClock.Advance(50);
                sm.Tick();
                Assert.That(sm.State, Is.EqualTo(ConsultState.Listening));

                // Speech start at +100ms, final at +300ms
                fakeClock.Advance(300);
                sm.Tick();
                Assert.That(sm.State, Is.EqualTo(ConsultState.Transcribing));

                // Transcript at +100ms -> Generating
                fakeClock.Advance(100);
                sm.Tick();
                Assert.That(sm.State, Is.EqualTo(ConsultState.Generating));

                // Reply at +150ms -> Listening with reply
                fakeClock.Advance(150);
                sm.Tick();
                Assert.That(sm.State, Is.EqualTo(ConsultState.Listening));
                Assert.That(sm.GetViewModel().MainText, Is.EqualTo("一番大事にしたい軸は何？"));

                // Turn 2: speech + end -> Idle
                fakeClock.Advance(300);
                sm.Tick();
                fakeClock.Advance(100);
                sm.Tick();
                Assert.That(sm.State, Is.EqualTo(ConsultState.Idle));
            }
        }

        [Test]
        public void ServerError_ForActiveJobShowsRetryTextAndIgnoresStaleJobError()
        {
            StartAndReachListening();

            _inference.RaiseUtteranceFinal("u1", 0, 400, _clock.NowMs);
            var tr = _inference.SentMessages.OfType<TranscribeMessage>().Single();

            // Error for another job_id must be ignored
            _inference.RaiseError(ConsultErrorCodes.DeadlineExceeded, "stale", _clock.NowMs, jobId: "j999");
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Transcribing));

            // Error for active job_id recovers to Listening with fallback text
            _inference.RaiseError(ConsultErrorCodes.DeadlineExceeded, "timeout", _clock.NowMs, jobId: tr.job_id);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
            Assert.That(_sm.GetViewModel().MainText, Is.EqualTo(ConsultTexts.TimeoutOrErrorRetry));
        }

        [Test]
        public void WorkContext_Exceeding200Chars_IsTruncatedBeforeSending()
        {
            _config.WorkContext = new string('あ', 250);
            _sm.GrantConsent(true, true);
            _sm.OpenConsult();

            var hello = _inference.SentMessages.OfType<HelloMessage>().Single();
            Assert.That(hello.work_context.Length, Is.EqualTo(ConsultConfig.MaxWorkContextChars));
        }

        [Test]
        public void MicrophoneUnavailable_SynchronouslyOnStart_ShowsMessageSendsByeErrorAndKeepsClose()
        {
            _sm.GrantConsent(true, true);
            _sm.OnStartAudioCaptureRequested += () => _sm.NotifyAudioCaptureUnavailable("no_microphone_device");

            _sm.OpenConsult();

            var vm = _sm.GetViewModel();
            Assert.That(vm.State, Is.EqualTo(ConsultState.MicrophoneUnavailable));
            Assert.That(vm.IsPanelVisible, Is.True);
            Assert.That(vm.IsButtonVisible, Is.False);
            Assert.That(vm.MainText, Is.EqualTo(ConsultTexts.MicrophoneUnavailable));
            Assert.That(vm.StatusText, Is.EqualTo(string.Empty));
            Assert.That(_micStopCount, Is.EqualTo(1));

            var bye = _inference.SentMessages.OfType<ByeMessage>().Single();
            Assert.That(bye.reason, Is.EqualTo(ConsultByeReasons.Error));
            Assert.That(_inference.DisconnectCount, Is.EqualTo(1));

            // Stale ready arriving afterwards is ignored
            _inference.RaiseReady("session-1", _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.MicrophoneUnavailable));

            // Close returns to Idle without sending another bye
            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));
            Assert.That(_inference.SentMessages.OfType<ByeMessage>().Count(), Is.EqualTo(1));
        }

        [Test]
        public void MicrophoneUnavailable_DuringActiveSession_DiscardsHistoryAndSendsByeError()
        {
            StartAndReachListening();
            _inference.RaiseUtteranceFinal("u1", 0, 300, _clock.NowMs);
            var tr = _inference.SentMessages.OfType<TranscribeMessage>().Single();
            _inference.RaiseTranscript(tr.job_id, 1, "相談テキスト", ConsultIntents.Continue, _clock.NowMs);
            var gen = _inference.SentMessages.OfType<GenerateMessage>().Single();
            _inference.RaiseReply(gen.job_id, 1, "返信テキスト", false, _clock.NowMs);
            _displayTracker.CompleteAll();
            Assert.That(_sm.History.Count, Is.EqualTo(2));

            _sm.NotifyAudioCaptureUnavailable("permission_denied");

            Assert.That(_sm.State, Is.EqualTo(ConsultState.MicrophoneUnavailable));
            Assert.That(_sm.GetViewModel().MainText, Is.EqualTo(ConsultTexts.MicrophoneUnavailable));
            Assert.That(_sm.History.Count, Is.EqualTo(0));
            Assert.That(_micStopCount, Is.EqualTo(1));
            Assert.That(_inference.SentMessages.OfType<ByeMessage>().Last().reason, Is.EqualTo(ConsultByeReasons.Error));
            Assert.That(_inference.DisconnectCount, Is.EqualTo(1));

            _sm.CloseConsult();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));
        }

        [Test]
        public void DebugConfig_DefaultFalseAndTruePopulatesHelloAndLatestDebugSnapshot()
        {
            Assert.That(_config.DebugEnabled, Is.False);

            _sm.GrantConsent(mic: true, sendToPc: true);
            _sm.OpenConsult();
            var defaultHello = _inference.SentMessages.OfType<HelloMessage>().Single();
            Assert.That(defaultHello.debug, Is.False);
            _sm.CloseConsult();

            _config.DebugEnabled = true;
            _sm.OpenConsult();
            var debugHello = _inference.SentMessages.OfType<HelloMessage>().Last();
            Assert.That(debugHello.debug, Is.True);
            _inference.RaiseReady(_sm.SessionId, _clock.NowMs);

            // Empty transcript shows (空)
            _inference.RaiseUtteranceFinal("u-empty", 0, 100, _clock.NowMs);
            var trEmpty = _inference.SentMessages.OfType<TranscribeMessage>().Last();
            _inference.RaiseTranscript(trEmpty.job_id, 1, "", ConsultIntents.Empty, _clock.NowMs);
            Assert.That(_sm.LatestDebugSnapshot.FormatDisplayText(), Does.Contain("認識：（空）（empty）"));

            // Continue turn receives reply, debug, and display metrics
            _inference.RaiseUtteranceFinal("u2", 100, 600, _clock.NowMs);
            var tr2 = _inference.SentMessages.OfType<TranscribeMessage>().Last();
            _inference.RaiseTranscript(tr2.job_id, 2, "配色で迷っています", ConsultIntents.Continue, _clock.NowMs);
            var gen2 = _inference.SentMessages.OfType<GenerateMessage>().Last();
            _inference.RaiseReply(gen2.job_id, 2, "どの色が一番近い？", fallback: false, _clock.NowMs);
            _inference.RaiseDebug(new DebugMessage
            {
                job_id = gen2.job_id,
                turn_id = 2,
                input = new[]
                {
                    new DebugInputEntry { role = ConsultRoles.User, content = "古い1" },
                    new DebugInputEntry { role = ConsultRoles.Assistant, content = "古い2" },
                    new DebugInputEntry { role = ConsultRoles.User, content = "直近3" },
                    new DebugInputEntry { role = ConsultRoles.Assistant, content = "直近4" },
                    new DebugInputEntry { role = ConsultRoles.User, content = "直近5" }
                },
                raw_output = "生の返事",
                finish_reason = "stop",
                verdict = ConsultDebugVerdicts.Fallback,
                reason = "too_long",
                llm_ms = 512.3,
                cached_tokens = 357,
                has_cached_tokens = true
            }, _clock.NowMs);

            _clock.Advance(20);
            _displayTracker.CompleteAll();

            var display = _sm.LatestDebugSnapshot.FormatDisplayText();
            Assert.That(display, Does.Contain("認識：「配色で迷っています」（continue）"));
            Assert.That(display, Does.Not.Contain("古い1"));
            Assert.That(display, Does.Contain("AI：古い2"));
            Assert.That(display, Does.Contain("あなた：直近3"));
            Assert.That(display, Does.Contain("AI：直近4"));
            Assert.That(display, Does.Contain("あなた：直近5"));
            Assert.That(display, Does.Contain("出力：「生の返事」"));
            Assert.That(display, Does.Contain("判定：定型文（too_long）"));
            Assert.That(display, Does.Contain("時間：認識 390 ms／生成 512 ms／合計 1425 ms"));
        }

        [Test]
        public void SessionEnd_ClearsLatestDebugSnapshotAndPanelDebugText()
        {
            var panelGo = new GameObject("TestConsultPanelForDebugClear");
            try
            {
                var panelRoot = new GameObject("PanelRoot");
                panelRoot.transform.SetParent(panelGo.transform, false);
                var debugArea = new GameObject("DebugArea");
                debugArea.transform.SetParent(panelRoot.transform, false);
                var debugText = new GameObject("DebugText").AddComponent<TextMeshProUGUI>();
                debugText.transform.SetParent(debugArea.transform, false);

                var panelView = panelGo.AddComponent<ConsultPanelView>();
                panelView.BindReferences(null, panelRoot, null, null, null, null, null, null);
                panelView.BindDebugReferences(debugArea, debugText, null, null);
                panelView.SetDebugFeatureEnabled(true);

                _sm.OnViewChanged += panelView.ApplyViewModel;
                _sm.OnDebugSnapshotChanged += panelView.ApplyDebugSnapshot;
                try
                {
                    _config.DebugEnabled = true;
                    StartAndReachListening();

                    _inference.RaiseUtteranceFinal("u1", 0, 400, _clock.NowMs);
                    var tr = _inference.SentMessages.OfType<TranscribeMessage>().Single();
                    _inference.RaiseTranscript(tr.job_id, 1, "秘密の相談内容", ConsultIntents.Continue, _clock.NowMs);
                    var gen = _inference.SentMessages.OfType<GenerateMessage>().Single();
                    _inference.RaiseReply(gen.job_id, 1, "返信です", fallback: false, _clock.NowMs);
                    _inference.RaiseDebug(new DebugMessage
                    {
                        job_id = gen.job_id,
                        turn_id = 1,
                        input = new[] { new DebugInputEntry { role = ConsultRoles.User, content = "秘密の入力" } },
                        raw_output = "秘密の出力",
                        finish_reason = "stop",
                        verdict = ConsultDebugVerdicts.Accepted,
                        reason = null,
                        llm_ms = 120.0
                    }, _clock.NowMs);
                    _displayTracker.CompleteAll();

                    Assert.That(_sm.LatestDebugSnapshot.HasTurn, Is.True);
                    Assert.That(panelView.CurrentDebugText, Does.Contain("秘密の相談内容"));
                    Assert.That(panelView.CurrentDebugText, Does.Contain("秘密の出力"));

                    // 閉じる操作でスナップショットとパネルのデバッグ欄の文が空になる
                    _sm.CloseConsult();
                    Assert.That(_sm.LatestDebugSnapshot.HasTurn, Is.False);
                    Assert.That(_sm.LatestDebugSnapshot.TranscriptText, Is.Empty);
                    Assert.That(_sm.LatestDebugSnapshot.InputEntries, Is.Empty);
                    Assert.That(_sm.LatestDebugSnapshot.RawOutput, Is.Empty);
                    Assert.That(panelView.CurrentDebugText, Is.Empty);

                    // 終了判定（end）でも同様にスナップショットとデバッグ欄の文が空になる
                    StartAndReachListening();
                    _inference.RaiseUtteranceFinal("u2", 0, 300, _clock.NowMs);
                    var trEnd = _inference.SentMessages.OfType<TranscribeMessage>().Last();
                    _inference.RaiseTranscript(trEnd.job_id, 1, "解決しました", ConsultIntents.End, _clock.NowMs);
                    _displayTracker.CompleteAll();

                    Assert.That(_sm.State, Is.EqualTo(ConsultState.Idle));
                    Assert.That(_sm.LatestDebugSnapshot.HasTurn, Is.False);
                    Assert.That(_sm.LatestDebugSnapshot.TranscriptText, Is.Empty);
                    Assert.That(panelView.CurrentDebugText, Is.Empty);
                }
                finally
                {
                    _sm.OnViewChanged -= panelView.ApplyViewModel;
                    _sm.OnDebugSnapshotChanged -= panelView.ApplyDebugSnapshot;
                }
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(panelGo);
            }
        }

        [Test]
        public void GenerateDeadlineExceeded_IgnoresLateDebugFrameForDiscardedJob()
        {
            _config.DebugEnabled = true;
            StartAndReachListening();

            _inference.RaiseUtteranceFinal("u1", 0, 400, _clock.NowMs);
            var transcribe = _inference.SentMessages.OfType<TranscribeMessage>().Single();
            _inference.RaiseTranscript(transcribe.job_id, 1, "締め切り超過の確認", ConsultIntents.Continue, _clock.NowMs);
            var generate = _inference.SentMessages.OfType<GenerateMessage>().Single();
            var snapshotBeforeDeadline = _sm.LatestDebugSnapshot;
            var displayBeforeDeadline = snapshotBeforeDeadline.FormatDisplayText();

            var generateDeadlineWithGraceMs = _config.GenerateDeadlineMs + ConsultConfig.ClientDeadlineGraceMs;
            _clock.Advance(generateDeadlineWithGraceMs);
            _sm.Tick();
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
            Assert.That(_sm.GetViewModel().MainText, Is.EqualTo(ConsultTexts.TimeoutOrErrorRetry));
            Assert.That(_inference.SentMessages.OfType<CancelMessage>().Last().job_id, Is.EqualTo(generate.job_id));

            var debugChangedCount = 0;
            _sm.OnDebugSnapshotChanged += _ => debugChangedCount++;

            _inference.RaiseDebug(new DebugMessage
            {
                job_id = generate.job_id,
                turn_id = generate.turn_id,
                input = new[] { new DebugInputEntry { role = ConsultRoles.User, content = "締め切り超過の確認" } },
                raw_output = "遅れて届いた返事",
                finish_reason = "stop",
                verdict = ConsultDebugVerdicts.Accepted,
                reason = null,
                llm_ms = 5600.0
            }, _clock.NowMs);

            _inference.RaiseDebug(new DebugMessage
            {
                job_id = string.Empty,
                turn_id = generate.turn_id,
                input = new[] { new DebugInputEntry { role = ConsultRoles.User, content = "締め切り超過の確認" } },
                raw_output = "遅れて届いた返事（job_idなし）",
                finish_reason = "stop",
                verdict = ConsultDebugVerdicts.Accepted,
                reason = null,
                llm_ms = 5600.0
            }, _clock.NowMs);

            var displayAfterLateDebug = _sm.LatestDebugSnapshot.FormatDisplayText();
            Assert.That(debugChangedCount, Is.EqualTo(0));
            Assert.That(_sm.LatestDebugSnapshot, Is.SameAs(snapshotBeforeDeadline));
            Assert.That(_sm.LatestDebugSnapshot.HasRawOutput, Is.False);
            Assert.That(_sm.LatestDebugSnapshot.Verdict, Is.Empty);
            Assert.That(displayAfterLateDebug, Is.EqualTo(displayBeforeDeadline));
            Assert.That(displayAfterLateDebug, Does.Not.Contain("採用"));
        }

        private void StartAndReachListening()
        {
            _sm.GrantConsent(mic: true, sendToPc: true);
            _sm.OpenConsult();
            _inference.RaiseReady(_sm.SessionId, _clock.NowMs);
            Assert.That(_sm.State, Is.EqualTo(ConsultState.Listening));
        }
    }
}
