using System;
using System.IO;
using System.Linq;
using Inspire.Consult;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.UI;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// CreateWindowShell で作ったウィンドウ土台に相談 UI・コントローラ・排他ブリッジを組み込み、
    /// ConsultWindow プレハブの保存とシーン配置を行う。
    /// </summary>
    static class ConsultWindowFactory
    {
        public const float WindowWidth = 760f;
        public const float WindowHeight = 460f;

        const float k_TitleBarHeightPx = 72f;
        const float k_InitialYawDegrees = 24f;
        const float k_InitialDistanceMeters = 0.62f;
        const float k_InitialHeightOffsetMeters = -0.15f;

        static readonly Color k_ConsultNormal = new Color(0.16f, 0.45f, 0.78f, 1f);
        static readonly Color k_ConsultHighlighted = new Color(0.26f, 0.56f, 0.88f, 1f);
        static readonly Color k_ConsultPressed = new Color(0.11f, 0.34f, 0.62f, 1f);

        static readonly Color k_ConsentNormal = new Color(0.11f, 0.49f, 0.41f, 1f);
        static readonly Color k_ConsentHighlighted = new Color(0.16f, 0.62f, 0.52f, 1f);
        static readonly Color k_ConsentPressed = new Color(0.08f, 0.36f, 0.30f, 1f);

        static readonly Color k_CloseNormal = new Color(0.32f, 0.36f, 0.44f, 1f);
        static readonly Color k_CloseHighlighted = new Color(0.45f, 0.50f, 0.60f, 1f);
        static readonly Color k_ClosePressed = new Color(0.22f, 0.25f, 0.32f, 1f);

        static readonly Color k_ConsentPanelColor = new Color(0.13f, 0.16f, 0.22f, 0.96f);
        static readonly Color k_ToggleBoxColor = new Color(0.20f, 0.24f, 0.32f, 1f);
        static readonly Color k_ToggleCheckColor = new Color(0.24f, 0.78f, 0.64f, 1f);
        static readonly Color k_StatusTextColor = new Color(0.68f, 0.82f, 0.98f, 1f);
        static readonly Color k_HintTextColor = new Color(0.80f, 0.85f, 0.92f, 1f);

        public static GameObject BuildAndPlace(
            GameObject shellRoot,
            RectTransform bodyRect,
            FloatingWindow window,
            Sprite rounded,
            Camera cam,
            VoiceInput voice)
        {
            var font = ConsultFontUtility.EnsureNotoSansJpFontAsset();
            if (font == null)
            {
                if (shellRoot != null)
                    UnityEngine.Object.DestroyImmediate(shellRoot);
                throw new InvalidOperationException(
                    $"Noto Sans JP TMP_FontAsset could not be prepared: {KomariPaths.ConsultFontSourcePath}");
            }

            ConfigureTitleBar(shellRoot.transform, window, font);

            var canvas = shellRoot.GetComponentInChildren<Canvas>(true);
            var contentRect = CreateContentContainer(bodyRect);

            var buttonView = BuildIdleArea(shellRoot, canvas, contentRect, rounded, font);
            var (panelView, consentArea, micToggle, sendToggle, consentButton) =
                BuildActiveArea(shellRoot, canvas, contentRect, rounded, font);

            var controller = ConfigureController(shellRoot, panelView, buttonView, font);
            var debugInput = shellRoot.AddComponent<ConsultDebugInput>();
            debugInput.BindController(controller);

            var bridge = shellRoot.AddComponent<ConsultWindowBridge>();
            bridge.BindReferences(
                controller,
                voiceInput: null,
                head: null,
                grab: shellRoot.GetComponent<XRGrabInteractable>(),
                consentArea: consentArea,
                micConsentToggle: micToggle,
                sendToPcConsentToggle: sendToggle,
                consentConfirmButton: consentButton);

            EnsureFolder(Path.GetDirectoryName(KomariPaths.ConsultWindowPrefabPath));
            var prefab = PrefabUtility.SaveAsPrefabAsset(shellRoot, KomariPaths.ConsultWindowPrefabPath);
            UnityEngine.Object.DestroyImmediate(shellRoot);

            return InstantiateInScene(prefab, cam, voice);
        }

        static GameObject InstantiateInScene(GameObject prefab, Camera cam, VoiceInput voice)
        {
            var scene = SceneManager.GetActiveScene();
            var instance = (GameObject)PrefabUtility.InstantiatePrefab(prefab, scene);
            instance.name = "ConsultWindow";

            var direction = Quaternion.AngleAxis(k_InitialYawDegrees, Vector3.up) * Vector3.forward;
            var initialPosition = direction * k_InitialDistanceMeters + Vector3.up * k_InitialHeightOffsetMeters;
            var initialRotation = Quaternion.LookRotation(initialPosition.normalized, Vector3.up);
            instance.transform.SetPositionAndRotation(initialPosition, initialRotation);

            var bridge = instance.GetComponent<ConsultWindowBridge>();
            if (bridge != null)
            {
                var so = new SerializedObject(bridge);
                so.FindProperty("m_VoiceInput").objectReferenceValue = voice;
                so.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
                so.ApplyModifiedPropertiesWithoutUndo();
            }

            return instance;
        }

        static void ConfigureTitleBar(Transform root, FloatingWindow window, TMP_FontAsset font)
        {
            window.title = "相談";

            // 閉じると出し直す手段が無いため、ウィンドウ破棄用の X ボタンは隠す（相談の閉じるボタンは本文内に置く）。
            var titleClose = FindChild(root, "CloseButton");
            if (titleClose != null)
                titleClose.gameObject.SetActive(false);

            var faceButton = FindChild(root, "FaceUserButton");
            if (faceButton != null)
            {
                var rect = faceButton.GetComponent<RectTransform>();
                if (rect != null)
                    rect.anchoredPosition = new Vector2(-12f, 0f);
            }

            if (font != null)
            {
                foreach (var textComponent in root.GetComponentsInChildren<TMP_Text>(true))
                    textComponent.font = font;
            }
        }

        static RectTransform CreateContentContainer(RectTransform bodyRect)
        {
            var content = CreateUIObject("Content", bodyRect);
            var contentRect = (RectTransform)content.transform;
            Stretch(contentRect, 24f, 24f, k_TitleBarHeightPx + 16f, 20f);
            return contentRect;
        }

        static ConsultButtonView BuildIdleArea(
            GameObject root,
            Canvas canvas,
            RectTransform contentRect,
            Sprite rounded,
            TMP_FontAsset font)
        {
            var idleArea = CreateUIObject("IdleArea", contentRect);
            var idleRect = (RectTransform)idleArea.transform;
            Stretch(idleRect, 0f, 0f, 0f, 0f);

            var hint = CreateText(
                "HintText",
                idleRect,
                "迷ったときや手が止まったときに、声で相談できます",
                22f,
                TextAlignmentOptions.Center,
                font);
            hint.color = k_HintTextColor;
            hint.textWrappingMode = TextWrappingModes.Normal;
            var hintRect = hint.rectTransform;
            hintRect.anchorMin = new Vector2(0f, 0.62f);
            hintRect.anchorMax = new Vector2(1f, 0.94f);
            hintRect.offsetMin = new Vector2(12f, 0f);
            hintRect.offsetMax = new Vector2(-12f, 0f);

            var (consultButton, consultLabel) = CreateButton(
                "OpenConsultButton",
                idleRect,
                rounded,
                "相談する",
                34f,
                k_ConsultNormal,
                k_ConsultHighlighted,
                k_ConsultPressed,
                font);
            var buttonRect = consultButton.GetComponent<RectTransform>();
            buttonRect.anchorMin = new Vector2(0.5f, 0.32f);
            buttonRect.anchorMax = new Vector2(0.5f, 0.32f);
            buttonRect.pivot = new Vector2(0.5f, 0.5f);
            buttonRect.sizeDelta = new Vector2(360f, 104f);
            buttonRect.anchoredPosition = Vector2.zero;

            var buttonView = root.AddComponent<ConsultButtonView>();
            buttonView.BindReferences(canvas, idleArea, consultButton, consultLabel);
            return buttonView;
        }

        static (ConsultPanelView panelView, GameObject consentArea, Toggle micToggle, Toggle sendToggle, Button consentButton)
            BuildActiveArea(
                GameObject root,
                Canvas canvas,
                RectTransform contentRect,
                Sprite rounded,
                TMP_FontAsset font)
        {
            var activeArea = CreateUIObject("ActiveArea", contentRect);
            var activeRect = (RectTransform)activeArea.transform;
            Stretch(activeRect, 0f, 0f, 0f, 0f);

            var mainText = CreateText(
                "MainText",
                activeRect,
                ConsultTexts.Greeting,
                32f,
                TextAlignmentOptions.MidlineLeft,
                font);
            mainText.textWrappingMode = TextWrappingModes.Normal;
            mainText.overflowMode = TextOverflowModes.Ellipsis;
            mainText.enableAutoSizing = true;
            mainText.fontSizeMin = 22f;
            mainText.fontSizeMax = 32f;
            var mainRect = mainText.rectTransform;
            mainRect.anchorMin = new Vector2(0f, 0.58f);
            mainRect.anchorMax = new Vector2(1f, 0.98f);
            mainRect.offsetMin = new Vector2(8f, 0f);
            mainRect.offsetMax = new Vector2(-8f, 0f);

            var (consentArea, micToggle, sendToggle) = BuildConsentArea(activeRect, rounded, font);

            var footer = CreateUIObject("Footer", activeRect);
            var footerRect = (RectTransform)footer.transform;
            footerRect.anchorMin = new Vector2(0f, 0f);
            footerRect.anchorMax = new Vector2(1f, 0f);
            footerRect.pivot = new Vector2(0.5f, 0f);
            footerRect.sizeDelta = new Vector2(0f, 68f);
            footerRect.anchoredPosition = Vector2.zero;

            var statusText = CreateText(
                "StatusText",
                footerRect,
                string.Empty,
                22f,
                TextAlignmentOptions.MidlineLeft,
                font);
            statusText.color = k_StatusTextColor;
            statusText.textWrappingMode = TextWrappingModes.Normal;
            statusText.enableAutoSizing = true;
            statusText.fontSizeMin = 16f;
            statusText.fontSizeMax = 22f;
            Stretch(statusText.rectTransform, 8f, 384f, 4f, 4f);

            var (closeButton, closeLabel) = CreateButton(
                "ConsultCloseButton",
                footerRect,
                rounded,
                "閉じる",
                24f,
                k_CloseNormal,
                k_CloseHighlighted,
                k_ClosePressed,
                font);
            AnchorRight(closeButton.GetComponent<RectTransform>(), 0f, new Vector2(136f, 58f));

            var (consentButton, consentLabel) = CreateButton(
                "ConsentButton",
                footerRect,
                rounded,
                "許可して相談する",
                21f,
                k_ConsentNormal,
                k_ConsentHighlighted,
                k_ConsentPressed,
                font);
            AnchorRight(consentButton.GetComponent<RectTransform>(), 148f, new Vector2(224f, 58f));
            consentButton.interactable = false;
            consentButton.gameObject.SetActive(false);

            var panelView = root.AddComponent<ConsultPanelView>();
            panelView.BindReferences(
                canvas,
                activeArea,
                mainText,
                statusText,
                closeButton,
                closeLabel,
                consentButton,
                consentLabel);
            activeArea.SetActive(false);

            return (panelView, consentArea, micToggle, sendToggle, consentButton);
        }

        static (GameObject consentArea, Toggle micToggle, Toggle sendToggle) BuildConsentArea(
            RectTransform activeRect,
            Sprite rounded,
            TMP_FontAsset font)
        {
            var areaImage = CreateImage("ConsentArea", activeRect, rounded, k_ConsentPanelColor);
            var areaRect = areaImage.rectTransform;
            areaRect.anchorMin = new Vector2(0f, 0.22f);
            areaRect.anchorMax = new Vector2(1f, 0.56f);
            areaRect.offsetMin = new Vector2(4f, 4f);
            areaRect.offsetMax = new Vector2(-4f, -4f);

            var micToggle = CreateConsentToggle(
                "MicConsentToggle",
                areaRect,
                rounded,
                "マイクを使う",
                new Vector2(0f, 0.50f),
                new Vector2(1f, 1f),
                font);

            var sendToggle = CreateConsentToggle(
                "SendToPcConsentToggle",
                areaRect,
                rounded,
                "相談中の音声をこの PC へ送る",
                new Vector2(0f, 0f),
                new Vector2(1f, 0.50f),
                font);

            areaImage.gameObject.SetActive(false);
            return (areaImage.gameObject, micToggle, sendToggle);
        }

        static Toggle CreateConsentToggle(
            string name,
            RectTransform parent,
            Sprite rounded,
            string labelText,
            Vector2 anchorMin,
            Vector2 anchorMax,
            TMP_FontAsset font)
        {
            var row = CreateUIObject(name, parent);
            var rowRect = (RectTransform)row.transform;
            rowRect.anchorMin = anchorMin;
            rowRect.anchorMax = anchorMax;
            rowRect.offsetMin = new Vector2(12f, 4f);
            rowRect.offsetMax = new Vector2(-12f, -4f);

            // 行全体をタップ・ポーク対象にして指で押しやすくする。
            var hitArea = row.AddComponent<Image>();
            hitArea.color = new Color(1f, 1f, 1f, 0.01f);
            hitArea.raycastTarget = true;

            var boxImage = CreateImage("Checkbox", rowRect, rounded, k_ToggleBoxColor);
            boxImage.raycastTarget = true;
            var boxRect = boxImage.rectTransform;
            boxRect.anchorMin = new Vector2(0f, 0.5f);
            boxRect.anchorMax = new Vector2(0f, 0.5f);
            boxRect.pivot = new Vector2(0f, 0.5f);
            boxRect.sizeDelta = new Vector2(36f, 36f);
            boxRect.anchoredPosition = new Vector2(6f, 0f);

            var checkFill = CreateImage("Checkmark", boxRect, rounded, k_ToggleCheckColor);
            Stretch(checkFill.rectTransform, 6f, 6f, 6f, 6f);

            var label = CreateText("Label", rowRect, labelText, 23f, TextAlignmentOptions.MidlineLeft, font);
            Stretch(label.rectTransform, 54f, 8f, 0f, 0f);
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;

            var toggle = row.AddComponent<Toggle>();
            toggle.targetGraphic = boxImage;
            toggle.graphic = checkFill;
            toggle.isOn = false;
            var navigation = toggle.navigation;
            navigation.mode = Navigation.Mode.None;
            toggle.navigation = navigation;

            return toggle;
        }

        static ConsultController ConfigureController(
            GameObject root,
            ConsultPanelView panelView,
            ConsultButtonView buttonView,
            TMP_FontAsset font)
        {
            var controller = root.AddComponent<ConsultController>();
            controller.ConfigureForHarness(
                ConsultInferenceMode.PcGateway,
                PcGatewayInference.DefaultGatewayUrl,
                ConsultAudioInputMode.Microphone,
                grantConsentOnStart: false);
            controller.BindViews(panelView, buttonView, font);
            return controller;
        }

        static Transform FindChild(Transform parent, string childName)
        {
            return parent.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == childName);
        }

        static void EnsureFolder(string folder)
        {
            folder = folder.Replace('\\', '/');
            if (AssetDatabase.IsValidFolder(folder))
                return;

            var parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }

        static GameObject CreateUIObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = LayerMask.NameToLayer("UI");
            go.transform.SetParent(parent, false);
            return go;
        }

        static Image CreateImage(string name, Transform parent, Sprite sprite, Color color)
        {
            var go = CreateUIObject(name, parent);
            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        static TextMeshProUGUI CreateText(
            string name,
            Transform parent,
            string text,
            float size,
            TextAlignmentOptions alignment,
            TMP_FontAsset font)
        {
            var go = CreateUIObject(name, parent);
            var label = go.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = size;
            label.alignment = alignment;
            label.color = Color.white;
            label.raycastTarget = false;
            if (font != null)
                label.font = font;
            return label;
        }

        static (Button button, TextMeshProUGUI label) CreateButton(
            string name,
            Transform parent,
            Sprite sprite,
            string text,
            float fontSize,
            Color normal,
            Color highlighted,
            Color pressed,
            TMP_FontAsset font)
        {
            var image = CreateImage(name, parent, sprite, Color.white);
            image.raycastTarget = true;

            var button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.transition = Selectable.Transition.ColorTint;
            var colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = highlighted;
            colors.pressedColor = pressed;
            colors.selectedColor = normal;
            colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.35f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.05f;
            button.colors = colors;

            var navigation = button.navigation;
            navigation.mode = Navigation.Mode.None;
            button.navigation = navigation;

            var label = CreateText("Label", image.transform, text, fontSize, TextAlignmentOptions.Center, font);
            Stretch(label.rectTransform, 8f, 8f, 0f, 0f);
            label.fontStyle = FontStyles.Bold;
            return (button, label);
        }

        static void Stretch(RectTransform rect, float left, float right, float top, float bottom)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        static void AnchorRight(RectTransform rect, float rightMargin, Vector2 size)
        {
            rect.anchorMin = new Vector2(1f, 0.5f);
            rect.anchorMax = new Vector2(1f, 0.5f);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.sizeDelta = size;
            rect.anchoredPosition = new Vector2(-rightMargin, 0f);
        }
    }
}
