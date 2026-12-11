using System.Linq;
using KomariAR.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.WebSearch
{
    /// <summary>
    /// 裏で行った Web 検索を見せる。
    /// - 検索を始めたら、視線の少し下に「調べています：検索語」と小さく出す（操作は要らない）。
    /// - 結果が届いたら、ブラウザの窓に結果ページ（答え・図表と画像・出典）を出す。2 回目からは同じ窓を使い回す。
    ///   出典や画像を押すとそのページを開き、「戻る」で結果ページに戻る。
    /// シーンにブラウザを出す WindowSpawner があれば、起動時に自分と WebSearchClient を作る（シーンの作り直しは要らない）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WebSearchPresenter : MonoBehaviour
    {
        /// <summary>結果ページの URL のホスト。実在しない名前で、読み込みには使わない（履歴とタイトルの見分けだけ）。</summary>
        public const string ResultHost = "websearch.inspire";

        [Tooltip("結果の窓を出す向き [度]。0 で正面、マイナスで左")]
        [SerializeField] float m_ResultYaw = -35f;
        [Tooltip("お知らせを出す位置: 頭からの距離 [m]")]
        [SerializeField, Min(0.2f)] float m_ToastDistance = 0.7f;
        [Tooltip("お知らせを出す位置: 目線からの高さ [m]")]
        [SerializeField] float m_ToastHeight = -0.28f;
        [Tooltip("検索を始めたお知らせを出しておく最長の時間 [秒]")]
        [SerializeField, Min(1f)] float m_SearchingSeconds = 180f;

        WebSearchClient m_Client;
        FloatingWindow m_ResultWindow;
        RectTransform m_Toast;
        TMP_Text m_ToastText;
        float m_ToastHideAt;
        string m_SearchingId;

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void Bootstrap()
        {
            if (FindFirstObjectByType<WindowSpawner>() == null || FindFirstObjectByType<WebSearchPresenter>() != null)
                return;
            var root = new GameObject("WebSearch");
            root.AddComponent<WebSearchClient>();
            root.AddComponent<WebSearchPresenter>();
        }

        void Awake()
        {
            m_Client = GetComponent<WebSearchClient>();
            BuildToast();
        }

        void OnEnable()
        {
            if (m_Client == null)
                return;
            m_Client.started += OnStarted;
            m_Client.resultReceived += OnResult;
            m_Client.failed += OnFailed;
        }

        void OnDisable()
        {
            if (m_Client == null)
                return;
            m_Client.started -= OnStarted;
            m_Client.resultReceived -= OnResult;
            m_Client.failed -= OnFailed;
        }

        void OnStarted(WebSearchClient.SearchMessage message)
        {
            m_SearchingId = message.search_id;
            ShowToast($"調べています：{message.query}", m_SearchingSeconds);
        }

        void OnResult(WebSearchClient.SearchMessage message)
        {
            if (string.IsNullOrEmpty(message.html))
                return;
            var web = ResultSurface();
            if (web == null)
                return;
            web.LoadHtml(message.html, $"https://{ResultHost}/{message.search_id}");
            if (m_SearchingId == null || m_SearchingId == message.search_id)
                ShowToast($"調べました：{message.query}", 4f);
            m_SearchingId = null;
            Debug.Log($"[KomariAR] Web 検索の結果を表示: 出典 {message.sources?.Length ?? 0} 件");
        }

        void OnFailed(WebSearchClient.SearchMessage message)
        {
            m_SearchingId = null;
            ShowToast($"検索できませんでした：{DescribeFailure(message.reason)}", 5f);
            Debug.Log($"[KomariAR] Web 検索に失敗: {message.reason}");
        }

        static string DescribeFailure(string reason) => reason switch
        {
            "quota" => "検索の上限に達しました（無料枠か 1 時間の回数）",
            "no_key" => "PC に Exa の API キーがありません",
            "key_rejected" => "PC の Exa の API キーが使えません",
            "network" => "PC がインターネットにつながりません",
            "no_results" => "見つかりませんでした",
            _ => "エラーが起きました",
        };

        WebViewSurface ResultSurface()
        {
            // 前の結果の窓が残っていれば使い回す（投げて割った・閉じたなら新しく出す）。
            var web = m_ResultWindow != null ? m_ResultWindow.GetComponentInChildren<WebViewSurface>(true) : null;
            if (web != null)
                return web;
            var spawner = FindFirstObjectByType<WindowSpawner>();
            m_ResultWindow = spawner != null ? spawner.SpawnBrowser(m_ResultYaw) : null;
            return m_ResultWindow != null ? m_ResultWindow.GetComponentInChildren<WebViewSurface>(true) : null;
        }

        // ------------------------------------------------------------------
        // お知らせ（視線の少し下に浮かぶ 1 行）
        // ------------------------------------------------------------------

        void BuildToast()
        {
            var canvasObject = new GameObject("WebSearchToast", typeof(RectTransform), typeof(Canvas));
            canvasObject.transform.SetParent(transform, false);
            var canvas = canvasObject.GetComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            m_Toast = (RectTransform)canvasObject.transform;
            m_Toast.sizeDelta = new Vector2(960f, 96f);
            m_Toast.localScale = Vector3.one * SettingsUiFactory.CanvasScale;

            var background = SettingsUiFactory.CreateImage("Background", m_Toast, null, SettingsUiFactory.PanelBackground);
            SettingsUiFactory.Stretch(background.rectTransform, 0f, 0f, 0f, 0f);
            background.raycastTarget = false;

            m_ToastText = SettingsUiFactory.CreateText(
                "Text", m_Toast, string.Empty, 34f, TextAlignmentOptions.Center, JapaneseFont(),
                SettingsUiFactory.TextPrimary);
            m_ToastText.textWrappingMode = TextWrappingModes.NoWrap;
            m_ToastText.overflowMode = TextOverflowModes.Ellipsis;
            SettingsUiFactory.Stretch(m_ToastText.rectTransform, 24f, 24f, 8f, 8f);

            canvasObject.SetActive(false);
        }

        static TMP_FontAsset JapaneseFont()
        {
            // 既定のフォントには日本語がないので、読み込み済みの日本語フォント（Noto Sans JP）を使う。
            var fonts = Resources.FindObjectsOfTypeAll<TMP_FontAsset>();
            return fonts.FirstOrDefault(font => font.name.Contains("NotoSansJP")) ??
                   fonts.FirstOrDefault(font => font.name.Contains("JP")) ??
                   SettingsUiFactory.ResolveFont(null);
        }

        void ShowToast(string text, float seconds)
        {
            m_ToastText.text = text;
            m_ToastHideAt = Time.unscaledTime + seconds;
            if (!m_Toast.gameObject.activeSelf)
            {
                m_Toast.gameObject.SetActive(true);
                PlaceToast(1f);
            }
        }

        void LateUpdate()
        {
            if (!m_Toast.gameObject.activeSelf)
                return;
            if (Time.unscaledTime >= m_ToastHideAt)
            {
                m_Toast.gameObject.SetActive(false);
                m_SearchingId = null;
                return;
            }
            // 頭の動きにはゆっくりついていく（視界に貼りつけない）。
            PlaceToast(1f - Mathf.Exp(-3f * Time.unscaledDeltaTime));
        }

        void PlaceToast(float blend)
        {
            var head = Camera.main != null ? Camera.main.transform : null;
            if (head == null)
                return;
            var forward = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            if (forward.sqrMagnitude < 1e-6f)
                forward = Vector3.forward;
            forward.Normalize();
            var target = head.position + forward * m_ToastDistance + Vector3.up * m_ToastHeight;
            m_Toast.position = Vector3.Lerp(m_Toast.position, target, blend);
            m_Toast.rotation = Quaternion.Slerp(m_Toast.rotation, Quaternion.LookRotation(forward, Vector3.up), blend);
        }
    }
}
