using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.Settings
{
    /// <summary>
    /// 設定画面の共通デザイン（配色・サイズ定数・uGUI 部品生成）をまとめるヘルパー。
    /// 濃い半透明スレート地＋ティール系アクセント 1 色で構成する。
    /// </summary>
    public static class SettingsUiFactory
    {
        // World Space キャンバス: 1 px = 0.5 mm (0.0005 m)
        // 幅 1200 px = 0.60 m、高さ 760 px = 0.38 m、ボタン高さ 88 px 以上 = 4.4 cm 以上
        public const float CanvasScale = 0.0005f;
        public const float PanelWidth = 1200f;
        public const float PanelHeight = 760f;
        public const float HeaderHeight = 104f;
        public const float SidebarWidth = 296f;
        public const float FrameBorder = 4f;
        public const float MinButtonHeight = 88f;

        // 配色（濃い半透明の板 + アクセント 1 色）
        public static readonly Color FrameColor = new Color(0.58f, 0.72f, 0.86f, 0.24f);
        public static readonly Color PanelBackground = new Color(0.06f, 0.08f, 0.12f, 0.91f);
        public static readonly Color SidebarBackground = new Color(0.07f, 0.09f, 0.14f, 0.94f);
        public static readonly Color CardBackground = new Color(0.11f, 0.14f, 0.20f, 0.90f);
        public static readonly Color DividerColor = new Color(1f, 1f, 1f, 0.10f);

        // アクセント色（1 色: 落ち着いたティールシアン）
        public static readonly Color AccentNormal = new Color(0.14f, 0.66f, 0.72f, 1f);
        public static readonly Color AccentHighlighted = new Color(0.22f, 0.76f, 0.82f, 1f);
        public static readonly Color AccentPressed = new Color(0.09f, 0.48f, 0.54f, 1f);

        // 非選択ボタン（ニュートラル暗色）
        public static readonly Color ButtonNormal = new Color(0.17f, 0.21f, 0.29f, 1f);
        public static readonly Color ButtonHighlighted = new Color(0.25f, 0.31f, 0.41f, 1f);
        public static readonly Color ButtonPressed = new Color(0.12f, 0.15f, 0.21f, 1f);

        // 閉じるボタン（ニュートラル暗色、押下時のみアクセント）
        public static readonly Color CloseNormal = new Color(0.20f, 0.24f, 0.32f, 1f);
        public static readonly Color CloseHighlighted = new Color(0.30f, 0.36f, 0.46f, 1f);
        public static readonly Color ClosePressed = AccentNormal;

        // スクロールバー
        public static readonly Color ScrollTrackColor = new Color(1f, 1f, 1f, 0.08f);
        public static readonly Color ScrollHandleColor = new Color(0.68f, 0.76f, 0.86f, 0.55f);

        // 文字色
        public static readonly Color TextPrimary = new Color(0.95f, 0.97f, 1.00f, 1f);
        public static readonly Color TextSecondary = new Color(0.72f, 0.78f, 0.87f, 1f);
        public static readonly Color TextMuted = new Color(0.55f, 0.61f, 0.70f, 1f);

        /// <summary>スクロール領域の構成部品をまとめて返す。</summary>
        public struct ScrollViewParts
        {
            public ScrollRect ScrollRect;
            public RectTransform Viewport;
            public RectTransform Content;
            public Scrollbar VerticalScrollbar;
        }

        public static GameObject CreateUIObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            var uiLayer = LayerMask.NameToLayer("UI");
            if (uiLayer >= 0)
                go.layer = uiLayer;
            go.transform.SetParent(parent, false);
            return go;
        }

        public static Image CreateImage(
            string name,
            Transform parent,
            Sprite sprite,
            Color color,
            bool raycastTarget = false,
            float pixelsPerUnitMultiplier = 1f)
        {
            var go = CreateUIObject(name, parent);
            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.type = sprite != null ? Image.Type.Sliced : Image.Type.Simple;
            image.pixelsPerUnitMultiplier = pixelsPerUnitMultiplier;
            image.color = color;
            image.raycastTarget = raycastTarget;
            return image;
        }

        public static TextMeshProUGUI CreateText(
            string name,
            Transform parent,
            string text,
            float fontSize,
            TextAlignmentOptions alignment,
            TMP_FontAsset font,
            Color? color = null,
            FontStyles fontStyle = FontStyles.Normal)
        {
            var go = CreateUIObject(name, parent);
            var label = go.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.alignment = alignment;
            label.color = color ?? TextPrimary;
            label.fontStyle = fontStyle;
            label.raycastTarget = false;
            label.textWrappingMode = TextWrappingModes.Normal;
            if (font != null)
                label.font = font;
            return label;
        }

        public static (Button button, TextMeshProUGUI label) CreateButton(
            string name,
            Transform parent,
            Sprite sprite,
            string text,
            float fontSize,
            TMP_FontAsset font,
            bool accent = false,
            TextAlignmentOptions labelAlignment = TextAlignmentOptions.Center,
            float pixelsPerUnitMultiplier = 1.5f)
        {
            var image = CreateImage(name, parent, sprite, Color.white, raycastTarget: true, pixelsPerUnitMultiplier: pixelsPerUnitMultiplier);
            var button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.transition = Selectable.Transition.ColorTint;

            ApplyButtonStyle(button, accent);

            var navigation = button.navigation;
            navigation.mode = Navigation.Mode.None;
            button.navigation = navigation;

            var label = CreateText("Label", image.transform, text, fontSize, labelAlignment, font, TextPrimary, FontStyles.Bold);
            Stretch(label.rectTransform, 18f, 18f, 6f, 6f);
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.overflowMode = TextOverflowModes.Ellipsis;
            return (button, label);
        }

        public static void ApplyButtonStyle(Button button, bool accent)
        {
            if (button == null)
                return;

            ApplyButtonColors(
                button,
                accent ? AccentNormal : ButtonNormal,
                accent ? AccentHighlighted : ButtonHighlighted,
                accent ? AccentPressed : ButtonPressed);
        }

        public static void ApplyButtonColors(Button button, Color normal, Color highlighted, Color pressed)
        {
            if (button == null)
                return;

            var colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = highlighted;
            colors.pressedColor = pressed;
            colors.selectedColor = normal;
            colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.38f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.05f;
            button.colors = colors;
        }

        /// <summary>縦スクロール領域（RectMask2D + 縦スクロールバー + VerticalLayoutGroup）を作る。</summary>
        public static ScrollViewParts CreateVerticalScrollView(
            string name,
            Transform parent,
            Sprite roundedSprite,
            float contentSpacing = 16f,
            RectOffset contentPadding = null,
            float scrollbarWidth = 18f)
        {
            var root = CreateUIObject(name, parent);
            var rootRect = (RectTransform)root.transform;
            Stretch(rootRect, 0f, 0f, 0f, 0f);

            var scrollRect = root.AddComponent<ScrollRect>();
            scrollRect.horizontal = false;
            scrollRect.vertical = true;
            scrollRect.movementType = ScrollRect.MovementType.Elastic;
            scrollRect.elasticity = 0.1f;
            scrollRect.inertia = true;
            scrollRect.decelerationRate = 0.135f;
            scrollRect.scrollSensitivity = 40f;

            // ビューポート: RectMask2D でクリップし、透明 Image でドラッグ操作を受ける。
            var viewport = CreateImage("Viewport", rootRect, null, new Color(0f, 0f, 0f, 0.004f), raycastTarget: true);
            var viewportRect = viewport.rectTransform;
            Stretch(viewportRect, 0f, scrollbarWidth + 10f, 0f, 0f);
            viewport.gameObject.AddComponent<RectMask2D>();

            // コンテンツ: 子要素の高さに応じて伸びる。
            var contentGo = CreateUIObject("Content", viewportRect);
            var contentRect = (RectTransform)contentGo.transform;
            contentRect.anchorMin = new Vector2(0f, 1f);
            contentRect.anchorMax = new Vector2(1f, 1f);
            contentRect.pivot = new Vector2(0.5f, 1f);
            contentRect.anchoredPosition = Vector2.zero;
            contentRect.sizeDelta = Vector2.zero;

            var layout = contentGo.AddComponent<VerticalLayoutGroup>();
            layout.spacing = contentSpacing;
            layout.padding = contentPadding ?? new RectOffset(4, 4, 4, 12);
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;

            var fitter = contentGo.AddComponent<ContentSizeFitter>();
            fitter.horizontalFit = ContentSizeFitter.FitMode.Unconstrained;
            fitter.verticalFit = ContentSizeFitter.FitMode.PreferredSize;

            // 縦スクロールバー
            var track = CreateImage("Scrollbar", rootRect, roundedSprite, ScrollTrackColor, raycastTarget: true, pixelsPerUnitMultiplier: 2.5f);
            var trackRect = track.rectTransform;
            trackRect.anchorMin = new Vector2(1f, 0f);
            trackRect.anchorMax = new Vector2(1f, 1f);
            trackRect.pivot = new Vector2(1f, 0.5f);
            trackRect.offsetMin = new Vector2(-scrollbarWidth, 8f);
            trackRect.offsetMax = new Vector2(0f, -8f);

            var slidingArea = CreateUIObject("SlidingArea", trackRect);
            Stretch((RectTransform)slidingArea.transform, 2f, 2f, 2f, 2f);

            var handle = CreateImage("Handle", slidingArea.transform, roundedSprite, ScrollHandleColor, raycastTarget: true, pixelsPerUnitMultiplier: 2.5f);
            Stretch(handle.rectTransform, 0f, 0f, 0f, 0f);

            var scrollbar = track.gameObject.AddComponent<Scrollbar>();
            scrollbar.direction = Scrollbar.Direction.BottomToTop;
            scrollbar.targetGraphic = handle;
            scrollbar.handleRect = handle.rectTransform;
            var nav = scrollbar.navigation;
            nav.mode = Navigation.Mode.None;
            scrollbar.navigation = nav;

            scrollRect.viewport = viewportRect;
            scrollRect.content = contentRect;
            scrollRect.verticalScrollbar = scrollbar;
            scrollRect.verticalScrollbarVisibility = ScrollRect.ScrollbarVisibility.AutoHide;
            scrollRect.verticalScrollbarSpacing = 8f;

            return new ScrollViewParts
            {
                ScrollRect = scrollRect,
                Viewport = viewportRect,
                Content = contentRect,
                VerticalScrollbar = scrollbar,
            };
        }

        /// <summary>縦並びレイアウト付きの角丸カード領域を作る。</summary>
        public static RectTransform CreateCard(
            string name,
            Transform parent,
            Sprite roundedSprite,
            int padLeft = 24,
            int padRight = 24,
            int padTop = 20,
            int padBottom = 20,
            float spacing = 12f)
        {
            var cardImage = CreateImage(name, parent, roundedSprite, CardBackground, raycastTarget: false, pixelsPerUnitMultiplier: 1.4f);
            var layout = cardImage.gameObject.AddComponent<VerticalLayoutGroup>();
            layout.padding = new RectOffset(padLeft, padRight, padTop, padBottom);
            layout.spacing = spacing;
            layout.childControlWidth = true;
            layout.childControlHeight = true;
            layout.childForceExpandWidth = true;
            layout.childForceExpandHeight = false;
            return cardImage.rectTransform;
        }

        public static void Stretch(RectTransform rect, float left, float right, float top, float bottom)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        public static TMP_FontAsset ResolveFont(TMP_FontAsset preferred)
        {
            if (preferred != null)
                return preferred;
            return TMP_Settings.defaultFontAsset;
        }
    }
}
