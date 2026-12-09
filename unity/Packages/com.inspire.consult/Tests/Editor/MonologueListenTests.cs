using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inspire.Consult.Audio;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;
using NUnit.Framework;
using UnityEngine;

namespace Inspire.Consult.Tests.Editor
{
    public sealed class MonologueListenTests
    {
        private sealed class StubAudioCapture : IAudioCapture
        {
            public bool IsCapturing { get; private set; }
            public int StartCount { get; private set; }
            public int StopCount { get; private set; }

            public event Action<byte[]> OnAudioChunk;
            event Action<string> IAudioCapture.OnCaptureUnavailable { add { } remove { } }

            public void StartCapture()
            {
                IsCapturing = true;
                StartCount++;
            }

            public void StopCapture()
            {
                if (IsCapturing)
                {
                    StopCount++;
                }

                IsCapturing = false;
            }

            public void Tick()
            {
            }

            public void Dispose()
            {
                StopCapture();
            }

            public void EmitChunk(byte[] chunk)
            {
                OnAudioChunk?.Invoke(chunk);
            }
        }

        private sealed class RecordingListenClient : IMonologueListenClient
        {
            public bool IsConnected { get; private set; }
            public List<ConsultMessage> SentMessages { get; } = new List<ConsultMessage>();
            public List<byte[]> SentAudioChunks { get; } = new List<byte[]>();
            public int ConnectCount { get; private set; }
            public int DisconnectCount { get; private set; }

            public event Action<ReadyMessage, double> OnReady;
            public event Action<HeardMessage, double> OnHeard;
            public event Action<ErrorMessage, double> OnError;
            public event Action<PongMessage, double> OnPong;
            public event Action<string> OnConnectionFailed;
            public event Action<string> OnDisconnected;

            public void Connect(HelloMessage hello)
            {
                ConnectCount++;
                IsConnected = true;
                SentMessages.Add(hello);
            }

            public void SendAudio(byte[] pcm16LeMono16k)
            {
                SentAudioChunks.Add(pcm16LeMono16k);
            }

            public void SendPing(PingMessage message) => SentMessages.Add(message);
            public void SendBye(ByeMessage message) => SentMessages.Add(message);

            public void Disconnect()
            {
                IsConnected = false;
                DisconnectCount++;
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

            public void RaiseHeard(int chars, int pending, double receivedAtMs)
            {
                OnHeard?.Invoke(new HeardMessage { chars = chars, pending = pending }, receivedAtMs);
            }

            public void RaiseError(string code, string message, double receivedAtMs)
            {
                OnError?.Invoke(new ErrorMessage { code = code, message = message }, receivedAtMs);
            }

            public void RaisePong(double clientMs, double serverMs, double receivedAtMs)
            {
                OnPong?.Invoke(new PongMessage { client_ms = clientMs, server_ms = serverMs }, receivedAtMs);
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

        [Test]
        public void Hello_IncludesConsentAndMatchesListenSchema()
        {
            var clock = new FakeClock(1000);
            var client = new RecordingListenClient();
            const string fixedUuid = "11111111-2222-3333-4444-555555555555";
            using var session = new MonologueListenSession(client, clock, () => fixedUuid);

            // 同意前は開始できず接続もしない
            Assert.That(session.StartListening(), Is.False);
            Assert.That(client.ConnectCount, Is.EqualTo(0));
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Stopped));

            session.GrantConsent();
            Assert.That(session.StartListening(), Is.True);
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Connecting));
            Assert.That(client.ConnectCount, Is.EqualTo(1));

            var hello = client.SentMessages.OfType<HelloMessage>().Single();
            Assert.That(hello.v, Is.EqualTo(1));
            Assert.That(hello.session_id, Is.EqualTo(fixedUuid));
            Assert.That(hello.consent, Is.Not.Null);
            Assert.That(hello.consent.mic, Is.True);
            Assert.That(hello.consent.send_to_pc, Is.True);
            Assert.That(hello.sample_rate, Is.EqualTo(16000));

            var json = ConsultMessageSerializer.Serialize(hello);
            Assert.That(
                json,
                Is.EqualTo(
                    "{\"type\":\"hello\",\"v\":1,\"session_id\":\"11111111-2222-3333-4444-555555555555\"," +
                    "\"consent\":{\"mic\":true,\"send_to_pc\":true},\"sample_rate\":16000}"));
        }

        [Test]
        public void AudioBeforeReady_IsNotSentAndAudioAfterReadyIsSent()
        {
            var clock = new FakeClock(1000);
            var client = new RecordingListenClient();
            var startCaptureCount = 0;
            using var session = new MonologueListenSession(client, clock, () => "sess-listen-1");
            session.OnStartAudioCaptureRequested += () => startCaptureCount++;

            session.GrantConsent();
            session.StartListening();

            // ready 受信前に届いた音声は送らない
            session.PushAudioChunk(new byte[] { 1, 2, 3, 4 });
            Assert.That(client.SentAudioChunks, Is.Empty);
            Assert.That(startCaptureCount, Is.EqualTo(0));

            // 別の session_id の ready は無視する
            client.RaiseReady("wrong-session", clock.NowMs);
            session.PushAudioChunk(new byte[] { 5, 6, 7, 8 });
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Connecting));
            Assert.That(client.SentAudioChunks, Is.Empty);

            // 一致する ready を受けたら記録中になり、以降の音声を送る
            client.RaiseReady("sess-listen-1", clock.NowMs);
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Recording));
            Assert.That(startCaptureCount, Is.EqualTo(1));

            var liveChunk = new byte[] { 9, 10, 11, 12 };
            session.PushAudioChunk(liveChunk);
            Assert.That(client.SentAudioChunks.Count, Is.EqualTo(1));
            Assert.That(client.SentAudioChunks[0], Is.EqualTo(liveChunk));
        }

        [Test]
        public void HeardMessage_DeserializesAndUpdatesPendingCountAndLastHeardTime()
        {
            const string heardJson = "{\"type\":\"heard\",\"chars\":24,\"pending\":3}";
            var parsed = ConsultMessageSerializer.Deserialize(heardJson) as HeardMessage;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed.type, Is.EqualTo(ConsultMessageTypes.Heard));
            Assert.That(parsed.chars, Is.EqualTo(24));
            Assert.That(parsed.pending, Is.EqualTo(3));

            using (var gatewayClient = new PcGatewayListenClient())
            {
                HeardMessage dispatchedHeard = null;
                double dispatchedAtMs = -1;
                var errorCount = 0;
                gatewayClient.OnHeard += (msg, ts) =>
                {
                    dispatchedHeard = msg;
                    dispatchedAtMs = ts;
                };
                gatewayClient.OnError += (_, __) => errorCount++;

                var dispatch = typeof(PcGatewayListenClient).GetMethod(
                    "DispatchDecodedMessage",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(dispatch, Is.Not.Null);

                Assert.DoesNotThrow(() => dispatch.Invoke(gatewayClient, new object[] { heardJson, 4567.5 }));
                Assert.That(dispatchedHeard, Is.Not.Null);
                Assert.That(dispatchedHeard.chars, Is.EqualTo(24));
                Assert.That(dispatchedHeard.pending, Is.EqualTo(3));
                Assert.That(dispatchedAtMs, Is.EqualTo(4567.5));

                Assert.DoesNotThrow(() => dispatch.Invoke(gatewayClient, new object[] { "{\"type\":\"future_msg\"}", 4570.0 }));
                Assert.That(errorCount, Is.EqualTo(0));
            }

            var clock = new FakeClock(2000);
            var client = new RecordingListenClient();
            using var session = new MonologueListenSession(client, clock, () => "sess-heard");
            session.GrantConsent();
            session.StartListening();
            client.RaiseReady("sess-heard", clock.NowMs);

            clock.Advance(3500);
            client.RaiseHeard(chars: 24, pending: 3, receivedAtMs: clock.NowMs);

            Assert.That(session.PendingCount, Is.EqualTo(3));
            Assert.That(session.LastHeardChars, Is.EqualTo(24));
            Assert.That(session.LastHeardAtMs, Is.EqualTo(5500));
            var snapshot = session.GetSnapshot();
            Assert.That(snapshot.HasHeard, Is.True);
            Assert.That(snapshot.PendingCount, Is.EqualTo(3));
            Assert.That(snapshot.LastHeardAtMs, Is.EqualTo(5500));
        }

        [Test]
        public void StopListening_SendsByeUserClosedAndStopsCapture()
        {
            var clock = new FakeClock(1000);
            var client = new RecordingListenClient();
            var stopCaptureCount = 0;
            using var session = new MonologueListenSession(client, clock, () => "sess-stop");
            session.OnStopAudioCaptureRequested += _ => stopCaptureCount++;

            session.GrantConsent();
            session.StartListening();
            client.RaiseReady("sess-stop", clock.NowMs);
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Recording));

            session.StopListening();

            Assert.That(session.State, Is.EqualTo(MonologueListenState.Stopped));
            Assert.That(session.IsUserRecordingEnabled, Is.False);
            Assert.That(stopCaptureCount, Is.EqualTo(1));
            Assert.That(client.DisconnectCount, Is.EqualTo(1));

            var bye = client.SentMessages.OfType<ByeMessage>().Single();
            Assert.That(bye.reason, Is.EqualTo(ConsultByeReasons.UserClosed));
        }

        [Test]
        public void ConnectionFailure_EntersReconnectWaitAndRetriesAfterFiveSeconds()
        {
            var clock = new FakeClock(1000);
            var client = new RecordingListenClient();
            var nextSessionNumber = 0;
            using var session = new MonologueListenSession(
                client,
                clock,
                () => $"sess-retry-{++nextSessionNumber}");

            session.GrantConsent();
            session.StartListening();
            Assert.That(client.ConnectCount, Is.EqualTo(1));

            client.RaiseConnectionFailed("connection_refused");
            Assert.That(session.State, Is.EqualTo(MonologueListenState.ReconnectWait));
            Assert.That(session.IsConnectionError, Is.True);

            clock.Advance(4999);
            session.Tick();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.ReconnectWait));
            Assert.That(client.ConnectCount, Is.EqualTo(1));

            clock.Advance(1);
            session.Tick();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Connecting));
            Assert.That(client.ConnectCount, Is.EqualTo(2));
            Assert.That(session.SessionId, Is.EqualTo("sess-retry-2"));

            client.RaiseReady("sess-retry-2", clock.NowMs);
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Recording));
            Assert.That(session.IsConnectionError, Is.False);
        }

        [Test]
        public void ConsultStartAndEnd_PausesMonologueAndResumesOnlyWhenWasRecording()
        {
            var clock = new FakeClock(1000);
            var consultInference = new RecordingInference();
            var listenClient = new RecordingListenClient();
            var nextListenId = 0;

            using var consult = new ConsultStateMachine(consultInference, clock, sessionIdFactory: () => "sess-consult");
            using var monologue = new MonologueListenSession(
                listenClient,
                clock,
                () => $"sess-listen-{++nextListenId}");

            consult.OnViewChanged += view =>
            {
                monologue.SetExternalMicBusy(
                    MonologueListenSession.ConsultMicHolderKey,
                    view.State != ConsultState.Idle);
            };

            // 1. 記録中に相談が始まると送信・接続を止め、相談終了で自動再開する
            monologue.GrantConsent();
            monologue.StartListening();
            listenClient.RaiseReady("sess-listen-1", clock.NowMs);
            monologue.PushAudioChunk(new byte[] { 1, 2 });
            Assert.That(listenClient.SentAudioChunks.Count, Is.EqualTo(1));

            consult.GrantConsent(mic: true, sendToPc: true);
            consult.OpenConsult();

            Assert.That(consult.State, Is.EqualTo(ConsultState.Greeting));
            Assert.That(monologue.State, Is.EqualTo(MonologueListenState.Stopped));
            Assert.That(monologue.IsUserRecordingEnabled, Is.True);
            Assert.That(monologue.IsPausedForExternalMic, Is.True);
            Assert.That(listenClient.SentMessages.OfType<ByeMessage>().Count(), Is.EqualTo(1));
            monologue.PushAudioChunk(new byte[] { 3, 4 });
            Assert.That(listenClient.SentAudioChunks.Count, Is.EqualTo(1));

            consult.CloseConsult();
            Assert.That(consult.State, Is.EqualTo(ConsultState.Idle));
            Assert.That(monologue.IsPausedForExternalMic, Is.False);
            Assert.That(monologue.State, Is.EqualTo(MonologueListenState.Connecting));
            Assert.That(listenClient.ConnectCount, Is.EqualTo(2));

            listenClient.RaiseReady("sess-listen-2", clock.NowMs);
            Assert.That(monologue.State, Is.EqualTo(MonologueListenState.Recording));
            monologue.PushAudioChunk(new byte[] { 5, 6 });
            Assert.That(listenClient.SentAudioChunks.Count, Is.EqualTo(2));

            // 2. 記録していないときに相談が開閉しても、独り言記録は勝手に始まらない
            monologue.StopListening();
            var connectsBeforeIdleConsult = listenClient.ConnectCount;
            consult.OpenConsult();
            consult.CloseConsult();

            Assert.That(monologue.State, Is.EqualTo(MonologueListenState.Stopped));
            Assert.That(monologue.IsUserRecordingEnabled, Is.False);
            Assert.That(listenClient.ConnectCount, Is.EqualTo(connectsBeforeIdleConsult));
        }

        [Test]
        public void SetConsentFalse_StopsRecordingAndSendsBye()
        {
            var clock = new FakeClock(1000);
            var client = new RecordingListenClient();
            var stopCaptureCount = 0;
            using var session = new MonologueListenSession(client, clock, () => "sess-revoke");
            session.OnStopAudioCaptureRequested += _ => stopCaptureCount++;

            session.GrantConsent();
            session.StartListening();
            client.RaiseReady("sess-revoke", clock.NowMs);
            session.PushAudioChunk(new byte[] { 1, 2, 3, 4 });
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Recording));
            Assert.That(client.SentAudioChunks.Count, Is.EqualTo(1));

            session.SetConsent(mic: false, sendToPc: false);

            Assert.That(session.State, Is.EqualTo(MonologueListenState.Stopped));
            Assert.That(session.IsUserRecordingEnabled, Is.False);
            Assert.That(session.HasFullConsent, Is.False);
            Assert.That(stopCaptureCount, Is.EqualTo(1));
            Assert.That(client.DisconnectCount, Is.EqualTo(1));
            var bye = client.SentMessages.OfType<ByeMessage>().Single();
            Assert.That(bye.reason, Is.EqualTo(ConsultByeReasons.UserClosed));

            session.PushAudioChunk(new byte[] { 5, 6, 7, 8 });
            Assert.That(client.SentAudioChunks.Count, Is.EqualTo(1));
        }

        [Test]
        public void AppPause_StopsRecordingAndReconnectsOnResume()
        {
            var host = new GameObject("TestMonologueController");
            try
            {
                var clock = new FakeClock(1000);
                var client = new RecordingListenClient();
                var capture = new StubAudioCapture();
                var controller = host.AddComponent<MonologueListenController>();
                controller.SetClock(clock);
                controller.SetClient(client);
                controller.SetAudioCapture(capture);

                controller.GrantConsent();
                Assert.That(controller.StartListening(), Is.True);
                var firstSessionId = controller.CurrentSessionId;
                client.RaiseReady(firstSessionId, clock.NowMs);
                capture.EmitChunk(new byte[] { 1, 2 });
                Assert.That(controller.CurrentState, Is.EqualTo(MonologueListenState.Recording));
                Assert.That(capture.IsCapturing, Is.True);
                Assert.That(client.SentAudioChunks.Count, Is.EqualTo(1));

                var onApplicationPause = typeof(MonologueListenController).GetMethod(
                    "OnApplicationPause",
                    BindingFlags.Instance | BindingFlags.NonPublic);
                Assert.That(onApplicationPause, Is.Not.Null);

                onApplicationPause.Invoke(controller, new object[] { true });
                Assert.That(controller.CurrentState, Is.EqualTo(MonologueListenState.Stopped));
                Assert.That(controller.IsUserRecordingEnabled, Is.True);
                Assert.That(controller.IsPausedForExternalMic, Is.True);
                Assert.That(capture.IsCapturing, Is.False);
                Assert.That(client.SentMessages.OfType<ByeMessage>().Count(), Is.EqualTo(1));

                capture.EmitChunk(new byte[] { 3, 4 });
                Assert.That(client.SentAudioChunks.Count, Is.EqualTo(1));

                onApplicationPause.Invoke(controller, new object[] { false });
                Assert.That(controller.IsPausedForExternalMic, Is.False);
                Assert.That(controller.CurrentState, Is.EqualTo(MonologueListenState.Connecting));
                Assert.That(client.ConnectCount, Is.EqualTo(2));

                var secondSessionId = controller.CurrentSessionId;
                Assert.That(secondSessionId, Is.Not.EqualTo(firstSessionId));
                client.RaiseReady(secondSessionId, clock.NowMs);
                Assert.That(controller.CurrentState, Is.EqualTo(MonologueListenState.Recording));
                Assert.That(capture.IsCapturing, Is.True);
                capture.EmitChunk(new byte[] { 5, 6 });
                Assert.That(client.SentAudioChunks.Count, Is.EqualTo(2));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }

        [Test]
        public void ConnectingWithoutReady_EntersReconnectWaitAfterFiveSeconds()
        {
            var clock = new FakeClock(1000);
            var client = new RecordingListenClient();
            var nextSessionNumber = 0;
            using var session = new MonologueListenSession(
                client,
                clock,
                () => $"sess-ready-timeout-{++nextSessionNumber}");

            session.GrantConsent();
            session.StartListening();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Connecting));
            Assert.That(client.ConnectCount, Is.EqualTo(1));

            clock.Advance(4999);
            session.Tick();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Connecting));
            Assert.That(session.IsConnectionError, Is.False);

            clock.Advance(1);
            session.Tick();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.ReconnectWait));
            Assert.That(session.IsConnectionError, Is.True);
            Assert.That(client.DisconnectCount, Is.EqualTo(1));

            clock.Advance(5000);
            session.Tick();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Connecting));
            Assert.That(client.ConnectCount, Is.EqualTo(2));
            Assert.That(session.SessionId, Is.EqualTo("sess-ready-timeout-2"));
        }

        [Test]
        public void InternalError_EntersReconnectWaitAndRetriesAfterFiveSeconds()
        {
            var clock = new FakeClock(1000);
            var client = new RecordingListenClient();
            var nextSessionNumber = 0;
            using var session = new MonologueListenSession(
                client,
                clock,
                () => $"sess-internal-error-{++nextSessionNumber}");

            session.GrantConsent();
            session.StartListening();
            client.RaiseReady("sess-internal-error-1", clock.NowMs);
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Recording));

            client.RaiseError(ConsultErrorCodes.Internal, "server_failure", clock.NowMs);

            Assert.That(session.State, Is.EqualTo(MonologueListenState.ReconnectWait));
            Assert.That(session.IsUserRecordingEnabled, Is.True);
            Assert.That(session.IsConnectionError, Is.True);
            Assert.That(session.LastErrorCode, Is.EqualTo(ConsultErrorCodes.Internal));
            Assert.That(client.DisconnectCount, Is.EqualTo(1));

            clock.Advance(4999);
            session.Tick();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.ReconnectWait));
            Assert.That(client.ConnectCount, Is.EqualTo(1));

            clock.Advance(1);
            session.Tick();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Connecting));
            Assert.That(client.ConnectCount, Is.EqualTo(2));
            Assert.That(session.SessionId, Is.EqualTo("sess-internal-error-2"));

            client.RaiseReady("sess-internal-error-2", clock.NowMs);
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Recording));
            Assert.That(session.IsConnectionError, Is.False);
        }

        [Test]
        public void RecordingWithoutFirstAudio_StopsAsMicrophoneUnavailableAfterTenSeconds()
        {
            var clock = new FakeClock(1000);
            var client = new RecordingListenClient();
            var stopCaptureCount = 0;
            using var session = new MonologueListenSession(client, clock, () => "sess-no-first-audio");
            session.OnStopAudioCaptureRequested += _ => stopCaptureCount++;

            session.GrantConsent();
            session.StartListening();
            client.RaiseReady("sess-no-first-audio", clock.NowMs);
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Recording));
            Assert.That(session.HasAudio, Is.False);

            // pong を受けても最初の音声チャンク待ちの 10 秒タイマーは延長されない
            clock.Advance(50);
            client.RaisePong(1000, 50, clock.NowMs);

            clock.Advance(9949);
            session.Tick();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Recording));
            Assert.That(session.IsUserRecordingEnabled, Is.True);
            Assert.That(session.IsMicrophoneUnavailable, Is.False);

            clock.Advance(1);
            session.Tick();
            Assert.That(session.State, Is.EqualTo(MonologueListenState.Stopped));
            Assert.That(session.IsUserRecordingEnabled, Is.False);
            Assert.That(session.IsMicrophoneUnavailable, Is.True);
            Assert.That(session.IsConnectionError, Is.False);
            Assert.That(stopCaptureCount, Is.EqualTo(1));
            Assert.That(client.DisconnectCount, Is.EqualTo(1));

            var bye = client.SentMessages.OfType<ByeMessage>().Single();
            Assert.That(bye.reason, Is.EqualTo(ConsultByeReasons.Error));
        }

        [Test]
        public void SetClientWhileRecording_PreservesRecordingStateAndReconnects()
        {
            var host = new GameObject("TestMonologueControllerSetClient");
            try
            {
                var clock = new FakeClock(1000);
                var firstClient = new RecordingListenClient();
                var secondClient = new RecordingListenClient();
                var capture = new StubAudioCapture();
                var snapshots = new List<MonologueListenSnapshot>();

                var controller = host.AddComponent<MonologueListenController>();
                controller.SetClock(clock);
                controller.SetClient(firstClient);
                controller.SetAudioCapture(capture);
                controller.OnSnapshotChanged += snapshots.Add;

                controller.GrantConsent();
                Assert.That(controller.StartListening(), Is.True);
                firstClient.RaiseReady(controller.CurrentSessionId, clock.NowMs);
                capture.EmitChunk(new byte[] { 1, 2 });
                Assert.That(controller.CurrentState, Is.EqualTo(MonologueListenState.Recording));
                Assert.That(controller.IsUserRecordingEnabled, Is.True);
                Assert.That(firstClient.SentAudioChunks.Count, Is.EqualTo(1));

                snapshots.Clear();
                controller.SetClient(secondClient);

                Assert.That(controller.HasFullConsent, Is.True);
                Assert.That(controller.IsUserRecordingEnabled, Is.True);
                Assert.That(controller.CurrentState, Is.EqualTo(MonologueListenState.Connecting));
                Assert.That(secondClient.ConnectCount, Is.EqualTo(1));
                Assert.That(firstClient.SentMessages.OfType<ByeMessage>().Count(), Is.EqualTo(1));
                Assert.That(snapshots.Count, Is.GreaterThanOrEqualTo(1));
                Assert.That(snapshots.Last().State, Is.EqualTo(MonologueListenState.Connecting));
                Assert.That(snapshots.Last().IsUserRecordingEnabled, Is.True);

                secondClient.RaiseReady(controller.CurrentSessionId, clock.NowMs);
                Assert.That(controller.CurrentState, Is.EqualTo(MonologueListenState.Recording));
                Assert.That(capture.IsCapturing, Is.True);
                capture.EmitChunk(new byte[] { 3, 4 });
                Assert.That(secondClient.SentAudioChunks.Count, Is.EqualTo(1));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(host);
            }
        }
    }
}
