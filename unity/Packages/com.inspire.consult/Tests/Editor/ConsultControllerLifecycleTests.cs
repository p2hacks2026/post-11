using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inspire.Consult.Audio;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;
using Inspire.Consult.UI;
using NUnit.Framework;
using UnityEngine;

namespace Inspire.Consult.Tests.Editor
{
    public sealed class ConsultControllerLifecycleTests
    {
        private sealed class CountingDisposableInference : IConsultInference
        {
            public bool IsConnected { get; private set; }
            public int DisposeCount { get; private set; }
            public int DisconnectCount { get; private set; }
            public List<ConsultMessage> SentMessages { get; } = new List<ConsultMessage>();

            public event Action<ReadyMessage, double> OnReady;
            event Action<SpeechStartMessage, double> IConsultInference.OnSpeechStart { add { } remove { } }
            event Action<UtteranceFinalMessage, double> IConsultInference.OnUtteranceFinal { add { } remove { } }
            event Action<TranscriptMessage, double> IConsultInference.OnTranscript { add { } remove { } }
            event Action<ReplyMessage, double> IConsultInference.OnReply { add { } remove { } }
            event Action<DebugMessage, double> IConsultInference.OnDebug { add { } remove { } }
            event Action<ErrorMessage, double> IConsultInference.OnError { add { } remove { } }
            event Action<PongMessage, double> IConsultInference.OnPong { add { } remove { } }
            event Action<string> IConsultInference.OnConnectionFailed { add { } remove { } }
            event Action<string> IConsultInference.OnDisconnected { add { } remove { } }

            public void Connect(HelloMessage hello)
            {
                IsConnected = true;
                SentMessages.Add(hello);
            }

            public void SendAudio(byte[] pcm16LeMono16k) { }
            public void SendTranscribe(TranscribeMessage message) => SentMessages.Add(message);
            public void SendGenerate(GenerateMessage message) => SentMessages.Add(message);
            public void SendCancel(CancelMessage message) => SentMessages.Add(message);
            public void SendDisplayed(DisplayedMessage message) => SentMessages.Add(message);
            public void SendPing(PingMessage message) => SentMessages.Add(message);
            public void BeginClosing() { }
            public void SendBye(ByeMessage message) => SentMessages.Add(message);

            public void Disconnect()
            {
                IsConnected = false;
                DisconnectCount++;
            }

            public void PumpEvents() { }

            public void RaiseReady(string sessionId)
            {
                OnReady?.Invoke(new ReadyMessage { session_id = sessionId, server_ms = 0 }, 10);
            }

            public void Dispose()
            {
                DisposeCount++;
                IsConnected = false;
            }
        }

        private sealed class CountingDisposableAudioCapture : IAudioCapture
        {
            public bool IsCapturing { get; private set; }
            public int StartCount { get; private set; }
            public int StopCount { get; private set; }
            public int DisposeCount { get; private set; }

            event Action<byte[]> IAudioCapture.OnAudioChunk { add { } remove { } }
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

            public void Tick() { }

            public void Dispose()
            {
                DisposeCount++;
                IsCapturing = false;
            }
        }

        private readonly List<GameObject> _createdObjects = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (var i = _createdObjects.Count - 1; i >= 0; i--)
            {
                if (_createdObjects[i] != null)
                {
                    var ctrl = _createdObjects[i].GetComponent<ConsultController>();
                    if (ctrl != null)
                    {
                        InvokeLifecycle(ctrl, "OnDestroy");
                    }

                    UnityEngine.Object.DestroyImmediate(_createdObjects[i]);
                }
            }

            _createdObjects.Clear();
        }

        [Test]
        public void OnDisable_WhileConsulting_SendsByeUserClosedStopsMicAndReturnsToIdleOnReEnable()
        {
            var (_, controller, panelView, buttonView) = CreateRunningControllerWithViews();
            var inference = new CountingDisposableInference();
            var capture = new CountingDisposableAudioCapture();

            controller.SetInference(inference);
            controller.SetAudioCapture(capture);
            controller.GrantConsent(mic: true, sendToPc: true);
            controller.OpenConsult();
            inference.RaiseReady(controller.CurrentSessionId);

            Assert.That(controller.CurrentState, Is.EqualTo(ConsultState.Listening));
            Assert.That(capture.IsCapturing, Is.True);
            Assert.That(panelView.IsVisible, Is.True);
            Assert.That(buttonView.IsVisible, Is.False);

            // Disabling the component/GameObject must stop mic, send bye(user_closed), disconnect, and return to Idle
            InvokeLifecycle(controller, "OnDisable");

            Assert.That(controller.CurrentState, Is.EqualTo(ConsultState.Idle));
            Assert.That(capture.IsCapturing, Is.False);
            Assert.That(capture.StopCount, Is.EqualTo(1));
            Assert.That(inference.DisconnectCount, Is.EqualTo(1));
            var bye = inference.SentMessages.OfType<ByeMessage>().Single();
            Assert.That(bye.reason, Is.EqualTo(ConsultByeReasons.UserClosed));
            Assert.That(panelView.IsVisible, Is.False);
            Assert.That(buttonView.IsVisible, Is.True);

            // Re-enabling must present Idle with only the consult button visible
            InvokeLifecycle(controller, "OnEnable");

            Assert.That(controller.CurrentState, Is.EqualTo(ConsultState.Idle));
            Assert.That(capture.IsCapturing, Is.False);
            Assert.That(panelView.IsVisible, Is.False);
            Assert.That(buttonView.IsVisible, Is.True);
        }

        [Test]
        public void SetInference_ReplacingRunningAToB_DisposesAExactlyOnce()
        {
            var (_, controller, _, _) = CreateRunningControllerWithViews();
            var inferenceA = new CountingDisposableInference();
            var inferenceB = new CountingDisposableInference();

            controller.SetInference(inferenceA);
            Assert.That(inferenceA.DisposeCount, Is.EqualTo(0));

            controller.SetInference(inferenceB);
            Assert.That(inferenceA.DisposeCount, Is.EqualTo(1));
            Assert.That(inferenceB.DisposeCount, Is.EqualTo(0));

            // Re-setting the same instance must not dispose it
            controller.SetInference(inferenceB);
            Assert.That(inferenceB.DisposeCount, Is.EqualTo(0));

            // Switching back to built-in mode disposes B once
            controller.SetInferenceMode(ConsultInferenceMode.Fake);
            Assert.That(inferenceB.DisposeCount, Is.EqualTo(1));

            InvokeLifecycle(controller, "OnDestroy");
            Assert.That(inferenceA.DisposeCount, Is.EqualTo(1));
            Assert.That(inferenceB.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void SetAudioCapture_ReplacingRunningAToB_DisposesAExactlyOnce()
        {
            var (_, controller, _, _) = CreateRunningControllerWithViews();
            var captureA = new CountingDisposableAudioCapture();
            var captureB = new CountingDisposableAudioCapture();
            var inferenceX = new CountingDisposableInference();

            controller.SetAudioCapture(captureA);
            Assert.That(captureA.DisposeCount, Is.EqualTo(0));

            controller.SetAudioCapture(captureB);
            Assert.That(captureA.DisposeCount, Is.EqualTo(1));
            Assert.That(captureB.DisposeCount, Is.EqualTo(0));

            // Re-setting the same capture instance must not dispose it
            controller.SetAudioCapture(captureB);
            Assert.That(captureB.DisposeCount, Is.EqualTo(0));

            // Replacing inference rebuilds runtime without disposing active custom capture B
            controller.SetInference(inferenceX);
            Assert.That(captureB.DisposeCount, Is.EqualTo(0));

            // Destroying controller disposes active custom capture B and inference X once each
            InvokeLifecycle(controller, "OnDestroy");
            Assert.That(captureA.DisposeCount, Is.EqualTo(1));
            Assert.That(captureB.DisposeCount, Is.EqualTo(1));
            Assert.That(inferenceX.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void SetInferenceAndAudioCapture_BeforeAwake_DisposesReplacedInstancesExactlyOnce()
        {
            var go = new GameObject("PreAwakeConsultController");
            var controller = go.AddComponent<ConsultController>();
            _createdObjects.Add(go);

            var inferenceA = new CountingDisposableInference();
            var inferenceB = new CountingDisposableInference();
            var captureA = new CountingDisposableAudioCapture();
            var captureB = new CountingDisposableAudioCapture();

            controller.SetInference(inferenceA);
            controller.SetInference(inferenceB);
            Assert.That(inferenceA.DisposeCount, Is.EqualTo(1));
            Assert.That(inferenceB.DisposeCount, Is.EqualTo(0));

            controller.SetAudioCapture(captureA);
            controller.SetAudioCapture(captureB);
            Assert.That(captureA.DisposeCount, Is.EqualTo(1));
            Assert.That(captureB.DisposeCount, Is.EqualTo(0));

            InvokeLifecycle(controller, "Awake");
            InvokeLifecycle(controller, "OnDestroy");
            Assert.That(inferenceA.DisposeCount, Is.EqualTo(1));
            Assert.That(inferenceB.DisposeCount, Is.EqualTo(1));
            Assert.That(captureA.DisposeCount, Is.EqualTo(1));
            Assert.That(captureB.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void SetInference_WhileListening_StopsCustomAudioCapture()
        {
            var (_, controller, panelView, buttonView) = CreateRunningControllerWithViews();
            var inferenceA = new CountingDisposableInference();
            var inferenceB = new CountingDisposableInference();
            var capture = new CountingDisposableAudioCapture();

            StartListeningWithCustomInference(controller, inferenceA, capture);

            controller.SetInference(inferenceB);

            AssertStoppedCustomCaptureAfterRebuild(controller, capture, panelView, buttonView);
            Assert.That(inferenceA.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void SetInferenceMode_WhileListening_StopsCustomAudioCapture()
        {
            var (_, controller, panelView, buttonView) = CreateRunningControllerWithViews();
            var inferenceA = new CountingDisposableInference();
            var capture = new CountingDisposableAudioCapture();

            StartListeningWithCustomInference(controller, inferenceA, capture);

            controller.SetInferenceMode(ConsultInferenceMode.Fake);

            AssertStoppedCustomCaptureAfterRebuild(controller, capture, panelView, buttonView);
            Assert.That(inferenceA.DisposeCount, Is.EqualTo(1));
        }

        [Test]
        public void SetGatewayUrl_WhileListening_StopsCustomAudioCapture()
        {
            var (_, controller, panelView, buttonView) = CreateRunningControllerWithViews();
            var capture = new CountingDisposableAudioCapture();

            controller.SetAudioCapture(capture);
            controller.SetGatewayUrl("invalid-gateway-url-1");
            controller.SetInferenceMode(ConsultInferenceMode.PcGateway);
            controller.GrantConsent(mic: true, sendToPc: true);
            controller.OpenConsult();
            SimulateReadyOnStateMachine(controller);

            Assert.That(controller.CurrentState, Is.EqualTo(ConsultState.Listening));
            Assert.That(capture.IsCapturing, Is.True);

            controller.SetGatewayUrl("invalid-gateway-url-2");

            AssertStoppedCustomCaptureAfterRebuild(controller, capture, panelView, buttonView);
        }

        private static void StartListeningWithCustomInference(
            ConsultController controller,
            CountingDisposableInference inference,
            CountingDisposableAudioCapture capture)
        {
            controller.SetInference(inference);
            controller.SetAudioCapture(capture);
            controller.GrantConsent(mic: true, sendToPc: true);
            controller.OpenConsult();
            inference.RaiseReady(controller.CurrentSessionId);

            Assert.That(controller.CurrentState, Is.EqualTo(ConsultState.Listening));
            Assert.That(capture.IsCapturing, Is.True);
        }

        private static void AssertStoppedCustomCaptureAfterRebuild(
            ConsultController controller,
            CountingDisposableAudioCapture capture,
            ConsultPanelView panelView,
            ConsultButtonView buttonView)
        {
            Assert.That(controller.CurrentState, Is.EqualTo(ConsultState.Idle));
            Assert.That(capture.IsCapturing, Is.False);
            Assert.That(capture.StopCount, Is.EqualTo(1));
            Assert.That(capture.DisposeCount, Is.EqualTo(0));
            Assert.That(panelView.IsVisible, Is.False);
            Assert.That(buttonView.IsVisible, Is.True);
            Assert.That(controller.HasFullConsent, Is.True);
        }

        private (GameObject go, ConsultController controller, ConsultPanelView panelView, ConsultButtonView buttonView) CreateRunningControllerWithViews()
        {
            var panelGo = new GameObject("TestPanel");
            var panelRoot = new GameObject("PanelRoot");
            panelRoot.transform.SetParent(panelGo.transform, false);
            var panelView = panelGo.AddComponent<ConsultPanelView>();
            panelView.BindReferences(null, panelRoot, null, null, null, null, null, null);
            _createdObjects.Add(panelGo);

            var buttonGo = new GameObject("TestButton");
            var buttonRoot = new GameObject("ButtonRoot");
            buttonRoot.transform.SetParent(buttonGo.transform, false);
            var buttonView = buttonGo.AddComponent<ConsultButtonView>();
            buttonView.BindReferences(null, buttonRoot, null, null);
            _createdObjects.Add(buttonGo);

            var go = new GameObject("TestConsultController");
            var controller = go.AddComponent<ConsultController>();
            controller.ConfigureForHarness(
                ConsultInferenceMode.Fake,
                PcGatewayInference.DefaultGatewayUrl,
                ConsultAudioInputMode.Microphone);
            controller.BindViews(panelView, buttonView);
            InvokeLifecycle(controller, "Awake");
            InvokeLifecycle(controller, "OnEnable");
            _createdObjects.Add(go);

            return (go, controller, panelView, buttonView);
        }

        private static void SimulateReadyOnStateMachine(ConsultController controller)
        {
            var field = typeof(ConsultController).GetField("_stateMachine", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(field, Is.Not.Null, "Expected '_stateMachine' field on ConsultController.");
            var stateMachine = field.GetValue(controller);
            Assert.That(stateMachine, Is.Not.Null, "Expected initialized ConsultStateMachine.");

            var handleReady = stateMachine.GetType().GetMethod("HandleReady", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(handleReady, Is.Not.Null, "Expected 'HandleReady' method on ConsultStateMachine.");
            handleReady.Invoke(
                stateMachine,
                new object[] { new ReadyMessage { session_id = controller.CurrentSessionId, server_ms = 0 }, 10d });
        }

        private static void InvokeLifecycle(MonoBehaviour target, string methodName)
        {
            var method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Expected lifecycle method '{methodName}' on {target.GetType().Name}.");
            method.Invoke(target, null);
        }
    }
}
