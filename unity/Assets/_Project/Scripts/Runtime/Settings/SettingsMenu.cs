using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.Settings
{
    /// <summary>
    /// 設定画面の本体。開閉、頭正面への配置、シーン内の ISettingsPage 収集とタブ切り替えを管理する。
    /// </summary>
    [DisallowMultipleComponent]
    public class SettingsMenu : MonoBehaviour
    {
        sealed class TabEntry
        {
            public ISettingsPage Page;
            public Button TabButton;
            public GameObject ActiveIndicator;
            public RectTransform PageRoot;
            public bool Built;
            public bool BuildFailed;
        }

        readonly struct DiscoveredPage
        {
            public readonly ISettingsPage Page;
            public readonly int Order;
            public readonly string Title;

            public DiscoveredPage(ISettingsPage page, int order, string title)
            {
                Page = page;
                Order = order;
                Title = title;
            }
        }

        [Header("参照")]
        [Tooltip("配置の基準になる頭（カメラ）。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head = null;
        [SerializeField] GameObject m_PanelRoot = null;
        [SerializeField] Canvas m_PanelCanvas = null;
        [SerializeField] RectTransform m_TabListContent = null;
        [SerializeField] RectTransform m_PageContainer = null;
        [SerializeField] Button m_CloseButton = null;

        [Header("見た目")]
        [SerializeField] TMP_FontAsset m_Font = null;
        [SerializeField] Sprite m_RoundedSprite = null;

        [Header("開くときの配置")]
        [Tooltip("頭から設定パネルまでの水平距離 [m]")]
        [SerializeField, Min(0.2f)] float m_OpenDistance = 0.55f;
        [Tooltip("目線からの高さのずれ [m]。マイナスで目線より少し下")]
        [SerializeField] float m_OpenHeightOffset = -0.08f;

        [Header("仮の開くボタン")]
        [Tooltip("視界の右下に仮の『設定』ボタンを出す（手首ジェスチャー導入後に false にする）")]
        [SerializeField] bool m_ShowTemporaryButton = true;
        [SerializeField] GameObject m_TemporaryButtonRoot = null;

        readonly List<TabEntry> m_Tabs = new List<TabEntry>();
        bool m_PagesDiscovered;
        int m_SelectedIndex = -1;

        /// <summary>設定画面が開いているか。</summary>
        public bool IsOpen { get; private set; }

        /// <summary>開閉状態が変わったときに呼ばれる。</summary>
        public event Action<bool> OpenChanged;

        /// <summary>仮の開くボタンを表示するか。</summary>
        public bool ShowTemporaryButton
        {
            get => m_ShowTemporaryButton;
            set
            {
                m_ShowTemporaryButton = value;
                ApplyTemporaryButtonVisibility();
            }
        }

        /// <summary>設定画面が使う標準フォント。</summary>
        public TMP_FontAsset DefaultFont => SettingsUiFactory.ResolveFont(m_Font);

        /// <summary>設定画面が使う角丸スプライト。</summary>
        public Sprite RoundedSprite => m_RoundedSprite;

        void Awake()
        {
            if (m_CloseButton != null)
                m_CloseButton.onClick.AddListener(Close);

            if (m_PanelRoot != null)
                m_PanelRoot.SetActive(false);

            IsOpen = false;
            ApplyTemporaryButtonVisibility();
        }

        void Start()
        {
            EnsureCanvasCamera();
            ApplyTemporaryButtonVisibility();
        }

        void OnDestroy()
        {
            if (m_CloseButton != null)
                m_CloseButton.onClick.RemoveListener(Close);

            if (IsOpen && m_SelectedIndex >= 0 && m_SelectedIndex < m_Tabs.Count)
            {
                var current = m_Tabs[m_SelectedIndex];
                if (!current.BuildFailed)
                    SafeOnHidden(current.Page);
            }
        }

        /// <summary>設定画面を頭の正面に開く。すでに開いている場合は何もしない。</summary>
        public void Open()
        {
            if (IsOpen)
                return;

            EnsureCanvasCamera();
            EnsurePagesDiscovered();
            PlacePanelInFrontOfHead();

            if (m_PanelRoot != null)
                m_PanelRoot.SetActive(true);

            IsOpen = true;
            ApplyTemporaryButtonVisibility();

            if (m_Tabs.Count > 0)
                SelectTab(0);

            OpenChanged?.Invoke(true);
        }

        /// <summary>設定画面を閉じる。すでに閉じている場合は何もしない。</summary>
        public void Close()
        {
            if (!IsOpen)
                return;

            if (m_SelectedIndex >= 0 && m_SelectedIndex < m_Tabs.Count)
            {
                var current = m_Tabs[m_SelectedIndex];
                if (!current.BuildFailed)
                    SafeOnHidden(current.Page);
                if (current.PageRoot != null)
                    current.PageRoot.gameObject.SetActive(false);
            }

            m_SelectedIndex = -1;

            if (m_PanelRoot != null)
                m_PanelRoot.SetActive(false);

            IsOpen = false;
            ApplyTemporaryButtonVisibility();
            OpenChanged?.Invoke(false);
        }

        /// <summary>設定画面の開閉を切り替える。</summary>
        public void Toggle()
        {
            if (IsOpen)
                Close();
            else
                Open();
        }

        void EnsurePagesDiscovered()
        {
            if (m_PagesDiscovered)
                return;

            if (m_TabListContent == null || m_PageContainer == null)
            {
                Debug.LogError("[KomariAR] SettingsMenu: タブ一覧またはページ領域の参照が未設定です。", this);
                return;
            }

            var pages = CollectScenePages();
            var font = SettingsUiFactory.ResolveFont(m_Font);

            for (var i = 0; i < pages.Count; i++)
            {
                try
                {
                    var tabIndex = m_Tabs.Count;
                    m_Tabs.Add(CreateTabEntry(pages[i], tabIndex, font));
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }

            m_PagesDiscovered = true;
            LayoutRebuilder.ForceRebuildLayoutImmediate(m_TabListContent);
        }

        TabEntry CreateTabEntry(DiscoveredPage discovered, int tabIndex, TMP_FontAsset font)
        {
            GameObject buttonGo = null;
            GameObject pageRootGo = null;
            try
            {
                var title = string.IsNullOrWhiteSpace(discovered.Title) ? $"タブ {tabIndex + 1}" : discovered.Title;

                var (button, label) = SettingsUiFactory.CreateButton(
                    $"Tab_{tabIndex}_{title}",
                    m_TabListContent,
                    m_RoundedSprite,
                    title,
                    28f,
                    font,
                    accent: false,
                    labelAlignment: TextAlignmentOptions.MidlineLeft,
                    pixelsPerUnitMultiplier: 1.6f);
                buttonGo = button.gameObject;

                // 左端に選択時インジケータを置くため、ラベルの左余白を広げる。
                SettingsUiFactory.Stretch(label.rectTransform, 26f, 14f, 6f, 6f);

                var layoutElement = buttonGo.AddComponent<LayoutElement>();
                layoutElement.minHeight = SettingsUiFactory.MinButtonHeight;
                layoutElement.preferredHeight = SettingsUiFactory.MinButtonHeight;

                var indicator = SettingsUiFactory.CreateImage(
                    "ActiveIndicator",
                    button.transform,
                    m_RoundedSprite,
                    SettingsUiFactory.TextPrimary,
                    raycastTarget: false,
                    pixelsPerUnitMultiplier: 3f);
                var indicatorRect = indicator.rectTransform;
                indicatorRect.anchorMin = new Vector2(0f, 0.22f);
                indicatorRect.anchorMax = new Vector2(0f, 0.78f);
                indicatorRect.pivot = new Vector2(0f, 0.5f);
                indicatorRect.sizeDelta = new Vector2(6f, 0f);
                indicatorRect.anchoredPosition = new Vector2(10f, 0f);
                indicator.gameObject.SetActive(false);

                pageRootGo = SettingsUiFactory.CreateUIObject($"Page_{tabIndex}_{title}", m_PageContainer);
                var pageRoot = (RectTransform)pageRootGo.transform;
                SettingsUiFactory.Stretch(pageRoot, 0f, 0f, 0f, 0f);
                pageRootGo.SetActive(false);

                // すべての UI 要素の生成が成功してからクリック時の選択を結び付ける。
                button.onClick.AddListener(() => SelectTab(tabIndex));

                return new TabEntry
                {
                    Page = discovered.Page,
                    TabButton = button,
                    ActiveIndicator = indicator.gameObject,
                    PageRoot = pageRoot,
                    Built = false,
                    BuildFailed = false,
                };
            }
            catch
            {
                HideAndDestroy(buttonGo);
                HideAndDestroy(pageRootGo);
                throw;
            }
        }

        List<DiscoveredPage> CollectScenePages()
        {
            var found = new List<DiscoveredPage>();
            var seen = new HashSet<ISettingsPage>();
            var behaviours = FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None);

            for (var i = 0; i < behaviours.Length; i++)
            {
                if (!(behaviours[i] is ISettingsPage page) || !seen.Add(page))
                    continue;

                // 外部タブの Order / Title 取得が例外を出しても、ほかのタブの収集を止めない。
                try
                {
                    var order = page.Order;
                    var title = page.Title;
                    found.Add(new DiscoveredPage(page, order, title));
                }
                catch (Exception ex)
                {
                    Debug.LogException(ex);
                }
            }

            found.Sort((a, b) =>
            {
                var orderCompare = a.Order.CompareTo(b.Order);
                if (orderCompare != 0)
                    return orderCompare;
                return string.CompareOrdinal(a.Title, b.Title);
            });

            return found;
        }

        void SelectTab(int index)
        {
            if (index < 0 || index >= m_Tabs.Count)
                return;
            if (index == m_SelectedIndex)
                return;

            if (m_SelectedIndex >= 0 && m_SelectedIndex < m_Tabs.Count)
            {
                var previous = m_Tabs[m_SelectedIndex];
                if (!previous.BuildFailed)
                    SafeOnHidden(previous.Page);
                if (previous.PageRoot != null)
                    previous.PageRoot.gameObject.SetActive(false);
            }

            m_SelectedIndex = index;
            var next = m_Tabs[index];

            if (next.PageRoot != null)
                next.PageRoot.gameObject.SetActive(true);

            if (!next.Built)
            {
                next.Built = true;
                next.BuildFailed = !SafeBuild(next.Page, next.PageRoot);
                if (next.BuildFailed)
                    ShowBuildErrorFallback(next.PageRoot);
            }

            if (!next.BuildFailed)
                SafeOnShown(next.Page);

            RefreshTabHighlights();
        }

        void RefreshTabHighlights()
        {
            for (var i = 0; i < m_Tabs.Count; i++)
            {
                var isSelected = i == m_SelectedIndex;
                var entry = m_Tabs[i];
                SettingsUiFactory.ApplyButtonStyle(entry.TabButton, isSelected);
                if (entry.ActiveIndicator != null)
                    entry.ActiveIndicator.SetActive(isSelected);
            }
        }

        void PlacePanelInFrontOfHead()
        {
            if (m_PanelRoot == null)
                return;

            var head = ResolveHead();
            var headPosition = head != null ? head.position : transform.position;
            var headForward = head != null ? head.forward : transform.forward;

            // 上下の視線に引きずられないよう水平方向の正面だけを使う。
            var flatForward = Vector3.ProjectOnPlane(headForward, Vector3.up);
            if (flatForward.sqrMagnitude < 1e-6f)
                flatForward = Vector3.forward;
            flatForward.Normalize();

            var position = headPosition + flatForward * m_OpenDistance + Vector3.up * m_OpenHeightOffset;
            var lookDirection = position - headPosition;
            if (lookDirection.sqrMagnitude < 1e-6f)
                lookDirection = flatForward;

            var rotation = Quaternion.LookRotation(lookDirection.normalized, Vector3.up);
            m_PanelRoot.transform.SetPositionAndRotation(position, rotation);
        }

        void ApplyTemporaryButtonVisibility()
        {
            // 設定パネルが開いている間は、タブとの重なりを防ぐため仮のボタンを隠す。
            if (m_TemporaryButtonRoot != null)
                m_TemporaryButtonRoot.SetActive(m_ShowTemporaryButton && !IsOpen);
        }

        void EnsureCanvasCamera()
        {
            if (m_PanelCanvas != null && m_PanelCanvas.worldCamera == null)
            {
                var head = ResolveHead();
                var cam = head != null ? head.GetComponent<Camera>() : null;
                m_PanelCanvas.worldCamera = cam != null ? cam : Camera.main;
            }
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }

        static bool SafeBuild(ISettingsPage page, RectTransform parent)
        {
            try
            {
                page.Build(parent);
                return true;
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
                return false;
            }
        }

        void ShowBuildErrorFallback(RectTransform parent)
        {
            if (parent == null)
                return;

            for (var i = parent.childCount - 1; i >= 0; i--)
                HideAndDestroy(parent.GetChild(i).gameObject);

            var card = SettingsUiFactory.CreateImage(
                "ErrorCard",
                parent,
                m_RoundedSprite,
                SettingsUiFactory.CardBackground,
                raycastTarget: false,
                pixelsPerUnitMultiplier: 1.4f);
            SettingsUiFactory.Stretch(card.rectTransform, 4f, 4f, 4f, 4f);

            var label = SettingsUiFactory.CreateText(
                "Message",
                card.rectTransform,
                "このタブは読み込めませんでした。",
                26f,
                TextAlignmentOptions.Center,
                SettingsUiFactory.ResolveFont(m_Font),
                SettingsUiFactory.TextSecondary,
                FontStyles.Bold);
            SettingsUiFactory.Stretch(label.rectTransform, 24f, 24f, 24f, 24f);
        }

        static void HideAndDestroy(GameObject target)
        {
            if (target == null)
                return;

            target.SetActive(false);
            Destroy(target);
        }

        static void SafeOnShown(ISettingsPage page)
        {
            try
            {
                page.OnShown();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }

        static void SafeOnHidden(ISettingsPage page)
        {
            try
            {
                page.OnHidden();
            }
            catch (Exception ex)
            {
                Debug.LogException(ex);
            }
        }
    }
}
