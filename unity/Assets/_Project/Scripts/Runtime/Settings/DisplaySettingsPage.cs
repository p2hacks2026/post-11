using System.Collections.Generic;
using KomariAR.FistGrab;
using TMPro;
using UnityEngine;
using UnityEngine.UI;

namespace KomariAR.Settings
{
    /// <summary>
    /// 設定画面の「表示」タブ（Order 20）。
    /// 「見え方」（MR / VR の切り替え）と「空間」（VR の空の選択）を提供する。
    /// </summary>
    [DisallowMultipleComponent]
    public class DisplaySettingsPage : MonoBehaviour, ISettingsPage
    {
        sealed class SpaceButtonItem
        {
            public int Index;
            public Material SkyboxMaterial;
            public Button Button;
        }

        [Header("参照")]
        [SerializeField] PassthroughController m_Passthrough = null;
        [SerializeField] VrSpaceCatalog m_Catalog = null;

        [Header("見た目")]
        [SerializeField] TMP_FontAsset m_Font = null;
        [SerializeField] Sprite m_RoundedSprite = null;

        readonly List<SpaceButtonItem> m_SpaceButtons = new List<SpaceButtonItem>();
        Button m_MrButton;
        Button m_VrButton;
        TMP_Text m_ModeUnavailableNotice;
        TMP_Text m_SpaceUnavailableNotice;
        RectTransform m_ContentRect;
        ScrollRect m_ScrollRect;
        int m_SelectedSpaceIndex = -1;

        public string Title => "表示";
        public int Order => 20;

        public void Build(RectTransform parent)
        {
            var font = SettingsUiFactory.ResolveFont(m_Font);
            var scroll = SettingsUiFactory.CreateVerticalScrollView(
                "DisplayScrollView",
                parent,
                m_RoundedSprite,
                contentSpacing: 20f,
                contentPadding: new RectOffset(4, 4, 4, 16));

            m_ScrollRect = scroll.ScrollRect;
            m_ContentRect = scroll.Content;

            BuildModeSection(scroll.Content, font);
            BuildSpaceSection(scroll.Content, font);
            BuildConsultWindowButton(scroll.Content, font);

            LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
            m_ScrollRect.verticalNormalizedPosition = 1f;
        }

        public void OnShown()
        {
            ResolvePassthrough();
            SyncSelectedSpaceFromRenderSettings();
            RefreshVisuals();

            if (m_ContentRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
        }

        public void OnHidden()
        {
        }

        void BuildModeSection(RectTransform content, TMP_FontAsset font)
        {
            var card = SettingsUiFactory.CreateCard("ModeSection", content, m_RoundedSprite, spacing: 14f);

            var heading = SettingsUiFactory.CreateText(
                "Heading",
                card,
                "見え方",
                28f,
                TextAlignmentOptions.MidlineLeft,
                font,
                SettingsUiFactory.TextPrimary,
                FontStyles.Bold);
            heading.textWrappingMode = TextWrappingModes.NoWrap;

            SettingsUiFactory.CreateText(
                "Description",
                card,
                "現実の視界（MR）と、空間に入る表示（VR）を切り替えます。",
                21f,
                TextAlignmentOptions.MidlineLeft,
                font,
                SettingsUiFactory.TextSecondary);

            var rowGo = SettingsUiFactory.CreateUIObject("ModeButtons", card);
            var rowLayout = rowGo.AddComponent<HorizontalLayoutGroup>();
            rowLayout.spacing = 16f;
            rowLayout.childControlWidth = true;
            rowLayout.childControlHeight = true;
            rowLayout.childForceExpandWidth = true;
            rowLayout.childForceExpandHeight = true;

            var rowElement = rowGo.AddComponent<LayoutElement>();
            rowElement.minHeight = 104f;
            rowElement.preferredHeight = 104f;

            var (mrButton, _) = SettingsUiFactory.CreateButton(
                "MrButton",
                rowGo.transform,
                m_RoundedSprite,
                "MR（現実が見える）",
                25f,
                font,
                accent: false);
            mrButton.onClick.AddListener(SelectMrMode);
            m_MrButton = mrButton;

            var (vrButton, _) = SettingsUiFactory.CreateButton(
                "VrButton",
                rowGo.transform,
                m_RoundedSprite,
                "VR（空間に入る）",
                25f,
                font,
                accent: false);
            vrButton.onClick.AddListener(SelectVrMode);
            m_VrButton = vrButton;

            m_ModeUnavailableNotice = SettingsUiFactory.CreateText(
                "ModeUnavailableNotice",
                card,
                string.Empty,
                20f,
                TextAlignmentOptions.MidlineLeft,
                font,
                SettingsUiFactory.TextMuted);
            m_ModeUnavailableNotice.gameObject.SetActive(false);
        }

        void BuildConsultWindowButton(RectTransform content, TMP_FontAsset font)
        {
            var card = SettingsUiFactory.CreateCard("ConsultWindowSection", content, m_RoundedSprite, spacing: 14f);

            // 相談の窓は投げて割ると隠れるだけなので、ここから正面に出し直す。
            var (button, _) = SettingsUiFactory.CreateButton(
                "ShowConsultWindowButton",
                card,
                m_RoundedSprite,
                "相談の窓を出す",
                25f,
                font,
                accent: false);
            var buttonElement = button.gameObject.AddComponent<LayoutElement>();
            buttonElement.minHeight = 92f;
            buttonElement.preferredHeight = 92f;
            button.onClick.AddListener(ShowConsultWindow);
        }

        static void ShowConsultWindow()
        {
            var consultWindow = FindFirstObjectByType<RecallableWindow>(FindObjectsInactive.Include);
            if (consultWindow == null)
            {
                Debug.LogWarning("[KomariAR] DisplaySettingsPage: 相談の窓（RecallableWindow）が見つかりません。");
                return;
            }

            consultWindow.ShowInFront();

            // 設定の窓（正面 0.55 m）の真後ろに隠れないよう、設定を閉じて相談の窓を見せる。
            var menu = FindFirstObjectByType<SettingsMenu>(FindObjectsInactive.Include);
            if (menu != null)
                menu.Close();
        }

        void BuildSpaceSection(RectTransform content, TMP_FontAsset font)
        {
            var card = SettingsUiFactory.CreateCard("SpaceSection", content, m_RoundedSprite, spacing: 14f);

            var heading = SettingsUiFactory.CreateText(
                "Heading",
                card,
                "空間",
                28f,
                TextAlignmentOptions.MidlineLeft,
                font,
                SettingsUiFactory.TextPrimary,
                FontStyles.Bold);
            heading.textWrappingMode = TextWrappingModes.NoWrap;

            SettingsUiFactory.CreateText(
                "Description",
                card,
                "空間を選ぶと、その空に切り替えて VR 表示にします。",
                21f,
                TextAlignmentOptions.MidlineLeft,
                font,
                SettingsUiFactory.TextSecondary);

            m_SpaceButtons.Clear();
            var entries = m_Catalog != null ? m_Catalog.Entries : null;
            if (entries != null)
            {
                for (var i = 0; i < entries.Count; i++)
                {
                    var entry = entries[i];
                    if (entry.skyboxMaterial == null)
                        continue;

                    var spaceIndex = m_SpaceButtons.Count;
                    var displayName = string.IsNullOrWhiteSpace(entry.displayName)
                        ? $"空間 {spaceIndex + 1}"
                        : entry.displayName;

                    var (button, label) = SettingsUiFactory.CreateButton(
                        $"SpaceButton_{spaceIndex}",
                        card,
                        m_RoundedSprite,
                        displayName,
                        26f,
                        font,
                        accent: false,
                        labelAlignment: TextAlignmentOptions.MidlineLeft);

                    SettingsUiFactory.Stretch(label.rectTransform, 26f, 20f, 6f, 6f);

                    var buttonElement = button.gameObject.AddComponent<LayoutElement>();
                    buttonElement.minHeight = 92f;
                    buttonElement.preferredHeight = 92f;

                    button.onClick.AddListener(() => SelectSpace(spaceIndex));

                    m_SpaceButtons.Add(new SpaceButtonItem
                    {
                        Index = spaceIndex,
                        SkyboxMaterial = entry.skyboxMaterial,
                        Button = button,
                    });
                }
            }

            if (m_SpaceButtons.Count == 0)
            {
                SettingsUiFactory.CreateText(
                    "EmptyNotice",
                    card,
                    "選べる空間がありません。",
                    23f,
                    TextAlignmentOptions.MidlineLeft,
                    font,
                    SettingsUiFactory.TextMuted);
                m_SpaceUnavailableNotice = null;
            }
            else
            {
                m_SpaceUnavailableNotice = SettingsUiFactory.CreateText(
                    "SpaceUnavailableNotice",
                    card,
                    "MR / VR を切り替える部品が無いため、空間を切り替えられません。",
                    20f,
                    TextAlignmentOptions.MidlineLeft,
                    font,
                    SettingsUiFactory.TextMuted);
                m_SpaceUnavailableNotice.gameObject.SetActive(false);
            }
        }

        void SelectMrMode()
        {
            var passthrough = ResolvePassthrough();
            if (passthrough != null)
                passthrough.SetPassthrough(true);
            RefreshVisuals();
        }

        void SelectVrMode()
        {
            var passthrough = ResolvePassthrough();
            if (passthrough == null || !EnsureCatalogSkyboxAssigned())
            {
                RefreshVisuals();
                return;
            }

            passthrough.SetPassthrough(false);
            SyncSelectedSpaceFromRenderSettings();
            RefreshVisuals();
        }

        void SelectSpace(int index)
        {
            if (index < 0 || index >= m_SpaceButtons.Count)
                return;

            var passthrough = ResolvePassthrough();
            var material = m_SpaceButtons[index].SkyboxMaterial;
            if (passthrough == null || material == null)
            {
                RefreshVisuals();
                return;
            }

            m_SelectedSpaceIndex = index;
            RenderSettings.skybox = material;
            DynamicGI.UpdateEnvironment();
            passthrough.SetPassthrough(false);
            RefreshVisuals();
        }

        bool EnsureCatalogSkyboxAssigned()
        {
            if (IsCatalogSkybox(RenderSettings.skybox))
                return true;

            if (m_SelectedSpaceIndex >= 0 && m_SelectedSpaceIndex < m_SpaceButtons.Count &&
                m_SpaceButtons[m_SelectedSpaceIndex].SkyboxMaterial != null)
            {
                RenderSettings.skybox = m_SpaceButtons[m_SelectedSpaceIndex].SkyboxMaterial;
                DynamicGI.UpdateEnvironment();
                return true;
            }

            for (var i = 0; i < m_SpaceButtons.Count; i++)
            {
                if (m_SpaceButtons[i].SkyboxMaterial != null)
                {
                    m_SelectedSpaceIndex = i;
                    RenderSettings.skybox = m_SpaceButtons[i].SkyboxMaterial;
                    DynamicGI.UpdateEnvironment();
                    return true;
                }
            }

            return false;
        }

        void SyncSelectedSpaceFromRenderSettings()
        {
            var currentSkybox = RenderSettings.skybox;
            if (currentSkybox == null)
            {
                m_SelectedSpaceIndex = -1;
                return;
            }

            for (var i = 0; i < m_SpaceButtons.Count; i++)
            {
                if (m_SpaceButtons[i].SkyboxMaterial == currentSkybox)
                {
                    m_SelectedSpaceIndex = i;
                    return;
                }
            }

            m_SelectedSpaceIndex = -1;
        }

        void RefreshVisuals()
        {
            var passthrough = ResolvePassthrough();
            var hasPassthrough = passthrough != null;
            var hasCatalogSkybox = HasCatalogSkybox();
            var canSwitchToVr = hasPassthrough && hasCatalogSkybox;
            var isMr = !hasPassthrough || passthrough.isPassthroughEnabled;

            SettingsUiFactory.ApplyButtonStyle(m_MrButton, isMr);
            SettingsUiFactory.ApplyButtonStyle(m_VrButton, !isMr && canSwitchToVr);

            if (m_VrButton != null)
                m_VrButton.interactable = canSwitchToVr;

            var layoutChanged = UpdateUnavailableNotices(hasPassthrough, hasCatalogSkybox);
            if (layoutChanged && m_ContentRect != null)
                LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);

            for (var i = 0; i < m_SpaceButtons.Count; i++)
            {
                var item = m_SpaceButtons[i];
                if (item.Button != null)
                    item.Button.interactable = hasPassthrough;
                SettingsUiFactory.ApplyButtonStyle(item.Button, IsSpaceSelected(item, isMr));
            }
        }

        bool UpdateUnavailableNotices(bool hasPassthrough, bool hasCatalogSkybox)
        {
            var layoutChanged = false;

            if (m_ModeUnavailableNotice != null)
            {
                string message = null;
                if (!hasPassthrough)
                    message = "MR / VR を切り替える部品が無いため、VR へ切り替えられません。";
                else if (!hasCatalogSkybox)
                    message = "VR 用の空間素材が無いため、現在は MR のみ利用できます。";

                var shouldShow = message != null;
                if (shouldShow && m_ModeUnavailableNotice.text != message)
                {
                    m_ModeUnavailableNotice.text = message;
                    layoutChanged = true;
                }

                if (m_ModeUnavailableNotice.gameObject.activeSelf != shouldShow)
                {
                    m_ModeUnavailableNotice.gameObject.SetActive(shouldShow);
                    layoutChanged = true;
                }
            }

            if (m_SpaceUnavailableNotice != null)
            {
                var shouldShowSpaceNotice = !hasPassthrough;
                if (m_SpaceUnavailableNotice.gameObject.activeSelf != shouldShowSpaceNotice)
                {
                    m_SpaceUnavailableNotice.gameObject.SetActive(shouldShowSpaceNotice);
                    layoutChanged = true;
                }
            }

            return layoutChanged;
        }

        bool HasCatalogSkybox()
        {
            for (var i = 0; i < m_SpaceButtons.Count; i++)
            {
                if (m_SpaceButtons[i].SkyboxMaterial != null)
                    return true;
            }

            return false;
        }

        bool IsCatalogSkybox(Material material)
        {
            if (material == null)
                return false;

            for (var i = 0; i < m_SpaceButtons.Count; i++)
            {
                if (m_SpaceButtons[i].SkyboxMaterial == material)
                    return true;
            }

            return false;
        }

        bool IsSpaceSelected(SpaceButtonItem item, bool isMr)
        {
            if (isMr)
                return false;
            if (item.Index == m_SelectedSpaceIndex)
                return true;
            return item.SkyboxMaterial != null && RenderSettings.skybox == item.SkyboxMaterial;
        }

        PassthroughController ResolvePassthrough()
        {
            if (m_Passthrough == null)
                m_Passthrough = FindFirstObjectByType<PassthroughController>(FindObjectsInactive.Include);
            return m_Passthrough;
        }
    }
}
