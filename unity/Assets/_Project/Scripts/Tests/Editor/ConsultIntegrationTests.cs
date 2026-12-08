using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Inspire.Consult;
using Inspire.Consult.Audio;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;
using Inspire.Consult.UI;
using NUnit.Framework;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace KomariAR.Tests.Editor
{
    public sealed class ConsultIntegrationTests
    {
        sealed class StubVoiceInputControl : IVoiceInputControl
        {
            public bool IsListening { get; set; }
            public bool IsBlocked { get; private set; }
            public int CancelCount { get; private set; }
            public int SetBlockedTrueCount { get; private set; }
            public int SetBlockedFalseCount { get; private set; }

            public void CancelListening()
            {
                if (IsListening)
                {
                    IsListening = false;
                    CancelCount++;
                }
            }

            public void SetBlocked(bool blocked)
            {
                IsBlocked = blocked;
                if (blocked)
                    SetBlockedTrueCount++;
                else
                    SetBlockedFalseCount++;
            }
        }

        sealed class StubAudioCapture : IAudioCapture
        {
            public bool IsCapturing { get; private set; }
            public int StartCount { get; private set; }
            public int StopCount { get; private set; }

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
                    StopCount++;
                IsCapturing = false;
            }

            public void Tick() { }
            public void Dispose() => StopCapture();
        }

        sealed class ManualClock : IConsultClock
        {
            public double NowMs { get; private set; }
            public void Advance(double deltaMs) => NowMs += deltaMs;
        }

        readonly List<GameObject> m_Created = new List<GameObject>();

        [TearDown]
        public void TearDown()
        {
            for (var i = m_Created.Count - 1; i >= 0; i--)
            {
                var go = m_Created[i];
                if (go == null)
                    continue;

                var bridge = go.GetComponent<ConsultWindowBridge>();
                if (bridge != null)
                {
                    InvokeLifecycle(bridge, "OnDisable");
                    InvokeLifecycle(bridge, "OnDestroy");
                }

                var ctrl = go.GetComponent<ConsultController>();
                if (ctrl != null)
                {
                    InvokeLifecycle(ctrl, "OnDisable");
                    InvokeLifecycle(ctrl, "OnDestroy");
                }

                UnityEngine.Object.DestroyImmediate(go);
            }

            m_Created.Clear();
        }

        [Test]
        public void MicArbiter_WhenConsultOpens_CancelsListeningVoiceInputAndBlocksStart()
        {
            var voice = new StubVoiceInputControl { IsListening = true };
            using var arbiter = new ConsultMicArbiter(voice);

            arbiter.HandleConsultStateChanged(ConsultState.WaitingConsent);

            Assert.That(voice.IsBlocked, Is.True);
            Assert.That(voice.IsListening, Is.False);
            Assert.That(voice.CancelCount, Is.EqualTo(1));
            Assert.That(arbiter.isBlockingVoiceInput, Is.True);
        }

        [Test]
        public void MicArbiter_WhenConsultCloses_ReleasesBlock()
        {
            var voice = new StubVoiceInputControl { IsListening = false };
            using var arbiter = new ConsultMicArbiter(voice);

            arbiter.HandleConsultStateChanged(ConsultState.Listening);
            Assert.That(voice.IsBlocked, Is.True);

            arbiter.HandleConsultStateChanged(ConsultState.Idle);
            Assert.That(voice.IsBlocked, Is.False);
            Assert.That(arbiter.isBlockingVoiceInput, Is.False);
        }

        [Test]
        public void MicArbiter_OnDispose_AlwaysReleasesBlock()
        {
            var voice = new StubVoiceInputControl();
            var arbiter = new ConsultMicArbiter(voice);

            arbiter.HandleConsultStateChanged(ConsultState.Greeting);
            Assert.That(voice.IsBlocked, Is.True);

            arbiter.Dispose();
            Assert.That(voice.IsBlocked, Is.False);
            Assert.That(arbiter.isBlockingVoiceInput, Is.False);
        }

        [Test]
        public void ConsentGate_RequiresBothFlagsAndResetsCleanly()
        {
            var gate = new ConsultConsentGate();
            var observed = new List<bool>();
            gate.canProceedChanged += observed.Add;

            Assert.That(gate.canProceed, Is.False);

            gate.SetMicConsent(true);
            Assert.That(gate.canProceed, Is.False);
            Assert.That(observed, Is.Empty);

            gate.SetSendToPcConsent(true);
            Assert.That(gate.canProceed, Is.True);
            Assert.That(observed, Is.EqualTo(new[] { true }));

            gate.Reset();
            Assert.That(gate.micConsent, Is.False);
            Assert.That(gate.sendToPcConsent, Is.False);
            Assert.That(gate.canProceed, Is.False);
            Assert.That(observed, Is.EqualTo(new[] { true, false }));
        }

        [Test]
        public void ConsultWindowBridge_FakeInferenceFullLoop_ExecutesFiveStepsAndExcludesVoiceInput()
        {
            var rig = CreateBridgeRig();
            var clock = new ManualClock();
            var fake = new FakeConsultInference(clock)
            {
                ReadyDelayMs = 50,
                TranscribeDelayMs = 100,
                GenerateDelayMs = 150,
                AutoSimulateSpeech = true,
            };
            var capture = new StubAudioCapture();
            var voice = new StubVoiceInputControl { IsListening = true };

            rig.controller.SetInference(fake);
            rig.controller.SetAudioCapture(capture);
            rig.bridge.SetVoiceInputControl(voice);

            Assert.That(rig.controller.CurrentState, Is.EqualTo(ConsultState.Idle));
            Assert.That(rig.controller.HasFullConsent, Is.False);
            Assert.That(rig.consentArea.activeSelf, Is.False);
            Assert.That(voice.IsBlocked, Is.False);

            // 1. 相談ボタン → 同意待ちへ遷移し、聞き取り中の VoiceInput を止めてブロック
            rig.openButton.onClick.Invoke();
            Assert.That(rig.controller.CurrentState, Is.EqualTo(ConsultState.WaitingConsent));
            Assert.That(rig.consentArea.activeSelf, Is.True);
            Assert.That(rig.consentButton.interactable, Is.False);
            Assert.That(voice.IsListening, Is.False);
            Assert.That(voice.CancelCount, Is.EqualTo(1));
            Assert.That(voice.IsBlocked, Is.True);
            Assert.That(capture.StartCount, Is.EqualTo(0));

            // 2. 同意（1 つ目だけでは不可、2 つともチェックすると許可ボタン有効化 → 押下）
            rig.micToggle.isOn = true;
            Assert.That(rig.consentButton.interactable, Is.False);
            rig.sendToggle.isOn = true;
            Assert.That(rig.consentButton.interactable, Is.True);

            rig.consentButton.onClick.Invoke();
            Assert.That(rig.controller.CurrentState, Is.EqualTo(ConsultState.Greeting));
            Assert.That(rig.consentArea.activeSelf, Is.False);
            Assert.That(rig.panelView.CurrentMainText, Is.EqualTo(ConsultTexts.Greeting));
            Assert.That(capture.IsCapturing, Is.True);
            Assert.That(voice.IsBlocked, Is.True);

            // 3. ready 受信後、「どうしたの？」＋「聞いています」
            clock.Advance(60);
            InvokeLifecycle(rig.controller, "Update");
            Assert.That(rig.controller.CurrentState, Is.EqualTo(ConsultState.Listening));
            Assert.That(rig.panelView.CurrentMainText, Is.EqualTo(ConsultTexts.Greeting));
            Assert.That(rig.panelView.CurrentStatusText, Is.EqualTo(ConsultTexts.StatusListening));

            // 4. 偽の推論で発話 → 文字起こし → 返信が表示される
            var receivedReply = false;
            for (var i = 0; i < 60; i++)
            {
                clock.Advance(100);
                InvokeLifecycle(rig.controller, "Update");
                if (rig.controller.CurrentState == ConsultState.Listening &&
                    !string.IsNullOrEmpty(rig.panelView.CurrentMainText) &&
                    rig.panelView.CurrentMainText != ConsultTexts.Greeting)
                {
                    receivedReply = true;
                    break;
                }
            }

            Assert.That(receivedReply, Is.True);
            Assert.That(rig.panelView.CurrentStatusText, Is.EqualTo(ConsultTexts.StatusListening));
            Assert.That(voice.IsBlocked, Is.True);

            // 5. 閉じる → 待機に戻り、マイク停止・bye 送信・VoiceInput ブロック解除
            rig.closeButton.onClick.Invoke();
            Assert.That(rig.controller.CurrentState, Is.EqualTo(ConsultState.Idle));
            Assert.That(rig.buttonView.IsVisible, Is.True);
            Assert.That(rig.panelView.IsVisible, Is.False);
            Assert.That(capture.IsCapturing, Is.False);
            Assert.That(voice.IsBlocked, Is.False);
            Assert.That(fake.SentMessages.OfType<ByeMessage>().Any(m => m.reason == ConsultByeReasons.UserClosed), Is.True);
        }

        [Test]
        public void ConsultWindowBridge_OnDisableWhileConsulting_ReleasesVoiceInputBlock()
        {
            var rig = CreateBridgeRig();
            var voice = new StubVoiceInputControl();
            var capture = new StubAudioCapture();
            rig.controller.SetAudioCapture(capture);
            rig.bridge.SetVoiceInputControl(voice);

            rig.openButton.onClick.Invoke();
            Assert.That(voice.IsBlocked, Is.True);

            InvokeLifecycle(rig.controller, "OnDisable");
            InvokeLifecycle(rig.bridge, "OnDisable");

            Assert.That(rig.controller.CurrentState, Is.EqualTo(ConsultState.Idle));
            Assert.That(voice.IsBlocked, Is.False);
        }

        [Test]
        public void VoiceInput_SetBlockedAndCancelListening_WorkSafelyWhenIdle()
        {
            var go = new GameObject("TestVoiceInput");
            m_Created.Add(go);
            var voice = go.AddComponent<VoiceInput>();
            var events = 0;
            voice.stateChanged += () => events++;

            Assert.That(voice.isBlocked, Is.False);
            Assert.That(voice.state, Is.EqualTo(VoiceInput.State.Idle));

            voice.SetBlocked(true);
            Assert.That(voice.isBlocked, Is.True);
            Assert.That(events, Is.EqualTo(1));

            // ブロック中は Toggle しても開始しない
            voice.Toggle(_ => { });
            Assert.That(voice.state, Is.EqualTo(VoiceInput.State.Idle));

            // 待機中の CancelListening は安全に no-op
            voice.CancelListening();
            Assert.That(voice.state, Is.EqualTo(VoiceInput.State.Idle));

            voice.SetBlocked(false);
            Assert.That(voice.isBlocked, Is.False);
        }

        [Test]
        public void ConsultWindowPrefab_HasExpectedXrUiFontAndGatewayConfig()
        {
            const string prefabPath = "Assets/_Project/Prefabs/ConsultWindow.prefab";
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
            Assert.That(prefab, Is.Not.Null, $"ConsultWindow prefab not found at {prefabPath}");

            Assert.That(prefab.GetComponent<FloatingWindow>(), Is.Not.Null);
            Assert.That(prefab.GetComponent<XRGrabInteractable>(), Is.Not.Null);
            Assert.That(prefab.GetComponentInChildren<TrackedDeviceGraphicRaycaster>(true), Is.Not.Null);

            var controller = prefab.GetComponent<ConsultController>();
            Assert.That(controller, Is.Not.Null);
            Assert.That(controller.InferenceMode, Is.EqualTo(ConsultInferenceMode.PcGateway));
            Assert.That(controller.GatewayUrl, Is.EqualTo("ws://127.0.0.1:8765/v1/consult"));

            var controllerSo = new SerializedObject(controller);
            Assert.That(controllerSo.FindProperty("_grantConsentOnStart").boolValue, Is.False);

            var font = controllerSo.FindProperty("_overrideFont").objectReferenceValue as TMP_FontAsset;
            Assert.That(font, Is.Not.Null);
            Assert.That(font.atlasPopulationMode, Is.EqualTo(AtlasPopulationMode.Dynamic));
            Assert.That(font.sourceFontFile, Is.Not.Null, "Dynamic TMP_FontAsset must keep sourceFontFile for Android builds.");

            var bridge = prefab.GetComponent<ConsultWindowBridge>();
            Assert.That(bridge, Is.Not.Null);
        }

        (
            ConsultController controller,
            ConsultWindowBridge bridge,
            ConsultPanelView panelView,
            ConsultButtonView buttonView,
            Button openButton,
            Button closeButton,
            Button consentButton,
            GameObject consentArea,
            Toggle micToggle,
            Toggle sendToggle
        ) CreateBridgeRig()
        {
            var root = new GameObject("TestConsultWindow");
            m_Created.Add(root);

            var canvasGo = new GameObject("Canvas", typeof(RectTransform), typeof(Canvas));
            canvasGo.transform.SetParent(root.transform, false);
            var canvas = canvasGo.GetComponent<Canvas>();

            var idleArea = new GameObject("IdleArea", typeof(RectTransform));
            idleArea.transform.SetParent(canvasGo.transform, false);
            var openButtonGo = new GameObject("OpenButton", typeof(RectTransform), typeof(Image), typeof(Button));
            openButtonGo.transform.SetParent(idleArea.transform, false);
            var openButton = openButtonGo.GetComponent<Button>();

            var activeArea = new GameObject("ActiveArea", typeof(RectTransform));
            activeArea.transform.SetParent(canvasGo.transform, false);
            var mainText = new GameObject("MainText", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            mainText.transform.SetParent(activeArea.transform, false);
            var statusText = new GameObject("StatusText", typeof(RectTransform)).AddComponent<TextMeshProUGUI>();
            statusText.transform.SetParent(activeArea.transform, false);

            var closeButtonGo = new GameObject("CloseButton", typeof(RectTransform), typeof(Image), typeof(Button));
            closeButtonGo.transform.SetParent(activeArea.transform, false);
            var closeButton = closeButtonGo.GetComponent<Button>();

            var consentButtonGo = new GameObject("ConsentButton", typeof(RectTransform), typeof(Image), typeof(Button));
            consentButtonGo.transform.SetParent(activeArea.transform, false);
            var consentButton = consentButtonGo.GetComponent<Button>();

            var consentArea = new GameObject("ConsentArea", typeof(RectTransform));
            consentArea.transform.SetParent(activeArea.transform, false);

            var micToggleGo = new GameObject("MicToggle", typeof(RectTransform), typeof(Toggle));
            micToggleGo.transform.SetParent(consentArea.transform, false);
            var micToggle = micToggleGo.GetComponent<Toggle>();

            var sendToggleGo = new GameObject("SendToggle", typeof(RectTransform), typeof(Toggle));
            sendToggleGo.transform.SetParent(consentArea.transform, false);
            var sendToggle = sendToggleGo.GetComponent<Toggle>();

            var buttonView = root.AddComponent<ConsultButtonView>();
            buttonView.BindReferences(canvas, idleArea, openButton, null);
            InvokeLifecycle(buttonView, "Awake");

            var panelView = root.AddComponent<ConsultPanelView>();
            panelView.BindReferences(canvas, activeArea, mainText, statusText, closeButton, null, consentButton, null);
            InvokeLifecycle(panelView, "Awake");

            var controller = root.AddComponent<ConsultController>();
            controller.ConfigureForHarness(
                ConsultInferenceMode.Fake,
                PcGatewayInference.DefaultGatewayUrl,
                ConsultAudioInputMode.Microphone,
                grantConsentOnStart: false);
            controller.BindViews(panelView, buttonView);

            var bridge = root.AddComponent<ConsultWindowBridge>();
            bridge.SetPlaceOnStart(false);
            bridge.SetShowEditorDebugOverlay(false);
            bridge.BindReferences(controller, null, null, null, consentArea, micToggle, sendToggle, consentButton);

            InvokeLifecycle(controller, "Awake");
            InvokeLifecycle(controller, "OnEnable");
            InvokeLifecycle(bridge, "Awake");
            InvokeLifecycle(bridge, "OnEnable");

            return (controller, bridge, panelView, buttonView, openButton, closeButton, consentButton, consentArea, micToggle, sendToggle);
        }

        static void InvokeLifecycle(MonoBehaviour target, string methodName)
        {
            var method = target.GetType().GetMethod(methodName, BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(method, Is.Not.Null, $"Expected lifecycle method '{methodName}' on {target.GetType().Name}.");
            method.Invoke(target, null);
        }
    }
}
