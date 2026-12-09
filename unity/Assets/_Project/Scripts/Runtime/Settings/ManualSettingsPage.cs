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
                "グーでつかんで動かせます（近くは手で、遠くは光線で）。秒速 1 m 以上で振って離すと飛び、水平より下向きに強く投げて床に当たると、閉じるボタンのある窓は割れて閉じます。普通に動かして離しただけでは飛びません。"),
            new ManualItem(
                "ボタンを押す",
                "指先で直接押すか、遠くから向けてつまむ（ピンチ）操作で押せます。"),
            new ManualItem(
                "窓の大きさ",
                "両手でつまんで広げると大きく、縮めると小さくなります。机（キーボードの窓）は奥の取っ手をグーでつかんで動かし、両手のグーで大きさを変えます。"),
            new ManualItem(
                "設定を開く",
                "手のひらを顔に向けると手首に C の輪が出ます。視線の印を輪に 0.6 秒合わせると開閉します。手の追跡が使えないときは、視界の右下に仮の「設定」ボタンが出ます。"),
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
