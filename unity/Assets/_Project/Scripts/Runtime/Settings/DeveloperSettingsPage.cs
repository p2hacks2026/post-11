using System;
using System.Collections.Generic;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.Settings
{
    /// <summary>
    /// 設定画面の「開発者」タブ（Order 90）。発表とデバッグのための入切をまとめる。
    /// 発表：PC の画面の追従、相談を開く動作（頬杖・首かしげ・天を仰ぐ）。
    /// デバッグ：停滞検出のデバッグ用の窓、相談の窓のデバッグ欄。
    /// どれも保存せず、起動するたびにシーンの値（デバッグは切）に戻る。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(PcScreenFollow))]
    public sealed class DeveloperSettingsPage : MonoBehaviour, ISettingsPage
    {
        sealed class ToggleRow
        {
            public string Label;
            public Func<bool> IsAvailable;
            public Func<bool> Get;
            public Action<bool> Set;
            public Button Button;
            public TMP_Text Text;
        }

        [Header("見た目")]
        [SerializeField] TMP_FontAsset m_Font = null;
        [SerializeField] Sprite m_RoundedSprite = null;

        readonly List<ToggleRow> m_Rows = new List<ToggleRow>();
        PcScreenFollow m_Follow;
        CheekRestTrigger m_CheekRest;
        ConsultWindowBridge m_Consult;
        RectTransform m_ContentRect;
        TMP_Text m_FollowStatus;

        public string Title => "開発者";
        public int Order => 90;

        void Awake()
        {
            m_Follow = GetComponent<PcScreenFollow>();
        }

        public void Build(RectTransform parent)
        {
            var font = SettingsUiFactory.ResolveFont(m_Font);
            var scroll = SettingsUiFactory.CreateVerticalScrollView(
                "DeveloperScrollView",
                parent,
                m_RoundedSprite,
                contentSpacing: 20f,
                contentPadding: new RectOffset(4, 4, 4, 16));
            m_ContentRect = scroll.Content;

            BuildPresentationSection(font);
            BuildDebugSection(font);

            LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
            scroll.ScrollRect.verticalNormalizedPosition = 1f;
        }

        public void OnShown()
        {
            // 判定と相談の窓はシーンに 1 つずつ。タブを開くたびに探し直す（作り直しても追える）。
            m_CheekRest = FindFirstObjectByType<CheekRestTrigger>(FindObjectsInactive.Include);
            m_Consult = FindFirstObjectByType<ConsultWindowBridge>(FindObjectsInactive.Include);
            Refresh();
        }

        public void OnHidden()
        {
        }

        void BuildPresentationSection(TMP_FontAsset font)
        {
            var card = CreateSection("PresentationSection", "発表", font);

            CreateNote(card, "入れた瞬間の自分と窓の位置関係のまま、歩いたぶんだけ PC の画面の窓がついてきます。" +
                             "窓の向きは変わりません。つかんで動かして離すと、その位置で保ち直します。", font);
            AddToggle(card, "FollowPcScreenButton", "PC の画面を追従",
                () => true,
                () => m_Follow.isFollowing,
                on => m_Follow.isFollowing = on,
                font);
            m_FollowStatus = CreateNote(card, string.Empty, font);
            m_FollowStatus.color = SettingsUiFactory.TextMuted;

            CreateNote(card, "相談を開く動作のうち、発表中に誤って反応するものだけを切れます。", font);
            AddToggle(card, "UseCheekRestButton", "頬杖で相談を開く",
                () => m_CheekRest != null,
                () => m_CheekRest.useCheekRest,
                on => m_CheekRest.useCheekRest = on,
                font);
            AddToggle(card, "UseTiltButton", "首かしげで相談を開く",
                () => m_CheekRest != null,
                () => m_CheekRest.useTilt,
                on => m_CheekRest.useTilt = on,
                font);
            AddToggle(card, "UseLookUpButton", "天を仰ぐで相談を開く",
                () => m_CheekRest != null,
                () => m_CheekRest.useLookUp,
                on => m_CheekRest.useLookUp = on,
                font);
        }

        void BuildDebugSection(TMP_FontAsset font)
        {
            var card = CreateSection("DebugSection", "デバッグ", font);

            CreateNote(card, "停滞検出の途中経過を窓に出し、姿勢を CSV に記録します。窓は設定を閉じると目の前にあります。", font);
            AddToggle(card, "CheekRestDebugButton", "停滞検出のデバッグ窓",
                () => m_CheekRest != null,
                () => m_CheekRest.debugEnabled,
                on => m_CheekRest.debugEnabled = on,
                font);

            CreateNote(card, "相談の窓に途中経過と「デバッグ」ボタンを出し、PC にもデバッグ用の記録を頼みます（次の相談から）。", font);
            AddToggle(card, "ConsultDebugButton", "相談の窓のデバッグ欄",
                () => m_Consult != null,
                () => m_Consult.enableDebugPanel,
                on => m_Consult.SetEnableDebugPanel(on),
                font);
        }

        RectTransform CreateSection(string name, string heading, TMP_FontAsset font)
        {
            var card = SettingsUiFactory.CreateCard(name, m_ContentRect, m_RoundedSprite, spacing: 14f);
            var title = SettingsUiFactory.CreateText(
                "Heading",
                card,
                heading,
                28f,
                TextAlignmentOptions.MidlineLeft,
                font,
                SettingsUiFactory.TextPrimary,
                FontStyles.Bold);
            title.textWrappingMode = TextWrappingModes.NoWrap;
            return card;
        }

        static TMP_Text CreateNote(RectTransform card, string text, TMP_FontAsset font)
        {
            return SettingsUiFactory.CreateText(
                "Note",
                card,
                text,
                21f,
                TextAlignmentOptions.MidlineLeft,
                font,
                SettingsUiFactory.TextSecondary);
        }

        void AddToggle(
            RectTransform card,
            string name,
            string label,
            Func<bool> isAvailable,
            Func<bool> get,
            Action<bool> set,
            TMP_FontAsset font)
        {
            var (button, text) = SettingsUiFactory.CreateButton(name, card, m_RoundedSprite, string.Empty, 24f, font);
            var element = button.gameObject.AddComponent<LayoutElement>();
            element.minHeight = SettingsUiFactory.MinButtonHeight;
            element.preferredHeight = SettingsUiFactory.MinButtonHeight;

            var row = new ToggleRow
            {
                Label = label,
                IsAvailable = isAvailable,
                Get = get,
                Set = set,
                Button = button,
                Text = text,
            };
            button.onClick.AddListener(() =>
            {
                if (!row.IsAvailable())
                    return;
                row.Set(!row.Get());
                Refresh();
            });
            m_Rows.Add(row);
        }

        void Refresh()
        {
            if (m_ContentRect == null)
                return;

            foreach (var row in m_Rows)
            {
                var available = row.IsAvailable();
                var on = available && row.Get();
                row.Button.interactable = available;
                row.Text.text = $"{row.Label}：{(on ? "入" : "切")}";
                SettingsUiFactory.ApplyButtonStyle(row.Button, on);
            }

            m_FollowStatus.text = m_Follow.isFollowing
                ? $"ついてきている窓：{m_Follow.followingCount} 枚（あとから出た窓もついてきます）"
                : "PC の画面の窓は、置いた場所に残ります。";

            LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
        }
    }
}
