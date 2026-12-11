using Inspire.Consult.UI;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.WebSearch
{
    /// <summary>
    /// 裏で行った Web 検索を見せる。
    /// - 検索を始めたら、相談ウィンドウの中に「Agent が Web を検索しています」と検索語を出す（ConsultSearchStatus）。
    /// - 結果が届いたら、出典のページを最大 2 枚、該当箇所に印を付けてスクロールした状態で開き、
    ///   画像が役立つ検索では画像と図のページも 1 枚出す（最大 3 枚）。相談ウィンドウには開いた窓の数と短い答えを出す。
    /// - 窓は相談ウィンドウの左・右・上に出す。2 回目からは同じ窓を使い回し、その回に使わない窓は閉じる。
    /// シーンにブラウザを出す WindowSpawner があれば、起動時に自分と WebSearchClient を作る（シーンの作り直しは要らない）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WebSearchPresenter : MonoBehaviour
    {
        /// <summary>画像ページの URL のホスト。実在しない名前で、読み込みには使わない（履歴とタイトルの見分けだけ）。</summary>
        public const string ResultHost = "websearch.inspire";

        // 窓の置き場所。出典 1 は相談ウィンドウの左、出典 2 は右、画像は上。
        const int k_FirstPageSlot = 0;
        const int k_PageSlots = 2;
        const int k_GallerySlot = 2;

        [Tooltip("出典の窓を相談ウィンドウから左右へずらす角度 [度]")]
        [SerializeField] float m_SideYaw = 43f;
        [Tooltip("頭から窓までの水平距離 [m]")]
        [SerializeField, Min(0.2f)] float m_WindowDistance = 0.65f;
        [Tooltip("出典の窓を相談ウィンドウより上げる高さ [m]")]
        [SerializeField] float m_SideRaise = 0.06f;
        [Tooltip("画像の窓を相談ウィンドウより上げる高さ [m]（窓どうしが重ならない高さ）")]
        [SerializeField] float m_AboveRaise = 0.34f;
        [Tooltip("相談ウィンドウが見つからないときの、目線からの高さ [m]")]
        [SerializeField] float m_FallbackHeight = -0.15f;
        [Tooltip("「検索しています」を出しておく最長の時間 [秒]")]
        [SerializeField, Min(1f)] float m_SearchingSeconds = 60f;
        [Tooltip("結果（答えと窓の数）を出しておく時間 [秒]")]
        [SerializeField, Min(1f)] float m_ResultSeconds = 60f;
        [Tooltip("失敗を出しておく時間 [秒]")]
        [SerializeField, Min(1f)] float m_FailureSeconds = 8f;

        readonly FloatingWindow[] m_Windows = new FloatingWindow[3];
        WebSearchClient m_Client;
        ConsultWindowBridge m_Consult;
        ConsultSearchStatus m_Status;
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
            ShowStatus(ConsultSearchStatus.Tone.Busy, "Agent が Web を検索しています", $"「{message.query}」", m_SearchingSeconds);
        }

        void OnResult(WebSearchClient.SearchMessage message)
        {
            var opened = 0;
            var pages = message.pages ?? System.Array.Empty<WebSearchClient.SearchPage>();
            for (var i = 0; i < k_PageSlots; i++)
            {
                var slot = k_FirstPageSlot + i;
                var page = i < pages.Length ? pages[i] : null;
                if (page == null || string.IsNullOrEmpty(page.url))
                {
                    CloseSlot(slot);
                    continue;
                }
                var web = SurfaceAt(slot);
                if (web == null)
                    continue;
                web.LoadUrlAndMark(page.url, page.fragments);
                opened++;
            }

            if (string.IsNullOrEmpty(message.html))
            {
                CloseSlot(k_GallerySlot);
            }
            else
            {
                var web = SurfaceAt(k_GallerySlot);
                if (web != null)
                {
                    web.LoadHtml(message.html, $"https://{ResultHost}/{message.search_id}");
                    opened++;
                }
            }

            // 古い検索の結果が遅れて届いたときは、いま調べている表示を上書きしない。
            if (m_SearchingId == null || m_SearchingId == message.search_id)
            {
                var title = opened > 0 ? $"Web で調べました：{opened} つのウィンドウに開きました" : "Web で調べました";
                var detail = string.IsNullOrEmpty(message.answer) ? $"「{message.query}」" : message.answer;
                ShowStatus(ConsultSearchStatus.Tone.Done, title, detail, m_ResultSeconds);
            }
            m_SearchingId = null;
            Debug.Log($"[KomariAR] Web 検索の結果を表示: 窓 {opened} 枚、出典 {message.sources?.Length ?? 0} 件");
        }

        void OnFailed(WebSearchClient.SearchMessage message)
        {
            m_SearchingId = null;
            ShowStatus(ConsultSearchStatus.Tone.Failed, "Web を検索できませんでした", DescribeFailure(message.reason), m_FailureSeconds);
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

        void ShowStatus(ConsultSearchStatus.Tone tone, string title, string detail, float seconds)
        {
            if (m_Status == null)
            {
                var consult = ConsultWindow();
                var panel = consult != null ? consult.GetComponent<ConsultPanelView>() : null;
                m_Status = panel != null ? ConsultSearchStatus.Attach(panel, RoundedSprite(consult.transform)) : null;
            }
            if (m_Status != null)
                m_Status.Show(tone, title, detail, seconds);
        }

        ConsultWindowBridge ConsultWindow()
        {
            if (m_Consult == null)
                m_Consult = FindFirstObjectByType<ConsultWindowBridge>();
            return m_Consult;
        }

        static Sprite RoundedSprite(Transform root)
        {
            foreach (var image in root.GetComponentsInChildren<Image>(true))
            {
                if (image.name == "ConsultCloseButton" && image.sprite != null)
                    return image.sprite;
            }
            return null;
        }

        // ------------------------------------------------------------------
        // 窓
        // ------------------------------------------------------------------

        WebViewSurface SurfaceAt(int slot)
        {
            // 前の窓が残っていれば使い回す（投げて割った・閉じたなら新しく出す）。
            if (m_Windows[slot] == null)
            {
                var spawner = FindFirstObjectByType<WindowSpawner>();
                m_Windows[slot] = spawner != null ? spawner.SpawnBrowserAt(SlotPosition(slot)) : null;
            }
            return m_Windows[slot] != null ? m_Windows[slot].GetComponentInChildren<WebViewSurface>(true) : null;
        }

        void CloseSlot(int slot)
        {
            if (m_Windows[slot] != null)
                m_Windows[slot].Close();
            m_Windows[slot] = null;
        }

        Vector3 SlotPosition(int slot)
        {
            var head = Camera.main != null ? Camera.main.transform : transform;
            var headPosition = head.position;

            // 相談ウィンドウの方向と高さを基準にする（見つからなければ頭の正面）。
            var direction = Vector3.ProjectOnPlane(head.forward, Vector3.up);
            var height = m_FallbackHeight;
            var consult = ConsultWindow();
            if (consult != null)
            {
                var toConsult = Vector3.ProjectOnPlane(consult.transform.position - headPosition, Vector3.up);
                if (toConsult.sqrMagnitude > 0.01f)
                {
                    direction = toConsult;
                    height = consult.transform.position.y - headPosition.y;
                }
            }
            if (direction.sqrMagnitude < 1e-6f)
                direction = Vector3.forward;
            direction.Normalize();

            if (slot == k_GallerySlot)
            {
                height += m_AboveRaise;
            }
            else
            {
                var yaw = slot == k_FirstPageSlot ? -m_SideYaw : m_SideYaw;
                direction = Quaternion.AngleAxis(yaw, Vector3.up) * direction;
                height += m_SideRaise;
            }
            return headPosition + direction * m_WindowDistance + Vector3.up * height;
        }
    }
}
