using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.Settings
{
    /// <summary>
    /// 設定画面の「コンテキスト」タブ。
    /// PC ゲートウェイの /v1/context と同期し、作業コンテキスト 5 項目の閲覧・音声編集・保存・手動整理を行う。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ContextSettingsPage : MonoBehaviour, ISettingsPage
    {
        enum SectionKind
        {
            None,
            Purpose,
            Discussion,
            CurrentIssue,
            Ideas,
            OpenIssues,
        }

        enum VoiceActionKind
        {
            None,
            ReplacePurpose,
            AppendPurpose,
            ReplaceDiscussion,
            AppendDiscussion,
            ReplaceCurrentIssue,
            AppendCurrentIssue,
            AddIdea,
            AddOpenIssue,
        }

        sealed class TextSectionView
        {
            public SectionKind Kind;
            public TMP_Text CounterLabel;
            public Button EditButton;
            public TMP_Text EditButtonLabel;
            public TMP_Text ValueLabel;
            public GameObject EditPanel;
            public Button ReplaceButton;
            public TMP_Text ReplaceLabel;
            public Image ReplaceImage;
            public Button AppendButton;
            public TMP_Text AppendLabel;
            public Image AppendImage;
            public TMP_Text ReasonLabel;
        }

        sealed class ListItemRowView
        {
            public GameObject Root;
            public TMP_Text TextLabel;
            public Button DeleteButton;
        }

        sealed class ListSectionView
        {
            public SectionKind Kind;
            public TMP_Text CounterLabel;
            public Button EditButton;
            public TMP_Text EditButtonLabel;
            public TMP_Text EmptyLabel;
            public RectTransform RowsParent;
            public readonly List<ListItemRowView> Rows = new List<ListItemRowView>();
            public GameObject EditPanel;
            public Button AddButton;
            public TMP_Text AddLabel;
            public Image AddImage;
            public TMP_Text ReasonLabel;
        }

        const string k_EmptyPlaceholder = "（まだありません）";
        const string k_ConflictNotice = "PC で整理が入りました。最新の内容を表示します";
        const float k_DefaultNoticeDurationSeconds = 6f;
        const float k_ConflictNoticeDurationSeconds = 8f;

        static readonly Color k_CardBgColor = new Color(0.14f, 0.16f, 0.22f, 0.96f);
        static readonly Color k_TopBarBgColor = new Color(0.11f, 0.13f, 0.18f, 0.96f);
        static readonly Color k_NoticeBgColor = new Color(0.24f, 0.20f, 0.10f, 0.96f);
        static readonly Color k_NoticeInfoBgColor = new Color(0.12f, 0.24f, 0.30f, 0.96f);
        static readonly Color k_ScrollbarTrackColor = new Color(0.18f, 0.21f, 0.28f, 0.85f);
        static readonly Color k_ScrollbarHandleColor = new Color(0.46f, 0.54f, 0.68f, 0.95f);

        static readonly Color k_TextPrimaryColor = new Color(0.95f, 0.97f, 1f, 1f);
        static readonly Color k_TextMutedColor = new Color(0.62f, 0.68f, 0.78f, 0.78f);
        static readonly Color k_TextHeaderColor = new Color(0.76f, 0.88f, 1f, 1f);
        static readonly Color k_StatusNormalColor = new Color(0.84f, 0.92f, 1f, 1f);
        static readonly Color k_StatusWarningColor = new Color(1f, 0.78f, 0.42f, 1f);
        static readonly Color k_ReasonTextColor = new Color(1f, 0.78f, 0.46f, 1f);

        static readonly Color k_ButtonNormal = new Color(0.26f, 0.31f, 0.40f, 1f);
        static readonly Color k_ButtonHighlighted = new Color(0.36f, 0.44f, 0.56f, 1f);
        static readonly Color k_ButtonPressed = new Color(0.16f, 0.52f, 0.80f, 1f);

        static readonly Color k_PrimaryNormal = new Color(0.16f, 0.46f, 0.74f, 1f);
        static readonly Color k_PrimaryHighlighted = new Color(0.24f, 0.58f, 0.88f, 1f);
        static readonly Color k_PrimaryPressed = new Color(0.10f, 0.34f, 0.58f, 1f);

        static readonly Color k_SaveNormal = new Color(0.13f, 0.52f, 0.42f, 1f);
        static readonly Color k_SaveHighlighted = new Color(0.18f, 0.66f, 0.54f, 1f);
        static readonly Color k_SavePressed = new Color(0.09f, 0.38f, 0.30f, 1f);

        static readonly Color k_DeleteNormal = new Color(0.62f, 0.22f, 0.24f, 1f);
        static readonly Color k_DeleteHighlighted = new Color(0.78f, 0.30f, 0.32f, 1f);
        static readonly Color k_DeletePressed = new Color(0.46f, 0.14f, 0.16f, 1f);

        static readonly Color k_VoiceListeningTint = new Color(0.95f, 0.36f, 0.36f, 1f);
        static readonly Color k_VoiceRecognizingTint = new Color(0.95f, 0.76f, 0.32f, 1f);

        [Header("参照")]
        [SerializeField] ContextClient m_Client = null;
        [SerializeField] VoiceInput m_VoiceInput = null;
        [SerializeField] TMP_FontAsset m_Font = null;
        [SerializeField] Sprite m_RoundedSprite = null;

        bool m_IsBuilt;
        bool m_IsShown;
        bool m_IsEditing;
        bool m_HasDraftChanges;
        bool m_IsSaving;
        bool m_IsIntegratePending;
        int m_EditBaseRevision;
        int m_EditSessionToken;
        SectionKind m_ExpandedSection = SectionKind.None;
        VoiceActionKind m_ActiveVoiceAction = VoiceActionKind.None;

        ContextStateMessage m_LatestServerState;
        ContextDocument m_Draft;

        string m_NoticeMessage = string.Empty;
        bool m_NoticeIsWarning;
        float m_NoticeUntilUnscaledTime;

        int m_UiLayer;
        RectTransform m_PageRoot;
        RectTransform m_ContentRect;
        TMP_Text m_StatusLabel;
        Button m_IntegrateButton;
        TMP_Text m_IntegrateButtonLabel;
        GameObject m_NoticeBanner;
        Image m_NoticeBannerImage;
        TMP_Text m_NoticeLabel;
        GameObject m_BottomBar;
        Button m_SaveButton;
        TMP_Text m_SaveButtonLabel;
        Button m_RevertButton;

        TextSectionView m_PurposeView;
        TextSectionView m_DiscussionView;
        TextSectionView m_CurrentIssueView;
        ListSectionView m_IdeasView;
        ListSectionView m_OpenIssuesView;

        public string Title => "コンテキスト";
        public int Order => 10;

        public void Build(RectTransform parent)
        {
            if (m_IsBuilt || parent == null)
                return;

            m_UiLayer = parent.gameObject.layer;

            m_PageRoot = CreateUIObject("ContextSettingsRoot", parent);
            Stretch(m_PageRoot, 0f, 0f, 0f, 0f);
            var rootLayout = m_PageRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            rootLayout.padding = new RectOffset(12, 12, 10, 10);
            rootLayout.spacing = 10f;
            rootLayout.childControlWidth = true;
            rootLayout.childControlHeight = true;
            rootLayout.childForceExpandWidth = true;
            rootLayout.childForceExpandHeight = false;

            BuildTopBar(m_PageRoot);
            BuildNoticeBanner(m_PageRoot);
            BuildScrollArea(m_PageRoot);
            BuildBottomBar(m_PageRoot);

            m_IsBuilt = true;
            RefreshAllUi();
        }

        public void OnShown()
        {
            m_IsShown = true;
            ResolveDependencies();
            SubscribeEvents();

            if (m_Client != null)
                m_Client.Connect();

            RefreshAllUi();
        }

        public void OnHidden()
        {
            m_IsShown = false;
            CancelActiveVoiceIfOwned();
            UnsubscribeEvents();

            if (m_Client != null)
                m_Client.Disconnect();

            ExitEditMode();
            m_IsIntegratePending = false;
            ClearNotice();
            RefreshAllUi();
        }

        void Update()
        {
            if (!m_IsShown || string.IsNullOrEmpty(m_NoticeMessage))
                return;

            if (Time.unscaledTime >= m_NoticeUntilUnscaledTime)
            {
                ClearNotice();
                RefreshNoticeBanner();
            }
        }

        void OnDestroy()
        {
            CancelActiveVoiceIfOwned();
            UnsubscribeEvents();
        }

        void ResolveDependencies()
        {
            if (m_Client == null)
                m_Client = GetComponent<ContextClient>();
            if (m_Client == null)
                m_Client = FindFirstObjectByType<ContextClient>(FindObjectsInactive.Include);

            if (m_VoiceInput == null)
                m_VoiceInput = FindFirstObjectByType<VoiceInput>(FindObjectsInactive.Include);
        }

        void SubscribeEvents()
        {
            if (m_Client != null)
            {
                m_Client.ConnectionStateChanged -= HandleConnectionStateChanged;
                m_Client.StateReceived -= HandleStateReceived;
                m_Client.SavedReceived -= HandleSavedReceived;
                m_Client.ConflictReceived -= HandleConflictReceived;
                m_Client.IntegrationReceived -= HandleIntegrationReceived;
                m_Client.ErrorReceived -= HandleErrorReceived;

                m_Client.ConnectionStateChanged += HandleConnectionStateChanged;
                m_Client.StateReceived += HandleStateReceived;
                m_Client.SavedReceived += HandleSavedReceived;
                m_Client.ConflictReceived += HandleConflictReceived;
                m_Client.IntegrationReceived += HandleIntegrationReceived;
                m_Client.ErrorReceived += HandleErrorReceived;
            }

            if (m_VoiceInput != null)
            {
                m_VoiceInput.stateChanged -= HandleVoiceStateChanged;
                m_VoiceInput.stateChanged += HandleVoiceStateChanged;
            }
        }

        void UnsubscribeEvents()
        {
            if (m_Client != null)
            {
                m_Client.ConnectionStateChanged -= HandleConnectionStateChanged;
                m_Client.StateReceived -= HandleStateReceived;
                m_Client.SavedReceived -= HandleSavedReceived;
                m_Client.ConflictReceived -= HandleConflictReceived;
                m_Client.IntegrationReceived -= HandleIntegrationReceived;
                m_Client.ErrorReceived -= HandleErrorReceived;
            }

            if (m_VoiceInput != null)
                m_VoiceInput.stateChanged -= HandleVoiceStateChanged;
        }

        // ------------------------------------------------------------------
        // サーバー・音声イベント処理
        // ------------------------------------------------------------------

        void HandleConnectionStateChanged(ContextConnectionState state)
        {
            if (state != ContextConnectionState.Connected)
            {
                m_IsSaving = false;
                m_IsIntegratePending = false;
            }

            RefreshAllUi();
        }

        void HandleStateReceived(ContextStateMessage state)
        {
            m_LatestServerState = state;
            if (state != null && !state.Integrating)
                m_IsIntegratePending = false;

            // 編集中は下書きを保持し、状態行のみ更新する。非編集中は即座に最新内容へ更新する。
            RefreshAllUi();
        }

        void HandleSavedReceived(ContextSavedMessage saved)
        {
            m_IsSaving = false;
            if (m_LatestServerState != null && m_Draft != null)
            {
                m_LatestServerState = new ContextStateMessage(
                    saved.Revision,
                    m_Draft.Clone(),
                    m_LatestServerState.Integrating,
                    m_LatestServerState.Consulting,
                    m_LatestServerState.Listening,
                    m_LatestServerState.PendingCount,
                    m_LatestServerState.LastIntegration);
            }

            ExitEditMode();
            ShowNotice("保存しました", isWarning: false, k_DefaultNoticeDurationSeconds);
            RefreshAllUi();
        }

        void HandleConflictReceived(ContextConflictMessage conflict)
        {
            m_IsSaving = false;
            CancelActiveVoiceIfOwned();
            ExitEditMode();
            ShowNotice(k_ConflictNotice, isWarning: true, k_ConflictNoticeDurationSeconds);
            RefreshAllUi();
        }

        void HandleIntegrationReceived(ContextIntegrationMessage integration)
        {
            m_IsIntegratePending = false;
            var message = ContextMessages.FormatIntegrationResponse(integration.Status);
            if (!string.IsNullOrEmpty(message))
            {
                var isWarning = integration.Status != ContextMessages.IntegrationStarted;
                ShowNotice(message, isWarning, k_DefaultNoticeDurationSeconds);
            }

            RefreshAllUi();
        }

        void HandleErrorReceived(ContextErrorMessage error)
        {
            m_IsSaving = false;
            m_IsIntegratePending = false;
            var message = string.IsNullOrEmpty(error.Code)
                ? "操作に失敗しました"
                : $"操作に失敗しました（{error.Code}）";
            ShowNotice(message, isWarning: true, k_DefaultNoticeDurationSeconds);
            RefreshAllUi();
        }

        void HandleVoiceStateChanged()
        {
            if (m_VoiceInput != null && m_VoiceInput.state == VoiceInput.State.Idle)
                m_ActiveVoiceAction = VoiceActionKind.None;

            RefreshAllUi();
        }

        // ------------------------------------------------------------------
        // ユーザー操作
        // ------------------------------------------------------------------

        void HandleIntegrateClicked()
        {
            if (m_Client == null || !m_Client.IsConnected || m_IsIntegratePending)
                return;

            if (m_Client.SendIntegrate())
            {
                m_IsIntegratePending = true;
                RefreshTopBar();
            }
        }

        void HandleSectionEditToggleClicked(SectionKind kind)
        {
            if (m_ExpandedSection == kind)
            {
                CancelActiveVoiceIfOwned();
                if (!m_HasDraftChanges)
                    ExitEditMode();
                else
                    m_ExpandedSection = SectionKind.None;
                RefreshAllUi();
                return;
            }

            if (!m_IsEditing)
            {
                if (m_Client == null || !m_Client.IsConnected || m_LatestServerState == null)
                    return;

                m_IsEditing = true;
                m_HasDraftChanges = false;
                m_EditSessionToken++;
                m_EditBaseRevision = m_LatestServerState.Revision;
                m_Draft = m_LatestServerState.Context != null
                    ? m_LatestServerState.Context.Clone()
                    : new ContextDocument();
            }

            CancelActiveVoiceIfOwned();
            m_ExpandedSection = kind;
            RefreshAllUi();
        }

        void HandleVoiceActionClicked(VoiceActionKind action)
        {
            ResolveDependencies();
            if (m_VoiceInput == null || m_VoiceInput.isBlocked || !m_VoiceInput.isReady)
            {
                RefreshAllUi();
                return;
            }

            if (m_VoiceInput.state == VoiceInput.State.Listening)
            {
                if (m_ActiveVoiceAction == action)
                    m_VoiceInput.Toggle(null);
                return;
            }

            if (m_VoiceInput.state != VoiceInput.State.Idle)
                return;

            if (!m_IsEditing)
                return;

            if ((action == VoiceActionKind.AddIdea && m_Draft.Ideas.Count >= ContextMessages.MaxListItems) ||
                (action == VoiceActionKind.AddOpenIssue && m_Draft.OpenIssues.Count >= ContextMessages.MaxListItems))
            {
                ShowNotice($"一覧は最大 {ContextMessages.MaxListItems} 件までです", isWarning: true, k_DefaultNoticeDurationSeconds);
                RefreshAllUi();
                return;
            }

            var capturedToken = m_EditSessionToken;
            m_ActiveVoiceAction = action;
            m_VoiceInput.Toggle(recognized => HandleVoiceRecognized(action, capturedToken, recognized));
            RefreshAllUi();
        }

        void HandleVoiceRecognized(VoiceActionKind action, int sessionToken, string recognizedText)
        {
            if (!m_IsShown || !m_IsEditing || sessionToken != m_EditSessionToken || m_Draft == null)
                return;

            var trimmed = (recognizedText ?? string.Empty).Trim();
            if (trimmed.Length == 0)
                return;

            var wasTruncated = false;
            var isListLimit = false;

            switch (action)
            {
                case VoiceActionKind.ReplacePurpose:
                    m_Draft.Purpose = ContextMessages.TruncateText(trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.AppendPurpose:
                    m_Draft.Purpose = ContextMessages.AppendText(m_Draft.Purpose, trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.ReplaceDiscussion:
                    m_Draft.Discussion = ContextMessages.TruncateText(trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.AppendDiscussion:
                    m_Draft.Discussion = ContextMessages.AppendText(m_Draft.Discussion, trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.ReplaceCurrentIssue:
                    m_Draft.CurrentIssue = ContextMessages.TruncateText(trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.AppendCurrentIssue:
                    m_Draft.CurrentIssue = ContextMessages.AppendText(m_Draft.CurrentIssue, trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.AddIdea:
                    AddListItem(m_Draft.Ideas, trimmed, out wasTruncated, out isListLimit);
                    break;
                case VoiceActionKind.AddOpenIssue:
                    AddListItem(m_Draft.OpenIssues, trimmed, out wasTruncated, out isListLimit);
                    break;
            }

            if (isListLimit)
            {
                ShowNotice($"一覧は最大 {ContextMessages.MaxListItems} 件までです", isWarning: true, k_DefaultNoticeDurationSeconds);
            }
            else
            {
                m_HasDraftChanges = true;
                if (wasTruncated)
                {
                    var limit = action == VoiceActionKind.AddIdea || action == VoiceActionKind.AddOpenIssue
                        ? ContextMessages.MaxListItemLength
                        : ContextMessages.MaxTextLength;
                    ShowNotice($"上限（{limit} 文字）を超えたため末尾を切り詰めました", isWarning: true, k_DefaultNoticeDurationSeconds);
                }
            }

            RefreshAllUi();
        }

        static void AddListItem(List<string> list, string text, out bool wasTruncated, out bool hitListLimit)
        {
            wasTruncated = false;
            hitListLimit = false;
            if (list.Count >= ContextMessages.MaxListItems)
            {
                hitListLimit = true;
                return;
            }

            var clamped = ContextMessages.TruncateText(text, ContextMessages.MaxListItemLength, out wasTruncated);
            if (clamped.Length > 0)
                list.Add(clamped);
        }

        void HandleDeleteListItemClicked(SectionKind kind, int index)
        {
            if (!m_IsEditing || m_Draft == null)
                return;

            var targetList = kind == SectionKind.Ideas ? m_Draft.Ideas : m_Draft.OpenIssues;
            if (index < 0 || index >= targetList.Count)
                return;

            targetList.RemoveAt(index);
            m_HasDraftChanges = true;
            RefreshAllUi();
        }

        void HandleSaveClicked()
        {
            if (!m_IsEditing || m_IsSaving || m_Draft == null || m_Client == null || !m_Client.IsConnected)
                return;

            CancelActiveVoiceIfOwned();
            if (m_Client.SendSave(m_EditBaseRevision, m_Draft, out var wasTruncated))
            {
                m_IsSaving = true;
                if (wasTruncated)
                    ShowNotice("上限を超えた部分を切り詰めて保存します", isWarning: true, k_DefaultNoticeDurationSeconds);
                RefreshAllUi();
            }
            else
            {
                ShowNotice("PC につながっていないため保存できません", isWarning: true, k_DefaultNoticeDurationSeconds);
                RefreshNoticeBanner();
            }
        }

        void HandleRevertClicked()
        {
            CancelActiveVoiceIfOwned();
            ExitEditMode();
            ClearNotice();
            RefreshAllUi();
        }

        void ExitEditMode()
        {
            m_IsEditing = false;
            m_HasDraftChanges = false;
            m_IsSaving = false;
            m_EditSessionToken++;
            m_ExpandedSection = SectionKind.None;
            m_ActiveVoiceAction = VoiceActionKind.None;
            m_Draft = null;
        }

        void CancelActiveVoiceIfOwned()
        {
            if (m_ActiveVoiceAction == VoiceActionKind.None)
                return;

            m_ActiveVoiceAction = VoiceActionKind.None;
            if (m_VoiceInput != null && m_VoiceInput.state == VoiceInput.State.Listening)
                m_VoiceInput.CancelListening();
        }

        void ShowNotice(string text, bool isWarning, float durationSeconds)
        {
            m_NoticeMessage = text ?? string.Empty;
            m_NoticeIsWarning = isWarning;
            m_NoticeUntilUnscaledTime = Time.unscaledTime + durationSeconds;
        }

        void ClearNotice()
        {
            m_NoticeMessage = string.Empty;
            m_NoticeIsWarning = false;
            m_NoticeUntilUnscaledTime = 0f;
        }

        // ------------------------------------------------------------------
        // UI 構築
        // ------------------------------------------------------------------

        void BuildTopBar(RectTransform parent)
        {
            var bar = CreateImage("TopBar", parent, k_TopBarBgColor);
            var barLayoutElement = bar.gameObject.AddComponent<LayoutElement>();
            barLayoutElement.preferredHeight = 60f;
            barLayoutElement.minHeight = 60f;
            barLayoutElement.flexibleHeight = 0f;

            var rowLayout = bar.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(14, 12, 6, 6);
            rowLayout.spacing = 12f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;

            m_StatusLabel = CreateText("StatusLabel", bar.rectTransform, "接続中", 18f, TextAlignmentOptions.MidlineLeft);
            m_StatusLabel.color = k_StatusNormalColor;
            m_StatusLabel.textWrappingMode = TextWrappingModes.Normal;
            m_StatusLabel.enableAutoSizing = true;
            m_StatusLabel.fontSizeMin = 13f;
            m_StatusLabel.fontSizeMax = 18f;
            m_StatusLabel.overflowMode = TextOverflowModes.Ellipsis;
            m_StatusLabel.richText = false;
            var statusElement = m_StatusLabel.gameObject.AddComponent<LayoutElement>();
            statusElement.flexibleWidth = 1f;

            (m_IntegrateButton, m_IntegrateButtonLabel, _) = CreateButton(
                "IntegrateButton",
                bar.rectTransform,
                "いますぐ整理",
                19f,
                k_PrimaryNormal,
                k_PrimaryHighlighted,
                k_PrimaryPressed);
            var buttonElement = m_IntegrateButton.gameObject.AddComponent<LayoutElement>();
            buttonElement.preferredWidth = 176f;
            buttonElement.minWidth = 160f;
            buttonElement.flexibleWidth = 0f;
            m_IntegrateButton.onClick.AddListener(HandleIntegrateClicked);
        }

        void BuildNoticeBanner(RectTransform parent)
        {
            m_NoticeBannerImage = CreateImage("NoticeBanner", parent, k_NoticeBgColor);
            m_NoticeBanner = m_NoticeBannerImage.gameObject;
            var layoutElement = m_NoticeBanner.AddComponent<LayoutElement>();
            layoutElement.preferredHeight = 42f;
            layoutElement.minHeight = 42f;
            layoutElement.flexibleHeight = 0f;

            m_NoticeLabel = CreateText("NoticeLabel", m_NoticeBannerImage.rectTransform, string.Empty, 17f, TextAlignmentOptions.MidlineLeft);
            m_NoticeLabel.textWrappingMode = TextWrappingModes.Normal;
            m_NoticeLabel.enableAutoSizing = true;
            m_NoticeLabel.fontSizeMin = 13f;
            m_NoticeLabel.fontSizeMax = 17f;
            m_NoticeLabel.richText = false;
            Stretch(m_NoticeLabel.rectTransform, 14f, 14f, 4f, 4f);

            m_NoticeBanner.SetActive(false);
        }

        void BuildScrollArea(RectTransform parent)
        {
            var scrollAreaRect = CreateUIObject("ScrollArea", parent);
            var areaElement = scrollAreaRect.gameObject.AddComponent<LayoutElement>();
            areaElement.flexibleHeight = 1f;
            areaElement.minHeight = 140f;

            var areaLayout = scrollAreaRect.gameObject.AddComponent<HorizontalLayoutGroup>();
            areaLayout.spacing = 8f;
            areaLayout.childControlWidth = true;
            areaLayout.childControlHeight = true;
            areaLayout.childForceExpandWidth = false;
            areaLayout.childForceExpandHeight = true;

            var viewportRect = CreateUIObject("Viewport", scrollAreaRect);
            var viewportElement = viewportRect.gameObject.AddComponent<LayoutElement>();
            viewportElement.flexibleWidth = 1f;
            var viewportHit = viewportRect.gameObject.AddComponent<Image>();
            viewportHit.color = new Color(1f, 1f, 1f, 0.01f);
            viewportHit.raycastTarget = true;
            viewportRect.gameObject.AddComponent<RectMask2D>();

            m_ContentRect = CreateUIObject("Content", viewportRect);
            m_ContentRect.anchorMin = new Vector2(0f, 1f);
            m_ContentRect.anchorMax = new Vector2(1f, 1f);
            m_ContentRect.pivot = new Vector2(0.5f, 1f);
            m_ContentRect.anchoredPosition = Vector2.zero;
            m_ContentRect.sizeDelta = Vector2.zero;

            var contentLayout = m_ContentRect.gameObject.AddComponent<VerticalLayoutGroup>();
            contentLayout.padding = new RectOffset(2, 2, 2, 6);
            contentLayout.spacing = 12f;
            contentLayout.childControlWidth = true;
            contentLayout.childControlHeight = true;
            contentLayout.childForceExpandWidth = true;
            contentLayout.childForceExpandHeight = false;

            var fitter = m_ContentRect.gameObject.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            m_PurposeView = BuildTextSection(m_ContentRect, "目的", SectionKind.Purpose, VoiceActionKind.ReplacePurpose, VoiceActionKind.AppendPurpose);
            m_DiscussionView = BuildTextSection(m_ContentRect, "議論の流れ", SectionKind.Discussion, VoiceActionKind.ReplaceDiscussion, VoiceActionKind.AppendDiscussion);
            m_CurrentIssueView = BuildTextSection(m_ContentRect, "現在の論点", SectionKind.CurrentIssue, VoiceActionKind.ReplaceCurrentIssue, VoiceActionKind.AppendCurrentIssue);
            m_IdeasView = BuildListSection(m_ContentRect, "アイデア", SectionKind.Ideas, VoiceActionKind.AddIdea);
            m_OpenIssuesView = BuildListSection(m_ContentRect, "未解決", SectionKind.OpenIssues, VoiceActionKind.AddOpenIssue);

            var scrollbar = BuildVerticalScrollbar(scrollAreaRect);

            var scrollRect = scrollAreaRect.gameObject.AddComponent<ScrollRect>();
            scrollRect.content = m_ContentRect;
            scrollRect.viewport = viewportRect;
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Clamped;
            scrollRect.inertia = true;
            scrollRect.decelerationRate = 0.135f;
            scrollRect.scrollSensitivity = 25f;
            scrollRect.verticalScrollbar = scrollbar;
            scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
        }

        Scrollbar BuildVerticalScrollbar(RectTransform parent)
        {
            var trackImage = CreateImage("VerticalScrollbar", parent, k_ScrollbarTrackColor);
            trackImage.raycastTarget = true;
            var trackElement = trackImage.gameObject.AddComponent<LayoutElement>();
            trackElement.preferredWidth = 22f;
            trackElement.minWidth = 22f;
            trackElement.flexibleWidth = 0f;

            var slidingArea = CreateUIObject("SlidingArea", trackImage.rectTransform);
            Stretch(slidingArea, 2f, 2f, 2f, 2f);

            var handleImage = CreateImage("Handle", slidingArea, k_ScrollbarHandleColor);
            handleImage.raycastTarget = true;
            Stretch(handleImage.rectTransform, 0f, 0f, 0f, 0f);

            var scrollbar = trackImage.gameObject.AddComponent<Scrollbar>();
            scrollbar.handleRect = handleImage.rectTransform;
            scrollbar.targetGraphic = handleImage;
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            var navigation = scrollbar.navigation;
            navigation.mode = Navigation.Mode.None;
            scrollbar.navigation = navigation;
            return scrollbar;
        }

        TextSectionView BuildTextSection(
            RectTransform parent,
            string heading,
            SectionKind kind,
            VoiceActionKind replaceAction,
            VoiceActionKind appendAction)
        {
            var card = CreateSectionCard(parent, $"Section_{kind}");
            var (counterLabel, editButton, editLabel) = BuildSectionHeader(card, heading, () => HandleSectionEditToggleClicked(kind));

            var valueLabel = CreateText("ValueText", card, k_EmptyPlaceholder, 19f, TextAlignmentOptions.TopLeft);
            valueLabel.color = k_TextMutedColor;
            valueLabel.textWrappingMode = TextWrappingModes.Normal;
            valueLabel.richText = false;

            var editPanelRect = CreateUIObject("EditPanel", card);
            var editPanelLayout = editPanelRect.gameObject.AddComponent<VerticalLayoutGroup>();
            editPanelLayout.spacing = 6f;
            editPanelLayout.childControlWidth = true;
            editPanelLayout.childControlHeight = true;
            editPanelLayout.childForceExpandWidth = true;
            editPanelLayout.childForceExpandHeight = false;

            var buttonRow = CreateUIObject("VoiceButtonsRow", editPanelRect);
            var rowElement = buttonRow.gameObject.AddComponent<LayoutElement>();
            rowElement.preferredHeight = 48f;
            rowElement.minHeight = 48f;
            var rowLayout = buttonRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 10f;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = true;
            rowLayout.childForceExpandHeight = true;

            var (replaceButton, replaceLabel, replaceImage) = CreateButton(
                "ReplaceVoiceButton",
                buttonRow,
                "話して置き換える",
                18f,
                k_PrimaryNormal,
                k_PrimaryHighlighted,
                k_PrimaryPressed);
            replaceButton.onClick.AddListener(() => HandleVoiceActionClicked(replaceAction));

            var (appendButton, appendLabel, appendImage) = CreateButton(
                "AppendVoiceButton",
                buttonRow,
                "話して足す",
                18f,
                k_ButtonNormal,
                k_ButtonHighlighted,
                k_ButtonPressed);
            appendButton.onClick.AddListener(() => HandleVoiceActionClicked(appendAction));

            var reasonLabel = CreateText("VoiceReason", editPanelRect, string.Empty, 15f, TextAlignmentOptions.MidlineLeft);
            reasonLabel.color = k_ReasonTextColor;
            reasonLabel.textWrappingMode = TextWrappingModes.Normal;
            reasonLabel.richText = false;
            reasonLabel.gameObject.SetActive(false);

            editPanelRect.gameObject.SetActive(false);

            return new TextSectionView
            {
                Kind = kind,
                CounterLabel = counterLabel,
                EditButton = editButton,
                EditButtonLabel = editLabel,
                ValueLabel = valueLabel,
                EditPanel = editPanelRect.gameObject,
                ReplaceButton = replaceButton,
                ReplaceLabel = replaceLabel,
                ReplaceImage = replaceImage,
                AppendButton = appendButton,
                AppendLabel = appendLabel,
                AppendImage = appendImage,
                ReasonLabel = reasonLabel,
            };
        }

        ListSectionView BuildListSection(
            RectTransform parent,
            string heading,
            SectionKind kind,
            VoiceActionKind addAction)
        {
            var card = CreateSectionCard(parent, $"Section_{kind}");
            var (counterLabel, editButton, editLabel) = BuildSectionHeader(card, heading, () => HandleSectionEditToggleClicked(kind));

            var emptyLabel = CreateText("EmptyText", card, k_EmptyPlaceholder, 19f, TextAlignmentOptions.TopLeft);
            emptyLabel.color = k_TextMutedColor;
            emptyLabel.richText = false;

            var rowsParent = CreateUIObject("ItemsContainer", card);
            var rowsLayout = rowsParent.gameObject.AddComponent<VerticalLayoutGroup>();
            rowsLayout.spacing = 8f;
            rowsLayout.childControlWidth = true;
            rowsLayout.childControlHeight = true;
            rowsLayout.childForceExpandWidth = true;
            rowsLayout.childForceExpandHeight = false;

            var editPanelRect = CreateUIObject("EditPanel", card);
            var editPanelLayout = editPanelRect.gameObject.AddComponent<VerticalLayoutGroup>();
            editPanelLayout.spacing = 6f;
            editPanelLayout.childControlWidth = true;
            editPanelLayout.childControlHeight = true;
            editPanelLayout.childForceExpandWidth = true;
            editPanelLayout.childForceExpandHeight = false;

            var (addButton, addLabel, addImage) = CreateButton(
                "AddVoiceButton",
                editPanelRect,
                "話して追加",
                18f,
                k_PrimaryNormal,
                k_PrimaryHighlighted,
                k_PrimaryPressed);
            var addElement = addButton.gameObject.AddComponent<LayoutElement>();
            addElement.preferredHeight = 48f;
            addElement.minHeight = 48f;
            addButton.onClick.AddListener(() => HandleVoiceActionClicked(addAction));

            var reasonLabel = CreateText("VoiceReason", editPanelRect, string.Empty, 15f, TextAlignmentOptions.MidlineLeft);
            reasonLabel.color = k_ReasonTextColor;
            reasonLabel.textWrappingMode = TextWrappingModes.Normal;
            reasonLabel.richText = false;
            reasonLabel.gameObject.SetActive(false);

            editPanelRect.gameObject.SetActive(false);

            var view = new ListSectionView
            {
                Kind = kind,
                CounterLabel = counterLabel,
                EditButton = editButton,
                EditButtonLabel = editLabel,
                EmptyLabel = emptyLabel,
                RowsParent = rowsParent,
                EditPanel = editPanelRect.gameObject,
                AddButton = addButton,
                AddLabel = addLabel,
                AddImage = addImage,
                ReasonLabel = reasonLabel,
            };

            for (var i = 0; i < ContextMessages.MaxListItems; i++)
                view.Rows.Add(CreateListItemRow(view, i));

            return view;
        }

        ListItemRowView CreateListItemRow(ListSectionView section, int index)
        {
            var rowRect = CreateUIObject($"Item_{index}", section.RowsParent);
            var rowLayout = rowRect.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 8f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = false;

            var textLabel = CreateText("Text", rowRect, string.Empty, 19f, TextAlignmentOptions.MidlineLeft);
            textLabel.color = k_TextPrimaryColor;
            textLabel.textWrappingMode = TextWrappingModes.Normal;
            textLabel.richText = false;
            var textElement = textLabel.gameObject.AddComponent<LayoutElement>();
            textElement.flexibleWidth = 1f;
            textElement.minHeight = 38f;

            var (deleteButton, _, _) = CreateButton(
                "DeleteButton",
                rowRect,
                "削除",
                17f,
                k_DeleteNormal,
                k_DeleteHighlighted,
                k_DeletePressed);
            var deleteElement = deleteButton.gameObject.AddComponent<LayoutElement>();
            deleteElement.preferredWidth = 88f;
            deleteElement.minWidth = 84f;
            deleteElement.preferredHeight = 42f;
            deleteElement.minHeight = 42f;
            deleteElement.flexibleWidth = 0f;

            var capturedIndex = index;
            var capturedKind = section.Kind;
            deleteButton.onClick.AddListener(() => HandleDeleteListItemClicked(capturedKind, capturedIndex));
            deleteButton.gameObject.SetActive(false);

            rowRect.gameObject.SetActive(false);
            return new ListItemRowView
            {
                Root = rowRect.gameObject,
                TextLabel = textLabel,
                DeleteButton = deleteButton,
            };
        }

        RectTransform CreateSectionCard(RectTransform parent, string name)
        {
            var cardImage = CreateImage(name, parent, k_CardBgColor);
            var layout = cardImage.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(14, 14, 10, 12);
            layout.spacing = 8f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            return cardImage.rectTransform;
        }

        (TMP_Text counterLabel, Button editButton, TMP_Text editLabel) BuildSectionHeader(
            RectTransform card,
            string heading,
            Action onEditClicked)
        {
            var headerRect = CreateUIObject("Header", card);
            var headerElement = headerRect.gameObject.AddComponent<LayoutElement>();
            headerElement.preferredHeight = 44f;
            headerElement.minHeight = 44f;

            var headerLayout = headerRect.gameObject.AddComponent<HorizontalLayoutGroup>();
            headerLayout.spacing = 10f;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = true;

            var titleLabel = CreateText("Title", headerRect, heading, 21f, TextAlignmentOptions.MidlineLeft);
            titleLabel.fontStyle = FontStyles.Bold;
            titleLabel.color = k_TextHeaderColor;
            var titleElement = titleLabel.gameObject.AddComponent<LayoutElement>();
            titleElement.flexibleWidth = 1f;

            var counterLabel = CreateText("Counter", headerRect, string.Empty, 16f, TextAlignmentOptions.MidlineRight);
            counterLabel.color = k_TextMutedColor;
            var counterElement = counterLabel.gameObject.AddComponent<LayoutElement>();
            counterElement.preferredWidth = 96f;
            counterElement.flexibleWidth = 0f;
            counterLabel.gameObject.SetActive(false);

            var (editButton, editLabel, _) = CreateButton(
                "EditButton",
                headerRect,
                "編集",
                18f,
                k_ButtonNormal,
                k_ButtonHighlighted,
                k_ButtonPressed);
            var editElement = editButton.gameObject.AddComponent<LayoutElement>();
            editElement.preferredWidth = 104f;
            editElement.minWidth = 96f;
            editElement.flexibleWidth = 0f;
            editButton.onClick.AddListener(() => onEditClicked());

            return (counterLabel, editButton, editLabel);
        }

        void BuildBottomBar(RectTransform parent)
        {
            var barRect = CreateUIObject("BottomBar", parent);
            m_BottomBar = barRect.gameObject;
            var barElement = m_BottomBar.AddComponent<LayoutElement>();
            barElement.preferredHeight = 56f;
            barElement.minHeight = 56f;
            barElement.flexibleHeight = 0f;

            var layout = m_BottomBar.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 14f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = true;

            (m_RevertButton, _, _) = CreateButton(
                "RevertButton",
                barRect,
                "元に戻す",
                20f,
                k_ButtonNormal,
                k_ButtonHighlighted,
                k_ButtonPressed);
            m_RevertButton.onClick.AddListener(HandleRevertClicked);

            (m_SaveButton, m_SaveButtonLabel, _) = CreateButton(
                "SaveButton",
                barRect,
                "保存",
                20f,
                k_SaveNormal,
                k_SaveHighlighted,
                k_SavePressed);
            m_SaveButton.onClick.AddListener(HandleSaveClicked);

            m_BottomBar.SetActive(false);
        }

        // ------------------------------------------------------------------
        // 表示更新
        // ------------------------------------------------------------------

        void RefreshAllUi()
        {
            if (!m_IsBuilt)
                return;

            RefreshTopBar();
            RefreshNoticeBanner();

            var doc = GetDisplayedDocument();
            var canOpenEditor = m_IsEditing || (m_Client != null && m_Client.IsConnected && m_LatestServerState != null);
            var (voiceAvailable, voiceReason) = EvaluateVoiceAvailability();

            RefreshTextSection(m_PurposeView, doc.Purpose, VoiceActionKind.ReplacePurpose, VoiceActionKind.AppendPurpose, canOpenEditor, voiceAvailable, voiceReason);
            RefreshTextSection(m_DiscussionView, doc.Discussion, VoiceActionKind.ReplaceDiscussion, VoiceActionKind.AppendDiscussion, canOpenEditor, voiceAvailable, voiceReason);
            RefreshTextSection(m_CurrentIssueView, doc.CurrentIssue, VoiceActionKind.ReplaceCurrentIssue, VoiceActionKind.AppendCurrentIssue, canOpenEditor, voiceAvailable, voiceReason);
            RefreshListSection(m_IdeasView, doc.Ideas, VoiceActionKind.AddIdea, canOpenEditor, voiceAvailable, voiceReason);
            RefreshListSection(m_OpenIssuesView, doc.OpenIssues, VoiceActionKind.AddOpenIssue, canOpenEditor, voiceAvailable, voiceReason);

            RefreshBottomBar();

            // 親幅を確定させてから子テキストの折り返し高さを再計算する。
            if (m_PageRoot != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(m_PageRoot);
            if (m_ContentRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
        }

        void RefreshTopBar()
        {
            var isConnected = m_Client != null && m_Client.IsConnected;
            var hasFailed = m_Client != null && m_Client.HasConnectionFailed;

            m_StatusLabel.text = ContextMessages.FormatStatusLine(isConnected, hasFailed, m_LatestServerState);
            m_StatusLabel.color = !isConnected && hasFailed ? k_StatusWarningColor : k_StatusNormalColor;

            var isIntegrating = m_LatestServerState != null && m_LatestServerState.Integrating;
            m_IntegrateButton.interactable = isConnected && !isIntegrating && !m_IsIntegratePending;
            m_IntegrateButtonLabel.text = isIntegrating || m_IsIntegratePending ? "整理中…" : "いますぐ整理";
        }

        void RefreshNoticeBanner()
        {
            var hasNotice = !string.IsNullOrEmpty(m_NoticeMessage);
            m_NoticeBanner.SetActive(hasNotice);
            if (!hasNotice)
                return;

            m_NoticeLabel.text = m_NoticeMessage;
            m_NoticeBannerImage.color = m_NoticeIsWarning ? k_NoticeBgColor : k_NoticeInfoBgColor;
        }

        void RefreshTextSection(
            TextSectionView view,
            string value,
            VoiceActionKind replaceAction,
            VoiceActionKind appendAction,
            bool canOpenEditor,
            bool voiceAvailable,
            string voiceReason)
        {
            var isExpanded = m_IsEditing && m_ExpandedSection == view.Kind;
            var text = value ?? string.Empty;
            var isEmpty = text.Length == 0;

            view.ValueLabel.text = isEmpty ? k_EmptyPlaceholder : text;
            view.ValueLabel.color = isEmpty ? k_TextMutedColor : k_TextPrimaryColor;

            view.EditButton.interactable = canOpenEditor && !m_IsSaving;
            view.EditButtonLabel.text = isExpanded ? "閉じる" : "編集";
            view.CounterLabel.gameObject.SetActive(isExpanded);
            if (isExpanded)
                view.CounterLabel.text = $"{text.Length}/{ContextMessages.MaxTextLength}";

            view.EditPanel.SetActive(isExpanded);
            if (!isExpanded)
                return;

            ApplyVoiceButtonState(view.ReplaceButton, view.ReplaceLabel, view.ReplaceImage, "話して置き換える", replaceAction, voiceAvailable);
            ApplyVoiceButtonState(view.AppendButton, view.AppendLabel, view.AppendImage, "話して足す", appendAction, voiceAvailable);

            var showReason = !string.IsNullOrEmpty(voiceReason);
            view.ReasonLabel.gameObject.SetActive(showReason);
            if (showReason)
                view.ReasonLabel.text = voiceReason;
        }

        void RefreshListSection(
            ListSectionView view,
            List<string> items,
            VoiceActionKind addAction,
            bool canOpenEditor,
            bool voiceAvailable,
            string voiceReason)
        {
            var isExpanded = m_IsEditing && m_ExpandedSection == view.Kind;
            var count = items != null ? items.Count : 0;

            view.EditButton.interactable = canOpenEditor && !m_IsSaving;
            view.EditButtonLabel.text = isExpanded ? "閉じる" : "編集";
            view.CounterLabel.gameObject.SetActive(isExpanded);
            if (isExpanded)
                view.CounterLabel.text = $"{count}/{ContextMessages.MaxListItems} 件";

            view.EmptyLabel.gameObject.SetActive(count == 0);

            while (view.Rows.Count < count)
                view.Rows.Add(CreateListItemRow(view, view.Rows.Count));

            for (var i = 0; i < view.Rows.Count; i++)
            {
                var row = view.Rows[i];
                var active = i < count;
                row.Root.SetActive(active);
                if (!active)
                    continue;

                row.TextLabel.text = "・ " + (items[i] ?? string.Empty);
                row.DeleteButton.gameObject.SetActive(isExpanded);
            }

            view.EditPanel.SetActive(isExpanded);
            if (!isExpanded)
                return;

            var isFull = count >= ContextMessages.MaxListItems;
            ApplyVoiceButtonState(view.AddButton, view.AddLabel, view.AddImage, "話して追加", addAction, voiceAvailable && !isFull);

            var reason = isFull ? $"一覧は最大 {ContextMessages.MaxListItems} 件までです" : voiceReason;
            var showReason = !string.IsNullOrEmpty(reason);
            view.ReasonLabel.gameObject.SetActive(showReason);
            if (showReason)
                view.ReasonLabel.text = reason;
        }

        void RefreshBottomBar()
        {
            m_BottomBar.SetActive(m_IsEditing);
            if (!m_IsEditing)
                return;

            var isConnected = m_Client != null && m_Client.IsConnected;
            m_SaveButton.interactable = isConnected && !m_IsSaving;
            m_SaveButtonLabel.text = m_IsSaving ? "保存中…" : "保存";
            m_RevertButton.interactable = !m_IsSaving;
        }

        ContextDocument GetDisplayedDocument()
        {
            if (m_IsEditing && m_Draft != null)
                return m_Draft;

            if (m_LatestServerState != null && m_LatestServerState.Context != null)
                return m_LatestServerState.Context;

            return new ContextDocument();
        }

        (bool available, string reason) EvaluateVoiceAvailability()
        {
            if (m_VoiceInput == null)
                return (false, "音声入力が利用できません");

            if (m_VoiceInput.isBlocked)
                return (false, "相談中などのため音声入力は使えません");

            if (!m_VoiceInput.isReady)
                return (false, "音声認識モデルを読み込み中です…");

            if (m_VoiceInput.state != VoiceInput.State.Idle && m_ActiveVoiceAction == VoiceActionKind.None)
                return (false, "他の画面で音声入力を使っています");

            return (true, string.Empty);
        }

        void ApplyVoiceButtonState(
            Button button,
            TMP_Text label,
            Image background,
            string idleLabel,
            VoiceActionKind action,
            bool canStart)
        {
            var voiceState = m_VoiceInput != null ? m_VoiceInput.state : VoiceInput.State.Idle;
            var isThisAction = m_ActiveVoiceAction == action;

            if (isThisAction && voiceState == VoiceInput.State.Listening)
            {
                button.interactable = true;
                label.text = "聞き取り中…（押して終了）";
                background.color = k_VoiceListeningTint;
                return;
            }

            if (isThisAction && voiceState == VoiceInput.State.Recognizing)
            {
                button.interactable = false;
                label.text = "認識中…";
                background.color = k_VoiceRecognizingTint;
                return;
            }

            var anotherActionBusy = m_ActiveVoiceAction != VoiceActionKind.None && !isThisAction;
            button.interactable = canStart && !anotherActionBusy && voiceState == VoiceInput.State.Idle;
            label.text = idleLabel;
            background.color = Color.white;
        }

        // ------------------------------------------------------------------
        // uGUI ヘルパー
        // ------------------------------------------------------------------

        RectTransform CreateUIObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = m_UiLayer;
            go.transform.SetParent(parent, false);
            return (RectTransform)go.transform;
        }

        Image CreateImage(string name, Transform parent, Color color)
        {
            var rect = CreateUIObject(name, parent);
            var image = rect.gameObject.AddComponent<Image>();
            image.sprite = m_RoundedSprite;
            image.type = m_RoundedSprite != null ? Image.Type.Sliced : Image.Type.Simple;
            image.color = color;
            image.raycastTarget = false;
            return image;
        }

        TextMeshProUGUI CreateText(
            string name,
            Transform parent,
            string text,
            float fontSize,
            TextAlignmentOptions alignment)
        {
            var rect = CreateUIObject(name, parent);
            var label = rect.gameObject.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.alignment = alignment;
            label.color = k_TextPrimaryColor;
            label.raycastTarget = false;
            if (m_Font != null)
                label.font = m_Font;
            return label;
        }

        (Button button, TextMeshProUGUI label, Image background) CreateButton(
            string name,
            Transform parent,
            string text,
            float fontSize,
            Color normal,
            Color highlighted,
            Color pressed)
        {
            var image = CreateImage(name, parent, Color.white);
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

            var label = CreateText("Label", image.transform, text, fontSize, TextAlignmentOptions.Center);
            Stretch(label.rectTransform, 8f, 8f, 2f, 2f);
            label.fontStyle = FontStyles.Bold;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            return (button, label, image);
        }

        static void Stretch(RectTransform rect, float left, float right, float top, float bottom)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }
    }
}
