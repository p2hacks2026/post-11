using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace KomariAR
{
    /// <summary>
    /// 目の前の Mac とつなぎ、Mac のディスプレイ 1 枚ごとにウィンドウ(MacDisplaySurface)を出す。
    /// Mac 側では KomariMacLink.app を動かしておく。つなぐのは USB(adb reverse の 127.0.0.1)の Mac だけで、
    /// Wi-Fi で探すのは wifiDiscovery を入れたときだけ(既定は切。知らない Mac に勝手につながらないように)。
    /// 操作(ディスプレイの追加など)は設定画面の「接続」タブ(Settings/ConnectionSettingsPage)から行う。
    /// 実体は Android 側の Assets/Plugins/Android/KomariMacLink.java で、実機でだけ動く。
    /// シーンに 1 つ置く。
    /// </summary>
    [DisallowMultipleComponent]
    public class MacLink : MonoBehaviour
    {
        [Serializable]
        public class DisplayInfo
        {
            public int id;
            public string name;
            public int w;
            public int h;
            public bool isVirtual;
            public bool isMain;
            public int x;
            public int y;
        }

        [Serializable]
        class DisplayList
        {
            public DisplayInfo[] displays = new DisplayInfo[0];
            public bool screenAccess = true;
            public bool canClick = true;
            public bool canAdd = true;
        }

        [SerializeField] FloatingWindow m_DisplayPrefab;
        [Tooltip("置き場所の基準になる頭(カメラ)。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head;
        [SerializeField] int m_Port = 47800;

        [Header("ディスプレイの置き場所")]
        [Tooltip("頭からディスプレイまでの水平距離 [m]")]
        [SerializeField, Min(0.2f)] float m_Distance = 0.9f;
        [Tooltip("目線からの高さのずれ [m]")]
        [SerializeField] float m_HeightOffset = 0.05f;
        [Tooltip("隣り合うディスプレイの角度差 [度]")]
        [SerializeField, Range(10f, 120f)] float m_AngleStep = 62f;

        [Tooltip("頭の位置が取れるまで待つ最大時間 [秒]")]
        [SerializeField, Min(0f)] float m_TrackingWaitTimeout = 3f;

        [Header("手での操作")]
        [Tooltip("つまんだ位置でクリック / ドラッグする。オフにすると Mac のマウスだけで操作する")]
        [SerializeField] bool m_HandClicks = true;

        readonly Dictionary<int, MacDisplaySurface> m_Windows = new Dictionary<int, MacDisplaySurface>();
        // ユーザーが閉じた(仮想ではない)ディスプレイ。つなぎ直すまで出し直さない。
        readonly HashSet<int> m_Hidden = new HashSet<int>();
        DisplayList m_List = new DisplayList();
        int m_SeenVersion = -1;
        bool m_Connected;
        bool m_WifiDiscovery;
        float m_NextPoll;

        // 起動したときの頭の位置と正面。ディスプレイはいつもこの向きを基準に並べる。
        bool m_HasAnchor;
        Vector3 m_AnchorPosition;
        Vector3 m_AnchorForward;

#if UNITY_ANDROID && !UNITY_EDITOR
        AndroidJavaObject m_Java;
#endif

        public static MacLink instance { get; private set; }

        public bool isConnected => m_Connected;
        public bool canAddDisplay => m_Connected && m_List.canAdd && m_List.screenAccess;
        public int displayCount => m_Windows.Count;
        /// <summary>いま開いているディスプレイのウィンドウ。</summary>
        public IReadOnlyCollection<MacDisplaySurface> windows => m_Windows.Values;
        /// <summary>Mac から届いたディスプレイの枚数(閉じて隠したものも含む)。</summary>
        public int macDisplayCount => m_List.displays.Length;
        /// <summary>閉じて隠している(仮想ではない)ディスプレイの枚数。</summary>
        public int hiddenDisplayCount => m_Hidden.Count;
        /// <summary>Mac 側で KomariMacLink に画面収録が許可されているか。</summary>
        public bool hasScreenAccess => m_List.screenAccess;
        /// <summary>Mac 側でアクセシビリティが許可されていて、手でクリックできるか。</summary>
        public bool canClickOnMac => m_List.canClick;

        /// <summary>同じ Wi-Fi で Mac の呼びかけを聞いてつなぐか。既定は切(USB の Mac だけにつなぐ)。</summary>
        public bool wifiDiscovery
        {
            get => m_WifiDiscovery;
            set
            {
                if (m_WifiDiscovery == value)
                    return;
                m_WifiDiscovery = value;
                Debug.Log("[KomariAR] Mac を Wi-Fi で探す: " + (value ? "入" : "切"));
                CallJava("setWifiDiscovery", value);
                stateChanged?.Invoke();
            }
        }

        public bool handClicks
        {
            get => m_HandClicks;
            set
            {
                m_HandClicks = value;
                stateChanged?.Invoke();
            }
        }

        /// <summary>接続・ディスプレイの枚数・設定のいずれかが変わったときに呼ばれる。</summary>
        public event Action stateChanged;

        void Awake()
        {
            instance = this;
        }

        IEnumerator Start()
        {
            // トラッキング開始前はカメラが原点にいるので、頭の位置が入るまで少し待つ。
            var deadline = Time.realtimeSinceStartup + m_TrackingWaitTimeout;
            while (Time.realtimeSinceStartup < deadline)
            {
                var head = ResolveHead();
                if (head != null && head.localPosition.sqrMagnitude > 1e-6f)
                    break;
                yield return null;
            }

            yield return null;
            ResolveAnchor();

#if UNITY_ANDROID && !UNITY_EDITOR
            try
            {
                m_Java = new AndroidJavaObject("com.komariar.maclink.KomariMacLink", m_Port);
                // 起動を待つ間に設定で入れられていれば反映する(既定は切)。
                if (m_WifiDiscovery)
                    m_Java.Call("setWifiDiscovery", true);
            }
            catch (Exception e)
            {
                Debug.LogError("[KomariAR] Mac との接続を開始できませんでした: " + e);
            }
#endif
            stateChanged?.Invoke();
        }

        void OnDestroy()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (m_Java != null)
            {
                m_Java.Call("destroy");
                m_Java.Dispose();
                m_Java = null;
            }
#endif
            if (instance == this)
                instance = null;
        }

        void Update()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (m_Java == null || Time.unscaledTime < m_NextPoll)
                return;
            m_NextPoll = Time.unscaledTime + 0.2f;

            var connected = m_Java.Call<bool>("isConnected");
            var version = m_Java.Call<int>("getDisplaysVersion");
            if (connected == m_Connected && version == m_SeenVersion)
                return;

            if (connected != m_Connected)
            {
                Debug.Log(connected ? "[KomariAR] Mac につながりました" : "[KomariAR] Mac との接続が切れました");
                // つないだときの頭の正面を基準に並べ直す(起動してからしばらく後に USB を挿すこともある)。
                if (connected)
                    m_HasAnchor = false;
            }
            if (!connected)
                m_Hidden.Clear();
            m_Connected = connected;
            m_SeenVersion = version;

            var json = m_Java.Call<string>("getDisplaysJson");
            m_List = string.IsNullOrEmpty(json) ? new DisplayList() : JsonUtility.FromJson<DisplayList>(json);
            if (m_List.displays == null)
                m_List.displays = new DisplayInfo[0];
            SyncWindows();
            stateChanged?.Invoke();
#endif
        }

        // ------------------------------------------------------------------
        // 操作
        // ------------------------------------------------------------------

        /// <summary>Mac に仮想ディスプレイを 1 枚増やす。</summary>
        public void AddDisplay() => CallJava("addDisplay");

        public void ToggleHandClicks() => handClicks = !m_HandClicks;

        /// <summary>閉じて隠したディスプレイを、いまの頭の正面を基準にもう一度出す。</summary>
        public void ShowHiddenDisplays()
        {
            if (m_Hidden.Count == 0)
                return;

            m_Hidden.Clear();
            m_HasAnchor = false;
            SyncWindows();
            stateChanged?.Invoke();
        }

        /// <summary>action: 0 = 移動, 1 = 押す, 2 = 離す, 3 = ドラッグ。x, y は画面の左上を 0、右下を 1 とした位置。</summary>
        public void SendPointer(int displayId, int action, float x, float y) => CallJava("sendPointer", displayId, action, x, y);

        /// <summary>ウィンドウが閉じられた。仮想ディスプレイなら Mac 側からも消す。</summary>
        public void OnWindowClosed(MacDisplaySurface surface)
        {
            if (!m_Windows.TryGetValue(surface.displayId, out var current) || current != surface)
                return;

            m_Windows.Remove(surface.displayId);
            if (surface.isVirtual)
                CallJava("removeDisplay", surface.displayId);
            else
                m_Hidden.Add(surface.displayId);
            stateChanged?.Invoke();
        }

        // ------------------------------------------------------------------

        void SyncWindows()
        {
            // 無くなったディスプレイのウィンドウを閉じる。
            var gone = new List<int>();
            foreach (var pair in m_Windows)
            {
                if (Array.FindIndex(m_List.displays, d => d.id == pair.Key) < 0)
                    gone.Add(pair.Key);
            }
            foreach (var id in gone)
            {
                var surface = m_Windows[id];
                m_Windows.Remove(id);
                if (surface != null)
                    Destroy(surface.window.gameObject);
            }

            // 増えたディスプレイのウィンドウを出す。Mac 側の並び(左から右)の順に、メインを正面にして扇状に置く。
            var ordered = new List<DisplayInfo>(m_List.displays);
            ordered.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.id.CompareTo(b.id));
            var mainIndex = Mathf.Max(ordered.FindIndex(d => d.isMain), 0);

            for (var i = 0; i < ordered.Count; i++)
            {
                var info = ordered[i];
                if (m_Windows.ContainsKey(info.id) || m_Hidden.Contains(info.id) || m_DisplayPrefab == null)
                    continue;

#if UNITY_ANDROID && !UNITY_EDITOR
                var decoder = m_Java.Call<AndroidJavaObject>("getDisplay", info.id);
                if (decoder == null)
                    continue;

                var window = Spawn(m_DisplayPrefab, (i - mainIndex) * m_AngleStep, m_Distance, m_HeightOffset);
                var surface = window.GetComponentInChildren<MacDisplaySurface>();
                surface.Initialize(this, info, decoder);
                m_Windows[info.id] = surface;
#endif
            }
        }

        FloatingWindow Spawn(FloatingWindow prefab, float yawDegrees, float distance, float heightOffset)
        {
            ResolveAnchor();
            var direction = Quaternion.AngleAxis(yawDegrees, Vector3.up) * m_AnchorForward;
            var position = m_AnchorPosition + direction * distance + Vector3.up * heightOffset;
            var rotation = Quaternion.LookRotation((position - m_AnchorPosition).normalized, Vector3.up);
            return Instantiate(prefab, position, rotation);
        }

        void ResolveAnchor()
        {
            if (m_HasAnchor)
                return;

            var head = ResolveHead();
            var forward = head != null ? Vector3.ProjectOnPlane(head.forward, Vector3.up) : Vector3.forward;
            m_AnchorForward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
            m_AnchorPosition = head != null ? head.position : transform.position;
            m_HasAnchor = true;
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }

        void CallJava(string method, params object[] args)
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            m_Java?.Call(method, args);
#endif
        }
    }
}
