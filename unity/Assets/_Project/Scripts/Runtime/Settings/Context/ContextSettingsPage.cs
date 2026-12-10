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
            public TMP_Text DeleteButtonLabel;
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
        const string k_DeleteLabel = "削除";
        const string k_DeleteConfirmLabel = "もう一度押すと\n削除";
        const float k_DefaultNoticeDurationSeconds = 6f;
        const float k_DeleteConfirmTimeoutSeconds = 4f;
        // 権限確認ダイアログ以外の開始失敗でボタンが固まらないよう、Idle のままなら解除する猶予。
#if UNITY_ANDROID && !UNITY_EDITOR
        const float k_VoiceStartGraceSeconds = 15f;
#else
        const float k_VoiceStartGraceSeconds = 0.5f;
#endif

        static readonly float k_ButtonHeight = SettingsUiFactory.MinButtonHeight;

        static readonly Color k_TopBarBgColor = new Color(0.09f, 0.12f, 0.17f, 0.94f);
        static readonly Color k_NoticeWarningBgColor = new Color(0.30f, 0.22f, 0.08f, 0.96f);
        static readonly Color k_NoticeInfoBgColor = new Color(0.10f, 0.25f, 0.31f, 0.96f);
        static readonly Color k_NoticeEmptyBgColor = new Color(0f, 0f, 0f, 0f);

        static readonly Color k_TextDisabledColor = new Color(0.76f, 0.80f, 0.86f, 0.45f);
        static readonly Color k_TextHeaderColor = new Color(0.76f, 0.88f, 1f, 1f);
        static readonly Color k_StatusNormalColor = new Color(0.86f, 0.93f, 1f, 1f);
        static readonly Color k_StatusWarningColor = new Color(1f, 0.78f, 0.42f, 1f);
        static readonly Color k_ReasonTextColor = new Color(1f, 0.78f, 0.46f, 1f);

        static readonly Color k_SaveNormal = new Color(0.13f, 0.54f, 0.44f, 1f);
        static readonly Color k_SaveHighlighted = new Color(0.18f, 0.68f, 0.56f, 1f);
        static readonly Color k_SavePressed = new Color(0.09f, 0.40f, 0.32f, 1f);

        static readonly Color k_DeleteNormal = new Color(0.56f, 0.22f, 0.24f, 1f);
        static readonly Color k_DeleteHighlighted = new Color(0.70f, 0.30f, 0.32f, 1f);
        static readonly Color k_DeletePressed = new Color(0.42f, 0.14f, 0.16f, 1f);

        static readonly Color k_DeleteConfirmNormal = new Color(0.84f, 0.20f, 0.20f, 1f);
        static readonly Color k_DeleteConfirmHighlighted = new Color(0.95f, 0.32f, 0.30f, 1f);
        static readonly Color k_DeleteConfirmPressed = new Color(0.64f, 0.12f, 0.12f, 1f);

        static readonly Color k_VoiceListeningTint = new Color(0.95f, 0.36f, 0.36f, 1f);
        static readonly Color k_VoiceRecognizingTint = new Color(0.95f, 0.76f, 0.32f, 1f);

        [Header("参照")]
        [SerializeField] ContextClient m_Client = null;
        [SerializeField] VoiceInput m_VoiceInput = null;
        [SerializeField] TMP_FontAsset m_Font = null;
        [SerializeField] Sprite m_RoundedSprite = null;

        readonly ContextEditState m_EditState = new ContextEditState();

        bool m_IsBuilt;
        bool m_IsShown;
        bool m_IsIntegratePending;
        SectionKind m_ExpandedSection = SectionKind.None;
        VoiceActionKind m_ActiveVoiceAction = VoiceActionKind.None;
        bool m_VoiceAwaitingStart;
        float m_VoiceStartGraceUntilUnscaledTime;

        SectionKind m_PendingDeleteSection = SectionKind.None;
        int m_PendingDeleteIndex = -1;
        string m_PendingDeleteItemText = string.Empty;
        float m_PendingDeleteUntilUnscaledTime;

        string m_NoticeMessage = string.Empty;
        bool m_NoticeIsWarning;
        bool m_NoticeIsSticky;
        float m_NoticeUntilUnscaledTime;

        int m_UiLayer;
        RectTransform m_PageRoot;
        RectTransform m_ContentRect;
        TMP_Text m_StatusLabel;
        Button m_IntegrateButton;
        TMP_Text m_IntegrateButtonLabel;
        Image m_NoticeBannerImage;
        TMP_Text m_NoticeLabel;
        GameObject m_BottomBar;
        Button m_SaveButton;
        TMP_Text m_SaveButtonLabel;
        Button m_RevertButton;
        TMP_Text m_RevertButtonLabel;

        TextSectionView m_PurposeView;
        TextSectionView m_DiscussionView;
        TextSectionView m_CurrentIssueView;
        ListSectionView m_IdeasView;
        ListSectionView m_OpenIssuesView;

        public string Title => "コンテキスト";
        public int Order => 10;

        bool IsAnyVoiceActive => m_VoiceInput != null && m_VoiceInput.state != VoiceInput.State.Idle;
        bool IsOwnedVoiceBusy => m_VoiceAwaitingStart || (m_ActiveVoiceAction != VoiceActionKind.None && IsAnyVoiceActive);

        public void Build(RectTransform parent)
        {
            if (m_IsBuilt || parent == null)
                return;

            m_UiLayer = parent.gameObject.layer;

            m_PageRoot = CreateUIObject("ContextSettingsRoot", parent);
            SettingsUiFactory.Stretch(m_PageRoot, 0f, 0f, 0f, 0f);
            var rootLayout = m_PageRoot.gameObject.AddComponent<VerticalLayoutGroup>();
            rootLayout.padding = new RectOffset(10, 10, 8, 8);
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

            var resumedNotice = m_EditState.OnTabShown();
            if (!string.IsNullOrEmpty(resumedNotice) && string.IsNullOrEmpty(m_NoticeMessage))
                ShowNotice(resumedNotice, isWarning: false, k_DefaultNoticeDurationSeconds);

            if (m_Client != null)
                m_Client.Connect();

            RefreshAllUi();
        }

        public void OnHidden()
        {
            m_IsShown = false;
            CancelActiveVoiceIfOwned();
            ClearPendingDelete();
            UnsubscribeEvents();

            if (m_Client != null)
                m_Client.Disconnect();

            m_EditState.OnTabHidden();
            if (!m_EditState.IsEditing)
                m_ExpandedSection = SectionKind.None;

            m_IsIntegratePending = false;
            if (!m_EditState.HasDraftChanges)
                ClearNotice();

            RefreshAllUi();
        }

        void Update()
        {
            if (!m_IsShown)
                return;

            var now = Time.unscaledTime;
            var needsRefresh = false;

            if (!string.IsNullOrEmpty(m_NoticeMessage) && !m_NoticeIsSticky && now >= m_NoticeUntilUnscaledTime)
            {
                ClearNotice();
                RefreshNoticeBanner();
            }

            if (m_PendingDeleteSection != SectionKind.None && now >= m_PendingDeleteUntilUnscaledTime)
            {
                ClearPendingDelete();
                needsRefresh = true;
            }

            if (m_ActiveVoiceAction != VoiceActionKind.None && m_VoiceAwaitingStart)
            {
                if (IsAnyVoiceActive)
                {
                    m_VoiceAwaitingStart = false;
                }
                else if (now >= m_VoiceStartGraceUntilUnscaledTime)
                {
                    CancelActiveVoiceIfOwned();
                    needsRefresh = true;
                }
            }

            if (needsRefresh)
                RefreshAllUi();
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
                m_EditState.OnErrorOrDisconnect();
                m_IsIntegratePending = false;
            }

            RefreshAllUi();
        }

        void HandleStateReceived(ContextStateMessage state)
        {
            if (state != null && !state.Integrating)
                m_IsIntegratePending = false;

            var warning = m_EditState.OnStateReceived(state, out var draftReplaced);
            if (draftReplaced)
                ClearPendingDelete();

            if (!string.IsNullOrEmpty(warning))
                ShowStickyWarning(warning);

            RefreshAllUi();
        }

        void HandleSavedReceived(ContextSavedMessage saved)
        {
            m_EditState.OnSavedReceived(saved);
            m_ExpandedSection = SectionKind.None;
            m_ActiveVoiceAction = VoiceActionKind.None;
            m_VoiceAwaitingStart = false;
            ClearPendingDelete();
            ShowNotice("保存しました", isWarning: false, k_DefaultNoticeDurationSeconds);
            RefreshAllUi();
        }

        void HandleConflictReceived(ContextConflictMessage conflict)
        {
            var warning = m_EditState.OnConflictReceived(conflict);
            if (!string.IsNullOrEmpty(warning))
                ShowStickyWarning(warning);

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
            m_EditState.OnErrorOrDisconnect();
            m_IsIntegratePending = false;
            ShowNotice(ContextMessages.FormatErrorCode(error.Code), isWarning: true, k_DefaultNoticeDurationSeconds);
            RefreshAllUi();
        }

        void HandleVoiceStateChanged()
        {
            if (m_VoiceInput == null)
                return;

            if (m_VoiceInput.state != VoiceInput.State.Idle)
            {
                m_VoiceAwaitingStart = false;
            }
            else if (!m_VoiceAwaitingStart)
            {
                m_ActiveVoiceAction = VoiceActionKind.None;
            }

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
            ClearPendingDelete();
            if (m_ExpandedSection == kind)
            {
                CancelActiveVoiceIfOwned();
                m_EditState.InvalidatePendingVoiceResults();
                m_ExpandedSection = SectionKind.None;
                m_EditState.EndEditIfUnmodified();
                RefreshAllUi();
                return;
            }

            var isConnected = m_Client != null && m_Client.IsConnected;
            if (!m_EditState.BeginEdit(isConnected))
                return;

            CancelActiveVoiceIfOwned();
            m_EditState.InvalidatePendingVoiceResults();
            m_ExpandedSection = kind;
            RefreshAllUi();
        }

        void HandleVoiceActionClicked(VoiceActionKind action)
        {
            ClearPendingDelete();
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

            if (m_VoiceInput.state != VoiceInput.State.Idle || m_VoiceAwaitingStart)
                return;

            if (!m_EditState.IsEditing || m_EditState.IsSaving || m_EditState.Draft == null)
                return;

            if ((action == VoiceActionKind.AddIdea && m_EditState.Draft.Ideas.Count >= ContextMessages.MaxListItems) ||
                (action == VoiceActionKind.AddOpenIssue && m_EditState.Draft.OpenIssues.Count >= ContextMessages.MaxListItems))
            {
                ShowNotice($"一覧は最大 {ContextMessages.MaxListItems} 件までです", isWarning: true, k_DefaultNoticeDurationSeconds);
                RefreshAllUi();
                return;
            }

            var capturedToken = m_EditState.SessionToken;
            m_ActiveVoiceAction = action;
            m_VoiceAwaitingStart = true;
            m_VoiceStartGraceUntilUnscaledTime = Time.unscaledTime + k_VoiceStartGraceSeconds;

            m_VoiceInput.Toggle(recognized => HandleVoiceRecognized(action, capturedToken, recognized));

            if (m_VoiceInput.state != VoiceInput.State.Idle)
                m_VoiceAwaitingStart = false;

            RefreshAllUi();
        }

        void HandleVoiceRecognized(VoiceActionKind action, int sessionToken, string recognizedText)
        {
            if (!m_IsShown || !m_EditState.CanApplyVoiceResult(sessionToken))
                return;

            var trimmed = (recognizedText ?? string.Empty).Trim();
            if (trimmed.Length == 0)
                return;

            var draft = m_EditState.Draft;
            var wasTruncated = false;
            var isListLimit = false;

            switch (action)
            {
                case VoiceActionKind.ReplacePurpose:
                    draft.Purpose = ContextMessages.TruncateText(trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.AppendPurpose:
                    draft.Purpose = ContextMessages.AppendText(draft.Purpose, trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.ReplaceDiscussion:
                    draft.Discussion = ContextMessages.TruncateText(trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.AppendDiscussion:
                    draft.Discussion = ContextMessages.AppendText(draft.Discussion, trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.ReplaceCurrentIssue:
                    draft.CurrentIssue = ContextMessages.TruncateText(trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.AppendCurrentIssue:
                    draft.CurrentIssue = ContextMessages.AppendText(draft.CurrentIssue, trimmed, ContextMessages.MaxTextLength, out wasTruncated);
                    break;
                case VoiceActionKind.AddIdea:
                    AddListItem(draft.Ideas, trimmed, out wasTruncated, out isListLimit);
                    break;
                case VoiceActionKind.AddOpenIssue:
                    AddListItem(draft.OpenIssues, trimmed, out wasTruncated, out isListLimit);
                    break;
            }

            if (isListLimit)
            {
                ShowNotice($"一覧は最大 {ContextMessages.MaxListItems} 件までです", isWarning: true, k_DefaultNoticeDurationSeconds);
            }
            else
            {
                m_EditState.MarkDraftChanged();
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
            if (!m_EditState.IsEditing || m_EditState.IsSaving || m_EditState.Draft == null)
                return;

            var targetList = kind == SectionKind.Ideas ? m_EditState.Draft.Ideas : m_EditState.Draft.OpenIssues;
            if (index < 0 || index >= targetList.Count)
                return;

            // 1 回目で確認状態に切り替え、2 回目で実際に削除する（誤タップ防止・文字列一致も確認）。
            var itemText = targetList[index] ?? string.Empty;
            var isConfirmed = m_PendingDeleteSection == kind &&
                              m_PendingDeleteIndex == index &&
                              string.Equals(m_PendingDeleteItemText, itemText, StringComparison.Ordinal) &&
                              Time.unscaledTime < m_PendingDeleteUntilUnscaledTime;
            if (!isConfirmed)
            {
                m_PendingDeleteSection = kind;
                m_PendingDeleteIndex = index;
                m_PendingDeleteItemText = itemText;
                m_PendingDeleteUntilUnscaledTime = Time.unscaledTime + k_DeleteConfirmTimeoutSeconds;
                RefreshAllUi();
                return;
            }

            ClearPendingDelete();
            targetList.RemoveAt(index);
            m_EditState.MarkDraftChanged();
            RefreshAllUi();
        }

        void HandleSaveClicked()
        {
            ClearPendingDelete();
            var isConnected = m_Client != null && m_Client.IsConnected;
            if (!m_EditState.CanStartSave(isConnected, IsOwnedVoiceBusy))
                return;

            CancelActiveVoiceIfOwned();
            m_EditState.MarkSaveStarted();
            var sendResult = m_Client.SendSave(m_EditState.BaseRevision, m_EditState.Draft, out var wasTruncated);
            switch (sendResult)
            {
                case ContextSendResult.Sent:
                    if (wasTruncated)
                        ShowNotice("上限を超えた部分を切り詰めて保存します", isWarning: true, k_DefaultNoticeDurationSeconds);
                    break;
                case ContextSendResult.MessageTooLarge:
                    m_EditState.MarkSaveFailedToSend();
                    ShowNotice("内容が大きすぎるため保存できません（16 KB 上限）", isWarning: true, k_DefaultNoticeDurationSeconds);
                    break;
                default:
                    m_EditState.MarkSaveFailedToSend();
                    ShowNotice("PC につながっていないため保存できません", isWarning: true, k_DefaultNoticeDurationSeconds);
                    break;
            }

            RefreshAllUi();
        }

        void HandleRevertClicked()
        {
            CancelActiveVoiceIfOwned();
            ClearPendingDelete();
            m_EditState.ResetEdit();
            m_ExpandedSection = SectionKind.None;
            ClearNotice();
            RefreshAllUi();
        }

        void CancelActiveVoiceIfOwned()
        {
            if (m_ActiveVoiceAction == VoiceActionKind.None && !m_VoiceAwaitingStart)
                return;

            var shouldCancel = m_VoiceAwaitingStart ||
                               (m_VoiceInput != null && m_VoiceInput.state == VoiceInput.State.Listening);
            m_ActiveVoiceAction = VoiceActionKind.None;
            m_VoiceAwaitingStart = false;
            if (shouldCancel && m_VoiceInput != null)
                m_VoiceInput.CancelListening();
        }

        void ClearPendingDelete()
        {
            m_PendingDeleteSection = SectionKind.None;
            m_PendingDeleteIndex = -1;
            m_PendingDeleteItemText = string.Empty;
            m_PendingDeleteUntilUnscaledTime = 0f;
        }

        void ShowNotice(string text, bool isWarning, float durationSeconds)
        {
            m_NoticeMessage = text ?? string.Empty;
            m_NoticeIsWarning = isWarning;
            m_NoticeIsSticky = false;
            m_NoticeUntilUnscaledTime = Time.unscaledTime + durationSeconds;
        }

        void ShowStickyWarning(string text)
        {
            m_NoticeMessage = text ?? string.Empty;
            m_NoticeIsWarning = true;
            m_NoticeIsSticky = true;
            m_NoticeUntilUnscaledTime = float.PositiveInfinity;
        }

        void ClearNotice()
        {
            m_NoticeMessage = string.Empty;
            m_NoticeIsWarning = false;
            m_NoticeIsSticky = false;
            m_NoticeUntilUnscaledTime = 0f;
        }

        // ------------------------------------------------------------------
        // UI 構築
        // ------------------------------------------------------------------

        void BuildTopBar(RectTransform parent)
        {
            var bar = CreateImage("TopBar", parent, k_TopBarBgColor);
            var barHeight = k_ButtonHeight + 12f;
            var barLayoutElement = bar.gameObject.AddComponent<LayoutElement>();
            barLayoutElement.preferredHeight = barHeight;
            barLayoutElement.minHeight = barHeight;
            barLayoutElement.flexibleHeight = 0f;

            var rowLayout = bar.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.padding = new RectOffset(14, 12, 6, 6);
            rowLayout.spacing = 12f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = true;

            m_StatusLabel = CreateText("StatusLabel", bar.rectTransform, "接続中", 22f, TextAlignmentOptions.MidlineLeft);
            m_StatusLabel.color = k_StatusNormalColor;
            m_StatusLabel.textWrappingMode = TextWrappingModes.Normal;
            m_StatusLabel.enableAutoSizing = true;
            m_StatusLabel.fontSizeMin = 16f;
            m_StatusLabel.fontSizeMax = 22f;
            m_StatusLabel.overflowMode = TextOverflowModes.Ellipsis;
            m_StatusLabel.richText = false;
            var statusElement = m_StatusLabel.gameObject.AddComponent<LayoutElement>();
            statusElement.flexibleWidth = 1f;

            (m_IntegrateButton, m_IntegrateButtonLabel, _) = CreateButton(
                "IntegrateButton",
                bar.rectTransform,
                "いますぐ整理",
                23f,
                SettingsUiFactory.AccentNormal,
                SettingsUiFactory.AccentHighlighted,
                SettingsUiFactory.AccentPressed);
            var buttonElement = m_IntegrateButton.gameObject.AddComponent<LayoutElement>();
            buttonElement.preferredWidth = 220f;
            buttonElement.minWidth = 200f;
            buttonElement.preferredHeight = k_ButtonHeight;
            buttonElement.minHeight = k_ButtonHeight;
            buttonElement.flexibleWidth = 0f;
            m_IntegrateButton.onClick.AddListener(HandleIntegrateClicked);
        }

        void BuildNoticeBanner(RectTransform parent)
        {
            // ポーク中にスクロール領域の位置が上下しないよう、通知枠の高さを常に確保しておく。
            m_NoticeBannerImage = CreateImage("NoticeBanner", parent, k_NoticeEmptyBgColor);
            var layoutElement = m_NoticeBannerImage.gameObject.AddComponent<LayoutElement>();
            layoutElement.preferredHeight = 48f;
            layoutElement.minHeight = 48f;
            layoutElement.flexibleHeight = 0f;

            m_NoticeLabel = CreateText("NoticeLabel", m_NoticeBannerImage.rectTransform, string.Empty, 20f, TextAlignmentOptions.MidlineLeft);
            m_NoticeLabel.textWrappingMode = TextWrappingModes.Normal;
            m_NoticeLabel.enableAutoSizing = true;
            m_NoticeLabel.fontSizeMin = 16f;
            m_NoticeLabel.fontSizeMax = 20f;
            m_NoticeLabel.richText = false;
            SettingsUiFactory.Stretch(m_NoticeLabel.rectTransform, 14f, 14f, 4f, 4f);
        }

        void BuildScrollArea(RectTransform parent)
        {
            var scrollAreaRect = CreateUIObject("ScrollArea", parent);
            var areaElement = scrollAreaRect.gameObject.AddComponent<LayoutElement>();
            areaElement.flexibleHeight = 1f;
            areaElement.minHeight = 140f;

            var areaLayout = scrollAreaRect.gameObject.AddComponent<HorizontalLayoutGroup>();
            areaLayout.spacing = 10f;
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
            contentLayout.padding = new RectOffset(2, 2, 2, 8);
            contentLayout.spacing = 14f;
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
            scrollRect.scrollSensitivity = 35f;
            scrollRect.verticalScrollbar = scrollbar;
            scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.Permanent;
        }

        Scrollbar BuildVerticalScrollbar(RectTransform parent)
        {
            var trackImage = CreateImage("VerticalScrollbar", parent, SettingsUiFactory.ScrollTrackColor);
            trackImage.raycastTarget = true;
            var trackElement = trackImage.gameObject.AddComponent<LayoutElement>();
            trackElement.preferredWidth = 24f;
            trackElement.minWidth = 24f;
            trackElement.flexibleWidth = 0f;

            var slidingArea = CreateUIObject("SlidingArea", trackImage.rectTransform);
            SettingsUiFactory.Stretch(slidingArea, 2f, 2f, 2f, 2f);

            var handleImage = CreateImage("Handle", slidingArea, SettingsUiFactory.ScrollHandleColor);
            handleImage.raycastTarget = true;
            SettingsUiFactory.Stretch(handleImage.rectTransform, 0f, 0f, 0f, 0f);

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

            var valueLabel = CreateText("ValueText", card, k_EmptyPlaceholder, 23f, TextAlignmentOptions.TopLeft);
            valueLabel.color = SettingsUiFactory.TextMuted;
            valueLabel.textWrappingMode = TextWrappingModes.Normal;
            valueLabel.richText = false;

            var editPanelRect = CreateUIObject("EditPanel", card);
            var editPanelLayout = editPanelRect.gameObject.AddComponent<VerticalLayoutGroup>();
            editPanelLayout.spacing = 10f;
            editPanelLayout.childControlWidth = true;
            editPanelLayout.childControlHeight = true;
            editPanelLayout.childForceExpandWidth = true;
            editPanelLayout.childForceExpandHeight = false;

            var buttonRow = CreateUIObject("VoiceButtonsRow", editPanelRect);
            var rowElement = buttonRow.gameObject.AddComponent<LayoutElement>();
            rowElement.preferredHeight = k_ButtonHeight;
            rowElement.minHeight = k_ButtonHeight;
            var rowLayout = buttonRow.gameObject.AddComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 14f;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = true;
            rowLayout.childForceExpandHeight = true;

            var (replaceButton, replaceLabel, replaceImage) = CreateButton(
                "ReplaceVoiceButton",
                buttonRow,
                "話して置き換える",
                22f,
                SettingsUiFactory.AccentNormal,
                SettingsUiFactory.AccentHighlighted,
                SettingsUiFactory.AccentPressed);
            replaceButton.onClick.AddListener(() => HandleVoiceActionClicked(replaceAction));

            var (appendButton, appendLabel, appendImage) = CreateButton(
                "AppendVoiceButton",
                buttonRow,
                "話して足す",
                22f,
                SettingsUiFactory.ButtonNormal,
                SettingsUiFactory.ButtonHighlighted,
                SettingsUiFactory.ButtonPressed);
            appendButton.onClick.AddListener(() => HandleVoiceActionClicked(appendAction));

            var reasonLabel = CreateText("VoiceReason", editPanelRect, string.Empty, 20f, TextAlignmentOptions.MidlineLeft);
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

            var emptyLabel = CreateText("EmptyText", card, k_EmptyPlaceholder, 23f, TextAlignmentOptions.TopLeft);
            emptyLabel.color = SettingsUiFactory.TextMuted;
            emptyLabel.richText = false;

            var rowsParent = CreateUIObject("ItemsContainer", card);
            var rowsLayout = rowsParent.gameObject.AddComponent<VerticalLayoutGroup>();
            // 削除ボタン同士を十分離し、Poke での誤削除を防ぐ。
            rowsLayout.spacing = 18f;
            rowsLayout.childControlWidth = true;
            rowsLayout.childControlHeight = true;
            rowsLayout.childForceExpandWidth = true;
            rowsLayout.childForceExpandHeight = false;

            var editPanelRect = CreateUIObject("EditPanel", card);
            var editPanelLayout = editPanelRect.gameObject.AddComponent<VerticalLayoutGroup>();
            editPanelLayout.spacing = 10f;
            editPanelLayout.childControlWidth = true;
            editPanelLayout.childControlHeight = true;
            editPanelLayout.childForceExpandWidth = true;
            editPanelLayout.childForceExpandHeight = false;

            var (addButton, addLabel, addImage) = CreateButton(
                "AddVoiceButton",
                editPanelRect,
                "話して追加",
                22f,
                SettingsUiFactory.AccentNormal,
                SettingsUiFactory.AccentHighlighted,
                SettingsUiFactory.AccentPressed);
            var addElement = addButton.gameObject.AddComponent<LayoutElement>();
            addElement.preferredHeight = k_ButtonHeight;
            addElement.minHeight = k_ButtonHeight;
            addButton.onClick.AddListener(() => HandleVoiceActionClicked(addAction));

            var reasonLabel = CreateText("VoiceReason", editPanelRect, string.Empty, 20f, TextAlignmentOptions.MidlineLeft);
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
            rowLayout.spacing = 14f;
            rowLayout.childAlignment = TextAnchor.MiddleLeft;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = false;
            rowLayout.childForceExpandHeight = false;

            var textLabel = CreateText("Text", rowRect, string.Empty, 23f, TextAlignmentOptions.MidlineLeft);
            textLabel.color = SettingsUiFactory.TextPrimary;
            textLabel.textWrappingMode = TextWrappingModes.Normal;
            textLabel.richText = false;
            var textElement = textLabel.gameObject.AddComponent<LayoutElement>();
            textElement.flexibleWidth = 1f;
            textElement.minHeight = 44f;

            var (deleteButton, deleteLabel, _) = CreateButton(
                "DeleteButton",
                rowRect,
                k_DeleteLabel,
                20f,
                k_DeleteNormal,
                k_DeleteHighlighted,
                k_DeletePressed);
            deleteLabel.textWrappingMode = TextWrappingModes.Normal;
            deleteLabel.enableAutoSizing = true;
            deleteLabel.fontSizeMin = 16f;
            deleteLabel.fontSizeMax = 22f;

            var deleteElement = deleteButton.gameObject.AddComponent<LayoutElement>();
            deleteElement.preferredWidth = 188f;
            deleteElement.minWidth = 180f;
            deleteElement.preferredHeight = k_ButtonHeight;
            deleteElement.minHeight = k_ButtonHeight;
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
                DeleteButtonLabel = deleteLabel,
            };
        }

        RectTransform CreateSectionCard(RectTransform parent, string name)
        {
            var cardImage = CreateImage(name, parent, SettingsUiFactory.CardBackground);
            var layout = cardImage.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(18, 18, 14, 16);
            layout.spacing = 12f;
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
            headerElement.preferredHeight = k_ButtonHeight;
            headerElement.minHeight = k_ButtonHeight;

            var headerLayout = headerRect.gameObject.AddComponent<HorizontalLayoutGroup>();
            headerLayout.spacing = 12f;
            headerLayout.childAlignment = TextAnchor.MiddleLeft;
            headerLayout.childControlWidth = true;
            headerLayout.childControlHeight = true;
            headerLayout.childForceExpandWidth = false;
            headerLayout.childForceExpandHeight = true;

            var titleLabel = CreateText("Title", headerRect, heading, 26f, TextAlignmentOptions.MidlineLeft);
            titleLabel.fontStyle = FontStyles.Bold;
            titleLabel.color = k_TextHeaderColor;
            var titleElement = titleLabel.gameObject.AddComponent<LayoutElement>();
            titleElement.flexibleWidth = 1f;

            var counterLabel = CreateText("Counter", headerRect, string.Empty, 20f, TextAlignmentOptions.MidlineRight);
            counterLabel.color = SettingsUiFactory.TextMuted;
            var counterElement = counterLabel.gameObject.AddComponent<LayoutElement>();
            counterElement.preferredWidth = 112f;
            counterElement.flexibleWidth = 0f;
            counterLabel.gameObject.SetActive(false);

            var (editButton, editLabel, _) = CreateButton(
                "EditButton",
                headerRect,
                "編集",
                22f,
                SettingsUiFactory.ButtonNormal,
                SettingsUiFactory.ButtonHighlighted,
                SettingsUiFactory.ButtonPressed);
            var editElement = editButton.gameObject.AddComponent<LayoutElement>();
            editElement.preferredWidth = 132f;
            editElement.minWidth = 120f;
            editElement.preferredHeight = k_ButtonHeight;
            editElement.minHeight = k_ButtonHeight;
            editElement.flexibleWidth = 0f;
            editButton.onClick.AddListener(() => onEditClicked());

            return (counterLabel, editButton, editLabel);
        }

        void BuildBottomBar(RectTransform parent)
        {
            var barRect = CreateUIObject("BottomBar", parent);
            m_BottomBar = barRect.gameObject;
            var barElement = m_BottomBar.AddComponent<LayoutElement>();
            barElement.preferredHeight = k_ButtonHeight;
            barElement.minHeight = k_ButtonHeight;
            barElement.flexibleHeight = 0f;

            var layout = m_BottomBar.AddComponent<HorizontalLayoutGroup>();
            layout.spacing = 16f;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = true;

            (m_RevertButton, m_RevertButtonLabel, _) = CreateButton(
                "RevertButton",
                barRect,
                "元に戻す",
                24f,
                SettingsUiFactory.ButtonNormal,
                SettingsUiFactory.ButtonHighlighted,
                SettingsUiFactory.ButtonPressed);
            m_RevertButton.onClick.AddListener(HandleRevertClicked);

            (m_SaveButton, m_SaveButtonLabel, _) = CreateButton(
                "SaveButton",
                barRect,
                "保存",
                24f,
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

            var doc = m_EditState.GetDisplayedDocument();
            var canOpenEditor = m_EditState.IsEditing ||
                                (m_Client != null && m_Client.IsConnected && m_EditState.LatestServerState != null);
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
            var latestState = m_EditState.LatestServerState;

            m_StatusLabel.text = ContextMessages.FormatStatusLine(isConnected, hasFailed, latestState);
            m_StatusLabel.color = !isConnected && hasFailed ? k_StatusWarningColor : k_StatusNormalColor;

            var isIntegrating = latestState != null && latestState.Integrating;
            var canIntegrate = isConnected && !isIntegrating && !m_IsIntegratePending;
            SetButtonInteractable(m_IntegrateButton, m_IntegrateButtonLabel, canIntegrate);
            m_IntegrateButtonLabel.text = isIntegrating || m_IsIntegratePending ? "整理中…" : "いますぐ整理";
        }

        void RefreshNoticeBanner()
        {
            var hasNotice = !string.IsNullOrEmpty(m_NoticeMessage);
            m_NoticeLabel.text = hasNotice ? m_NoticeMessage : string.Empty;
            m_NoticeBannerImage.color = !hasNotice
                ? k_NoticeEmptyBgColor
                : (m_NoticeIsWarning ? k_NoticeWarningBgColor : k_NoticeInfoBgColor);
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
            var isExpanded = m_EditState.IsEditing && m_ExpandedSection == view.Kind;
            var text = value ?? string.Empty;
            var isEmpty = text.Length == 0;

            view.ValueLabel.text = isEmpty ? k_EmptyPlaceholder : text;
            view.ValueLabel.color = isEmpty ? SettingsUiFactory.TextMuted : SettingsUiFactory.TextPrimary;

            SetButtonInteractable(view.EditButton, view.EditButtonLabel, canOpenEditor && !m_EditState.IsSaving);
            view.EditButtonLabel.text = isExpanded ? "閉じる" : "編集";
            view.CounterLabel.gameObject.SetActive(isExpanded);
            if (isExpanded)
                view.CounterLabel.text = $"{ContextMessages.CountCodePoints(text)}/{ContextMessages.MaxTextLength}";

            view.EditPanel.SetActive(isExpanded);
            if (!isExpanded)
                return;

            var canVoiceEdit = voiceAvailable && !m_EditState.IsSaving;
            ApplyVoiceButtonState(view.ReplaceButton, view.ReplaceLabel, view.ReplaceImage, "話して置き換える", replaceAction, canVoiceEdit);
            ApplyVoiceButtonState(view.AppendButton, view.AppendLabel, view.AppendImage, "話して足す", appendAction, canVoiceEdit);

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
            var isExpanded = m_EditState.IsEditing && m_ExpandedSection == view.Kind;
            var count = items != null ? items.Count : 0;

            SetButtonInteractable(view.EditButton, view.EditButtonLabel, canOpenEditor && !m_EditState.IsSaving);
            view.EditButtonLabel.text = isExpanded ? "閉じる" : "編集";
            view.CounterLabel.gameObject.SetActive(isExpanded);
            if (isExpanded)
                view.CounterLabel.text = $"{count}/{ContextMessages.MaxListItems} 件";

            view.EmptyLabel.gameObject.SetActive(count == 0);

            while (view.Rows.Count < count)
                view.Rows.Add(CreateListItemRow(view, view.Rows.Count));

            var now = Time.unscaledTime;
            for (var i = 0; i < view.Rows.Count; i++)
            {
                var row = view.Rows[i];
                var active = i < count;
                row.Root.SetActive(active);
                if (!active)
                    continue;

                var itemText = items[i] ?? string.Empty;
                row.TextLabel.text = "・ " + itemText;
                row.DeleteButton.gameObject.SetActive(isExpanded);
                if (!isExpanded)
                    continue;

                var isArmed = m_PendingDeleteSection == view.Kind &&
                              m_PendingDeleteIndex == i &&
                              string.Equals(m_PendingDeleteItemText, itemText, StringComparison.Ordinal) &&
                              now < m_PendingDeleteUntilUnscaledTime;
                row.DeleteButtonLabel.text = isArmed ? k_DeleteConfirmLabel : k_DeleteLabel;
                SettingsUiFactory.ApplyButtonColors(
                    row.DeleteButton,
                    isArmed ? k_DeleteConfirmNormal : k_DeleteNormal,
                    isArmed ? k_DeleteConfirmHighlighted : k_DeleteHighlighted,
                    isArmed ? k_DeleteConfirmPressed : k_DeletePressed);
                SetButtonInteractable(row.DeleteButton, row.DeleteButtonLabel, !m_EditState.IsSaving);
            }

            view.EditPanel.SetActive(isExpanded);
            if (!isExpanded)
                return;

            var isFull = count >= ContextMessages.MaxListItems;
            var canAdd = voiceAvailable && !isFull && !m_EditState.IsSaving;
            ApplyVoiceButtonState(view.AddButton, view.AddLabel, view.AddImage, "話して追加", addAction, canAdd);

            var reason = isFull ? $"一覧は最大 {ContextMessages.MaxListItems} 件までです" : voiceReason;
            var showReason = !string.IsNullOrEmpty(reason);
            view.ReasonLabel.gameObject.SetActive(showReason);
            if (showReason)
                view.ReasonLabel.text = reason;
        }

        void RefreshBottomBar()
        {
            m_BottomBar.SetActive(m_EditState.IsEditing);
            if (!m_EditState.IsEditing)
                return;

            var isConnected = m_Client != null && m_Client.IsConnected;
            var isOwnedVoiceBusy = IsOwnedVoiceBusy;
            var canSave = m_EditState.CanStartSave(isConnected, isOwnedVoiceBusy);
            SetButtonInteractable(m_SaveButton, m_SaveButtonLabel, canSave);
            if (m_EditState.IsSaving)
                m_SaveButtonLabel.text = "保存中…";
            else if (isOwnedVoiceBusy)
                m_SaveButtonLabel.text = "認識完了待ち…";
            else
                m_SaveButtonLabel.text = "保存";

            SetButtonInteractable(m_RevertButton, m_RevertButtonLabel, !m_EditState.IsSaving && !isOwnedVoiceBusy);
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
                SetButtonInteractable(button, label, true);
                label.text = "聞き取り中…（押して終了）";
                background.color = k_VoiceListeningTint;
                return;
            }

            if (isThisAction && voiceState == VoiceInput.State.Recognizing)
            {
                SetButtonInteractable(button, label, false);
                label.text = "認識中…";
                background.color = k_VoiceRecognizingTint;
                return;
            }

            var anotherActionBusy = m_ActiveVoiceAction != VoiceActionKind.None && !isThisAction;
            var interactable = canStart && !anotherActionBusy && !m_VoiceAwaitingStart && voiceState == VoiceInput.State.Idle;
            SetButtonInteractable(button, label, interactable);
            label.text = idleLabel;
            background.color = Color.white;
        }

        static void SetButtonInteractable(Button button, TMP_Text label, bool interactable)
        {
            if (button != null)
                button.interactable = interactable;
            if (label != null)
                label.color = interactable ? SettingsUiFactory.TextPrimary : k_TextDisabledColor;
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
            label.color = SettingsUiFactory.TextPrimary;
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
            SettingsUiFactory.ApplyButtonColors(button, normal, highlighted, pressed);

            var navigation = button.navigation;
            navigation.mode = Navigation.Mode.None;
            button.navigation = navigation;

            var label = CreateText("Label", image.transform, text, fontSize, TextAlignmentOptions.Center);
            SettingsUiFactory.Stretch(label.rectTransform, 10f, 10f, 4f, 4f);
            label.fontStyle = FontStyles.Bold;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            return (button, label, image);
        }
    }
}
