using Inspire.Consult.UI;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR.WebSearch
{
    /// <summary>
    /// 裏で行った Web 検索を見せる。
    /// - 検索を始めたら、相談ウィンドウの中に「Agent が Web を検索しています」と検索語を出す（ConsultSearchStatus）。
    /// - 結果が届いたら、出典のページを最大 2 枚、該当箇所に印を付けてスクロールした状態で開き、
    ///   画像が役立つ検索では画像と図のページも 1 枚出す（最大 3 枚）。相談ウィンドウには開いた窓の数と短い答えを出す。
    /// - 窓は相談ウィンドウの左・右・上に出す。左右は、ほかの窓と重なるならさらに外へずらす。
    ///   2 回目からは同じ窓を使い回し、その回に使わない窓は閉じる。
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

        // 出典の窓がほかの窓と重なるときに、さらに外へずらす角度 [度] と試す回数。
        const float k_SideStepYaw = 12f;
        const int k_SideTries = 5;
        // 出すブラウザの窓の半分の幅と高さ [m]（1036 x 788 px、1 px = 0.5 mm）。
        const float k_PageHalfWidth = 0.26f;
        const float k_PageHalfHeight = 0.2f;
        const float k_OverlapMarginDegrees = 1f;
        static readonly Vector3[] s_Corners = new Vector3[4];

        [Tooltip("出典の窓を相談ウィンドウから左右へずらす角度 [度]（ほかの窓と重なるときはさらに外へ）")]
        [SerializeField] float m_SideYaw = 43f;
        [Tooltip("頭から窓までの水平距離 [m]")]
        [SerializeField, Min(0.2f)] float m_WindowDistance = 0.65f;
        [Tooltip("出典の窓を相談ウィンドウより上げる高さ [m]")]
        [SerializeField] float m_SideRaise = 0.06f;
        [Tooltip("画像の窓を相談ウィンドウより上げる高さ [m]（相談ウィンドウとのあいだを 8 cm ほど空ける）")]
        [SerializeField] float m_AboveRaise = 0.40f;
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
                return headPosition + direction * m_WindowDistance + Vector3.up * (height + m_AboveRaise);

            // 出典の窓は、ほかの窓（頬杖のデバッグ用の窓など）と重ならない角度まで外へずらす。
            // どこも重なるときは最初の角度に出す。
            var side = slot == k_FirstPageSlot ? -1f : 1f;
            var pageHeight = height + m_SideRaise;
            var chosen = Quaternion.AngleAxis(side * m_SideYaw, Vector3.up) * direction;
            for (var i = 0; i < k_SideTries; i++)
            {
                var candidate = Quaternion.AngleAxis(side * (m_SideYaw + i * k_SideStepYaw), Vector3.up) * direction;
                if (!OverlapsOtherWindow(headPosition, candidate, pageHeight))
                {
                    chosen = candidate;
                    break;
                }
            }
            return headPosition + chosen * m_WindowDistance + Vector3.up * pageHeight;
        }

        /// <summary>
        /// 頭から見て、direction の向きと高さ height に出すブラウザの窓が、いま見えているほかの窓と重なるか。
        /// 窓どうしの奥行きは違うので、頭から見た左右と上下の角度の範囲で比べる。
        /// </summary>
        bool OverlapsOtherWindow(Vector3 headPosition, Vector3 direction, float height)
        {
            var halfYaw = Mathf.Atan2(k_PageHalfWidth, m_WindowDistance) * Mathf.Rad2Deg + k_OverlapMarginDegrees;
            var minPitch = PitchDegrees(height - k_PageHalfHeight, m_WindowDistance) - k_OverlapMarginDegrees;
            var maxPitch = PitchDegrees(height + k_PageHalfHeight, m_WindowDistance) + k_OverlapMarginDegrees;

            foreach (var window in FindObjectsByType<XRGrabInteractable>(FindObjectsSortMode.None))
            {
                // 隠している窓・閉じているキャラのチャット窓は、つかむ部品を止めているので比べない。
                if (!window.isActiveAndEnabled)
                    continue;
                // 自分で出した検索の窓どうしは、決めた配置のまま並べる。
                if (IsSearchWindow(window.gameObject))
                    continue;
                var canvas = window.GetComponentInChildren<Canvas>();
                if (canvas == null || !canvas.isActiveAndEnabled)
                    continue;

                ((RectTransform)canvas.transform).GetWorldCorners(s_Corners);
                float yawMin = float.MaxValue, yawMax = float.MinValue;
                float pitchMin = float.MaxValue, pitchMax = float.MinValue;
                var inFront = true;
                foreach (var corner in s_Corners)
                {
                    var offset = corner - headPosition;
                    var flat = Vector3.ProjectOnPlane(offset, Vector3.up);
                    var yaw = Vector3.SignedAngle(direction, flat, Vector3.up);
                    // 頭の真上や後ろ側にかかる窓は角度の範囲が決まらないので比べない。
                    if (flat.sqrMagnitude < 1e-4f || Mathf.Abs(yaw) > 150f)
                    {
                        inFront = false;
                        break;
                    }
                    var pitch = PitchDegrees(offset.y, flat.magnitude);
                    yawMin = Mathf.Min(yawMin, yaw);
                    yawMax = Mathf.Max(yawMax, yaw);
                    pitchMin = Mathf.Min(pitchMin, pitch);
                    pitchMax = Mathf.Max(pitchMax, pitch);
                }
                if (inFront && yawMax > -halfYaw && yawMin < halfYaw && pitchMax > minPitch && pitchMin < maxPitch)
                    return true;
            }
            return false;
        }

        bool IsSearchWindow(GameObject candidate)
        {
            foreach (var window in m_Windows)
            {
                if (window != null && window.gameObject == candidate)
                    return true;
            }
            return false;
        }

        static float PitchDegrees(float up, float horizontalDistance) => Mathf.Atan2(up, horizontalDistance) * Mathf.Rad2Deg;
    }
}
