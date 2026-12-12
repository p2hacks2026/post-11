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
            // Mac 側での大きさ(ポイント単位)。モニターメニューの図に使う。
            public int pw;
            public int ph;
            // 選べる解像度("幅x高さ")。
            public string[] modes = new string[0];

            /// <summary>Mac 側での位置と大きさ(ポイント単位)。古い Mac 側アプリは大きさを送らないので、映像の大きさで代用する。</summary>
            public Rect macBounds => new Rect(x, y, pw > 0 ? pw : Mathf.Max(w, 1), ph > 0 ? ph : Mathf.Max(h, 1));

            public bool Supports(int width, int height) => modes != null && Array.IndexOf(modes, width + "x" + height) >= 0;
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
        [Tooltip("モニターメニューから増やしたディスプレイを、隣のウィンドウからどれだけ離して置くか [m]")]
        [SerializeField, Min(0f)] float m_WindowGap = 0.02f;
        [Tooltip("頭の位置が取れるまで待つ最大時間 [秒]")]
        [SerializeField, Min(0f)] float m_TrackingWaitTimeout = 3f;

        [Header("モニターメニュー")]
        [Tooltip("設定の「接続」タブから開くメニュー")]
        [SerializeField] FloatingWindow m_MonitorMenuPrefab;
        [SerializeField, Min(0.2f)] float m_MenuDistance = 0.55f;
        [Tooltip("目線からの高さのずれ [m]")]
        [SerializeField] float m_MenuHeightOffset = -0.08f;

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
        FloatingWindow m_MonitorMenu;

        // 「+」で追加を頼んだ相手と向き。新しいディスプレイが届いたら、VR の中でもその向きの隣に出す。
        int m_PendingBesideId = -1;
        int m_PendingDirection;
        float m_PendingUntil;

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
        /// <summary>Mac から届いたディスプレイの枚数(閉じて隠したものも含む)。</summary>
        public int macDisplayCount => m_List.displays.Length;
        /// <summary>閉じて隠している(仮想ではない)ディスプレイの枚数。</summary>
        public int hiddenDisplayCount => m_Hidden.Count;
        /// <summary>Mac 側で KomariMacLink に画面収録が許可されているか。</summary>
        public bool hasScreenAccess => m_List.screenAccess;
        /// <summary>Mac 側でアクセシビリティが許可されていて、手でクリックできるか。</summary>
        public bool canClickOnMac => m_List.canClick;

        /// <summary>Mac から届いている、いまのディスプレイの一覧。</summary>
        public IReadOnlyList<DisplayInfo> displays => m_List.displays;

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
                m_PendingBesideId = -1;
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
        public void AddDisplay()
        {
            m_PendingBesideId = -1;
            CallJava("addDisplay");
        }

        /// <summary>仮想ディスプレイを、そのディスプレイの隣に増やす。direction: 0 = 右, 1 = 左, 2 = 上, 3 = 下。</summary>
        public void AddDisplayBeside(int displayId, int direction)
        {
            m_PendingBesideId = displayId;
            m_PendingDirection = direction;
            m_PendingUntil = Time.unscaledTime + 10f;
            CallJava("addDisplayBeside", displayId, direction);
        }

        /// <summary>Mac 側の並びで、ディスプレイを別のディスプレイの隣へ移す。direction: 0 = 右, 1 = 左, 2 = 上, 3 = 下。</summary>
        public void MoveDisplayBeside(int displayId, int referenceId, int direction)
        {
            CallJava("arrange", displayId, 0, referenceId, direction);
            // VR の中のウィンドウも同じように動かす(ほかのウィンドウはそのまま)。
            if (TryGetWindow(displayId, out var window) && TryGetWindow(referenceId, out var reference))
                PlaceBeside(window, reference, direction);
        }

        /// <summary>Mac 側の並びで、2 枚のディスプレイの場所を入れ替える。</summary>
        public void SwapDisplays(int displayId, int otherId)
        {
            CallJava("arrange", displayId, 1, otherId, 0);
            // VR の中のウィンドウも、2 枚の場所を入れ替える。
            if (TryGetWindow(displayId, out var a) && TryGetWindow(otherId, out var b))
            {
                var ta = a.transform;
                var tb = b.transform;
                var position = ta.position;
                var rotation = ta.rotation;
                ta.SetPositionAndRotation(tb.position, tb.rotation);
                tb.SetPositionAndRotation(position, rotation);
            }
        }

        bool TryGetWindow(int displayId, out FloatingWindow window)
        {
            window = m_Windows.TryGetValue(displayId, out var surface) && surface != null ? surface.window : null;
            return window != null;
        }

        /// <summary>
        /// ウィンドウを、基準のウィンドウの隣(0 右 / 1 左 / 2 上 / 3 下)に置く。
        /// 左右は境目を軸に、自分の方を向くように少し内側へ傾ける。
        /// </summary>
        void PlaceBeside(FloatingWindow window, FloatingWindow reference, int direction)
        {
            var r = reference.transform;
            var referenceSize = reference.worldSize;
            var size = window.worldSize;
            var rotation = r.rotation;
            Vector3 position;

            if (direction <= 1)
            {
                var side = direction == 0 ? 1f : -1f;
                var hinge = r.position + r.rotation * new Vector3(side * (referenceSize.x * 0.5f + m_WindowGap), 0f, 0f);
                position = hinge + rotation * new Vector3(side * size.x * 0.5f, 0f, 0f);
                var head = ResolveHead();
                if (head != null)
                {
                    var toWindow = Vector3.ProjectOnPlane(position - head.position, Vector3.up);
                    var forward = Vector3.ProjectOnPlane(r.forward, Vector3.up);
                    if (toWindow.sqrMagnitude > 1e-6f && forward.sqrMagnitude > 1e-6f)
                    {
                        var yaw = Mathf.Clamp(Vector3.SignedAngle(forward, toWindow, Vector3.up), -60f, 60f);
                        rotation = Quaternion.AngleAxis(yaw, Vector3.up) * r.rotation;
                        position = hinge + rotation * new Vector3(side * size.x * 0.5f, 0f, 0f);
                    }
                }
            }
            else
            {
                var up = direction == 2 ? 1f : -1f;
                position = r.position + r.rotation * new Vector3(0f, up * ((referenceSize.y + size.y) * 0.5f + m_WindowGap), 0f);
            }

            window.transform.SetPositionAndRotation(position, rotation);
        }

        /// <summary>仮想ディスプレイを消す(ウィンドウも閉じる)。Mac 本体や実物のモニターは消せない。</summary>
        public void RemoveDisplay(int displayId) => CallJava("removeDisplay", displayId);

        /// <summary>ディスプレイの解像度を変える。Mac が対応している大きさ(DisplayInfo.modes)だけ効く。</summary>
        public void SetResolution(int displayId, int width, int height) => CallJava("setMode", displayId, width, height);

        /// <summary>モニターメニューを、いまの頭の正面に出す。すでに出ていれば正面へ持ってくる。</summary>
        public void OpenMonitorMenu()
        {
            if (m_MonitorMenuPrefab == null)
                return;

            var head = ResolveHead();
            var headPosition = head != null ? head.position : transform.position;
            var forward = Vector3.ProjectOnPlane(head != null ? head.forward : transform.forward, Vector3.up);
            forward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;
            var offset = forward * m_MenuDistance + Vector3.up * m_MenuHeightOffset;
            var rotation = Quaternion.LookRotation(offset.normalized, Vector3.up);

            if (m_MonitorMenu == null)
                m_MonitorMenu = Instantiate(m_MonitorMenuPrefab, headPosition + offset, rotation);
            else
                m_MonitorMenu.transform.SetPositionAndRotation(headPosition + offset, rotation);
        }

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
            // 上下に重なっているものは同じ列にする。
            var columns = new Dictionary<int, int>();
            for (var i = 0; i < ordered.Count; i++)
            {
                var column = i == 0 ? 0 : columns[ordered[i - 1].id] + (IsStacked(ordered[i - 1], ordered[i]) ? 0 : 1);
                columns[ordered[i].id] = column;
            }
            var main = ordered.Find(d => d.isMain);
            var mainColumn = main != null ? columns[main.id] : 0;
            // 上下の相手を先に出しておくため、メインに近い順に出す。
            if (main != null)
            {
                var center = main.macBounds.center;
                ordered.Sort((a, b) => (a.macBounds.center - center).sqrMagnitude.CompareTo((b.macBounds.center - center).sqrMagnitude));
            }

            foreach (var info in ordered)
            {
                if (m_Windows.ContainsKey(info.id) || m_Hidden.Contains(info.id) || m_DisplayPrefab == null)
                    continue;

#if UNITY_ANDROID && !UNITY_EDITOR
                var decoder = m_Java.Call<AndroidJavaObject>("getDisplay", info.id);
                if (decoder == null)
                    continue;

                var window = Spawn(m_DisplayPrefab, (columns[info.id] - mainColumn) * m_AngleStep, m_Distance, m_HeightOffset);
                var surface = window.GetComponentInChildren<MacDisplaySurface>();
                surface.Initialize(this, info, decoder);
                if (info.isVirtual && Time.unscaledTime < m_PendingUntil && TryGetWindow(m_PendingBesideId, out var reference))
                {
                    PlaceBeside(window, reference, m_PendingDirection);
                    m_PendingBesideId = -1;
                }
                else if (TryFindStacked(info, out var stacked, out var direction))
                {
                    PlaceBeside(window, stacked, direction);
                }
                m_Windows[info.id] = surface;
#endif
            }
        }

        /// <summary>Mac の並びで、2 枚が上下に重なっているか(横の範囲が重なり、縦の範囲は重ならない)。</summary>
        static bool IsStacked(DisplayInfo a, DisplayInfo b)
        {
            var ra = a.macBounds;
            var rb = b.macBounds;
            return ra.xMin < rb.xMax && rb.xMin < ra.xMax && (ra.yMax <= rb.yMin || rb.yMax <= ra.yMin);
        }

        /// <summary>Mac の並びで上か下にあり、もうウィンドウが出ているディスプレイのうち、いちばん近いものを探す。</summary>
        bool TryFindStacked(DisplayInfo info, out FloatingWindow reference, out int direction)
        {
            reference = null;
            direction = 0;
            var best = float.MaxValue;
            foreach (var other in m_List.displays)
            {
                if (other.id == info.id || !IsStacked(info, other) || !TryGetWindow(other.id, out var window))
                    continue;
                var dy = info.macBounds.center.y - other.macBounds.center.y;
                if (Mathf.Abs(dy) >= best)
                    continue;
                best = Mathf.Abs(dy);
                reference = window;
                direction = dy < 0f ? 2 : 3; // Mac の座標は下向きが正
            }
            return reference != null;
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
