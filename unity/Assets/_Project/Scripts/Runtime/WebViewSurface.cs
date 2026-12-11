using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KomariAR
{
    /// <summary>
    /// RawImage に Web ページを映し、レイやポークの操作をタッチとしてページへ渡す。
    /// 実体は Android の WebView(Assets/Plugins/Android/KomariWebView.java)で、実機でだけ動く。
    /// エディタでは何も読み込まず、白い面と URL の状態だけを持つ。
    /// 両手での拡大縮小(TwoHandScaler)が始まったら、ページへのタッチは取り消す。
    /// </summary>
    [RequireComponent(typeof(RawImage))]
    public class WebViewSurface : MonoBehaviour,
        IPointerDownHandler, IPointerUpHandler, IDragHandler, IInitializePotentialDragHandler
    {
        // android.view.MotionEvent.ACTION_*
        const int k_ActionDown = 0;
        const int k_ActionUp = 1;
        const int k_ActionMove = 2;
        const int k_ActionCancel = 3;

        // android.view.KeyEvent.KEYCODE_*
        const int k_KeyEnter = 66;

        [SerializeField] string m_HomeUrl = "https://www.google.com/";
        [Tooltip("入力欄が選ばれていないときに音声入力された言葉は、この URL の後ろに付けて検索する")]
        [SerializeField] string m_SearchUrl = "https://www.google.com/search?q=";

        [Header("解像度")]
        [Tooltip("テクスチャの大きさ [px]。大きいほど鮮明だが、毎フレームのコピーが重くなる")]
        [SerializeField, Min(64)] int m_TextureWidth = 1280;
        [SerializeField, Min(64)] int m_TextureHeight = 800;
        [Tooltip("ページから見た画面の幅 [CSS px]。小さいほど文字が大きく表示される")]
        [SerializeField, Min(160)] int m_CssWidth = 512;

        [Header("操作")]
        [Tooltip("押してからこの距離 [テクスチャ px] 動くまではタップ扱いにする(手ぶれでスクロールにならないように)")]
        [SerializeField, Min(0f)] float m_TapSlop = 24f;

        RawImage m_Image;
        Texture2D m_Texture;

        // ページを操作している 1 本目のポインタ
        bool m_Pressed;
        bool m_Dragging;
        int m_PointerId;
        Vector2 m_PressPoint;
        Vector2 m_LastPoint;

        // Start より前に頼まれた読み込み(生成直後の窓に検索結果を出すとき)。Java のメソッド名と引数、表示する URL。
        string m_PendingMethod;
        object[] m_PendingArgs;
        string m_PendingUrl;
        bool m_Started;

#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject m_Java;
        AndroidJavaObject m_PixelBuffer;
        NativeArray<byte> m_Pixels;
        float m_NextStatePoll;
#endif

        public string homeUrl => m_HomeUrl;
        public string url { get; private set; } = string.Empty;
        public string pageTitle { get; private set; } = string.Empty;
        public bool canGoBack { get; private set; }
        public bool canGoForward { get; private set; }

        /// <summary>URL・タイトル・戻れるかどうか、のいずれかが変わったときに呼ばれる。</summary>
        public event Action stateChanged;

        void Awake()
        {
            m_Image = GetComponent<RawImage>();

            // sRGB の画素をそのまま受け取る。行の並びが上下逆なので UV を反転して表示する。
            m_Texture = new Texture2D(m_TextureWidth, m_TextureHeight, TextureFormat.RGBA32, false, false)
            {
                name = "WebView",
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Bilinear,
            };
            var blank = m_Texture.GetRawTextureData<byte>();
            for (var i = 0; i < blank.Length; i++)
                blank[i] = 255;
            m_Texture.Apply(false);

            m_Image.texture = m_Texture;
            m_Image.uvRect = new Rect(0f, 1f, 1f, -1f);
            m_Image.raycastTarget = true;
        }

        void Start()
        {
            m_Started = true;
            // 先に読み込みを頼まれていれば、ホームは読まずにそのページを出す。
            var initialUrl = m_PendingMethod != null ? string.Empty : m_HomeUrl;
            url = m_PendingMethod != null ? m_PendingUrl : m_HomeUrl;

#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                using var unityPlayer = new AndroidJavaClass("com.unity3d.player.UnityPlayer");
                using var activity = unityPlayer.GetStatic<AndroidJavaObject>("currentActivity");
                m_Java = new AndroidJavaObject("com.komariar.web.KomariWebView",
                    activity, m_TextureWidth, m_TextureHeight, m_CssWidth, initialUrl);
                m_PixelBuffer = m_Java.Call<AndroidJavaObject>("getPixelBuffer");
                m_Pixels = AndroidJNI.GetDirectByteBuffer(m_PixelBuffer.GetRawObject());
            }
            catch (Exception e)
            {
                Debug.LogError("[KomariAR] WebView を作成できませんでした: " + e);
                m_Java = null;
            }
#endif
            if (m_PendingMethod != null)
            {
                CallJava(m_PendingMethod, m_PendingArgs);
                m_PendingMethod = null;
                m_PendingArgs = null;
                m_PendingUrl = null;
            }
            stateChanged?.Invoke();
        }

        void Update()
        {
            // 両手での拡大縮小が始まったら、押していたタッチは取り消す(リンクを押したことにしない)。
            if (m_Pressed && WindowGrab.WindowOwnerScaleTransformer.isScaling)
            {
                m_Pressed = false;
                m_Dragging = false;
                SendTouch(k_ActionCancel, m_LastPoint);
            }

#if UNITY_ANDROID && !UNITY_EDITOR
            if (m_Java == null)
                return;

            if (m_Java.Call<bool>("consumeFrame"))
            {
                m_Texture.LoadRawTextureData(m_Pixels);
                m_Texture.Apply(false);
            }

            if (Time.unscaledTime >= m_NextStatePoll)
            {
                m_NextStatePoll = Time.unscaledTime + 0.25f;
                PollState();
            }
#endif
        }

        void OnDestroy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (m_Java != null)
            {
                m_Java.Call("destroy");
                m_PixelBuffer?.Dispose();
                m_Java.Dispose();
                m_Java = null;
            }
#endif
            if (m_Texture != null)
                Destroy(m_Texture);
        }

        // ------------------------------------------------------------------
        // ナビゲーション
        // ------------------------------------------------------------------

        public void LoadUrl(string target)
        {
            if (string.IsNullOrWhiteSpace(target))
                return;
            CallJava("loadUrl", target.Trim());
        }

        /// <summary>
        /// 手元で作った HTML(Web 検索の結果ページ)を表示する。baseUrl はこのページの URL として履歴に残る。
        /// 生成した直後(Start の前)に呼んでもよい。
        /// </summary>
        public void LoadHtml(string html, string baseUrl)
        {
            if (string.IsNullOrEmpty(html) || string.IsNullOrEmpty(baseUrl))
                return;
            CallOrDefer(baseUrl, "loadHtml", html, baseUrl);
        }

        /// <summary>
        /// ページを開き、読み込みが終わったら fragments の文を探して黄色の印を付け、そこまでスクロールする
        /// (Web 検索の出典を該当箇所から見せる)。見つからなければページの先頭のまま。生成した直後に呼んでもよい。
        /// </summary>
        public void LoadUrlAndMark(string target, string[] fragments)
        {
            if (string.IsNullOrWhiteSpace(target))
                return;
            var lines = fragments != null ? string.Join("\n", fragments).Replace("\r", " ") : string.Empty;
            CallOrDefer(target.Trim(), "loadUrlAndMark", target.Trim(), lines);
        }

        void CallOrDefer(string displayUrl, string method, params object[] args)
        {
            if (m_Started)
            {
                CallJava(method, args);
                return;
            }
            m_PendingMethod = method;
            m_PendingArgs = args;
            m_PendingUrl = displayUrl;
        }

        public void GoHome() => LoadUrl(m_HomeUrl);
        public void GoBack() => CallJava("goBack");
        public void GoForward() => CallJava("goForward");
        public void Reload() => CallJava("reload");

        // ------------------------------------------------------------------
        // 文字入力(ページ内でフォーカスされている入力欄へ)
        // ------------------------------------------------------------------

        public void SendText(string text)
        {
            if (!string.IsNullOrEmpty(text))
                CallJava("sendText", text);
        }

        public void SendEnter() => CallJava("sendKey", k_KeyEnter);

        /// <summary>
        /// 音声入力などで得た文章を入れる。ページ内の入力欄が選ばれていればそこへ入力し、
        /// 選ばれていなければその言葉で検索する。
        /// </summary>
        public void InputText(string text)
        {
            if (!string.IsNullOrWhiteSpace(text))
                CallJava("inputText", text.Trim(), m_SearchUrl);
        }

        // ------------------------------------------------------------------
        // ポインタ → タッチ
        // ------------------------------------------------------------------

        public void OnInitializePotentialDrag(PointerEventData eventData)
        {
            // ドラッグ開始のしきい値は自前(m_TapSlop)で見るので、uGUI 側のしきい値は使わない。
            eventData.useDragThreshold = false;
        }

        public void OnPointerDown(PointerEventData eventData)
        {
            // ページを操作できるのは 1 本目のポインタだけ。拡大縮小の最中は受け付けない。
            if (m_Pressed || WindowGrab.WindowOwnerScaleTransformer.isScaling)
                return;
            if (!TryGetTexturePoint(eventData, out var point))
                return;

            m_Pressed = true;
            m_Dragging = false;
            m_PointerId = eventData.pointerId;
            m_PressPoint = point;
            m_LastPoint = point;
            SendTouch(k_ActionDown, point);
        }

        public void OnDrag(PointerEventData eventData)
        {
            if (!m_Pressed || eventData.pointerId != m_PointerId)
                return;
            if (!TryGetTexturePoint(eventData, out var point))
                return;

            if (!m_Dragging)
            {
                if ((point - m_PressPoint).sqrMagnitude < m_TapSlop * m_TapSlop)
                    return;
                m_Dragging = true;
            }

            m_LastPoint = point;
            SendTouch(k_ActionMove, point);
        }

        public void OnPointerUp(PointerEventData eventData)
        {
            if (!m_Pressed || eventData.pointerId != m_PointerId)
                return;

            m_Pressed = false;
            m_Dragging = false;
            // 離した位置は「最後に送った位置」にする。タップなら押した位置と同じになり、確実にクリックになる。
            SendTouch(k_ActionUp, m_LastPoint);
        }

        void OnDisable()
        {
            m_Pressed = false;
            m_Dragging = false;
        }

        bool TryGetTexturePoint(PointerEventData eventData, out Vector2 point)
        {
            var rect = (RectTransform)transform;
            Vector2 local;

            var hit = eventData.pointerCurrentRaycast;
            if (hit.gameObject == gameObject)
            {
                // レイ/ポーク: ワールド座標の当たり位置から求める(スクリーン座標は使えない)。
                local = rect.InverseTransformPoint(hit.worldPosition);
            }
            else if (hit.gameObject != null ||
                     !RectTransformUtility.ScreenPointToLocalPointInRectangle(rect, eventData.position, eventData.pressEventCamera, out local))
            {
                // ドラッグ中にページの外へ出た。
                point = default;
                return false;
            }

            var area = rect.rect;
            var u = Mathf.Clamp01((local.x - area.xMin) / area.width);
            var v = Mathf.Clamp01((area.yMax - local.y) / area.height);
            point = new Vector2(u * m_TextureWidth, v * m_TextureHeight);
            return true;
        }

        void SendTouch(int action, Vector2 point) => CallJava("touch", action, point.x, point.y);

        // ------------------------------------------------------------------

        void CallJava(string method, params object[] args)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Java?.Call(method, args);
#endif
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        void PollState()
        {
            // 読み込み開始前は空文字が返るので、その間はホーム URL の表示を残す。
            var newUrl = m_Java.Call<string>("getUrl");
            if (string.IsNullOrEmpty(newUrl))
                newUrl = url;
            var newTitle = m_Java.Call<string>("getTitle") ?? string.Empty;
            var back = m_Java.Call<bool>("canGoBack");
            var forward = m_Java.Call<bool>("canGoForward");

            if (newUrl == url && newTitle == pageTitle && back == canGoBack && forward == canGoForward)
                return;

            url = newUrl;
            pageTitle = newTitle;
            canGoBack = back;
            canGoForward = forward;
            stateChanged?.Invoke();
        }
#endif
    }
}
