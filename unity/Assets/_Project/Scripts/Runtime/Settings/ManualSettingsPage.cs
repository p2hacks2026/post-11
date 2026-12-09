using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.Settings
{
    /// <summary>
    /// 設定画面の「マニュアル」タブ（Order 30）。
    /// 基本操作をスクロール可能なカード一覧で簡潔に案内する。
    /// </summary>
    [DisallowMultipleComponent]
    public class ManualSettingsPage : MonoBehaviour, ISettingsPage
    {
        readonly struct ManualItem
        {
            public readonly string Title;
            public readonly string Body;

            public ManualItem(string title, string body)
            {
                Title = title;
                Body = body;
            }
        }

        static readonly ManualItem[] k_Items =
        {
            new ManualItem(
                "窓を動かす",
                "グーでつかんで好きな場所へ動かせます。そのまま投げると空中を飛び、床に向かって投げると割れて消えます。"),
            new ManualItem(
                "ボタンを押す",
                "指先で直接押すか、遠くから向けてつまむ（ピンチ）操作で押せます。"),
            new ManualItem(
                "窓の拡大縮小",
                "両手で窓をつまんで広げると大きく、近づけると小さくなります。"),
            new ManualItem(
                "設定を開く",
                "手を開いて手のひらを自分に向け、手首の下に出る鍵の輪に、視線の丸い印を入れると開きます。"),
            new ManualItem(
                "相談",
                "相談の窓で話しかけて相談できます。「ありがとう」または「終了」と話すと閉じます。"),
            new ManualItem(
                "独り言の記録",
                "「独り言を記録」を押すと記録を始め、「記録を止める」を押すと停止します。"),
            new ManualItem(
                "ブラウザーの音声入力",
                "ブラウザーのマイクボタンを押して話すと、声で入力できます。"),
        };

        [Header("見た目")]
        [SerializeField] TMP_FontAsset m_Font = null;
        [SerializeField] Sprite m_RoundedSprite = null;

        ScrollRect m_ScrollRect;
        RectTransform m_ContentRect;

        public string Title => "マニュアル";
        public int Order => 30;

        public void Build(RectTransform parent)
        {
            var font = SettingsUiFactory.ResolveFont(m_Font);
            var scroll = SettingsUiFactory.CreateVerticalScrollView(
                "ManualScrollView",
                parent,
                m_RoundedSprite,
                contentSpacing: 14f,
                contentPadding: new RectOffset(4, 4, 4, 20));

            m_ScrollRect = scroll.ScrollRect;
            m_ContentRect = scroll.Content;

            for (var i = 0; i < k_Items.Length; i++)
            {
                var item = k_Items[i];
                var card = SettingsUiFactory.CreateCard(
                    $"ManualItem_{i}",
                    scroll.Content,
                    m_RoundedSprite,
                    padLeft: 24,
                    padRight: 24,
                    padTop: 18,
                    padBottom: 18,
                    spacing: 8f);

                var title = SettingsUiFactory.CreateText(
                    "Title",
                    card,
                    item.Title,
                    26f,
                    TextAlignmentOptions.MidlineLeft,
                    font,
                    SettingsUiFactory.AccentHighlighted,
                    FontStyles.Bold);
                title.textWrappingMode = TextWrappingModes.NoWrap;

                var body = SettingsUiFactory.CreateText(
                    "Body",
                    card,
                    item.Body,
                    23f,
                    TextAlignmentOptions.TopLeft,
                    font,
                    SettingsUiFactory.TextPrimary);
                body.lineSpacing = 8f;
            }

            LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
            m_ScrollRect.verticalNormalizedPosition = 1f;
        }

        public void OnShown()
        {
            if (m_ContentRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
        }

        public void OnHidden()
        {
        }
    }
}
