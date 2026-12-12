using Inspire.Consult.UI;
using KomariAR.Settings;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.WebSearch
{
    /// <summary>
    /// 相談ウィンドウの中（返事の下、フッターの上）に出す Web 検索の状態。
    /// 調べている間は「Agent が Web を検索しています」と検索語、終わったら開いた窓の数と短い答えを出し、しばらくして消す。
    /// デバッグ欄が出ているときは 2 行に縮め、デバッグ欄をその上へ詰める（消すと元に戻す）。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class ConsultSearchStatus : MonoBehaviour
    {
        public enum Tone { Busy, Done, Failed }

        // ActiveArea（高さ 340px）の中で、フッター（68px）のすぐ上に置く。
        const float k_Bottom = 72f;
        const float k_FullHeight = 118f;
        const float k_CompactHeight = 64f;
        const float k_Gap = 4f;
        const string k_DebugAreaName = "DebugArea";

        static readonly Color k_Background = new Color(0.10f, 0.17f, 0.25f, 0.97f);
        static readonly Color k_DoneColor = new Color(0.40f, 0.82f, 0.55f, 1f);
        static readonly Color k_FailedColor = new Color(1f, 0.76f, 0.42f, 1f);

        RectTransform m_Rect;
        RectTransform m_DebugArea;
        float m_DebugDefaultMinY;
        TMP_Text m_Dot;
        TMP_Text m_Title;
        TMP_Text m_Detail;
        string m_TitleText = string.Empty;
        Tone m_Tone;
        float m_HideAt;

        /// <summary>相談ウィンドウに状態の欄を作る（作ってあればそれを返す）。</summary>
        public static ConsultSearchStatus Attach(ConsultPanelView panel, Sprite rounded)
        {
            var activeRect = panel != null ? panel.PanelRootObject.transform as RectTransform : null;
            if (activeRect == null)
                return null;
            var existing = activeRect.GetComponentInChildren<ConsultSearchStatus>(true);
            if (existing != null)
                return existing;

            var font = panel.MainTextComponent != null ? panel.MainTextComponent.font : null;
            var background = SettingsUiFactory.CreateImage("WebSearchStatus", activeRect, rounded, k_Background);
            var rect = background.rectTransform;
            rect.anchorMin = new Vector2(0f, 0f);
            rect.anchorMax = new Vector2(1f, 0f);
            rect.pivot = new Vector2(0.5f, 0f);
            rect.offsetMin = new Vector2(4f, k_Bottom);
            rect.offsetMax = new Vector2(-4f, k_Bottom + k_FullHeight);

            var status = background.gameObject.AddComponent<ConsultSearchStatus>();
            status.m_Rect = rect;

            status.m_Dot = SettingsUiFactory.CreateText(
                "Dot", rect, "●", 20f, TextAlignmentOptions.Center, font, SettingsUiFactory.AccentNormal);
            var dotRect = status.m_Dot.rectTransform;
            dotRect.anchorMin = dotRect.anchorMax = new Vector2(0f, 1f);
            dotRect.pivot = new Vector2(0f, 1f);
            dotRect.sizeDelta = new Vector2(28f, 34f);
            dotRect.anchoredPosition = new Vector2(12f, -6f);

            status.m_Title = SettingsUiFactory.CreateText(
                "Title", rect, string.Empty, 23f, TextAlignmentOptions.MidlineLeft, font,
                SettingsUiFactory.TextPrimary, FontStyles.Bold);
            status.m_Title.textWrappingMode = TextWrappingModes.NoWrap;
            status.m_Title.overflowMode = TextOverflowModes.Ellipsis;
            status.m_Title.richText = false;
            var titleRect = status.m_Title.rectTransform;
            titleRect.anchorMin = new Vector2(0f, 1f);
            titleRect.anchorMax = new Vector2(1f, 1f);
            titleRect.pivot = new Vector2(0.5f, 1f);
            titleRect.offsetMin = new Vector2(42f, -40f);
            titleRect.offsetMax = new Vector2(-12f, -6f);

            status.m_Detail = SettingsUiFactory.CreateText(
                "Detail", rect, string.Empty, 20f, TextAlignmentOptions.TopLeft, font, SettingsUiFactory.TextSecondary);
            status.m_Detail.enableAutoSizing = true;
            status.m_Detail.fontSizeMin = 15f;
            status.m_Detail.fontSizeMax = 20f;
            status.m_Detail.overflowMode = TextOverflowModes.Ellipsis;
            status.m_Detail.richText = false;
            var detailRect = status.m_Detail.rectTransform;
            detailRect.anchorMin = Vector2.zero;
            detailRect.anchorMax = Vector2.one;
            detailRect.offsetMin = new Vector2(42f, 6f);
            detailRect.offsetMax = new Vector2(-12f, -40f);

            status.FindDebugArea();
            background.gameObject.SetActive(false);
            return status;
        }

        public void Show(Tone tone, string title, string detail, float seconds)
        {
            m_Tone = tone;
            m_TitleText = title ?? string.Empty;
            m_Title.text = m_TitleText;
            m_Detail.text = detail ?? string.Empty;
            m_Dot.color = tone == Tone.Done ? k_DoneColor : tone == Tone.Failed ? k_FailedColor : SettingsUiFactory.AccentNormal;
            m_HideAt = Time.unscaledTime + seconds;
            gameObject.SetActive(true);
            transform.SetAsLastSibling();
            ApplyLayout();
        }

        public void Hide()
        {
            gameObject.SetActive(false);
            if (m_DebugArea != null)
                SetDebugMinY(m_DebugDefaultMinY);
        }

        void OnDisable()
        {
            // 相談を閉じて隠れた間はデバッグ欄を元の位置に戻す（また見えたら LateUpdate で詰め直す）。
            if (m_DebugArea != null)
                SetDebugMinY(m_DebugDefaultMinY);
        }

        void LateUpdate()
        {
            if (Time.unscaledTime >= m_HideAt)
            {
                Hide();
                return;
            }
            if (m_Tone == Tone.Busy)
            {
                // 調べている間は点を明滅させ、末尾の「…」を伸び縮みさせる。
                var dots = new string('.', 1 + (int)(Time.unscaledTime * 2f) % 3);
                m_Title.text = m_TitleText + dots;
                var color = SettingsUiFactory.AccentNormal;
                color.a = 0.35f + 0.65f * (0.5f + 0.5f * Mathf.Sin(Time.unscaledTime * 5f));
                m_Dot.color = color;
            }
            ApplyLayout();
        }

        /// <summary>相談ウィンドウのデバッグ欄を探す。デバッグ欄は表示を初めて切り替えたときに作られるので、見つかるまで探し直す。</summary>
        void FindDebugArea()
        {
            if (m_DebugArea != null || m_Rect == null || m_Rect.parent == null)
                return;
            m_DebugArea = m_Rect.parent.Find(k_DebugAreaName) as RectTransform;
            if (m_DebugArea != null)
                m_DebugDefaultMinY = m_DebugArea.anchorMin.y;
        }

        void ApplyLayout()
        {
            FindDebugArea();
            var debugVisible = m_DebugArea != null && m_DebugArea.gameObject.activeSelf;
            var height = debugVisible ? k_CompactHeight : k_FullHeight;
            var top = k_Bottom + height;
            if (!Mathf.Approximately(m_Rect.offsetMax.y, top))
                m_Rect.offsetMax = new Vector2(m_Rect.offsetMax.x, top);
            if (m_DebugArea == null)
                return;
            var parentHeight = ((RectTransform)m_Rect.parent).rect.height;
            var minY = parentHeight > 1f ? Mathf.Max(m_DebugDefaultMinY, (top + k_Gap) / parentHeight) : m_DebugDefaultMinY;
            SetDebugMinY(minY);
        }

        void SetDebugMinY(float minY)
        {
            var anchorMin = m_DebugArea.anchorMin;
            if (Mathf.Approximately(anchorMin.y, minY))
                return;
            anchorMin.y = minY;
            m_DebugArea.anchorMin = anchorMin;
        }
    }
}
