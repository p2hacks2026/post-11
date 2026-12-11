using System;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace Nspire.Chat
{
    public enum NspireMicState { Idle, Listening, Recognizing }

    /// <summary>
    /// 「AIチャット」ウィンドウ (空間に浮かぶ板)。見た目は起動時にコードで組み立てるので、
    /// 空の GameObject にこのコンポーネントを付けるだけで出る (プレハブや画像は不要)。
    ///
    /// - 何も話していないとき: 真ん中に「なんでも相談にのるよ！」と入力欄
    /// - 話し始めると: 入力欄が下へ移り、上から順に吹き出しが並ぶ (自分 = 灰色、AI = 白)
    /// - AI の返事は NspireStreamingText で、うすい色からふわっと濃くなりながら流れて出る
    ///
    /// AI とのやりとりはこのクラスでは行わない (NspireChatSession がつなぐ)。
    /// 文字入力・マイク・閉じるの操作は、イベント (submitted / micPressed / closePressed) で外へ知らせる。
    /// </summary>
    [DisallowMultipleComponent]
    public class NspireChatWindow : MonoBehaviour
    {
        [Header("文言")]
        public string title = "AIチャット";
        public string emptyMessage = "大丈夫？いつでも相談のるよ！";
        public string placeholder = "相談する";
        public string thinkingLabel = "考え中";
        public string listeningPlaceholder = "聞き取ってます";
        public string recognizingPlaceholder = "聞き取ってます";

        [Header("大きさ")]
        [Tooltip("キャンバスの 1 単位の大きさ (m)。初期値でウィンドウの幅は約 44cm")]
        public float metersPerUnit = 0.0007f;
        public Vector2 size = new Vector2(624f, 432f);

        [Header("色")]
        public Color titleBarColor = new Color32(12, 15, 48, 255);
        public Color bodyColor = new Color32(240, 240, 240, 255);
        public Color borderColor = new Color32(130, 130, 130, 255);
        [Tooltip("自分の吹き出し (右寄せ)")]
        public Color userBubbleColor = Color.white;
        [Tooltip("AI の返事の背景。初期値は透明 (板なしで文字だけ)")]
        public Color aiBubbleColor = new Color(1f, 1f, 1f, 0f);
        public Color textColor = Color.black;
        public Color placeholderColor = new Color32(180, 180, 180, 255);
        public Color iconColor = new Color32(60, 60, 60, 255);
        [Tooltip("聞き取り中のマイクの色")]
        public Color listeningColor = new Color32(60, 60, 60, 255);

        [Header("その他")]
        [Tooltip("日本語の TMP フォント。空なら端末のフォントから作る (NspireChatFonts)")]
        public TMP_FontAsset fontOverride;
        [Tooltip("マウス用の GraphicRaycaster を付ける。XR ではアプリ側の Raycaster (TrackedDeviceGraphicRaycaster など) を Canvas に付ける")]
        public bool addGraphicRaycaster = true;
        [Tooltip("× を押したら自分で閉じる (false なら closePressed を知らせるだけ)")]
        public bool closeOnCloseButton = true;
        [Tooltip("起動時に開いておく")]
        public bool openOnStart;
        [Tooltip("開く / 閉じるアニメーションの秒数")]
        public float popSeconds = 0.5f;
        [Tooltip("送ったとき、入力欄の文字が吹き出しになって会話の位置まで上がっていく秒数")]
        public float sendFlySeconds = 0.5f;

        /// <summary>文字が送られた (入力欄で決定 / Submit)。</summary>
        public event Action<string> submitted;
        /// <summary>マイクのボタンが押された。</summary>
        public event Action micPressed;
        /// <summary>× が押された。</summary>
        public event Action closePressed;
        /// <summary>開いた / 閉じた。</summary>
        public event Action<bool> openChanged;

        public Canvas Canvas { get; private set; }
        public bool IsOpen { get; private set; }
        /// <summary>true の間は送れない (AI が返事をしている間など)。入力はできる。</summary>
        public bool SubmitLocked { get; set; }
        public bool HasMessages => _content && _content.childCount > 0;

        RectTransform _root, _content, _inputBar, _messagesArea, _inputTextArea;
        CanvasGroup _group;
        Image _micIcon, _bigMicIcon;
        CanvasGroup _inlineMicGroup, _bigMicGroup;
        RectTransform _bigMic;
        TMP_Text _emptyLabel, _placeholderText;
        TMP_InputField _input;
        ScrollRect _scroll;
        TMP_FontAsset _font;
        bool _built, _chatLayout, _stickToBottom;
        float _layoutT, _openT;
        NspireMicState _mic;

        const float k_Title = 40f;
        /// <summary>タイトルバーの高さ (キャンバスの単位)。窓をつかむ所をタイトルバーだけにするときなどに。</summary>
        public const float TitleBarHeight = k_Title;
        const float k_InputH = 39f;
        const float k_InputMargin = 25f;
        const float k_InputBottom = 20f;
        // 最初 (会話の前) の配置: 文 → マイク → 入力欄
        const float k_EmptyLabelTop = 150f;
        const float k_BigMicTop = 209f;
        const float k_BigMicSize = 48f;
        const float k_EmptyInputTop = 277f;

        void Awake()
        {
            EnsureBuilt();
            if (!openOnStart)
            {
                _openT = 0f;
                ApplyOpen();
                _root.gameObject.SetActive(false);
            }
            else
            {
                IsOpen = true;
                _openT = 1f;
                ApplyOpen();
            }
        }

        // ───────────── 公開の操作 ─────────────

        public void Open()
        {
            EnsureBuilt();
            if (IsOpen) return;
            IsOpen = true;
            _root.gameObject.SetActive(true);
            openChanged?.Invoke(true);
        }

        public void Close()
        {
            if (!IsOpen) return;
            IsOpen = false;
            if (_input) _input.DeactivateInputField();
            openChanged?.Invoke(false);
        }

        /// <summary>会話を消して、最初の「なんでも相談にのるよ！」に戻す。</summary>
        public void ClearMessages()
        {
            EnsureBuilt();
            for (var i = _content.childCount - 1; i >= 0; i--) Destroy(_content.GetChild(i).gameObject);
            _chatLayout = false;
        }

        /// <summary>入力欄に文字を入れる (送らない)。</summary>
        public void SetInputText(string text)
        {
            EnsureBuilt();
            _input.text = text ?? string.Empty;
        }

        /// <summary>文字を送る (入力欄で決定したのと同じ)。音声入力の結果などに使う。</summary>
        public void Submit(string text)
        {
            text = text?.Trim();
            if (string.IsNullOrEmpty(text) || SubmitLocked) return;
            _input.text = string.Empty;
            submitted?.Invoke(text);
        }

        /// <summary>自分の吹き出しを足す。</summary>
        public void AddUserMessage(string text)
        {
            EnsureBuilt();
            var b = CreateBubble(userBubbleColor, false);
            b.text.text = text;
            b.MarkDirty();
            _chatLayout = true;
            ScrollToBottom();
            StartSendFlight(b, text);
        }

        /// <summary>AI の吹き出しを足す。はじめは「考え中」が出て、Append で文字が届くと流れて出る。</summary>
        public NspireChatReply BeginReply()
        {
            EnsureBuilt();
            var b = CreateBubble(aiBubbleColor, true);
            if (_flights.Count > 0)
            {
                // 送った吹き出しが上がりきるまで「考え中」は出さない
                var g = b.gameObject.AddComponent<CanvasGroup>();
                g.alpha = 0f;
                _waitingForFlight.Add(g);
            }
            var stream = b.text.gameObject.AddComponent<NspireStreamingText>();
            stream.enabled = false;
            stream.textChanged += () => { b.MarkDirty(); if (_stickToBottom) ScrollToBottom(); };
            _chatLayout = true;
            ScrollToBottom();
            return new NspireChatReply(this, b, stream);
        }

        /// <summary>AI の吹き出しを、流さずにすぐ全部出す。</summary>
        public void AddAssistantMessage(string text)
        {
            var r = BeginReply();
            r.Append(text);
            r.Complete();
            r.Stream.ShowAllImmediately();
        }

        public void SetMicState(NspireMicState state)
        {
            _mic = state;
            if (!_built) return;
            var ic = state == NspireMicState.Listening ? listeningColor : state == NspireMicState.Recognizing ? placeholderColor : iconColor;
            _micIcon.color = ic;
            _bigMicIcon.color = ic;
            _placeholderText.text = state == NspireMicState.Listening ? listeningPlaceholder : state == NspireMicState.Recognizing ? recognizingPlaceholder : placeholder;
        }

        /// <summary>開閉・配置のアニメーションを今すぐ終わらせる (アニメーションなしで出したいとき / エディターの確認用)。</summary>
        public void SnapAnimations()
        {
            EnsureBuilt();
            _root.gameObject.SetActive(true);
            _openT = IsOpen ? 1f : 0f;
            _layoutT = _chatLayout ? 1f : 0f;
            ApplyOpen();
            ApplyLayout();
            UpdateFlights(sendFlySeconds + 1f);
            if (!IsOpen) _root.gameObject.SetActive(false);
        }

        internal string ThinkingLabel => thinkingLabel;
        internal void OnReplyTextChanged() { if (_stickToBottom) ScrollToBottom(); }

        // ───────────── 毎フレーム ─────────────

        void Update() => Tick(Time.unscaledDeltaTime);

        /// <summary>時間を進める (ふだんは Update が呼ぶ。エディターで動画を作るときにも使う)。</summary>
        public void Tick(float dt)
        {
            if (!_built) return;

            // 開く / 閉じる
            var targetOpen = IsOpen ? 1f : 0f;
            if (!Mathf.Approximately(_openT, targetOpen))
            {
                _openT = Mathf.MoveTowards(_openT, targetOpen, dt / Mathf.Max(0.01f, popSeconds));
                ApplyOpen();
                if (!IsOpen && _openT <= 0f) _root.gameObject.SetActive(false);
            }

            // 最初の真ん中の配置 → 会話中の配置 (入力欄が下へ)
            var targetLayout = _chatLayout ? 1f : 0f;
            if (!Mathf.Approximately(_layoutT, targetLayout))
            {
                _layoutT = Mathf.MoveTowards(_layoutT, targetLayout, dt / 0.35f);
                ApplyLayout();
            }

            UpdateFlights(dt);

            // 下までスクロールしているときは、新しい文字が来ても下に付いていく
            _stickToBottom = _scroll.verticalNormalizedPosition <= 0.02f || _content.rect.height <= _scroll.viewport.rect.height + 1f;
        }

        void ApplyOpen()
        {
            var t = _openT;
            var e = IsOpen ? 1f - Mathf.Pow(1f - t, 3f) : t * t;
            // 開くときは少しはねる
            var s = IsOpen ? Mathf.LerpUnclamped(0.86f, 1f, BackOut(t)) : Mathf.Lerp(0.9f, 1f, e);
            _root.localScale = Vector3.one * s;
            _group.alpha = e;
            _group.blocksRaycasts = IsOpen;
        }

        static float BackOut(float t)
        {
            const float c1 = 1.4f, c3 = c1 + 1f;
            var u = t - 1f;
            return 1f + c3 * u * u * u + c1 * u * u;
        }

        void ApplyLayout()
        {
            var t = _layoutT * _layoutT * (3f - 2f * _layoutT);
            var centeredTop = k_EmptyInputTop;
            var chatTop = size.y - k_InputBottom - k_InputH;
            var top = Mathf.Lerp(centeredTop, chatTop, t);
            _inputBar.anchoredPosition = new Vector2(0f, -top);
            // 最初は真ん中の大きいマイク、会話がはじまったら入力欄の中のマイク
            var fadeOut = 1f - Mathf.Clamp01(t * 2.5f);
            _emptyLabel.alpha = fadeOut;
            _emptyLabel.gameObject.SetActive(t < 0.99f);
            _bigMicGroup.alpha = fadeOut;
            _bigMicGroup.blocksRaycasts = t < 0.5f;
            _bigMic.gameObject.SetActive(t < 0.99f);
            _inlineMicGroup.alpha = Mathf.Clamp01((t - 0.5f) * 2f);
            _inlineMicGroup.blocksRaycasts = t >= 0.5f;
            _messagesArea.gameObject.SetActive(t > 0.01f);
        }

        // ── 送ったときのアニメーション: 入力欄の文字が吹き出しになって、会話の位置まで上がっていく ──

        class Flight
        {
            public RectTransform rect;
            public Image background;
            public RectTransform target;
            public CanvasGroup targetGroup;
            public Vector2 startPos, startSize;
            public float t;
        }

        readonly System.Collections.Generic.List<Flight> _flights = new System.Collections.Generic.List<Flight>();
        readonly System.Collections.Generic.List<CanvasGroup> _waitingForFlight = new System.Collections.Generic.List<CanvasGroup>();

        void StartSendFlight(NspireChatBubble target, string text)
        {
            if (sendFlySeconds <= 0f || !_inputTextArea) return;
            var group = target.gameObject.AddComponent<CanvasGroup>();
            group.alpha = 0f;

            // 飛んでいく吹き出し (レイアウトの外に置く)
            var img = NewImage("SendFlight", _root, userBubbleColor);
            NspireChatGraphics.SetRounded(img, 6f);
            img.raycastTarget = false;
            var rt = img.rectTransform;
            rt.anchorMin = rt.anchorMax = new Vector2(0.5f, 0.5f);
            rt.pivot = new Vector2(0f, 1f);
            var t = NewText("Text", rt, text, 14f, textColor);
            t.alignment = TextAlignmentOptions.TopLeft;
            t.textWrappingMode = TextWrappingModes.Normal;
            t.lineSpacing = 8f;
            t.rectTransform.anchorMin = new Vector2(0f, 1f);
            t.rectTransform.anchorMax = new Vector2(0f, 1f);
            t.rectTransform.pivot = new Vector2(0f, 1f);
            t.rectTransform.anchoredPosition = new Vector2(target.padding.x, -target.padding.y);
            t.rectTransform.sizeDelta = new Vector2(target.maxWidth - target.padding.x * 2f, 200f);
            rt.SetAsLastSibling();

            // 出発点: 入力欄の文字の位置 (文字の左端が入力欄の文字の左端に重なるように)
            Canvas.ForceUpdateCanvases();
            var area = LocalRect(_inputTextArea);
            var h = target.preferredHeight > 0f ? target.preferredHeight : 26f;
            var f = new Flight
            {
                rect = rt,
                background = img,
                target = (RectTransform)target.transform,
                targetGroup = group,
                startPos = new Vector2(area.xMin - target.padding.x, area.center.y + h * 0.5f),
                startSize = new Vector2(area.width + target.padding.x * 2f, h),
            };
            _flights.Add(f);
            UpdateFlight(f, 0f);
        }

        void UpdateFlights(float dt)
        {
            for (var i = _flights.Count - 1; i >= 0; i--)
            {
                var f = _flights[i];
                if (!f.target || !f.rect)
                {
                    if (f.rect) Destroy(f.rect.gameObject);
                    _flights.RemoveAt(i);
                    continue;
                }
                f.t += dt / Mathf.Max(0.01f, sendFlySeconds);
                if (f.t >= 1f)
                {
                    f.targetGroup.alpha = 1f;
                    DestroyImmediateSafe(f.targetGroup);
                    DestroyImmediateSafe(f.rect.gameObject);
                    _flights.RemoveAt(i);
                    continue;
                }
                UpdateFlight(f, f.t);
            }

            if (_flights.Count == 0 && _waitingForFlight.Count > 0)
            {
                foreach (var g in _waitingForFlight)
                {
                    if (!g) continue;
                    g.alpha = 1f;
                    DestroyImmediateSafe(g);
                }
                _waitingForFlight.Clear();
            }
        }

        void UpdateFlight(Flight f, float t)
        {
            // 速く出て、ゆっくり止まる
            var e = 1f - Mathf.Pow(1f - Mathf.Clamp01(t), 3f);
            var end = LocalRect(f.target);
            var endPos = new Vector2(end.xMin, end.yMax);
            f.rect.anchoredPosition = Vector2.LerpUnclamped(f.startPos, endPos, e) - _root.rect.center;
            f.rect.sizeDelta = Vector2.LerpUnclamped(f.startSize, end.size, e);
            // 板は最初は入力欄にとけていて、上がりながら色が付く
            var c = userBubbleColor;
            c.a *= Mathf.Clamp01(t / 0.35f);
            f.background.color = c;
        }

        Rect LocalRect(RectTransform rt)
        {
            var corners = new Vector3[4];
            rt.GetWorldCorners(corners);
            var a = (Vector2)_root.InverseTransformPoint(corners[0]);
            var b = (Vector2)_root.InverseTransformPoint(corners[2]);
            return Rect.MinMaxRect(Mathf.Min(a.x, b.x), Mathf.Min(a.y, b.y), Mathf.Max(a.x, b.x), Mathf.Max(a.y, b.y));
        }

        static void DestroyImmediateSafe(UnityEngine.Object o)
        {
            if (!o) return;
            if (Application.isPlaying) Destroy(o); else DestroyImmediate(o);
        }

        void ScrollToBottom()
        {
            Canvas.ForceUpdateCanvases();
            _scroll.verticalNormalizedPosition = 0f;
            _stickToBottom = true;
        }

        // ───────────── 組み立て ─────────────

        /// <summary>見た目を組み立てる (Awake で自動。エディターの確認用に外からも呼べる)。</summary>
        public void EnsureBuilt()
        {
            if (_built) return;
            _built = true;
            _font = fontOverride ? fontOverride : NspireChatFonts.Get();

            // Canvas はこの GameObject に付ける。中身は子の "Window" に作る (開閉の拡大縮小用)。
            var rt = gameObject.GetComponent<RectTransform>();
            if (!rt) rt = gameObject.AddComponent<RectTransform>();
            Canvas = gameObject.GetComponent<Canvas>();
            if (!Canvas) Canvas = gameObject.AddComponent<Canvas>();
            Canvas.renderMode = RenderMode.WorldSpace;
            if (!Canvas.worldCamera) Canvas.worldCamera = Camera.main;
            var scaler = gameObject.GetComponent<CanvasScaler>();
            if (!scaler) scaler = gameObject.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 3f;
            if (addGraphicRaycaster && !gameObject.GetComponent<GraphicRaycaster>()) gameObject.AddComponent<GraphicRaycaster>();
            rt.sizeDelta = size;
            rt.localScale = Vector3.one * metersPerUnit;

            _root = NewRect("Window", rt);
            Stretch(_root);
            _group = _root.gameObject.AddComponent<CanvasGroup>();

            // 本体
            var body = NewImage("Body", _root, bodyColor);
            NspireChatGraphics.SetRounded(body, 6f);
            Stretch(body.rectTransform);

            // タイトルバー
            var bar = NewImage("TitleBar", _root, titleBarColor);
            NspireChatGraphics.SetTopRounded(bar, 6f);
            bar.raycastTarget = false;
            TopStrip(bar.rectTransform, 0f, k_Title);

            var titleText = NewText("Title", bar.rectTransform, title, 15f, Color.white);
            titleText.alignment = TextAlignmentOptions.MidlineLeft;
            Stretch(titleText.rectTransform);
            titleText.rectTransform.offsetMin = new Vector2(20f, 0f);
            titleText.rectTransform.offsetMax = new Vector2(-60f, 0f);

            var closeGo = NewImage("CloseButton", bar.rectTransform, new Color(1f, 1f, 1f, 0f));
            var crt = closeGo.rectTransform;
            crt.anchorMin = crt.anchorMax = new Vector2(1f, 0.5f);
            crt.pivot = new Vector2(1f, 0.5f);
            crt.sizeDelta = new Vector2(44f, 40f);
            crt.anchoredPosition = new Vector2(-6f, 0f);
            closeGo.raycastTarget = true;
            var closeBtn = closeGo.gameObject.AddComponent<Button>();
            closeBtn.transition = Selectable.Transition.None;
            closeBtn.onClick.AddListener(() =>
            {
                closePressed?.Invoke();
                if (closeOnCloseButton) Close();
            });
            var cross = NewImage("Icon", crt, Color.white);
            cross.sprite = NspireChatGraphics.Cross();
            cross.raycastTarget = false;
            var xrt = cross.rectTransform;
            xrt.anchorMin = xrt.anchorMax = new Vector2(0.5f, 0.5f);
            xrt.sizeDelta = new Vector2(24f, 24f);

            // 枠線 (いちばん上に重ねる)
            var border = NewImage("Border", _root, borderColor);
            NspireChatGraphics.SetRoundedRing(border, 6f, 1f);
            border.raycastTarget = false;
            Stretch(border.rectTransform);

            // 会話の一覧
            _messagesArea = NewRect("Messages", _root);
            _messagesArea.anchorMin = new Vector2(0f, 0f);
            _messagesArea.anchorMax = new Vector2(1f, 1f);
            _messagesArea.offsetMin = new Vector2(1f, k_InputBottom + k_InputH + 10f);
            _messagesArea.offsetMax = new Vector2(-1f, -k_Title - 6f);
            _messagesArea.SetSiblingIndex(border.transform.GetSiblingIndex());
            var viewport = NewRect("Viewport", _messagesArea);
            Stretch(viewport);
            viewport.gameObject.AddComponent<RectMask2D>();
            var vpImg = viewport.gameObject.AddComponent<Image>();
            vpImg.color = new Color(1f, 1f, 1f, 0f); // スクロールの当たり判定用 (見えない)
            _content = NewRect("Content", viewport);
            _content.anchorMin = new Vector2(0f, 1f);
            _content.anchorMax = new Vector2(1f, 1f);
            _content.pivot = new Vector2(0.5f, 1f);
            _content.sizeDelta = Vector2.zero;
            var vlg = _content.gameObject.AddComponent<VerticalLayoutGroup>();
            vlg.padding = new RectOffset(26, 26, 24, 10);
            vlg.spacing = 16f;
            // 自分の吹き出しは右寄せ。AI の返事は横幅いっぱい (文字は左から) なので左に見える
            vlg.childAlignment = TextAnchor.UpperRight;
            vlg.childControlWidth = vlg.childControlHeight = true;
            vlg.childForceExpandWidth = vlg.childForceExpandHeight = false;
            var fitter = _content.gameObject.AddComponent<ContentSizeFitter>();
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;
            _scroll = _messagesArea.gameObject.AddComponent<ScrollRect>();
            _scroll.viewport = viewport;
            _scroll.content = _content;
            _scroll.horizontal = false;
            _scroll.movementType = ScrollRect.MovementType.Clamped;
            _scroll.scrollSensitivity = 20f;

            // 最初の真ん中の文
            _emptyLabel = NewText("EmptyMessage", _root, emptyMessage, 22f, textColor);
            _emptyLabel.alignment = TextAlignmentOptions.Center;
            _emptyLabel.fontStyle = FontStyles.Bold;
            TopStrip(_emptyLabel.rectTransform, k_EmptyLabelTop, 46f);

            // 最初の真ん中のマイク
            var big = NewImage("BigMicButton", _root, Color.white);
            NspireChatGraphics.SetRounded(big, 7f);
            _bigMic = big.rectTransform;
            _bigMic.anchorMin = _bigMic.anchorMax = new Vector2(0.5f, 1f);
            _bigMic.pivot = new Vector2(0.5f, 1f);
            _bigMic.sizeDelta = new Vector2(k_BigMicSize, k_BigMicSize);
            _bigMic.anchoredPosition = new Vector2(0f, -k_BigMicTop);
            var bigRing = NewImage("Outline", _bigMic, new Color32(150, 150, 150, 255));
            NspireChatGraphics.SetRoundedRing(bigRing, 7f, 1f);
            bigRing.raycastTarget = false;
            Stretch(bigRing.rectTransform);
            var bigBtn = big.gameObject.AddComponent<Button>();
            bigBtn.transition = Selectable.Transition.None;
            bigBtn.onClick.AddListener(() => micPressed?.Invoke());
            _bigMicIcon = NewImage("Icon", _bigMic, iconColor);
            _bigMicIcon.sprite = NspireChatGraphics.Mic();
            _bigMicIcon.raycastTarget = false;
            var birt = _bigMicIcon.rectTransform;
            birt.anchorMin = birt.anchorMax = new Vector2(0.5f, 0.5f);
            birt.sizeDelta = new Vector2(32f, 32f);
            _bigMicGroup = big.gameObject.AddComponent<CanvasGroup>();

            // 入力欄
            BuildInput();

            _messagesArea.SetSiblingIndex(border.transform.GetSiblingIndex());
            SetMicState(_mic);
            ApplyLayout();
        }

        void BuildInput()
        {
            var barImg = NewImage("InputBar", _root, Color.white);
            NspireChatGraphics.SetRounded(barImg, 8f);
            _inputBar = barImg.rectTransform;
            _inputBar.anchorMin = new Vector2(0f, 1f);
            _inputBar.anchorMax = new Vector2(1f, 1f);
            _inputBar.pivot = new Vector2(0.5f, 1f);
            _inputBar.sizeDelta = new Vector2(-k_InputMargin * 2f, k_InputH);
            var ring = NewImage("Outline", _inputBar, new Color32(150, 150, 150, 255));
            NspireChatGraphics.SetRoundedRing(ring, 8f, 1f);
            ring.raycastTarget = false;
            Stretch(ring.rectTransform);

            var area = NewRect("TextArea", _inputBar);
            Stretch(area);
            area.offsetMin = new Vector2(10f, 4f);
            area.offsetMax = new Vector2(-44f, -4f);
            area.gameObject.AddComponent<RectMask2D>();
            _inputTextArea = area;

            var ph = NewText("Placeholder", area, placeholder, 15f, placeholderColor);
            ph.alignment = TextAlignmentOptions.MidlineLeft;
            ph.textWrappingMode = TextWrappingModes.NoWrap;
            Stretch(ph.rectTransform);
            _placeholderText = ph;

            var txt = NewText("Text", area, "", 15f, textColor);
            txt.alignment = TextAlignmentOptions.MidlineLeft;
            txt.textWrappingMode = TextWrappingModes.NoWrap;
            Stretch(txt.rectTransform);

            _input = _inputBar.gameObject.AddComponent<TMP_InputField>();
            _input.textViewport = area;
            _input.textComponent = txt;
            _input.placeholder = ph;
            _input.lineType = TMP_InputField.LineType.SingleLine;
            _input.richText = false;
            _input.onFocusSelectAll = false;
            _input.shouldHideSoftKeyboard = false;
            _input.shouldHideMobileInput = true;
            _input.caretColor = textColor;
            _input.customCaretColor = true;
            _input.caretWidth = 2;
            _input.selectionColor = new Color(0.4f, 0.6f, 1f, 0.35f);
            if (_font) _input.fontAsset = _font;
            _input.pointSize = 15f;
            _input.onSubmit.AddListener(Submit);   // 端末のソフトキーボードの「完了」でも呼ばれる

            var micImg = NewImage("MicButton", _inputBar, new Color(1f, 1f, 1f, 0f));
            var mrt = micImg.rectTransform;
            mrt.anchorMin = mrt.anchorMax = new Vector2(1f, 0.5f);
            mrt.pivot = new Vector2(1f, 0.5f);
            mrt.sizeDelta = new Vector2(40f, 36f);
            mrt.anchoredPosition = new Vector2(-2f, 0f);
            _inlineMicGroup = micImg.gameObject.AddComponent<CanvasGroup>();
            var micBtn = micImg.gameObject.AddComponent<Button>();
            micBtn.transition = Selectable.Transition.None;
            micBtn.onClick.AddListener(() => micPressed?.Invoke());
            _micIcon = NewImage("Icon", mrt, iconColor);
            _micIcon.sprite = NspireChatGraphics.Mic();
            _micIcon.raycastTarget = false;
            var irt = _micIcon.rectTransform;
            irt.anchorMin = irt.anchorMax = new Vector2(0.5f, 0.5f);
            irt.sizeDelta = new Vector2(26f, 26f);
        }

        NspireChatBubble CreateBubble(Color color, bool assistant)
        {
            var img = NewImage("Message", _content, color);
            NspireChatGraphics.SetRounded(img, 6f);
            img.raycastTarget = false;
            var bubble = img.gameObject.AddComponent<NspireChatBubble>();
            bubble.background = img;
            // AI の返事は板なし (文字だけ) なので、左右の余白をなくして横幅いっぱいまで使う
            if (assistant) { bubble.padding = new Vector2(0f, 3f); bubble.fillWidth = true; }
            else bubble.padding = new Vector2(10f, 7f);
            bubble.maxWidth = assistant ? size.x - 52f : size.x - 52f - 80f;
            var t = NewText("Text", img.rectTransform, "", 14f, textColor);
            t.alignment = TextAlignmentOptions.TopLeft;
            t.textWrappingMode = TextWrappingModes.Normal;
            t.lineSpacing = 8f;
            Stretch(t.rectTransform);
            t.rectTransform.offsetMin = new Vector2(bubble.padding.x, bubble.padding.y);
            t.rectTransform.offsetMax = new Vector2(-bubble.padding.x, -bubble.padding.y);
            bubble.text = t;
            return bubble;
        }

        // ───────────── 小物 ─────────────

        static RectTransform NewRect(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = parent.gameObject.layer;
            var rt = (RectTransform)go.transform;
            rt.SetParent(parent, false);
            return rt;
        }

        static Image NewImage(string name, Transform parent, Color color)
        {
            var rt = NewRect(name, parent);
            var img = rt.gameObject.AddComponent<Image>();
            img.color = color;
            return img;
        }

        TextMeshProUGUI NewText(string name, Transform parent, string text, float size, Color color)
        {
            var rt = NewRect(name, parent);
            var t = rt.gameObject.AddComponent<TextMeshProUGUI>();
            if (_font) t.font = _font;
            t.text = text;
            t.fontSize = size;
            t.color = color;
            t.raycastTarget = false;
            t.richText = true;
            t.textWrappingMode = TextWrappingModes.Normal;
            t.overflowMode = TextOverflowModes.Overflow;
            return t;
        }

        static void Stretch(RectTransform rt, float outset = 0f)
        {
            rt.anchorMin = Vector2.zero;
            rt.anchorMax = Vector2.one;
            rt.offsetMin = new Vector2(outset, outset);
            rt.offsetMax = new Vector2(-outset, -outset);
        }

        static void TopStrip(RectTransform rt, float top, float height)
        {
            rt.anchorMin = new Vector2(0f, 1f);
            rt.anchorMax = new Vector2(1f, 1f);
            rt.pivot = new Vector2(0.5f, 1f);
            rt.sizeDelta = new Vector2(0f, height);
            rt.anchoredPosition = new Vector2(0f, -top);
        }
    }

    /// <summary>AI の返事 1 つ分の吹き出し。BeginReply で作る。</summary>
    public class NspireChatReply
    {
        readonly NspireChatWindow _window;
        readonly NspireChatBubble _bubble;
        bool _started, _done;
        float _t;

        public NspireStreamingText Stream { get; }
        /// <summary>まだ文字が届いていない (考え中を出している)。</summary>
        public bool IsThinking => !_started && !_done;
        public bool IsDone => _done;

        internal NspireChatReply(NspireChatWindow window, NspireChatBubble bubble, NspireStreamingText stream)
        {
            _window = window;
            _bubble = bubble;
            Stream = stream;
            var anim = bubble.gameObject.AddComponent<ThinkingAnimator>();
            anim.reply = this;
            UpdateThinking(0f);
        }

        /// <summary>届いた文字を足す。最初の 1 回で「考え中」が消えて、文字が流れはじめる。</summary>
        public void Append(string delta)
        {
            if (_done || string.IsNullOrEmpty(delta)) return;
            if (!_started)
            {
                _started = true;
                Stream.enabled = true;
                Stream.Clear();
            }
            Stream.Append(delta);
        }

        /// <summary>返事が終わった。</summary>
        public void Complete()
        {
            if (!_started) { Append(" "); }
            _done = true;
            Stream.Complete();
        }

        /// <summary>うまくいかなかったとき。message を (灰色で) 出して終わる。</summary>
        public void Fail(string message)
        {
            if (!_started) Append(message);
            else Append("\n" + message);
            Complete();
        }

        /// <summary>「考え中」の点を動かす (ふだんは自動。エディターで動画を作るときに使う)。</summary>
        public void UpdateThinking(float dt)
        {
            if (_started || _done || !_bubble) return;
            _t += dt;
            // 「考え中・・・」の点が左から順に濃くなる
            var sb = new System.Text.StringBuilder();
            sb.Append(_window.ThinkingLabel);
            for (var i = 0; i < 3; i++)
            {
                var a = 0.25f + 0.75f * Mathf.Clamp01(Mathf.Sin((_t * 2.4f - i * 0.22f) * Mathf.PI * 2f) * 0.5f + 0.5f);
                sb.Append("<color=#000000").Append(((int)(a * 255)).ToString("x2")).Append(">・</color>");
            }
            _bubble.text.text = sb.ToString();
            _bubble.MarkDirty();
        }

        class ThinkingAnimator : MonoBehaviour
        {
            public NspireChatReply reply;
            void Update()
            {
                if (reply == null || !reply.IsThinking) { enabled = false; return; }
                reply.UpdateThinking(Time.unscaledDeltaTime);
            }
        }
    }
}
