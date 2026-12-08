using System;
using System.IO;
using System.Text;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.UI;
using TMPro;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// 相談の窓の各状態（待機・「どうしたの？」・返信・「マイクを使えません」・同意）を
    /// オフスクリーン描画して local_only/screens/ に PNG 保存する Editor ツール。
    /// 併せて、プレハブとシーンの再生成（EditorBuildSettings.scenes を更新）および KomariBuild のバッチ入口を提供する。
    /// </summary>
    public static class ConsultWindowCapture
    {
        sealed class ManualClock : IConsultClock
        {
            public double NowMs { get; private set; }
            public void Advance(double deltaMs) => NowMs += deltaMs;
        }

        const int k_CaptureWidthPx = 1280;
        const int k_CaptureHeightPx = 800;
        const float k_CameraDistanceMeters = 0.52f;
        const float k_CameraFovDegrees = 30f;

        static readonly Color k_BackgroundColor = new Color(0.11f, 0.13f, 0.18f, 1f);

        [MenuItem("KomariAR/Consult/Capture Window Screens (PNG)", priority = 200)]
        public static void CaptureAllScreensMenu()
        {
            CaptureAllScreens();
        }

        /// <summary>
        /// バッチ実行用:
        /// Unity -batchmode -projectPath unity -executeMethod KomariAR.EditorTools.ConsultWindowCapture.CaptureAllScreensBatch -quit
        /// </summary>
        public static void CaptureAllScreensBatch()
        {
            try
            {
                CaptureAllScreens();
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (Application.isBatchMode)
                    EditorApplication.Exit(1);
                throw;
            }
        }

        /// <summary>
        /// バッチ実行用（プレハブとシーンを再生成する。ビルド対象シーン登録のため EditorBuildSettings は書き換える）:
        /// Unity -batchmode -projectPath unity -executeMethod KomariAR.EditorTools.ConsultWindowCapture.BatchBuildSceneOnly -quit
        /// </summary>
        public static void BatchBuildSceneOnly()
        {
            try
            {
                WindowPrototypeBuilder.BuildPrefabAndScene(askToSave: false);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (Application.isBatchMode)
                    EditorApplication.Exit(1);
                throw;
            }
        }

        /// <summary>
        /// バッチ実行用（チーム手順 KomariBuild で Android APK をビルド）:
        /// Unity -batchmode -projectPath unity -buildTarget Android -executeMethod KomariAR.EditorTools.ConsultWindowCapture.BatchBuildApk -quit
        /// </summary>
        public static void BatchBuildApk()
        {
            try
            {
                var ok = KomariBuild.BuildApk();
                var appId = PlayerSettings.GetApplicationIdentifier(NamedBuildTarget.Android);
                var appEntry = PlayerSettings.Android.applicationEntry;
                var fullApkPath = Path.GetFullPath(KomariPaths.ApkOutputPath);
                Debug.Log($"[KomariAR] BatchBuildApk Result={ok} AppId={appId} ApplicationEntry={appEntry} Apk={fullApkPath}");

                if (!ok && Application.isBatchMode)
                    EditorApplication.Exit(1);
            }
            catch (Exception e)
            {
                Debug.LogException(e);
                if (Application.isBatchMode)
                    EditorApplication.Exit(1);
                throw;
            }
        }

        public static void CaptureAllScreens()
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(KomariPaths.ConsultWindowPrefabPath);
            if (prefab == null)
                throw new FileNotFoundException($"ConsultWindow prefab not found: {KomariPaths.ConsultWindowPrefabPath}");

            var font = ConsultFontUtility.EnsureNotoSansJpFontAsset();
            if (font == null)
                throw new InvalidOperationException("Noto Sans JP TMP_FontAsset could not be prepared.");

            var localOnlyDir = ResolveLocalOnlyDirectory();
            var screensDir = Path.Combine(localOnlyDir, "screens");
            Directory.CreateDirectory(screensDir);
            EnsureLocalOnlyGitIgnore(localOnlyDir);

            var previewScene = EditorSceneManager.NewPreviewScene();
            RenderTexture renderTexture = null;
            try
            {
                var captureCamera = CreateCaptureCamera(previewScene);
                var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, previewScene);
                instance.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

                var buttonView = instance.GetComponent<ConsultButtonView>();
                var panelView = instance.GetComponent<ConsultPanelView>();
                var bridge = instance.GetComponent<ConsultWindowBridge>();
                var canvas = instance.GetComponentInChildren<Canvas>(true);
                if (canvas != null)
                    canvas.worldCamera = captureCamera;

                ApplyFontToHierarchy(instance, font);

                renderTexture = new RenderTexture(
                    k_CaptureWidthPx,
                    k_CaptureHeightPx,
                    24,
                    RenderTextureFormat.ARGB32,
                    RenderTextureReadWrite.sRGB);
                captureCamera.targetTexture = renderTexture;

                CaptureStatesWithStateMachine(captureCamera, renderTexture, instance, buttonView, panelView, bridge, screensDir);
                Debug.Log($"[KomariAR] Consult screens captured to: {screensDir}");
            }
            finally
            {
                if (renderTexture != null)
                {
                    renderTexture.Release();
                    UnityEngine.Object.DestroyImmediate(renderTexture);
                }

                EditorSceneManager.ClosePreviewScene(previewScene);
            }
        }

        static void CaptureStatesWithStateMachine(
            Camera captureCamera,
            RenderTexture renderTexture,
            GameObject instance,
            ConsultButtonView buttonView,
            ConsultPanelView panelView,
            ConsultWindowBridge bridge,
            string outDir)
        {
            var clock = new ManualClock();
            var fakeInference = new FakeConsultInference(clock)
            {
                ReadyDelayMs = 50,
                TranscribeDelayMs = 100,
                GenerateDelayMs = 150,
                AutoSimulateSpeech = true,
            };

            using var stateMachine = new ConsultStateMachine(fakeInference, clock);

            // 1. 待機
            ApplyViewToInstance(stateMachine.GetViewModel(), buttonView, panelView, bridge, micChecked: false, sendChecked: false);
            RenderAndSave(captureCamera, renderTexture, instance, Path.Combine(outDir, "01_idle.png"), "Idle");

            // 同意画面（確認補助）
            stateMachine.OpenConsult();
            ApplyViewToInstance(stateMachine.GetViewModel(), buttonView, panelView, bridge, micChecked: true, sendChecked: false);
            RenderAndSave(captureCamera, renderTexture, instance, Path.Combine(outDir, "05_consent.png"), "WaitingConsent");

            // 2. 「どうしたの？」（同意後、ready を受けて聞き取り中）
            stateMachine.GrantConsent(mic: true, sendToPc: true);
            clock.Advance(60);
            stateMachine.Tick();
            ApplyViewToInstance(stateMachine.GetViewModel(), buttonView, panelView, bridge, micChecked: true, sendChecked: true);
            RenderAndSave(captureCamera, renderTexture, instance, Path.Combine(outDir, "02_greeting.png"), "GreetingListening");

            // 3. 返信の表示（FakeConsultInference の 1 ターン目を進行）
            AdvanceUntil(clock, stateMachine, () => stateMachine.State == ConsultState.Listening && stateMachine.CurrentTurnId >= 2, maxSteps: 80, stepMs: 100);
            ApplyViewToInstance(stateMachine.GetViewModel(), buttonView, panelView, bridge, micChecked: true, sendChecked: true);
            RenderAndSave(captureCamera, renderTexture, instance, Path.Combine(outDir, "03_reply.png"), "ReplyListening");

            // 4. 「マイクを使えません」
            stateMachine.NotifyAudioCaptureUnavailable("no_microphone_device");
            ApplyViewToInstance(stateMachine.GetViewModel(), buttonView, panelView, bridge, micChecked: true, sendChecked: true);
            RenderAndSave(captureCamera, renderTexture, instance, Path.Combine(outDir, "04_mic_unavailable.png"), "MicrophoneUnavailable");

            stateMachine.CloseConsult();
        }

        static void AdvanceUntil(ManualClock clock, ConsultStateMachine stateMachine, Func<bool> condition, int maxSteps, double stepMs)
        {
            for (var i = 0; i < maxSteps; i++)
            {
                if (condition())
                    return;
                clock.Advance(stepMs);
                stateMachine.Tick();
            }

            throw new TimeoutException($"Timed out while advancing ConsultStateMachine (state={stateMachine.State}, turn={stateMachine.CurrentTurnId}).");
        }

        static void ApplyViewToInstance(
            ConsultViewModel viewModel,
            ConsultButtonView buttonView,
            ConsultPanelView panelView,
            ConsultWindowBridge bridge,
            bool micChecked,
            bool sendChecked)
        {
            if (buttonView != null)
                buttonView.SetVisible(viewModel.IsButtonVisible);
            if (panelView != null)
                panelView.ApplyViewModel(viewModel);
            if (bridge != null)
                bridge.ApplyConsentPreview(viewModel.IsConsentPromptVisible, micChecked, sendChecked);
        }

        static void RenderAndSave(Camera captureCamera, RenderTexture renderTexture, GameObject instance, string outputPath, string stateLabel)
        {
            Canvas.ForceUpdateCanvases();
            foreach (var textComponent in instance.GetComponentsInChildren<TMP_Text>(true))
            {
                if (textComponent != null && textComponent.gameObject.activeInHierarchy)
                    textComponent.ForceMeshUpdate(true, true);
            }

            Canvas.ForceUpdateCanvases();
            captureCamera.Render();

            var previousRenderTexture = RenderTexture.active;
            RenderTexture.active = renderTexture;
            var captureTexture = new Texture2D(k_CaptureWidthPx, k_CaptureHeightPx, TextureFormat.RGBA32, mipChain: false, linear: false);
            try
            {
                captureTexture.ReadPixels(new Rect(0, 0, k_CaptureWidthPx, k_CaptureHeightPx), 0, 0);
                captureTexture.Apply();
                var pngBytes = captureTexture.EncodeToPNG();
                File.WriteAllBytes(outputPath, pngBytes);
                Debug.Log($"[KomariAR] Captured state={stateLabel} path={outputPath} bytes={pngBytes.Length}");
            }
            finally
            {
                RenderTexture.active = previousRenderTexture;
                UnityEngine.Object.DestroyImmediate(captureTexture);
            }
        }

        static Camera CreateCaptureCamera(Scene previewScene)
        {
            var cameraGo = new GameObject("CaptureCamera");
            SceneManager.MoveGameObjectToScene(cameraGo, previewScene);
            cameraGo.transform.SetPositionAndRotation(new Vector3(0f, 0f, -k_CameraDistanceMeters), Quaternion.identity);

            var captureCamera = cameraGo.AddComponent<Camera>();
            captureCamera.clearFlags = CameraClearFlags.SolidColor;
            captureCamera.backgroundColor = k_BackgroundColor;
            captureCamera.fieldOfView = k_CameraFovDegrees;
            captureCamera.nearClipPlane = 0.05f;
            captureCamera.farClipPlane = 10f;
            captureCamera.scene = previewScene;

            var cameraData = captureCamera.GetUniversalAdditionalCameraData();
            cameraData.renderPostProcessing = false;
            return captureCamera;
        }

        static void ApplyFontToHierarchy(GameObject root, TMP_FontAsset font)
        {
            foreach (var textComponent in root.GetComponentsInChildren<TMP_Text>(true))
            {
                if (textComponent != null)
                    textComponent.font = font;
            }
        }

        static void EnsureLocalOnlyGitIgnore(string localOnlyDir)
        {
            var gitIgnorePath = Path.Combine(localOnlyDir, ".gitignore");
            if (File.Exists(gitIgnorePath))
                return;

            File.WriteAllText(gitIgnorePath, "*\n", new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        }

        static string ResolveLocalOnlyDirectory()
        {
            // Application.dataPath = <repo>/unity/Assets → <repo>/local_only
            var unityDir = Directory.GetParent(Application.dataPath)?.FullName ?? ".";
            var repoRoot = Directory.GetParent(unityDir)?.FullName ?? unityDir;
            return Path.Combine(repoRoot, "local_only");
        }
    }
}
