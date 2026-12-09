using System.Collections;
using Inspire.Consult;
using Inspire.Consult.Core;
using Inspire.Consult.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR
{
    /// <summary>
    /// チームの FloatingWindow / VoiceInput と、相談パッケージ（ConsultController）をつなぐコンポーネント。
    /// ・相談開始時の VoiceInput 停止と相談中の開始抑止（マイク排他）
    /// ・2 項目（「マイクを使う」「相談中の音声をこの PC へ送る」）の同意 UI 制御（ディスク非保存）
    /// ・起動時の頭基準の初期配置（他の窓と重ならない正面やや右側）
    /// ・Editor 再生（XR なし）で偽の推論へ切り替えて一周確認するためのデバッグ操作
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ConsultWindowBridge : MonoBehaviour
    {
        sealed class VoiceInputAdapter : IVoiceInputControl
        {
            readonly VoiceInput m_Voice;

            public VoiceInputAdapter(VoiceInput voice)
            {
                m_Voice = voice;
            }

            public bool IsListening => m_Voice != null && m_Voice.state == VoiceInput.State.Listening;
            public bool IsBlocked => m_Voice != null && m_Voice.isBlocked;

            public void CancelListening()
            {
                if (m_Voice != null)
                    m_Voice.CancelListening();
            }

            public void SetBlocked(bool blocked)
            {
                if (m_Voice != null)
                    m_Voice.SetBlocked(blocked);
            }
        }

        [Header("参照")]
        [SerializeField] ConsultController m_Controller;
        [SerializeField] VoiceInput m_VoiceInput;
        [SerializeField] Transform m_Head;
        [SerializeField] XRGrabInteractable m_Grab;

        [Header("同意 UI")]
        [SerializeField] GameObject m_ConsentArea;
        [SerializeField] Toggle m_MicConsentToggle;
        [SerializeField] Toggle m_SendToPcConsentToggle;
        [SerializeField] Button m_ConsentConfirmButton;

        [Header("起動時の置き場所（頭から見て）")]
        [SerializeField] bool m_PlaceOnStart = true;
        [Tooltip("正面からの角度 [度]。プラスで右")]
        [SerializeField] float m_YawDegrees = 24f;
        [Tooltip("頭からの水平距離 [m]")]
        [SerializeField, Min(0.2f)] float m_Distance = 0.62f;
        [Tooltip("目線からの高さのずれ [m]")]
        [SerializeField] float m_HeightOffset = -0.15f;
        [Tooltip("頭の位置が取れるまで待つ最大時間 [秒]")]
        [SerializeField, Min(0f)] float m_TrackingWaitTimeout = 3f;

        [Header("デバッグ表示")]
        [Tooltip("ON にすると PC ゲートウェイへ debug: true を送り、相談の窓にデバッグ欄と「デバッグ」ボタンを出す。")]
        [SerializeField] bool m_EnableDebugPanel = true;

        [Header("Editor 確認用")]
        [SerializeField] bool m_ShowEditorDebugOverlay = true;

        // ActiveArea（高さ 340px）内で Footer（68px）と MainText（0.68..0.99）の間に収める範囲
        const float k_DebugAreaAnchorMinY = 0.21f;
        const float k_DebugAreaAnchorMaxY = 0.66f;
        const float k_DebugAreaHorizontalInsetPx = 4f;
        const float k_DebugTextHorizontalPaddingPx = 10f;
        const float k_DebugTextVerticalPaddingPx = 6f;

        // TitleBar 右側：FaceUserButton（右端 12px + 幅 190px）の左隣に 12px 空けて配置
        const float k_DebugToggleRightOffsetPx = 214f;
        const float k_DebugToggleWidthPx = 132f;
        const float k_DebugToggleHeightPx = 52f;
        const float k_TitleRightMarginWithDebugPx = 360f;

        static readonly Color k_DebugAreaBackgroundColor = new Color(0.05f, 0.07f, 0.11f, 0.92f);
        static readonly Color k_DebugTextColor = new Color(0.84f, 0.90f, 0.98f, 1f);
        static readonly Color k_DebugButtonNormal = new Color(0.18f, 0.48f, 0.72f, 1f);
        static readonly Color k_DebugButtonHighlighted = new Color(0.28f, 0.58f, 0.84f, 1f);
        static readonly Color k_DebugButtonPressed = new Color(0.12f, 0.36f, 0.56f, 1f);

        readonly ConsultConsentGate m_ConsentGate = new ConsultConsentGate();
        ConsultMicArbiter m_Arbiter;
        IVoiceInputControl m_CustomVoiceControl;
        bool m_UserMovedWindow;
        bool m_DebugUiBuilt;

        public ConsultController controller => m_Controller;
        public ConsultConsentGate consentGate => m_ConsentGate;
        public bool isBlockingVoiceInput => m_Arbiter != null && m_Arbiter.isBlockingVoiceInput;
        public bool enableDebugPanel => m_EnableDebugPanel;

        public void BindReferences(
            ConsultController controllerRef,
            VoiceInput voiceInput,
            Transform head,
            XRGrabInteractable grab,
            GameObject consentArea,
            Toggle micConsentToggle,
            Toggle sendToPcConsentToggle,
            Button consentConfirmButton)
        {
            m_Controller = controllerRef;
            m_VoiceInput = voiceInput;
            m_Head = head;
            m_Grab = grab;
            m_ConsentArea = consentArea;
            m_MicConsentToggle = micConsentToggle;
            m_SendToPcConsentToggle = sendToPcConsentToggle;
            m_ConsentConfirmButton = consentConfirmButton;
        }

        /// <summary>テストやホスト側から音声入力制御を差し替える。</summary>
        public void SetVoiceInputControl(IVoiceInputControl customControl)
        {
            m_Arbiter?.ReleaseBlock();
            m_CustomVoiceControl = customControl;
            m_Arbiter = new ConsultMicArbiter(ResolveVoiceControl());
            if (m_Controller != null)
                m_Arbiter.HandleConsultStateChanged(m_Controller.CurrentState);
        }

        public void SetPlaceOnStart(bool placeOnStart)
        {
            m_PlaceOnStart = placeOnStart;
        }

        public void SetShowEditorDebugOverlay(bool show)
        {
            m_ShowEditorDebugOverlay = show;
        }

        public void SetEnableDebugPanel(bool enabled)
        {
            m_EnableDebugPanel = enabled;
            ApplyDebugConfiguration();
        }

        /// <summary>撮影・プレビュー用に同意エリアの表示状態とチェック状態を明示反映する。</summary>
        public void ApplyConsentPreview(bool visible, bool micChecked, bool sendToPcChecked)
        {
            if (m_ConsentArea != null)
                m_ConsentArea.SetActive(visible);
            if (m_MicConsentToggle != null)
                m_MicConsentToggle.SetIsOnWithoutNotify(micChecked);
            if (m_SendToPcConsentToggle != null)
                m_SendToPcConsentToggle.SetIsOnWithoutNotify(sendToPcChecked);

            m_ConsentGate.SetMicConsent(micChecked);
            m_ConsentGate.SetSendToPcConsent(sendToPcChecked);
            RefreshConsentConfirmInteractable();
        }

        void Awake()
        {
            if (m_Controller == null)
                m_Controller = GetComponent<ConsultController>();
            if (m_Grab == null)
                m_Grab = GetComponent<XRGrabInteractable>();
            if (m_VoiceInput == null && m_CustomVoiceControl == null)
                m_VoiceInput = FindFirstObjectByType<VoiceInput>();

            DisableDebugInputInReleaseBuild();

            m_Arbiter = new ConsultMicArbiter(ResolveVoiceControl());
            ResetConsentUi();
            ApplyDebugConfiguration();
        }

        void OnEnable()
        {
            if (m_Controller != null)
                m_Controller.OnViewModelChanged += HandleViewModelChanged;
            if (m_MicConsentToggle != null)
                m_MicConsentToggle.onValueChanged.AddListener(HandleMicToggleChanged);
            if (m_SendToPcConsentToggle != null)
                m_SendToPcConsentToggle.onValueChanged.AddListener(HandleSendToPcToggleChanged);
            if (m_Grab != null)
                m_Grab.selectEntered.AddListener(HandleWindowGrabbed);

            m_ConsentGate.canProceedChanged += HandleCanProceedChanged;

            if (m_Controller != null)
                SyncState(m_Controller.CurrentState);
            else
                RefreshConsentUi(false);
        }

        void OnDisable()
        {
            if (m_Controller != null)
            {
                m_Controller.OnViewModelChanged -= HandleViewModelChanged;
                if (m_Controller.CurrentState != ConsultState.Idle)
                    m_Controller.CloseConsult();
            }

            if (m_MicConsentToggle != null)
                m_MicConsentToggle.onValueChanged.RemoveListener(HandleMicToggleChanged);
            if (m_SendToPcConsentToggle != null)
                m_SendToPcConsentToggle.onValueChanged.RemoveListener(HandleSendToPcToggleChanged);
            if (m_Grab != null)
                m_Grab.selectEntered.RemoveListener(HandleWindowGrabbed);

            m_ConsentGate.canProceedChanged -= HandleCanProceedChanged;
            m_Arbiter?.ReleaseBlock();
        }

        void OnDestroy()
        {
            m_Arbiter?.Dispose();
            m_Arbiter = null;
        }

        IEnumerator Start()
        {
            if (!m_PlaceOnStart)
                yield break;

            // 既存の MacLink / WindowSpawner と同じく、トラッキング開始前は頭の位置が入るまで少し待つ。
            var deadline = Time.realtimeSinceStartup + m_TrackingWaitTimeout;
            while (Time.realtimeSinceStartup < deadline)
            {
                var head = ResolveHead();
                if (head != null && head.localPosition.sqrMagnitude > 1e-6f)
                    break;
                yield return null;
            }

            yield return null;
            if (!m_UserMovedWindow)
                PlaceInFrontOfHead();
        }

        public void PlaceInFrontOfHead()
        {
            var head = ResolveHead();
            var headPosition = head != null ? head.position : Vector3.zero;
            var headForward = head != null ? head.forward : Vector3.forward;

            var flatForward = Vector3.ProjectOnPlane(headForward, Vector3.up);
            if (flatForward.sqrMagnitude < 1e-6f)
                flatForward = Vector3.forward;
            flatForward.Normalize();

            var direction = Quaternion.AngleAxis(m_YawDegrees, Vector3.up) * flatForward;
            var position = headPosition + direction * m_Distance + Vector3.up * m_HeightOffset;
            var rotation = Quaternion.LookRotation((position - headPosition).normalized, Vector3.up);
            transform.SetPositionAndRotation(position, rotation);
        }

        void DisableDebugInputInReleaseBuild()
        {
            if (Application.isEditor || Debug.isDebugBuild)
                return;

            var debugInput = GetComponent<ConsultDebugInput>();
            if (debugInput != null)
                debugInput.enabled = false;
        }

        IVoiceInputControl ResolveVoiceControl()
        {
            if (m_CustomVoiceControl != null)
                return m_CustomVoiceControl;
            return m_VoiceInput != null ? new VoiceInputAdapter(m_VoiceInput) : null;
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }

        void HandleWindowGrabbed(SelectEnterEventArgs args)
        {
            m_UserMovedWindow = true;
        }

        void HandleViewModelChanged(ConsultViewModel viewModel)
        {
            SyncState(viewModel.State);
        }

        void SyncState(ConsultState state)
        {
            m_Arbiter?.HandleConsultStateChanged(state);

            var showConsent = state == ConsultState.WaitingConsent;
            if (state == ConsultState.Idle && m_Controller != null && !m_Controller.HasFullConsent)
                ResetConsentUi();

            RefreshConsentUi(showConsent);
        }

        void HandleMicToggleChanged(bool isOn)
        {
            m_ConsentGate.SetMicConsent(isOn);
        }

        void HandleSendToPcToggleChanged(bool isOn)
        {
            m_ConsentGate.SetSendToPcConsent(isOn);
        }

        void HandleCanProceedChanged(bool canProceed)
        {
            RefreshConsentConfirmInteractable();
        }

        void ResetConsentUi()
        {
            m_ConsentGate.Reset();
            if (m_MicConsentToggle != null)
                m_MicConsentToggle.SetIsOnWithoutNotify(false);
            if (m_SendToPcConsentToggle != null)
                m_SendToPcConsentToggle.SetIsOnWithoutNotify(false);
            RefreshConsentConfirmInteractable();
        }

        void RefreshConsentUi(bool showConsentArea)
        {
            if (m_ConsentArea != null)
                m_ConsentArea.SetActive(showConsentArea);
            RefreshConsentConfirmInteractable();
        }

        void RefreshConsentConfirmInteractable()
        {
            if (m_ConsentConfirmButton != null)
                m_ConsentConfirmButton.interactable = m_ConsentGate.canProceed;
        }

        void ApplyDebugConfiguration()
        {
            if (m_EnableDebugPanel)
                EnsureDebugUi();

            if (m_Controller != null)
                m_Controller.SetDebugEnabled(m_EnableDebugPanel);
            else
            {
                var panelView = GetComponent<ConsultPanelView>();
                if (panelView != null)
                    panelView.SetDebugFeatureEnabled(m_EnableDebugPanel);
            }
        }

        void EnsureDebugUi()
        {
            if (m_DebugUiBuilt)
                return;

            var panelView = GetComponent<ConsultPanelView>();
            if (panelView == null)
                return;

            var panelRoot = panelView.PanelRootObject;
            var activeRect = panelRoot != null ? panelRoot.transform as RectTransform : null;
            if (activeRect == null)
                return;

            var font = ResolveUiFont(panelView);
            var roundedSprite = ResolveRoundedSprite();
            var uiLayer = activeRect.gameObject.layer;

            var (debugArea, debugText) = CreateDebugArea(activeRect, roundedSprite, font, uiLayer);
            var (toggleButton, toggleLabel) = CreateDebugToggleButton(activeRect, roundedSprite, font, uiLayer);

            panelView.BindDebugReferences(debugArea, debugText, toggleButton, toggleLabel);
            m_DebugUiBuilt = true;
        }

        TMP_FontAsset ResolveUiFont(ConsultPanelView panelView)
        {
            if (panelView.MainTextComponent != null && panelView.MainTextComponent.font != null)
                return panelView.MainTextComponent.font;

            var anyText = GetComponentInChildren<TMP_Text>(true);
            return anyText != null ? anyText.font : null;
        }

        Sprite ResolveRoundedSprite()
        {
            var faceButton = FindDescendantByName(transform, "FaceUserButton");
            if (faceButton != null)
            {
                var faceImage = faceButton.GetComponent<Image>();
                if (faceImage != null && faceImage.sprite != null)
                    return faceImage.sprite;
            }

            if (m_ConsentConfirmButton != null && m_ConsentConfirmButton.targetGraphic is Image consentImage && consentImage.sprite != null)
                return consentImage.sprite;

            return null;
        }

        static (GameObject debugArea, TMP_Text debugText) CreateDebugArea(
            RectTransform activeRect,
            Sprite roundedSprite,
            TMP_FontAsset font,
            int uiLayer)
        {
            var areaGo = new GameObject("DebugArea", typeof(RectTransform));
            areaGo.layer = uiLayer;
            areaGo.transform.SetParent(activeRect, false);

            var areaRect = (RectTransform)areaGo.transform;
            areaRect.anchorMin = new Vector2(0f, k_DebugAreaAnchorMinY);
            areaRect.anchorMax = new Vector2(1f, k_DebugAreaAnchorMaxY);
            areaRect.pivot = new Vector2(0.5f, 0.5f);
            areaRect.offsetMin = new Vector2(k_DebugAreaHorizontalInsetPx, 0f);
            areaRect.offsetMax = new Vector2(-k_DebugAreaHorizontalInsetPx, 0f);

            var background = areaGo.AddComponent<Image>();
            background.sprite = roundedSprite;
            background.type = roundedSprite != null ? Image.Type.Sliced : Image.Type.Simple;
            background.color = k_DebugAreaBackgroundColor;
            background.raycastTarget = false;

            var textGo = new GameObject("DebugText", typeof(RectTransform));
            textGo.layer = uiLayer;
            textGo.transform.SetParent(areaRect, false);

            var textRect = (RectTransform)textGo.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.pivot = new Vector2(0.5f, 0.5f);
            textRect.offsetMin = new Vector2(k_DebugTextHorizontalPaddingPx, k_DebugTextVerticalPaddingPx);
            textRect.offsetMax = new Vector2(-k_DebugTextHorizontalPaddingPx, -k_DebugTextVerticalPaddingPx);

            var debugText = textGo.AddComponent<TextMeshProUGUI>();
            debugText.text = string.Empty;
            debugText.fontSize = 14f;
            debugText.enableAutoSizing = true;
            debugText.fontSizeMin = 10f;
            debugText.fontSizeMax = 15f;
            debugText.alignment = TextAlignmentOptions.TopLeft;
            debugText.color = k_DebugTextColor;
            debugText.textWrappingMode = TextWrappingModes.Normal;
            debugText.overflowMode = TextOverflowModes.Ellipsis;
            debugText.richText = false;
            debugText.raycastTarget = false;
            if (font != null)
                debugText.font = font;

            areaGo.SetActive(false);
            return (areaGo, debugText);
        }

        (Button button, TMP_Text label) CreateDebugToggleButton(
            RectTransform activeRect,
            Sprite roundedSprite,
            TMP_FontAsset font,
            int uiLayer)
        {
            var titleBar = FindDescendantByName(transform, "TitleBar") as RectTransform;
            RectTransform parentRect;
            Vector2 anchorMin;
            Vector2 anchorMax;
            Vector2 pivot;
            Vector2 size;
            Vector2 anchoredPosition;

            if (titleBar != null)
            {
                ExpandTitleRightMarginForDebugButton(titleBar);
                parentRect = titleBar;
                anchorMin = new Vector2(1f, 0.5f);
                anchorMax = new Vector2(1f, 0.5f);
                pivot = new Vector2(1f, 0.5f);
                size = new Vector2(k_DebugToggleWidthPx, k_DebugToggleHeightPx);
                anchoredPosition = new Vector2(-k_DebugToggleRightOffsetPx, 0f);
            }
            else
            {
                parentRect = activeRect;
                anchorMin = new Vector2(1f, 1f);
                anchorMax = new Vector2(1f, 1f);
                pivot = new Vector2(1f, 1f);
                size = new Vector2(124f, 44f);
                anchoredPosition = new Vector2(-4f, -4f);
            }

            var buttonGo = new GameObject("DebugToggleButton", typeof(RectTransform));
            buttonGo.layer = uiLayer;
            buttonGo.transform.SetParent(parentRect, false);

            var buttonRect = (RectTransform)buttonGo.transform;
            buttonRect.anchorMin = anchorMin;
            buttonRect.anchorMax = anchorMax;
            buttonRect.pivot = pivot;
            buttonRect.sizeDelta = size;
            buttonRect.anchoredPosition = anchoredPosition;

            var image = buttonGo.AddComponent<Image>();
            image.sprite = roundedSprite;
            image.type = roundedSprite != null ? Image.Type.Sliced : Image.Type.Simple;
            image.color = Color.white;
            image.raycastTarget = true;

            var button = buttonGo.AddComponent<Button>();
            button.targetGraphic = image;
            button.transition = Selectable.Transition.ColorTint;
            var colors = button.colors;
            colors.normalColor = k_DebugButtonNormal;
            colors.highlightedColor = k_DebugButtonHighlighted;
            colors.pressedColor = k_DebugButtonPressed;
            colors.selectedColor = k_DebugButtonNormal;
            colors.disabledColor = new Color(k_DebugButtonNormal.r, k_DebugButtonNormal.g, k_DebugButtonNormal.b, 0.35f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.05f;
            button.colors = colors;

            var navigation = button.navigation;
            navigation.mode = Navigation.Mode.None;
            button.navigation = navigation;

            var labelGo = new GameObject("Label", typeof(RectTransform));
            labelGo.layer = uiLayer;
            labelGo.transform.SetParent(buttonRect, false);

            var labelRect = (RectTransform)labelGo.transform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.pivot = new Vector2(0.5f, 0.5f);
            labelRect.offsetMin = new Vector2(6f, 0f);
            labelRect.offsetMax = new Vector2(-6f, 0f);

            var label = labelGo.AddComponent<TextMeshProUGUI>();
            label.text = "デバッグ";
            label.fontSize = 20f;
            label.alignment = TextAlignmentOptions.Center;
            label.color = Color.white;
            label.fontStyle = FontStyles.Bold;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.raycastTarget = false;
            if (font != null)
                label.font = font;

            buttonGo.SetActive(false);
            return (button, label);
        }

        static void ExpandTitleRightMarginForDebugButton(RectTransform titleBar)
        {
            var titleTransform = FindDescendantByName(titleBar, "Title") as RectTransform;
            if (titleTransform != null && titleTransform.offsetMax.x > -k_TitleRightMarginWithDebugPx)
                titleTransform.offsetMax = new Vector2(-k_TitleRightMarginWithDebugPx, titleTransform.offsetMax.y);
        }

        static Transform FindDescendantByName(Transform root, string targetName)
        {
            if (root == null)
                return null;

            foreach (var child in root.GetComponentsInChildren<Transform>(true))
            {
                if (child != null && child.name == targetName)
                    return child;
            }

            return null;
        }

#if UNITY_EDITOR
        void OnGUI()
        {
            if (!Application.isPlaying || Application.isBatchMode || !m_ShowEditorDebugOverlay || m_Controller == null)
                return;

            const float width = 280f;
            const float padding = 12f;
            GUILayout.BeginArea(new Rect(padding, padding, width, 220f), "Consult Editor Debug", GUI.skin.window);

            var modeLabel = m_Controller.InferenceMode == ConsultInferenceMode.Fake
                ? "Inference: Fake"
                : "Inference: PC Gateway";
            if (GUILayout.Button(modeLabel))
            {
                var next = m_Controller.InferenceMode == ConsultInferenceMode.Fake
                    ? ConsultInferenceMode.PcGateway
                    : ConsultInferenceMode.Fake;
                m_Controller.SetInferenceMode(next);
                SyncState(m_Controller.CurrentState);
            }

            GUILayout.Label($"State: {m_Controller.CurrentState}");
            GUILayout.Label($"Consent: {(m_Controller.HasFullConsent ? "Granted" : "Not Granted")}");
            GUILayout.Label($"VoiceInput Blocked: {isBlockingVoiceInput}");

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open (Space)"))
                m_Controller.OpenConsult();
            if (GUILayout.Button("Close (Esc)"))
                m_Controller.CloseConsult();
            GUILayout.EndHorizontal();

            if (m_Controller.CurrentState == ConsultState.WaitingConsent)
            {
                if (GUILayout.Button("Grant Both Consents"))
                {
                    if (m_MicConsentToggle != null)
                        m_MicConsentToggle.isOn = true;
                    if (m_SendToPcConsentToggle != null)
                        m_SendToPcConsentToggle.isOn = true;
                    m_Controller.GrantConsent(mic: true, sendToPc: true);
                }
            }

            GUILayout.EndArea();
        }
#endif
    }
}
