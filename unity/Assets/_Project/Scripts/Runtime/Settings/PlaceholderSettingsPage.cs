using TMPro;
using UnityEngine;

namespace KomariAR.Settings
{
    /// <summary>
    /// 後から実装する設定項目向けの準備中タブ（「モデル」「見た目」などで共用する）。
    /// </summary>
    [DisallowMultipleComponent]
    public class PlaceholderSettingsPage : MonoBehaviour, ISettingsPage
    {
        [Header("タブ設定")]
        [SerializeField] string m_Title = "準備中";
        [SerializeField] int m_Order = 40;
        [SerializeField] string m_Message = "準備中";

        [Header("見た目")]
        [SerializeField] TMP_FontAsset m_Font = null;
        [SerializeField] Sprite m_RoundedSprite = null;

        public string Title => m_Title;
        public int Order => m_Order;

        public void Build(RectTransform parent)
        {
            var font = SettingsUiFactory.ResolveFont(m_Font);
            var card = SettingsUiFactory.CreateImage(
                "PlaceholderCard",
                parent,
                m_RoundedSprite,
                SettingsUiFactory.CardBackground,
                raycastTarget: false,
                pixelsPerUnitMultiplier: 1.4f);
            SettingsUiFactory.Stretch(card.rectTransform, 4f, 4f, 4f, 4f);

            var label = SettingsUiFactory.CreateText(
                "Message",
                card.rectTransform,
                string.IsNullOrWhiteSpace(m_Message) ? "準備中" : m_Message,
                32f,
                TextAlignmentOptions.Center,
                font,
                SettingsUiFactory.TextSecondary,
                FontStyles.Bold);
            SettingsUiFactory.Stretch(label.rectTransform, 24f, 24f, 24f, 24f);
        }

        public void OnShown()
        {
        }

        public void OnHidden()
        {
        }
    }
}
