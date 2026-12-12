using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace KomariAR
{
    /// <summary>
    /// モニターメニュー。左に Mac のディスプレイの並びを格子(グリッド)の図で出し、選んだディスプレイの解像度を
    /// 右の一覧から選んで「適用」する(適用するとメニューは閉じる)。
    /// 番号は Mac 本体(メイン)が 1、ほかは Mac が認識した順に 2, 3, …。
    /// 押せる解像度は、そのディスプレイが対応しているものだけ(仮想ディスプレイは一覧の全部)。
    /// ディスプレイに手(レイや指先)を合わせると、上下左右の空いているマスに丸い「+」が出て、そこに仮想ディスプレイを増やせる。
    /// ディスプレイをつまんで動かすと並べ替えられる: ほかのディスプレイの上で離すと入れ替え、空いているマスで離すとそこへ移る。
    /// 並べ替えは離した時点で Mac と VR の中のウィンドウに反映する。
    /// 「Delete」は、選んでいる仮想ディスプレイを消す(Mac 本体や実物のモニターは消せない)。
    ///
    /// 図は Mac の座標をそのまま描くのではなく、マス目にそろえて描く
    /// (Mac 本体と仮想ディスプレイは大きさが違うので、そのまま描くと段がずれて見えるため)。
    /// </summary>
    [DisallowMultipleComponent]
    public class MonitorMenu : MonoBehaviour
    {
        // 右に並べる解像度(上から)。ボタンの並びと同じ順。
        static readonly Vector2Int[] k_Resolutions =
        {
            new Vector2Int(3840, 2160),
            new Vector2Int(1920, 1080),
            new Vector2Int(1680, 1080),
            new Vector2Int(1600, 900),
            new Vector2Int(1440, 1080),
            new Vector2Int(1440, 900),
            new Vector2Int(1366, 768),
            new Vector2Int(1360, 768),
        };

        // マス 1 つの大きさ(Mac のポイント単位)。仮想ディスプレイの既定の大きさ。
        static readonly Vector2 k_Cell = new Vector2(1920f, 1080f);

        // 上下左右。並びは Mac に送る向きの番号と同じ(0 右 / 1 左 / 2 上 / 3 下)。図の座標は上向きが正。
        static readonly Vector2Int[] k_Directions = { Vector2Int.right, Vector2Int.left, Vector2Int.up, Vector2Int.down };

        [Header("参照(プレハブ内で設定済み)")]
        [Tooltip("ディスプレイの図を置く領域")]
        [SerializeField] RectTransform m_Area;
        [Tooltip("ディスプレイ 1 枚ぶんの箱のひな形(非表示にしておく)")]
        [SerializeField] Button m_BoxTemplate;
        [Tooltip("解像度のボタン。k_Resolutions と同じ順")]
        [SerializeField] Button[] m_ResolutionButtons = new Button[0];
        [SerializeField] Button m_ApplyButton;
        [Tooltip("空いているマスに出す「+」のひな形(非表示にしておく)")]
        [SerializeField] Button m_PlusTemplate;
        [SerializeField] Button m_DeleteButton;

        [Header("+ ボタン")]
        [Tooltip("手を離してから「+」を消すまでの時間 [秒](「+」へ手を動かす間に消えないように)")]
        [SerializeField, Min(0f)] float m_PlusLinger = 1.2f;

        [Header("図")]
        [Tooltip("1 マスを、領域の横幅に対してどれだけの幅で描くか(多いときは収まるように小さくする)")]
        [SerializeField, Range(0.05f, 0.5f)] float m_BoxWidthRatio = 0.245f;
        [SerializeField, Min(0f)] float m_BoxGap = 12f;

        [Header("色")]
        // ボタンはふだん 0.8 倍の明るさで描き、指したときに元の明るさになる。ここはその「元の明るさ」。
        [SerializeField] Color m_BoxColor = new Color(0.84f, 0.84f, 0.84f, 1f);
        [SerializeField] Color m_SelectedColor = new Color(0.30f, 0.67f, 1f, 1f);
        [SerializeField] Color m_ResolutionColor = new Color(0.16f, 0.16f, 0.25f, 1f);
        [Tooltip("並べ替えの行き先(入れ替える相手、空いているマス)と、追加中のディスプレイの色")]
        [SerializeField] Color m_DropColor = new Color(0.55f, 0.80f, 1f, 1f);

        readonly List<Button> m_Boxes = new List<Button>();
        readonly List<int> m_BoxIds = new List<int>();
        // ディスプレイごとのマス(メインが (0, 0)、右と上が正)
        readonly Dictionary<int, Vector2Int> m_Cells = new Dictionary<int, Vector2Int>();
        readonly Button[] m_Plus = new Button[4];
        readonly bool[] m_PlusFree = new bool[4];
        float m_PlusUntil;
        int m_PlusOwnerId = -1; // 「+」を出している相手のディスプレイ
        MacLink m_Link;
        int m_SelectedId = -1;
        int m_Pending = -1; // 選んだがまだ適用していない解像度(k_Resolutions の番号)

        // 図の描き方(マス → 図の座標)。いったん決めたら、収まらなくなるまで変えない。
        bool m_HasDiagram;
        Vector2 m_GridCenter;
        float m_Scale = 1f;

        // 並べ替え(ドラッグ)
        int m_DragId = -1;
        Vector2 m_DragHome;
        Vector2 m_DragGrip;
        int m_DropSwapId = -1;
        int m_DropBesideId = -1;
        int m_DropDirection;
        Vector2Int m_DropCell;
        Image m_Ghost;

        // 「+」を押してから、新しいディスプレイが届くまでの仮の箱
        int m_AddingCount = -1;
        Vector2Int m_AddingCell;
        float m_AddingUntil;

        /// <summary>右に並べる解像度(上から)。</summary>
        public static IReadOnlyList<Vector2Int> resolutions => k_Resolutions;

        public static string Label(Vector2Int resolution) => resolution.x + " × " + resolution.y;

        Vector2 pitch => k_Cell * m_Scale;

        void Start()
        {
            m_Link = MacLink.instance != null ? MacLink.instance : FindFirstObjectByType<MacLink>();

            for (var i = 0; i < m_ResolutionButtons.Length && i < k_Resolutions.Length; i++)
            {
                var index = i;
                m_ResolutionButtons[i].onClick.AddListener(() => OnResolution(index));
            }
            m_ApplyButton.onClick.AddListener(OnApply);
            m_DeleteButton.onClick.AddListener(OnDelete);
            for (var i = 0; i < m_Plus.Length; i++)
            {
                var direction = i;
                m_Plus[i] = Instantiate(m_PlusTemplate, m_Area);
                m_Plus[i].onClick.AddListener(() => OnAdd(direction));
            }

            if (m_Link != null)
                m_Link.stateChanged += Rebuild;
            Rebuild();
        }

        void OnDestroy()
        {
            if (m_Link != null)
                m_Link.stateChanged -= Rebuild;
        }

        void Update()
        {
            // 追加が届かないまま時間が経ったら、仮の箱を消す。
            if (m_AddingCount >= 0 && Time.unscaledTime > m_AddingUntil)
            {
                m_AddingCount = -1;
                ShowGhost(false, default);
            }

            // ディスプレイか「+」に手が乗っている間、そのディスプレイのまわりに「+」を出しておく。
            var over = false;
            for (var i = 0; i < m_Plus.Length && !over; i++)
                over = m_Plus[i] != null && m_Plus[i].gameObject.activeSelf && IsOver(m_Plus[i]);
            for (var i = 0; i < m_Boxes.Count && !over; i++)
            {
                if (!IsOver(m_Boxes[i]))
                    continue;
                over = true;
                if (m_PlusOwnerId != m_BoxIds[i])
                {
                    m_PlusOwnerId = m_BoxIds[i];
                    PlacePlusButtons();
                }
            }
            if (over)
                m_PlusUntil = Time.unscaledTime + m_PlusLinger;

            var show = m_DragId < 0 && m_AddingCount < 0 && m_Cells.ContainsKey(m_PlusOwnerId)
                && Time.unscaledTime < m_PlusUntil && m_Link != null && m_Link.canAddDisplay;
            for (var i = 0; i < m_Plus.Length; i++)
            {
                if (m_Plus[i] == null)
                    continue;
                var active = show && m_PlusFree[i];
                if (m_Plus[i].gameObject.activeSelf != active)
                    m_Plus[i].gameObject.SetActive(active);
            }
        }

        static bool IsOver(Component target)
        {
            var hover = target.GetComponent<PointerHover>();
            return hover != null && hover.isOver;
        }

        // ------------------------------------------------------------------
        // ボタン
        // ------------------------------------------------------------------

        void OnResolution(int index)
        {
            m_Pending = index;
            RefreshButtons();
        }

        void OnApply()
        {
            var info = Find(m_SelectedId);
            if (m_Link != null && info != null && m_Pending >= 0 && info.Supports(k_Resolutions[m_Pending].x, k_Resolutions[m_Pending].y))
            {
                var resolution = k_Resolutions[m_Pending];
                m_Link.SetResolution(info.id, resolution.x, resolution.y);
            }
            m_Pending = -1;

            // 適用したらメニューを閉じる。
            var window = GetComponent<FloatingWindow>();
            if (window != null)
                window.Close();
            else
                RefreshButtons();
        }

        void OnAdd(int direction)
        {
            if (m_Link == null || !m_Cells.TryGetValue(m_PlusOwnerId, out var cell))
                return;
            m_Link.AddDisplayBeside(m_PlusOwnerId, direction);
            m_PlusUntil = 0f;

            // Mac から届くまでの間も、押した向きのマスに仮の箱を出しておく。
            m_AddingCell = cell + k_Directions[direction];
            m_AddingCount = m_Link.displays.Count;
            m_AddingUntil = Time.unscaledTime + 6f;
            ShowGhost(true, m_AddingCell);
        }

        void OnDelete()
        {
            var info = Find(m_SelectedId);
            if (m_Link != null && info != null && info.isVirtual)
                m_Link.RemoveDisplay(info.id);
        }

        void Select(int id)
        {
            if (m_SelectedId == id)
                return;
            m_SelectedId = id;
            m_Pending = -1;
            RefreshBoxes();
            RefreshButtons();
        }

        // ------------------------------------------------------------------
        // 並べ替え(ディスプレイの箱をつまんで動かす)
        // ------------------------------------------------------------------

        void OnDragBegan(int id, PointerEventData eventData)
        {
            var index = m_BoxIds.IndexOf(id);
            if (index < 0 || m_DragId >= 0 || m_Link == null || !m_Link.isConnected)
                return;

            var box = (RectTransform)m_Boxes[index].transform;
            m_DragId = id;
            m_DragHome = box.anchoredPosition;
            m_DragGrip = TryGetPoint(eventData, out var point) ? m_DragHome - point : Vector2.zero;
            box.SetAsLastSibling();
            ClearDrop();
        }

        void OnDragMoved(int id, PointerEventData eventData)
        {
            var index = m_BoxIds.IndexOf(id);
            if (id != m_DragId || index < 0)
                return;

            var box = (RectTransform)m_Boxes[index].transform;
            if (!TryGetPoint(eventData, out var point))
            {
                // 図の外へ出たら取りやめ(そこで離しても並びは変わらない)。
                box.anchoredPosition = m_DragHome;
                ClearDrop();
                return;
            }
            box.anchoredPosition = point + m_DragGrip;
            FindDrop(id, box.anchoredPosition);
        }

        void OnDragEnded(int id)
        {
            if (id != m_DragId)
                return;

            var index = m_BoxIds.IndexOf(id);
            var box = index >= 0 ? (RectTransform)m_Boxes[index].transform : null;

            // 図は、Mac から新しい並びが届いたときに描き直される。それまでは離した先に置いておく。
            if (m_Link != null && m_DropSwapId >= 0)
            {
                var other = (RectTransform)m_Boxes[m_BoxIds.IndexOf(m_DropSwapId)].transform;
                if (box != null)
                    box.anchoredPosition = other.anchoredPosition;
                other.anchoredPosition = m_DragHome;
                m_Link.SwapDisplays(id, m_DropSwapId);
            }
            else if (m_Link != null && m_DropBesideId >= 0)
            {
                if (box != null)
                    box.anchoredPosition = ToDiagram(m_DropCell);
                m_Link.MoveDisplayBeside(id, m_DropBesideId, m_DropDirection);
            }
            else if (box != null)
            {
                box.anchoredPosition = m_DragHome;
            }

            m_DragId = -1;
            ClearDrop();
        }

        /// <summary>レイが当たっている場所を、図の座標で返す。図の外(後ろの窓など)なら false。</summary>
        bool TryGetPoint(PointerEventData eventData, out Vector2 point)
        {
            var hit = eventData.pointerCurrentRaycast;
            if (!hit.isValid || !hit.gameObject.transform.IsChildOf(m_Area))
            {
                point = default;
                return false;
            }
            point = m_Area.InverseTransformPoint(hit.worldPosition);
            return true;
        }

        /// <summary>いま離したらどうなるかを決めて、行き先に色を付ける。箱の中心がいちばん近いマスで決める。</summary>
        void FindDrop(int id, Vector2 boxCenter)
        {
            ClearDrop();
            if (!m_Cells.TryGetValue(id, out var home))
                return;

            var cell = ToCell(boxCenter);
            if (cell == home)
                return;

            // ほかのディスプレイのマスなら、入れ替え。
            var occupant = OccupantOf(cell, id);
            if (occupant >= 0)
            {
                m_DropSwapId = occupant;
                RefreshBoxes();
                return;
            }

            // 空いているマスなら、隣にある(自分以外の)ディスプレイを基準に、そこへ移す。
            for (var direction = 0; direction < k_Directions.Length; direction++)
            {
                var neighbor = OccupantOf(cell - k_Directions[direction], id);
                if (neighbor < 0)
                    continue;
                m_DropBesideId = neighbor;
                m_DropDirection = direction;
                m_DropCell = cell;
                ShowGhost(true, cell);
                return;
            }
        }

        void ClearDrop()
        {
            m_DropSwapId = -1;
            m_DropBesideId = -1;
            if (m_AddingCount < 0)
                ShowGhost(false, default);
            else
                ShowGhost(true, m_AddingCell);
            RefreshBoxes();
        }

        /// <summary>薄い青の仮の箱(並べ替えの行き先や、追加中のディスプレイ)を、そのマスに出す。</summary>
        void ShowGhost(bool show, Vector2Int cell)
        {
            if (!show)
            {
                if (m_Ghost != null)
                    m_Ghost.gameObject.SetActive(false);
                return;
            }

            if (m_Ghost == null)
            {
                var go = new GameObject("DropGhost", typeof(RectTransform));
                go.layer = m_Area.gameObject.layer;
                go.transform.SetParent(m_Area, false);
                m_Ghost = go.AddComponent<Image>();
                m_Ghost.raycastTarget = false;
                var ghostRect = m_Ghost.rectTransform;
                ghostRect.anchorMin = ghostRect.anchorMax = ghostRect.pivot = new Vector2(0.5f, 0.5f);
            }
            m_Ghost.color = new Color(m_DropColor.r, m_DropColor.g, m_DropColor.b, 0.45f);
            m_Ghost.rectTransform.sizeDelta = BoxSize(k_Cell);
            m_Ghost.rectTransform.anchoredPosition = ToDiagram(cell);
            m_Ghost.transform.SetAsFirstSibling();
            m_Ghost.gameObject.SetActive(true);
        }

        // ------------------------------------------------------------------
        // 図
        // ------------------------------------------------------------------

        /// <summary>ディスプレイの図を作り直す(増減や解像度・並びの変更のたび)。</summary>
        void Rebuild()
        {
            // 動かしている最中に並びが変わったら、並べ替えはやめる。
            m_DragId = -1;
            m_DropSwapId = -1;
            m_DropBesideId = -1;

            foreach (var box in m_Boxes)
                Destroy(box.gameObject);
            m_Boxes.Clear();
            m_BoxIds.Clear();
            m_Cells.Clear();

            var displays = m_Link != null ? m_Link.displays : null;
            var count = displays != null ? displays.Count : 0;
            if (m_AddingCount >= 0 && count > m_AddingCount)
                m_AddingCount = -1; // 追加したディスプレイが届いた
            if (m_AddingCount < 0)
                ShowGhost(false, default);

            if (count == 0)
            {
                m_SelectedId = -1;
                m_Pending = -1;
                RefreshButtons();
                return;
            }

            // 選んでいたディスプレイが無くなったら、メインを選び直す。
            if (Find(m_SelectedId) == null)
            {
                m_SelectedId = displays[0].id;
                foreach (var info in displays)
                {
                    if (info.isMain)
                        m_SelectedId = info.id;
                }
                m_Pending = -1;
            }

            AssignCells(displays);

            // いまの描き方のままで全部が収まるなら、描き方を変えない(増やしたり動かしたりしても、ほかの箱が動かない)。
            // 収まらないときだけ、全体が真ん中に来るように描き直す。
            var min = new Vector2Int(int.MaxValue, int.MaxValue);
            var max = new Vector2Int(int.MinValue, int.MinValue);
            foreach (var cell in m_Cells.Values)
            {
                min = Vector2Int.Min(min, cell);
                max = Vector2Int.Max(max, cell);
            }
            if (m_AddingCount >= 0)
            {
                min = Vector2Int.Min(min, m_AddingCell);
                max = Vector2Int.Max(max, m_AddingCell);
            }
            var area = m_Area.rect.size;
            if (!m_HasDiagram || !Fits(min, max, area))
            {
                var columns = max.x - min.x + 1;
                var rows = max.y - min.y + 1;
                // 「+」と、並べ替えの行き先のぶん、まわりに 1 マス分ずつ余白を残す。
                m_Scale = Mathf.Min(area.x * m_BoxWidthRatio / k_Cell.x, area.x / ((columns + 1.4f) * k_Cell.x), area.y / ((rows + 1.4f) * k_Cell.y));
                m_GridCenter = (Vector2)(min + max) * 0.5f;
                m_HasDiagram = true;
            }

            // 番号: メインが 1、ほかは id の小さい順。
            var others = new List<int>();
            foreach (var info in displays)
            {
                if (!info.isMain)
                    others.Add(info.id);
            }
            others.Sort();

            foreach (var info in displays)
            {
                var box = Instantiate(m_BoxTemplate, m_Area);
                box.gameObject.SetActive(true);

                // 大きさは実物の比率で、置く場所はマスの真ん中。
                var boxRect = (RectTransform)box.transform;
                boxRect.sizeDelta = BoxSize(info.macBounds.size);
                boxRect.anchoredPosition = ToDiagram(m_Cells[info.id]);

                var number = info.isMain ? 1 : others.IndexOf(info.id) + 2;
                var label = box.GetComponentInChildren<TMP_Text>();
                if (label != null)
                    label.text = number.ToString();

                var id = info.id;
                box.onClick.AddListener(() => Select(id));
                var drag = box.GetComponent<PointerDrag>();
                if (drag != null)
                {
                    drag.began += e => OnDragBegan(id, e);
                    drag.dragged += e => OnDragMoved(id, e);
                    drag.ended += e => OnDragEnded(id);
                }
                m_Boxes.Add(box);
                m_BoxIds.Add(id);
            }

            RefreshBoxes();
            RefreshButtons();
            PlacePlusButtons();
            if (m_AddingCount >= 0)
                ShowGhost(true, m_AddingCell);
        }

        /// <summary>
        /// Mac の並びから、各ディスプレイのマスを決める。メインを (0, 0) とし、辺が接している相手を順にたどる。
        /// (大きさが混ざっていても段や列がずれないように、距離ではなく隣り合わせで決める)
        /// </summary>
        void AssignCells(IReadOnlyList<MacLink.DisplayInfo> displays)
        {
            var main = displays[0];
            foreach (var info in displays)
            {
                if (info.isMain)
                    main = info;
            }
            m_Cells[main.id] = Vector2Int.zero;

            var queue = new Queue<MacLink.DisplayInfo>();
            queue.Enqueue(main);
            while (queue.Count > 0)
            {
                var current = queue.Dequeue();
                foreach (var other in displays)
                {
                    if (m_Cells.ContainsKey(other.id) || !TryGetTouchingSide(current.macBounds, other.macBounds, out var side))
                        continue;
                    m_Cells[other.id] = NearestFreeCell(m_Cells[current.id] + side);
                    queue.Enqueue(other);
                }
            }

            // 角だけで接しているなど、たどれなかったものはメインからのおおよその位置に置く。
            var mainRect = main.macBounds;
            foreach (var info in displays)
            {
                if (m_Cells.ContainsKey(info.id))
                    continue;
                var rect = info.macBounds;
                var offset = rect.center - mainRect.center;
                m_Cells[info.id] = NearestFreeCell(new Vector2Int(
                    Mathf.RoundToInt(offset.x / ((mainRect.width + rect.width) * 0.5f)),
                    -Mathf.RoundToInt(offset.y / ((mainRect.height + rect.height) * 0.5f)))); // Mac は下向きが正
            }
        }

        /// <summary>other が rect のどの辺に接しているか(図の向き。上が正)。接していなければ false。</summary>
        static bool TryGetTouchingSide(Rect rect, Rect other, out Vector2Int side)
        {
            const float tolerance = 2f;
            side = default;
            if (rect.yMin < other.yMax && other.yMin < rect.yMax)
            {
                if (Mathf.Abs(other.xMin - rect.xMax) <= tolerance)
                    side = Vector2Int.right;
                else if (Mathf.Abs(other.xMax - rect.xMin) <= tolerance)
                    side = Vector2Int.left;
            }
            if (side == default && rect.xMin < other.xMax && other.xMin < rect.xMax)
            {
                if (Mathf.Abs(other.yMax - rect.yMin) <= tolerance)
                    side = Vector2Int.up;
                else if (Mathf.Abs(other.yMin - rect.yMax) <= tolerance)
                    side = Vector2Int.down;
            }
            return side != default;
        }

        Vector2Int NearestFreeCell(Vector2Int cell)
        {
            for (var radius = 0; radius < 8; radius++)
            {
                for (var x = -radius; x <= radius; x++)
                {
                    for (var y = -radius; y <= radius; y++)
                    {
                        if (Mathf.Max(Mathf.Abs(x), Mathf.Abs(y)) != radius)
                            continue;
                        var candidate = cell + new Vector2Int(x, y);
                        if (OccupantOf(candidate, -1) < 0)
                            return candidate;
                    }
                }
            }
            return cell;
        }

        /// <summary>そのマスにいるディスプレイ(ignoreId は除く)。いなければ -1。</summary>
        int OccupantOf(Vector2Int cell, int ignoreId)
        {
            foreach (var pair in m_Cells)
            {
                if (pair.Key != ignoreId && pair.Value == cell)
                    return pair.Key;
            }
            return -1;
        }

        /// <summary>手を合わせているディスプレイの上下左右のうち、空いているマスに「+」を置く。</summary>
        void PlacePlusButtons()
        {
            var hasOwner = m_Cells.TryGetValue(m_PlusOwnerId, out var cell);
            var index = m_BoxIds.IndexOf(m_PlusOwnerId);
            for (var i = 0; i < m_Plus.Length; i++)
            {
                m_PlusFree[i] = false;
                if (!hasOwner || index < 0 || m_Plus[i] == null)
                    continue;

                m_PlusFree[i] = OccupantOf(cell + k_Directions[i], -1) < 0;

                // 箱の縁のすぐ外に置く。
                var box = (RectTransform)m_Boxes[index].transform;
                var plus = (RectTransform)m_Plus[i].transform;
                var direction = (Vector2)k_Directions[i];
                plus.anchoredPosition = box.anchoredPosition + Vector2.Scale(direction, box.sizeDelta * 0.5f + plus.sizeDelta * 0.5f + Vector2.one * 8f);
                plus.SetAsLastSibling();
            }
        }

        void RefreshBoxes()
        {
            for (var i = 0; i < m_Boxes.Count; i++)
            {
                var selected = m_BoxIds[i] == m_SelectedId;
                m_Boxes[i].targetGraphic.color = m_BoxIds[i] == m_DropSwapId ? m_DropColor : selected ? m_SelectedColor : m_BoxColor;
                var outline = m_Boxes[i].GetComponent<Outline>();
                if (outline != null)
                    outline.enabled = selected;
            }
        }

        void RefreshButtons()
        {
            var info = Find(m_SelectedId);
            var current = -1;
            if (info != null)
            {
                for (var i = 0; i < k_Resolutions.Length; i++)
                {
                    if (k_Resolutions[i].x == info.pw && k_Resolutions[i].y == info.ph)
                        current = i;
                }
            }

            // 色を付けるのは、選び直した解像度。まだ選んでいなければ、いまの解像度。
            var highlighted = m_Pending >= 0 ? m_Pending : current;
            for (var i = 0; i < m_ResolutionButtons.Length && i < k_Resolutions.Length; i++)
            {
                var button = m_ResolutionButtons[i];
                button.interactable = info != null && info.Supports(k_Resolutions[i].x, k_Resolutions[i].y);
                button.targetGraphic.color = i == highlighted ? m_SelectedColor : m_ResolutionColor;
            }

            m_DeleteButton.interactable = info != null && info.isVirtual;
            // 「適用」はいつでも押せる(解像度を選び直していなければ、閉じるだけ)。
            m_ApplyButton.interactable = true;
        }

        // ------------------------------------------------------------------
        // 座標
        // ------------------------------------------------------------------

        /// <summary>マスの真ん中の、図の座標。</summary>
        Vector2 ToDiagram(Vector2Int cell) => Vector2.Scale((Vector2)cell - m_GridCenter, pitch);

        /// <summary>図の座標が入っているマス。</summary>
        Vector2Int ToCell(Vector2 point)
        {
            var p = new Vector2(point.x / pitch.x, point.y / pitch.y) + m_GridCenter;
            return new Vector2Int(Mathf.RoundToInt(p.x), Mathf.RoundToInt(p.y));
        }

        /// <summary>Mac での大きさ(ポイント)の箱を、図で描く大きさ。隣に重ならないよう、マスより大きいものは縮める。</summary>
        Vector2 BoxSize(Vector2 macSize)
        {
            var scale = m_Scale * Mathf.Min(1f, k_Cell.x / macSize.x, k_Cell.y / macSize.y);
            return new Vector2(
                Mathf.Max(macSize.x * scale - m_BoxGap, 24f),
                Mathf.Max(macSize.y * scale - m_BoxGap, 24f));
        }

        /// <summary>min〜max のマス(と「+」の余白)が、いまの描き方で領域に収まるか。</summary>
        bool Fits(Vector2Int min, Vector2Int max, Vector2 area)
        {
            var low = ToDiagram(min) - pitch * 0.5f;
            var high = ToDiagram(max) + pitch * 0.5f;
            const float margin = 60f;
            return low.x >= -area.x * 0.5f + margin && high.x <= area.x * 0.5f - margin
                && low.y >= -area.y * 0.5f + margin && high.y <= area.y * 0.5f - margin;
        }

        MacLink.DisplayInfo Find(int id)
        {
            var displays = m_Link != null ? m_Link.displays : null;
            if (displays == null)
                return null;
            foreach (var info in displays)
            {
                if (info.id == id)
                    return info;
            }
            return null;
        }
    }
}
