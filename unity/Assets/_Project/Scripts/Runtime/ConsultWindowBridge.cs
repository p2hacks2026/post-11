using System.Collections;
using Inspire.Consult;
using Inspire.Consult.Core;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;
using Inspire.Consult.UI;
using TMPro;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR
{
    /// <summary>
    /// チームの FloatingWindow / VoiceInput と、相談パッケージ（ConsultController / MonologueListenController）をつなぐコンポーネント。
    /// ・相談開始時の VoiceInput 停止と相談中の開始抑止、および独り言聞き取りとのマイク排他
    /// ・起動時に 1 回だけ出す同意（独り言の記録と相談の両方。ディスク非保存）と、同意後の独り言の常時記録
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

            public override bool Equals(object obj)
            {
                return obj is VoiceInputAdapter other && ReferenceEquals(m_Voice, other.m_Voice);
            }

            public override int GetHashCode()
            {
                return m_Voice != null ? m_Voice.GetHashCode() : 0;
            }
        }

        sealed class MonologueListenAdapter : IMonologueListenControl
        {
            readonly MonologueListenController m_Listener;

            public MonologueListenAdapter(MonologueListenController listener)
            {
                m_Listener = listener;
            }

            public void SetPausedByConsult(bool paused)
            {
                if (m_Listener != null)
                {
                    m_Listener.SetExternalMicBusy(
                        MonologueListenSession.ConsultMicHolderKey,
                        paused,
                        preserveExternalRecording: false);
                }
            }

            public void SetPausedByVoiceInput(bool paused)
            {
                if (m_Listener != null)
                {
                    // VoiceInput.Listen() は Microphone.Start 直後に stateChanged を出すため、
                    // 一時停止時はハードウェアの Microphone.End を呼ばずに録音を引き渡す。
                    m_Listener.SetExternalMicBusy(
                        MonologueListenSession.VoiceInputMicHolderKey,
                        paused,
                        preserveExternalRecording: paused);
                }
            }
        }

        [Header("参照")]
        [SerializeField] ConsultController m_Controller;
        [SerializeField] MonologueListenController m_MonologueListener;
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
        // TitleBar 左側：「相談」（x=24..124）と DebugToggleButton（x=402..534）の間に状態表示を収める
        const float k_TitleRightMarginWithStatusPx = 624f;
        const float k_MonologueStatusLeftOffsetPx = 132f;
        const float k_MonologueStatusWidthPx = 262f;
        const float k_MonologueStatusHeightPx = 48f;
        const float k_RecordingDotSizePx = 18f;
        const float k_RecordingDotTextIndentPx = 26f;
        const int k_CircleTextureSizePx = 32;

        // IdleArea（700x340px）内で「相談する」と「独り言を記録」を左右に並べて重なりを防ぐ
        const float k_IdleButtonWidthPx = 320f;
        const float k_IdleButtonHeightPx = 104f;
        const float k_IdleButtonCenterOffsetXPx = 174f;
        const float k_IdleButtonAnchorY = 0.40f;
        const float k_IdleHintAnchorMinY = 0.66f;
        const float k_IdleHintAnchorMaxY = 0.96f;

        // 同意パネル内のボタン配置（Content 700x340px 内）
        const float k_ConsentPromptButtonWidthPx = 240f;
        const float k_ConsentPromptButtonHeightPx = 84f;
        const float k_ConsentPromptButtonOffsetXPx = 140f;
        const float k_ConsentPromptButtonAnchorY = 0.22f;

        const string k_MonologueStartLabel = "記録を始める";
        const string k_MonologueResumeLabel = "記録を再開する";
        const string k_MonologueStopLabel = "記録を止める";
        const string k_MonologueRecordingText = "記録中";
        const string k_MonologueConnectingText = "接続中…";
        const string k_MonologueConnectionFailedText = "PC に接続できません";
        const string k_MonologueMicUnavailableText = "マイクを使えません";
        const string k_MonologueStoppedWithCodeFormat = "記録を止めました（{0}）";
        const float k_MonologueStopErrorDisplaySeconds = 5f;
        const string k_ConsentPromptMessage =
            "マイクを使い、話した声をこのPCへ送って文字にします（独り言の記録と相談）。\n周りの人の声も入ることがあります。";
        const string k_ConsentPromptAcceptLabel = "同意する";
        const string k_ConsentPromptDeclineLabel = "同意しない";

        static readonly Color k_DebugAreaBackgroundColor = new Color(0.05f, 0.07f, 0.11f, 0.92f);
        static readonly Color k_DebugTextColor = new Color(0.84f, 0.90f, 0.98f, 1f);
        static readonly Color k_DebugButtonNormal = new Color(0.18f, 0.48f, 0.72f, 1f);
        static readonly Color k_DebugButtonHighlighted = new Color(0.28f, 0.58f, 0.84f, 1f);
        static readonly Color k_DebugButtonPressed = new Color(0.12f, 0.36f, 0.56f, 1f);

        static readonly Color k_MonologueStartNormal = new Color(0.16f, 0.46f, 0.46f, 1f);
        static readonly Color k_MonologueStartHighlighted = new Color(0.24f, 0.58f, 0.58f, 1f);
        static readonly Color k_MonologueStartPressed = new Color(0.11f, 0.34f, 0.34f, 1f);
        static readonly Color k_MonologueStopNormal = new Color(0.68f, 0.20f, 0.22f, 1f);
        static readonly Color k_MonologueStopHighlighted = new Color(0.82f, 0.30f, 0.32f, 1f);
        static readonly Color k_MonologueStopPressed = new Color(0.50f, 0.14f, 0.16f, 1f);

        static readonly Color k_ConsentPromptBgColor = new Color(0.10f, 0.12f, 0.17f, 0.98f);
        static readonly Color k_ConsentPromptAcceptNormal = new Color(0.11f, 0.49f, 0.41f, 1f);
        static readonly Color k_ConsentPromptAcceptHighlighted = new Color(0.16f, 0.62f, 0.52f, 1f);
        static readonly Color k_ConsentPromptAcceptPressed = new Color(0.08f, 0.36f, 0.30f, 1f);
        static readonly Color k_ConsentPromptDeclineNormal = new Color(0.32f, 0.36f, 0.44f, 1f);
        static readonly Color k_ConsentPromptDeclineHighlighted = new Color(0.45f, 0.50f, 0.60f, 1f);
        static readonly Color k_ConsentPromptDeclinePressed = new Color(0.22f, 0.25f, 0.32f, 1f);

        static readonly Color k_RecordingDotColor = new Color(0.94f, 0.23f, 0.23f, 1f);
        static readonly Color k_RecordingTextColor = Color.white;
        static readonly Color k_ConnectionErrorTextColor = new Color(1f, 0.76f, 0.42f, 1f);
        static readonly Color k_ConnectingTextColor = new Color(0.74f, 0.85f, 0.98f, 1f);

        readonly ConsultConsentGate m_ConsentGate = new ConsultConsentGate();
        ConsultMicArbiter m_Arbiter;
        IVoiceInputControl m_CustomVoiceControl;
        bool m_UserMovedWindow;
        bool m_DebugUiBuilt;
        bool m_MonologueUiBuilt;
        bool m_HasConsent;
        bool m_IsConsentPromptVisible;
        bool m_StartupConsentPromptShown;
        bool m_HasStarted;
        bool m_HasHandledCurrentStopError;
        string m_MonologueStopErrorNoticeCode;
        float m_MonologueStopErrorNoticeUntilUnscaledTime;

        Button m_MonologueToggleButton;
        TMP_Text m_MonologueToggleLabel;
        GameObject m_MonologueStatusArea;
        Image m_MonologueRecordingDot;
        TMP_Text m_MonologueStatusText;
        GameObject m_ConsentPromptPanel;
        Button m_ConsentPromptAcceptButton;
        Button m_ConsentPromptDeclineButton;
        Texture2D m_CircleTexture;
        Sprite m_CircleSprite;

        public ConsultController controller => m_Controller;
        public MonologueListenController monologueListener => m_MonologueListener;
        public ConsultConsentGate consentGate => m_ConsentGate;
        public bool isBlockingVoiceInput => m_Arbiter != null && m_Arbiter.isBlockingVoiceInput;
        public bool enableDebugPanel => m_EnableDebugPanel;
        public bool isConsentPromptVisible => m_IsConsentPromptVisible;
        public bool hasConsent => m_HasConsent;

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
            m_CustomVoiceControl = customControl;
            var voiceControl = ResolveVoiceControl();
            var monologueControl = ResolveMonologueControl();
            m_Arbiter = m_Arbiter != null
                ? m_Arbiter.TransferTo(voiceControl, monologueControl)
                : new ConsultMicArbiter(voiceControl, monologueControl);

            if (m_Controller != null)
                m_Arbiter.HandleConsultStateChanged(m_Controller.CurrentState);
            SyncVoiceInputListeningState();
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

        /// <summary>
        /// 丸いメニューの「相談」から呼ぶ。窓が隠れていれば（割れたあと）正面へ出し直し、
        /// 「相談する」ボタンと同じく ConsultController.OpenConsult で相談を始める（同意がなければ同意の画面になる）。
        /// </summary>
        public void ShowAndOpenConsult()
        {
            // 相談中に隠れているのはキャラクターで相談を見せている間なので、出し直さない。
            var isIdle = m_Controller == null || m_Controller.CurrentState == ConsultState.Idle;

            // RecallableWindow は隠すときに Canvas を無効にするので、それで隠れているかを見る。
            var recallable = GetComponentInParent<FistGrab.RecallableWindow>();
            var canvas = GetComponentInChildren<Canvas>(true);
            if (isIdle && recallable != null && canvas != null && !canvas.enabled)
                recallable.ShowInFront();

            if (m_Controller != null && isIdle)
                m_Controller.OpenConsult();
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

            EnsureMonologueListener();
            DisableDebugInputInReleaseBuild();

            m_Arbiter = new ConsultMicArbiter(ResolveVoiceControl(), ResolveMonologueControl());
            ResetConsentUi();
            ApplyDebugConfiguration();
            EnsureMonologueUi();
            RefreshMonologueUi();
        }

        void OnEnable()
        {
            if (m_Controller != null)
                m_Controller.OnViewModelChanged += HandleViewModelChanged;
            if (m_MonologueListener != null)
                m_MonologueListener.OnSnapshotChanged += HandleMonologueSnapshotChanged;
            if (m_VoiceInput != null)
                m_VoiceInput.stateChanged += HandleVoiceInputStateChanged;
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

            SyncVoiceInputListeningState();
            RefreshMonologueUi();
        }

        void OnDisable()
        {
            if (m_Controller != null)
            {
                m_Controller.OnViewModelChanged -= HandleViewModelChanged;
                if (m_Controller.CurrentState != ConsultState.Idle)
                    m_Controller.CloseConsult();
            }

            if (m_MonologueListener != null)
            {
                m_MonologueListener.OnSnapshotChanged -= HandleMonologueSnapshotChanged;
                m_MonologueListener.StopListening();
            }

            if (m_VoiceInput != null)
                m_VoiceInput.stateChanged -= HandleVoiceInputStateChanged;

            if (m_MicConsentToggle != null)
                m_MicConsentToggle.onValueChanged.RemoveListener(HandleMicToggleChanged);
            if (m_SendToPcConsentToggle != null)
                m_SendToPcConsentToggle.onValueChanged.RemoveListener(HandleSendToPcToggleChanged);
            if (m_Grab != null)
                m_Grab.selectEntered.RemoveListener(HandleWindowGrabbed);

            m_ConsentGate.canProceedChanged -= HandleCanProceedChanged;
            SetConsentPromptVisible(false);
            ClearMonologueStopErrorNotice();
            m_HasHandledCurrentStopError = false;
            m_Arbiter?.ReleaseBlock();
        }

        void Update()
        {
            if (!string.IsNullOrEmpty(m_MonologueStopErrorNoticeCode) &&
                Time.unscaledTime >= m_MonologueStopErrorNoticeUntilUnscaledTime)
            {
                ClearMonologueStopErrorNotice();
                RefreshMonologueUi();
            }
        }

        void OnDestroy()
        {
            if (m_MonologueListener != null)
                m_MonologueListener.StopListening();
            if (m_MonologueToggleButton != null)
                m_MonologueToggleButton.onClick.RemoveListener(HandleMonologueToggleClicked);
            if (m_ConsentPromptAcceptButton != null)
                m_ConsentPromptAcceptButton.onClick.RemoveListener(AcceptConsent);
            if (m_ConsentPromptDeclineButton != null)
                m_ConsentPromptDeclineButton.onClick.RemoveListener(DeclineConsent);

            m_Arbiter?.Dispose();
            m_Arbiter = null;

            DestroyUnityObject(m_CircleSprite);
            m_CircleSprite = null;
            DestroyUnityObject(m_CircleTexture);
            m_CircleTexture = null;
        }

        IEnumerator Start()
        {
            m_HasStarted = true;
            TryShowStartupConsentPrompt();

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

        IMonologueListenControl ResolveMonologueControl()
        {
            return m_MonologueListener != null ? new MonologueListenAdapter(m_MonologueListener) : null;
        }

        void EnsureMonologueListener()
        {
            if (m_MonologueListener == null)
                m_MonologueListener = GetComponent<MonologueListenController>();
            if (m_MonologueListener == null)
                m_MonologueListener = gameObject.AddComponent<MonologueListenController>();

            if (m_Controller != null)
                m_MonologueListener.SetListenUrl(PcGatewayListenClient.DeriveListenUrl(m_Controller.GatewayUrl));
        }

        void SyncVoiceInputListeningState()
        {
            var voiceControl = ResolveVoiceControl();
            var isVoiceListening = voiceControl != null && voiceControl.IsListening;
            m_Arbiter?.HandleVoiceInputListeningChanged(isVoiceListening);
        }

        void HandleVoiceInputStateChanged()
        {
            SyncVoiceInputListeningState();
        }

        void HandleMonologueSnapshotChanged(MonologueListenSnapshot snapshot)
        {
            UpdateMonologueStopErrorNotice(snapshot);
            RefreshMonologueUi();
        }

        void UpdateMonologueStopErrorNotice(MonologueListenSnapshot snapshot)
        {
            if (snapshot.State != MonologueListenState.Stopped || snapshot.IsUserRecordingEnabled)
            {
                m_HasHandledCurrentStopError = false;
                ClearMonologueStopErrorNotice();
                return;
            }

            if (snapshot.IsMicrophoneUnavailable || !IsFatalMonologueStopError(snapshot.LastErrorCode))
            {
                m_HasHandledCurrentStopError = false;
                return;
            }

            if (!m_HasHandledCurrentStopError)
            {
                m_HasHandledCurrentStopError = true;
                m_MonologueStopErrorNoticeCode = snapshot.LastErrorCode;
                m_MonologueStopErrorNoticeUntilUnscaledTime = Time.unscaledTime + k_MonologueStopErrorDisplaySeconds;
            }
        }

        void ClearMonologueStopErrorNotice()
        {
            m_MonologueStopErrorNoticeCode = null;
            m_MonologueStopErrorNoticeUntilUnscaledTime = 0f;
        }

        static bool IsFatalMonologueStopError(string errorCode)
        {
            return string.Equals(errorCode, ConsultErrorCodes.ConsentRequired, System.StringComparison.Ordinal) ||
                   string.Equals(errorCode, ConsultErrorCodes.BadRequest, System.StringComparison.Ordinal);
        }

        /// <summary>起動後に 1 回だけ、独り言の記録と相談をまとめた同意を聞く。</summary>
        void TryShowStartupConsentPrompt()
        {
            if (m_StartupConsentPromptShown || m_HasConsent)
                return;

            if (m_Controller != null && m_Controller.CurrentState != ConsultState.Idle)
                return;

            m_StartupConsentPromptShown = true;
            SetConsentPromptVisible(true);
            RefreshMonologueUi();
        }

        void HandleMonologueToggleClicked()
        {
            if (m_MonologueListener == null)
                return;

            if (!m_HasConsent)
            {
                SetConsentPromptVisible(true);
                RefreshMonologueUi();
                return;
            }

            if (m_MonologueListener.IsUserRecordingEnabled)
            {
                m_MonologueListener.StopListening();
                Debug.Log("[KomariAR] 独り言の記録を止めました");
            }
            else
            {
                m_MonologueListener.StartListening();
                Debug.Log("[KomariAR] 独り言の記録を再開しました");
            }

            RefreshMonologueUi();
        }

        /// <summary>
        /// 同意パネルの「同意する」。相談の 2 項目と独り言の同意をまとめて満たし、独り言の記録を始める。
        /// 相談の同意待ちから来た場合は、状態機械がそのまま相談を始める。
        /// </summary>
        public void AcceptConsent()
        {
            m_HasConsent = true;
            SetConsentPromptVisible(false);

            m_ConsentGate.SetMicConsent(true);
            m_ConsentGate.SetSendToPcConsent(true);
            if (m_MonologueListener != null)
            {
                m_MonologueListener.GrantConsent();
                m_MonologueListener.StartListening();
            }

            Debug.Log("[KomariAR] 同意を受けました。独り言の記録を始めます");

            // 相談の同意待ちから来た場合はここで相談が始まる。独り言は相談の間だけ調停で一時停止され、閉じると再開する。
            if (m_Controller != null)
                m_Controller.GrantConsent(mic: true, sendToPc: true);

            RefreshMonologueUi();
        }

        /// <summary>同意パネルの「同意しない」。記録も相談もせず、相談の同意待ちなら待機へ戻す。</summary>
        public void DeclineConsent()
        {
            SetConsentPromptVisible(false);
            Debug.Log("[KomariAR] 同意されませんでした。記録と相談をしません");

            if (m_Controller != null && m_Controller.CurrentState == ConsultState.WaitingConsent)
                m_Controller.CloseConsult();

            RefreshMonologueUi();
        }

        void SetConsentPromptVisible(bool visible)
        {
            m_IsConsentPromptVisible = visible;
            if (m_ConsentPromptPanel != null)
                m_ConsentPromptPanel.SetActive(visible);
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

            // 相談の同意待ちでは、パッケージの 2 項目の欄ではなく共通の同意パネルを出す。
            var needsConsentPrompt = state == ConsultState.WaitingConsent && !m_HasConsent;
            if (needsConsentPrompt)
                SetConsentPromptVisible(true);
            else if (state != ConsultState.Idle && m_IsConsentPromptVisible)
                SetConsentPromptVisible(false);

            if (state == ConsultState.Idle && m_Controller != null && !m_Controller.HasFullConsent)
                ResetConsentUi();

            RefreshConsentUi(false);
            if (m_HasStarted && state == ConsultState.Idle)
                TryShowStartupConsentPrompt();
            RefreshMonologueUi();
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
            if (panelView != null && panelView.MainTextComponent != null && panelView.MainTextComponent.font != null)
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

        void EnsureMonologueUi()
        {
            if (m_MonologueUiBuilt)
                return;

            var idleArea = FindDescendantByName(transform, "IdleArea") as RectTransform;
            if (idleArea == null)
                return;

            var panelView = GetComponent<ConsultPanelView>();
            var font = ResolveUiFont(panelView);
            var roundedSprite = ResolveRoundedSprite();
            var uiLayer = idleArea.gameObject.layer;

            AdjustIdleAreaForMonologueButton(idleArea);
            (m_MonologueToggleButton, m_MonologueToggleLabel) = CreateMonologueToggleButton(
                idleArea,
                roundedSprite,
                font,
                uiLayer);
            m_MonologueToggleButton.onClick.AddListener(HandleMonologueToggleClicked);

            var titleBar = FindDescendantByName(transform, "TitleBar") as RectTransform;
            var statusParent = titleBar != null ? titleBar : idleArea.parent as RectTransform;
            if (statusParent != null)
            {
                if (titleBar != null)
                    ShrinkTitleRightMarginForStatusArea(titleBar);

                (m_MonologueStatusArea, m_MonologueRecordingDot, m_MonologueStatusText) = CreateMonologueStatusArea(
                    statusParent,
                    isInTitleBar: titleBar != null,
                    font,
                    uiLayer);
            }

            var contentParent = idleArea.parent as RectTransform;
            if (contentParent != null)
            {
                (m_ConsentPromptPanel, m_ConsentPromptAcceptButton, m_ConsentPromptDeclineButton) =
                    CreateConsentPromptPanel(contentParent, roundedSprite, font, uiLayer);
                m_ConsentPromptAcceptButton.onClick.AddListener(AcceptConsent);
                m_ConsentPromptDeclineButton.onClick.AddListener(DeclineConsent);
            }

            m_MonologueUiBuilt = true;
        }

        static void AdjustIdleAreaForMonologueButton(RectTransform idleArea)
        {
            var openButton = FindDescendantByName(idleArea, "OpenConsultButton") as RectTransform;
            if (openButton != null)
            {
                openButton.anchorMin = new Vector2(0.5f, k_IdleButtonAnchorY);
                openButton.anchorMax = new Vector2(0.5f, k_IdleButtonAnchorY);
                openButton.pivot = new Vector2(0.5f, 0.5f);
                openButton.sizeDelta = new Vector2(k_IdleButtonWidthPx, k_IdleButtonHeightPx);
                openButton.anchoredPosition = new Vector2(-k_IdleButtonCenterOffsetXPx, 0f);
            }

            var hintText = FindDescendantByName(idleArea, "HintText") as RectTransform;
            if (hintText != null)
            {
                hintText.anchorMin = new Vector2(0f, k_IdleHintAnchorMinY);
                hintText.anchorMax = new Vector2(1f, k_IdleHintAnchorMaxY);
            }
        }

        static void ShrinkTitleRightMarginForStatusArea(RectTransform titleBar)
        {
            var titleTransform = FindDescendantByName(titleBar, "Title") as RectTransform;
            if (titleTransform != null && titleTransform.offsetMax.x > -k_TitleRightMarginWithStatusPx)
                titleTransform.offsetMax = new Vector2(-k_TitleRightMarginWithStatusPx, titleTransform.offsetMax.y);
        }

        static (Button button, TMP_Text label) CreateMonologueToggleButton(
            RectTransform idleArea,
            Sprite roundedSprite,
            TMP_FontAsset font,
            int uiLayer)
        {
            var (button, label) = CreateStyledButton(
                "MonologueToggleButton",
                idleArea,
                roundedSprite,
                k_MonologueStartLabel,
                fontSize: 28f,
                minFontSize: 20f,
                k_MonologueStartNormal,
                k_MonologueStartHighlighted,
                k_MonologueStartPressed,
                font,
                uiLayer);

            var buttonRect = (RectTransform)button.transform;
            buttonRect.anchorMin = new Vector2(0.5f, k_IdleButtonAnchorY);
            buttonRect.anchorMax = new Vector2(0.5f, k_IdleButtonAnchorY);
            buttonRect.pivot = new Vector2(0.5f, 0.5f);
            buttonRect.sizeDelta = new Vector2(k_IdleButtonWidthPx, k_IdleButtonHeightPx);
            buttonRect.anchoredPosition = new Vector2(k_IdleButtonCenterOffsetXPx, 0f);
            return (button, label);
        }

        (GameObject statusArea, Image recordingDot, TMP_Text statusText) CreateMonologueStatusArea(
            RectTransform parentRect,
            bool isInTitleBar,
            TMP_FontAsset font,
            int uiLayer)
        {
            var statusGo = new GameObject("MonologueStatusArea", typeof(RectTransform));
            statusGo.layer = uiLayer;
            statusGo.transform.SetParent(parentRect, false);

            var statusRect = (RectTransform)statusGo.transform;
            if (isInTitleBar)
            {
                statusRect.anchorMin = new Vector2(0f, 0.5f);
                statusRect.anchorMax = new Vector2(0f, 0.5f);
                statusRect.pivot = new Vector2(0f, 0.5f);
                statusRect.sizeDelta = new Vector2(k_MonologueStatusWidthPx, k_MonologueStatusHeightPx);
                statusRect.anchoredPosition = new Vector2(k_MonologueStatusLeftOffsetPx, 0f);
            }
            else
            {
                statusRect.anchorMin = new Vector2(0f, 1f);
                statusRect.anchorMax = new Vector2(0f, 1f);
                statusRect.pivot = new Vector2(0f, 1f);
                statusRect.sizeDelta = new Vector2(k_MonologueStatusWidthPx, k_MonologueStatusHeightPx);
                statusRect.anchoredPosition = new Vector2(8f, -4f);
            }

            var dotGo = new GameObject("RecordingDot", typeof(RectTransform));
            dotGo.layer = uiLayer;
            dotGo.transform.SetParent(statusRect, false);
            var dotRect = (RectTransform)dotGo.transform;
            dotRect.anchorMin = new Vector2(0f, 0.5f);
            dotRect.anchorMax = new Vector2(0f, 0.5f);
            dotRect.pivot = new Vector2(0f, 0.5f);
            dotRect.sizeDelta = new Vector2(k_RecordingDotSizePx, k_RecordingDotSizePx);
            dotRect.anchoredPosition = Vector2.zero;

            var dotImage = dotGo.AddComponent<Image>();
            dotImage.sprite = EnsureCircleSprite();
            dotImage.color = k_RecordingDotColor;
            dotImage.raycastTarget = false;

            var textGo = new GameObject("MonologueStatusText", typeof(RectTransform));
            textGo.layer = uiLayer;
            textGo.transform.SetParent(statusRect, false);
            var textRect = (RectTransform)textGo.transform;
            textRect.anchorMin = Vector2.zero;
            textRect.anchorMax = Vector2.one;
            textRect.pivot = new Vector2(0.5f, 0.5f);
            textRect.offsetMin = new Vector2(k_RecordingDotTextIndentPx, 0f);
            textRect.offsetMax = Vector2.zero;

            var statusText = textGo.AddComponent<TextMeshProUGUI>();
            statusText.text = string.Empty;
            statusText.fontSize = 20f;
            statusText.enableAutoSizing = true;
            statusText.fontSizeMin = 11f;
            statusText.fontSizeMax = 20f;
            statusText.fontStyle = FontStyles.Bold;
            statusText.alignment = TextAlignmentOptions.MidlineLeft;
            statusText.color = k_RecordingTextColor;
            statusText.textWrappingMode = TextWrappingModes.NoWrap;
            statusText.overflowMode = TextOverflowModes.Ellipsis;
            statusText.raycastTarget = false;
            if (font != null)
                statusText.font = font;

            statusGo.SetActive(false);
            return (statusGo, dotImage, statusText);
        }

        static (GameObject panel, Button acceptButton, Button declineButton) CreateConsentPromptPanel(
            RectTransform contentParent,
            Sprite roundedSprite,
            TMP_FontAsset font,
            int uiLayer)
        {
            var panelGo = new GameObject("ConsentPromptPanel", typeof(RectTransform));
            panelGo.layer = uiLayer;
            panelGo.transform.SetParent(contentParent, false);
            panelGo.transform.SetAsLastSibling();

            var panelRect = (RectTransform)panelGo.transform;
            panelRect.anchorMin = Vector2.zero;
            panelRect.anchorMax = Vector2.one;
            panelRect.pivot = new Vector2(0.5f, 0.5f);
            panelRect.offsetMin = Vector2.zero;
            panelRect.offsetMax = Vector2.zero;

            var backgroundImage = panelGo.AddComponent<Image>();
            backgroundImage.sprite = roundedSprite;
            backgroundImage.type = roundedSprite != null ? Image.Type.Sliced : Image.Type.Simple;
            backgroundImage.color = k_ConsentPromptBgColor;
            backgroundImage.raycastTarget = true;

            var messageGo = new GameObject("Message", typeof(RectTransform));
            messageGo.layer = uiLayer;
            messageGo.transform.SetParent(panelRect, false);
            var messageRect = (RectTransform)messageGo.transform;
            messageRect.anchorMin = new Vector2(0f, 0.42f);
            messageRect.anchorMax = new Vector2(1f, 0.94f);
            messageRect.pivot = new Vector2(0.5f, 0.5f);
            messageRect.offsetMin = new Vector2(20f, 8f);
            messageRect.offsetMax = new Vector2(-20f, -8f);

            var messageText = messageGo.AddComponent<TextMeshProUGUI>();
            messageText.text = k_ConsentPromptMessage;
            messageText.fontSize = 25f;
            messageText.enableAutoSizing = true;
            messageText.fontSizeMin = 18f;
            messageText.fontSizeMax = 25f;
            messageText.alignment = TextAlignmentOptions.MidlineLeft;
            messageText.color = Color.white;
            messageText.textWrappingMode = TextWrappingModes.Normal;
            messageText.overflowMode = TextOverflowModes.Ellipsis;
            messageText.raycastTarget = false;
            if (font != null)
                messageText.font = font;

            var (declineButton, _) = CreateStyledButton(
                "ConsentPromptDeclineButton",
                panelRect,
                roundedSprite,
                k_ConsentPromptDeclineLabel,
                fontSize: 26f,
                minFontSize: 20f,
                k_ConsentPromptDeclineNormal,
                k_ConsentPromptDeclineHighlighted,
                k_ConsentPromptDeclinePressed,
                font,
                uiLayer);
            var declineRect = (RectTransform)declineButton.transform;
            declineRect.anchorMin = new Vector2(0.5f, k_ConsentPromptButtonAnchorY);
            declineRect.anchorMax = new Vector2(0.5f, k_ConsentPromptButtonAnchorY);
            declineRect.pivot = new Vector2(0.5f, 0.5f);
            declineRect.sizeDelta = new Vector2(k_ConsentPromptButtonWidthPx, k_ConsentPromptButtonHeightPx);
            declineRect.anchoredPosition = new Vector2(-k_ConsentPromptButtonOffsetXPx, 0f);

            var (acceptButton, _) = CreateStyledButton(
                "ConsentPromptAcceptButton",
                panelRect,
                roundedSprite,
                k_ConsentPromptAcceptLabel,
                fontSize: 26f,
                minFontSize: 20f,
                k_ConsentPromptAcceptNormal,
                k_ConsentPromptAcceptHighlighted,
                k_ConsentPromptAcceptPressed,
                font,
                uiLayer);
            var acceptRect = (RectTransform)acceptButton.transform;
            acceptRect.anchorMin = new Vector2(0.5f, k_ConsentPromptButtonAnchorY);
            acceptRect.anchorMax = new Vector2(0.5f, k_ConsentPromptButtonAnchorY);
            acceptRect.pivot = new Vector2(0.5f, 0.5f);
            acceptRect.sizeDelta = new Vector2(k_ConsentPromptButtonWidthPx, k_ConsentPromptButtonHeightPx);
            acceptRect.anchoredPosition = new Vector2(k_ConsentPromptButtonOffsetXPx, 0f);

            panelGo.SetActive(false);
            return (panelGo, acceptButton, declineButton);
        }

        static (Button button, TMP_Text label) CreateStyledButton(
            string name,
            RectTransform parentRect,
            Sprite roundedSprite,
            string text,
            float fontSize,
            float minFontSize,
            Color normal,
            Color highlighted,
            Color pressed,
            TMP_FontAsset font,
            int uiLayer)
        {
            var buttonGo = new GameObject(name, typeof(RectTransform));
            buttonGo.layer = uiLayer;
            buttonGo.transform.SetParent(parentRect, false);

            var image = buttonGo.AddComponent<Image>();
            image.sprite = roundedSprite;
            image.type = roundedSprite != null ? Image.Type.Sliced : Image.Type.Simple;
            image.color = Color.white;
            image.raycastTarget = true;

            var button = buttonGo.AddComponent<Button>();
            button.targetGraphic = image;
            button.transition = Selectable.Transition.ColorTint;
            ApplyButtonColors(button, normal, highlighted, pressed);

            var navigation = button.navigation;
            navigation.mode = Navigation.Mode.None;
            button.navigation = navigation;

            var labelGo = new GameObject("Label", typeof(RectTransform));
            labelGo.layer = uiLayer;
            labelGo.transform.SetParent(buttonGo.transform, false);

            var labelRect = (RectTransform)labelGo.transform;
            labelRect.anchorMin = Vector2.zero;
            labelRect.anchorMax = Vector2.one;
            labelRect.pivot = new Vector2(0.5f, 0.5f);
            labelRect.offsetMin = new Vector2(10f, 0f);
            labelRect.offsetMax = new Vector2(-10f, 0f);

            var label = labelGo.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.enableAutoSizing = true;
            label.fontSizeMin = minFontSize;
            label.fontSizeMax = fontSize;
            label.alignment = TextAlignmentOptions.Center;
            label.color = Color.white;
            label.fontStyle = FontStyles.Bold;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            label.raycastTarget = false;
            if (font != null)
                label.font = font;

            return (button, label);
        }

        static void ApplyButtonColors(Button button, Color normal, Color highlighted, Color pressed)
        {
            if (button == null)
                return;

            var colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = highlighted;
            colors.pressedColor = pressed;
            colors.selectedColor = normal;
            colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.35f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.05f;
            button.colors = colors;
        }

        void RefreshMonologueUi()
        {
            var snapshot = m_MonologueListener != null
                ? m_MonologueListener.CurrentSnapshot
                : new MonologueListenSnapshot(MonologueListenState.Stopped, false, false, false, false, 0, 0, null, string.Empty);

            UpdateMonologueToggleButton(snapshot);
            UpdateMonologueStatusIndicator(snapshot);
        }

        void UpdateMonologueToggleButton(MonologueListenSnapshot snapshot)
        {
            if (m_MonologueToggleButton == null)
                return;

            // 同意パネルを出している間は切り替えボタンを隠し、同意の判断に集中させる。
            m_MonologueToggleButton.gameObject.SetActive(!m_IsConsentPromptVisible);

            var isRecordingActive = snapshot.IsUserRecordingEnabled;
            if (m_MonologueToggleLabel != null)
                m_MonologueToggleLabel.text = ResolveMonologueToggleLabel(isRecordingActive);

            if (isRecordingActive)
                ApplyButtonColors(m_MonologueToggleButton, k_MonologueStopNormal, k_MonologueStopHighlighted, k_MonologueStopPressed);
            else
                ApplyButtonColors(m_MonologueToggleButton, k_MonologueStartNormal, k_MonologueStartHighlighted, k_MonologueStartPressed);
        }

        string ResolveMonologueToggleLabel(bool isRecordingActive)
        {
            if (isRecordingActive)
                return k_MonologueStopLabel;
            return m_HasConsent ? k_MonologueResumeLabel : k_MonologueStartLabel;
        }

        void UpdateMonologueStatusIndicator(MonologueListenSnapshot snapshot)
        {
            if (m_MonologueStatusArea == null || m_MonologueStatusText == null)
                return;

            var showRecording = snapshot.State == MonologueListenState.Recording && snapshot.HasAudio;
            var isAwaitingFirstAudio = snapshot.State == MonologueListenState.Recording && !snapshot.HasAudio;
            var showConnectionError = !showRecording && snapshot.IsUserRecordingEnabled && !snapshot.IsPausedForExternalMic && snapshot.IsConnectionError;
            var showConnecting = !showRecording && !showConnectionError &&
                (snapshot.State == MonologueListenState.Connecting || isAwaitingFirstAudio);
            var showMicError = !showRecording && !showConnectionError && !showConnecting && snapshot.IsMicrophoneUnavailable;
            var showStopError = !showRecording && !showConnectionError && !showConnecting && !showMicError &&
                !string.IsNullOrEmpty(m_MonologueStopErrorNoticeCode);

            var visible = showRecording || showConnectionError || showConnecting || showMicError || showStopError;
            m_MonologueStatusArea.SetActive(visible);
            if (!visible)
                return;

            if (m_MonologueRecordingDot != null)
                m_MonologueRecordingDot.gameObject.SetActive(showRecording);

            var textRect = m_MonologueStatusText.rectTransform;
            textRect.offsetMin = new Vector2(showRecording ? k_RecordingDotTextIndentPx : 0f, 0f);

            if (showRecording)
            {
                m_MonologueStatusText.text = k_MonologueRecordingText;
                m_MonologueStatusText.color = k_RecordingTextColor;
            }
            else if (showConnectionError)
            {
                m_MonologueStatusText.text = k_MonologueConnectionFailedText;
                m_MonologueStatusText.color = k_ConnectionErrorTextColor;
            }
            else if (showConnecting)
            {
                m_MonologueStatusText.text = k_MonologueConnectingText;
                m_MonologueStatusText.color = k_ConnectingTextColor;
            }
            else if (showMicError)
            {
                m_MonologueStatusText.text = k_MonologueMicUnavailableText;
                m_MonologueStatusText.color = k_ConnectionErrorTextColor;
            }
            else
            {
                m_MonologueStatusText.text = string.Format(k_MonologueStoppedWithCodeFormat, m_MonologueStopErrorNoticeCode);
                m_MonologueStatusText.color = k_ConnectionErrorTextColor;
            }
        }

        Sprite EnsureCircleSprite()
        {
            if (m_CircleSprite != null)
                return m_CircleSprite;

            var texture = new Texture2D(k_CircleTextureSizePx, k_CircleTextureSizePx, TextureFormat.RGBA32, mipChain: false);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;

            var center = (k_CircleTextureSizePx - 1) * 0.5f;
            var radius = k_CircleTextureSizePx * 0.5f - 1.5f;
            var pixels = new Color32[k_CircleTextureSizePx * k_CircleTextureSizePx];

            for (var y = 0; y < k_CircleTextureSizePx; y++)
            {
                for (var x = 0; x < k_CircleTextureSizePx; x++)
                {
                    var deltaX = x - center;
                    var deltaY = y - center;
                    var distanceFromCenter = Mathf.Sqrt(deltaX * deltaX + deltaY * deltaY);
                    var alpha = Mathf.Clamp01(radius - distanceFromCenter + 0.5f);
                    pixels[y * k_CircleTextureSizePx + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(alpha * 255f));
                }
            }

            texture.SetPixels32(pixels);
            texture.Apply();

            m_CircleTexture = texture;
            m_CircleSprite = Sprite.Create(
                texture,
                new Rect(0f, 0f, k_CircleTextureSizePx, k_CircleTextureSizePx),
                new Vector2(0.5f, 0.5f),
                pixelsPerUnit: 100f);
            return m_CircleSprite;
        }

        static void DestroyUnityObject(Object target)
        {
            if (target == null)
                return;

            if (Application.isPlaying)
                Destroy(target);
            else
                DestroyImmediate(target);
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
            GUILayout.BeginArea(new Rect(padding, padding, width, 280f), "Consult Editor Debug", GUI.skin.window);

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
            if (m_MonologueListener != null)
            {
                GUILayout.Label($"Monologue: {m_MonologueListener.CurrentState} (Pending: {m_MonologueListener.PendingCount})");
                var monologueActionLabel = m_MonologueListener.IsUserRecordingEnabled
                    ? "Stop Monologue"
                    : "Start Monologue";
                if (GUILayout.Button(monologueActionLabel))
                    HandleMonologueToggleClicked();
            }

            GUILayout.BeginHorizontal();
            if (GUILayout.Button("Open (Space)"))
                m_Controller.OpenConsult();
            if (GUILayout.Button("Close (Esc)"))
                m_Controller.CloseConsult();
            GUILayout.EndHorizontal();

            if (m_Controller.CurrentState == ConsultState.WaitingConsent)
            {
                if (GUILayout.Button("Accept Consent"))
                    AcceptConsent();
            }

            GUILayout.EndArea();
        }
#endif
    }
}
