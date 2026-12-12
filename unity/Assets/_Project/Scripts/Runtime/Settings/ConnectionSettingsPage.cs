using System;
using System.Collections;
using System.Net.Http;
using System.Threading.Tasks;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.Settings
{
    /// <summary>
    /// 設定画面の「接続」タブ（Order 25）。いまつないでいる相手に合わせて中身を出し分ける。
    /// - Mac（MacLink.isConnected）: Mac link の管理（状態、ディスプレイの追加、閉じたディスプレイの出し直し、手でのクリック）。
    /// - Windows の PC（ゲートウェイの GET /health が status=ok）: 接続の状態と、音声認識・LLM の準備。
    /// - どちらでもない: つなぎ方の説明。
    /// Mac を Wi-Fi で探す切り替え（既定は切）は、PC につないでいるとき以外に出す。
    /// /health はタブを開いている間だけ数秒おきに確かめる（ゲートウェイへはこの GET だけ）。
    /// </summary>
    [DisallowMultipleComponent]
    public class ConnectionSettingsPage : MonoBehaviour, ISettingsPage
    {
        const string k_HealthUrl = "http://127.0.0.1:8765/health";

        enum Peer
        {
            None,
            Mac,
            Windows,
        }

        [Serializable]
        class HealthModels
        {
            public bool vad;
            public bool asr;
            public bool llm;
        }

        [Serializable]
        class HealthWebSearch
        {
            // JsonUtility は項目がなくても空の値を作るので、PC が検索を止めているときは enabled=false になる。
            public bool enabled;
            public bool key;
            public bool llm;
        }

        [Serializable]
        class HealthResponse
        {
            public string status;
            public HealthModels models;
            public HealthWebSearch web_search;
        }

        [Header("見た目")]
        [SerializeField] TMP_FontAsset m_Font = null;
        [SerializeField] Sprite m_RoundedSprite = null;

        [Header("PC（ゲートウェイ）の確認")]
        [Tooltip("タブを開いている間、/health を確かめる間隔 [秒]")]
        [SerializeField, Min(1f)] float m_HealthIntervalSeconds = 3f;
        [Tooltip("/health の応答を待つ最大時間 [秒]")]
        [SerializeField, Min(0.5f)] float m_HealthTimeoutSeconds = 2f;

        static HttpClient s_Http;

        MacLink m_MacLink;
        // 最後に確かめた /health の結果。null なら PC にはつながっていない（または未確認）。
        HealthResponse m_PcHealth;
        Coroutine m_HealthLoop;

        RectTransform m_ContentRect;
        TMP_Text m_Heading;

        GameObject m_MacCard;
        TMP_Text m_MacStatus;
        Button m_AddDisplayButton;
        Button m_MonitorMenuButton;
        Button m_ShowHiddenButton;
        TMP_Text m_ShowHiddenLabel;
        Button m_HandClickButton;
        TMP_Text m_HandClickLabel;

        GameObject m_PcCard;
        TMP_Text m_PcStatus;
        Button m_WebSearchButton;
        TMP_Text m_WebSearchLabel;
        TMP_Text m_WebSearchStatus;

        GameObject m_NoneCard;

        GameObject m_WifiCard;
        Button m_WifiButton;
        TMP_Text m_WifiLabel;

        public string Title => "接続";
        public int Order => 25;

        public void Build(RectTransform parent)
        {
            var font = SettingsUiFactory.ResolveFont(m_Font);
            var scroll = SettingsUiFactory.CreateVerticalScrollView(
                "ConnectionScrollView",
                parent,
                m_RoundedSprite,
                contentSpacing: 14f,
                contentPadding: new RectOffset(4, 4, 4, 20));
            m_ContentRect = scroll.Content;

            m_Heading = SettingsUiFactory.CreateText(
                "Heading", m_ContentRect, string.Empty, 28f, TextAlignmentOptions.MidlineLeft, font,
                SettingsUiFactory.AccentHighlighted, FontStyles.Bold);

            BuildMacCard(font);
            BuildPcCard(font);
            BuildNoneCard(font);
            BuildWifiCard(font);

            LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
            scroll.ScrollRect.verticalNormalizedPosition = 1f;
        }

        public void OnShown()
        {
            m_MacLink = MacLink.instance != null ? MacLink.instance : FindFirstObjectByType<MacLink>();
            if (m_MacLink != null)
                m_MacLink.stateChanged += Refresh;

            m_HealthLoop = StartCoroutine(HealthLoop());
            Refresh();
        }

        public void OnHidden()
        {
            if (m_MacLink != null)
                m_MacLink.stateChanged -= Refresh;

            if (m_HealthLoop != null)
            {
                StopCoroutine(m_HealthLoop);
                m_HealthLoop = null;
            }
        }

        // ------------------------------------------------------------------
        // 中身を作る
        // ------------------------------------------------------------------

        void BuildMacCard(TMP_FontAsset font)
        {
            var card = SettingsUiFactory.CreateCard("MacCard", m_ContentRect, m_RoundedSprite);
            m_MacCard = card.gameObject;
            m_MacStatus = CreateBody(card, font);

            (m_AddDisplayButton, _) = CreateCardButton(card, "AddDisplayButton", "ディスプレイを足す", font);
            m_AddDisplayButton.onClick.AddListener(() => m_MacLink?.AddDisplay());

            (m_MonitorMenuButton, _) = CreateCardButton(card, "MonitorMenuButton", "モニターの配置と解像度", font);
            m_MonitorMenuButton.onClick.AddListener(OpenMonitorMenu);

            (m_ShowHiddenButton, m_ShowHiddenLabel) = CreateCardButton(card, "ShowHiddenButton", string.Empty, font);
            m_ShowHiddenButton.onClick.AddListener(() => m_MacLink?.ShowHiddenDisplays());

            (m_HandClickButton, m_HandClickLabel) = CreateCardButton(card, "HandClickButton", string.Empty, font);
            m_HandClickButton.onClick.AddListener(() => m_MacLink?.ToggleHandClicks());
        }

        void OpenMonitorMenu()
        {
            if (m_MacLink == null)
                return;

            // メニューは設定と同じ頭の正面に出すので、重ならないよう設定は閉じる。
            m_MacLink.OpenMonitorMenu();
            var menu = GetComponentInParent<SettingsMenu>(true);
            if (menu != null)
                menu.Close();
        }

        void BuildPcCard(TMP_FontAsset font)
        {
            var card = SettingsUiFactory.CreateCard("PcCard", m_ContentRect, m_RoundedSprite);
            m_PcCard = card.gameObject;
            m_PcStatus = CreateBody(card, font);

            (m_WebSearchButton, m_WebSearchLabel) = CreateCardButton(card, "WebSearchButton", string.Empty, font);
            m_WebSearchButton.onClick.AddListener(() =>
            {
                var client = WebSearch.WebSearchClient.instance;
                if (client != null)
                    client.searchEnabled = !client.searchEnabled;
                Refresh();
            });
            m_WebSearchStatus = CreateBody(card, font);
            m_WebSearchStatus.fontSize = 21f;
            m_WebSearchStatus.color = SettingsUiFactory.TextSecondary;
        }

        void BuildNoneCard(TMP_FontAsset font)
        {
            var card = SettingsUiFactory.CreateCard("NoneCard", m_ContentRect, m_RoundedSprite);
            m_NoneCard = card.gameObject;
            CreateBody(card, font).text =
                "Mac：KomariMacLink.app を起動した Mac と USB でつなぐと、自動でつながり、Mac の画面が窓で出ます。\n" +
                "Windows：PC でゲートウェイを起動し、USB でつないで adb reverse tcp:8765 tcp:8765 を実行すると、ここに PC の状態が出ます。";
        }

        void BuildWifiCard(TMP_FontAsset font)
        {
            var card = SettingsUiFactory.CreateCard("WifiCard", m_ContentRect, m_RoundedSprite);
            m_WifiCard = card.gameObject;
            (m_WifiButton, m_WifiLabel) = CreateCardButton(card, "WifiDiscoveryButton", string.Empty, font);
            m_WifiButton.onClick.AddListener(() =>
            {
                if (m_MacLink != null)
                    m_MacLink.wifiDiscovery = !m_MacLink.wifiDiscovery;
            });

            var note = CreateBody(card, font);
            note.fontSize = 21f;
            note.color = SettingsUiFactory.TextSecondary;
            note.text = "入れると、同じ Wi-Fi で KomariMacLink を動かしている Mac を探して確認なしでつなぎます。" +
                        "公共の Wi-Fi では入れないでください。アプリを起動し直すと切に戻ります。";
        }

        static TMP_Text CreateBody(RectTransform card, TMP_FontAsset font)
        {
            var body = SettingsUiFactory.CreateText(
                "Body", card, string.Empty, 23f, TextAlignmentOptions.TopLeft, font, SettingsUiFactory.TextPrimary);
            body.lineSpacing = 8f;
            return body;
        }

        (Button button, TMP_Text label) CreateCardButton(RectTransform card, string name, string text, TMP_FontAsset font)
        {
            var (button, label) = SettingsUiFactory.CreateButton(name, card, m_RoundedSprite, text, 24f, font);
            var element = button.gameObject.AddComponent<LayoutElement>();
            element.minHeight = SettingsUiFactory.MinButtonHeight;
            element.preferredHeight = SettingsUiFactory.MinButtonHeight;
            return (button, label);
        }

        // ------------------------------------------------------------------
        // 表示を合わせる
        // ------------------------------------------------------------------

        Peer CurrentPeer()
        {
            if (m_MacLink != null && m_MacLink.isConnected)
                return Peer.Mac;
            return m_PcHealth != null ? Peer.Windows : Peer.None;
        }

        void Refresh()
        {
            if (m_ContentRect == null)
                return;

            var peer = CurrentPeer();
            m_MacCard.SetActive(peer == Peer.Mac);
            m_PcCard.SetActive(peer == Peer.Windows);
            m_NoneCard.SetActive(peer == Peer.None);
            m_WifiCard.SetActive(peer != Peer.Windows);

            switch (peer)
            {
                case Peer.Mac:
                    m_Heading.text = "Mac につないでいます";
                    RefreshMac();
                    break;
                case Peer.Windows:
                    m_Heading.text = "Windows の PC につないでいます";
                    m_PcStatus.text = DescribePc(m_PcHealth);
                    RefreshWebSearch();
                    break;
                default:
                    m_Heading.text = "どこにもつながっていません";
                    break;
            }

            var wifiOn = m_MacLink != null && m_MacLink.wifiDiscovery;
            m_WifiButton.interactable = m_MacLink != null;
            m_WifiLabel.text = wifiOn ? "Wi-Fi で Mac を探す：入" : "Wi-Fi で Mac を探す：切";
            SettingsUiFactory.ApplyButtonStyle(m_WifiButton, wifiOn);

            LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
        }

        void RefreshMac()
        {
            var link = m_MacLink;
            string status;
            if (!link.hasScreenAccess)
                status = "Mac で KomariMacLink に「画面収録」を許可し、KomariMacLink を起動し直してください。";
            else
                status = $"ディスプレイ {link.macDisplayCount} 枚（表示中 {link.displayCount} 枚、閉じたもの {link.hiddenDisplayCount} 枚）";
            if (link.handClicks && !link.canClickOnMac)
                status += "\n手でクリックするには、Mac で KomariMacLink に「アクセシビリティ」を許可してください。";
            m_MacStatus.text = status;

            m_AddDisplayButton.interactable = link.canAddDisplay;
            m_MonitorMenuButton.interactable = link.macDisplayCount > 0;
            m_ShowHiddenButton.interactable = link.hiddenDisplayCount > 0;
            m_ShowHiddenLabel.text = $"閉じたディスプレイを出し直す（{link.hiddenDisplayCount}）";
            m_HandClickLabel.text = link.handClicks ? "手でクリック：入" : "手でクリック：切";
            SettingsUiFactory.ApplyButtonStyle(m_HandClickButton, link.handClicks);
        }

        void RefreshWebSearch()
        {
            var client = WebSearch.WebSearchClient.instance;
            var on = client != null && client.searchEnabled;
            m_WebSearchButton.interactable = client != null;
            m_WebSearchLabel.text = on ? "Web 検索：入" : "Web 検索：切";
            SettingsUiFactory.ApplyButtonStyle(m_WebSearchButton, on);

            var search = m_PcHealth?.web_search;
            string status;
            if (!on)
                status = "切のあいだは、相談の内容から検索しません。";
            else if (search == null || !search.enabled)
                status = "PC で Web 検索が止まっています（INSPIRE_WEB_SEARCH=off）。";
            else if (!search.key)
                status = "PC に Exa の API キー（環境変数 EXA_API_KEY）がありません。";
            else if (!search.llm)
                status = "検索用の LLM を準備しています。";
            else
                status = "相談の発言から、必要なときに PC が裏で検索します。PC から外へ送るのは検索語だけです。";
            m_WebSearchStatus.text = status;
        }

        static string DescribePc(HealthResponse health)
        {
            var models = health.models ?? new HealthModels();
            return "ゲートウェイ：つながっています\n" +
                   $"音声の区切り（VAD）：{ReadyText(models.vad)}\n" +
                   $"音声認識：{ReadyText(models.asr)}\n" +
                   $"LLM：{ReadyText(models.llm)}";
        }

        static string ReadyText(bool ready) => ready ? "準備できています" : "準備中";

        // ------------------------------------------------------------------
        // PC（ゲートウェイ）の確認
        // ------------------------------------------------------------------

        IEnumerator HealthLoop()
        {
            var interval = new WaitForSecondsRealtime(m_HealthIntervalSeconds);
            while (true)
            {
                // Mac につないでいる間は PC のページを出さないので、確かめない。
                if (m_MacLink == null || !m_MacLink.isConnected)
                {
                    var task = FetchHealthAsync();
                    while (!task.IsCompleted)
                        yield return null;

                    var health = task.Status == TaskStatus.RanToCompletion ? task.Result : null;
                    var wasReachable = m_PcHealth != null;
                    var isReachable = health != null;
                    if (isReachable != wasReachable)
                        Debug.Log(isReachable ? "[KomariAR] PC のゲートウェイにつながっています" : "[KomariAR] PC のゲートウェイにつながっていません");
                    m_PcHealth = health;
                    Refresh();
                }
                yield return interval;
            }
        }

        async Task<HealthResponse> FetchHealthAsync()
        {
            // ゲートウェイの無い環境では毎回つながらないのが普通なので、失敗はログに出さず「つながっていない」とする。
            // Player Settings で HTTP が不許可のため、UnityWebRequest ではなく HttpClient を使う。
            try
            {
                s_Http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(m_HealthTimeoutSeconds) };
                var json = await s_Http.GetStringAsync(k_HealthUrl).ConfigureAwait(false);
                var health = JsonUtility.FromJson<HealthResponse>(json);
                // モデルの読み込み中（loading）も PC にはつながっているので、そのまま models を見せる。
                return health != null && (health.status == "ok" || health.status == "loading") ? health : null;
            }
            catch (Exception)
            {
                return null;
            }
        }
    }
}
