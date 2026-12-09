using System.Collections.Generic;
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
        TMP_Text m_VrUnavailableNotice;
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

            m_VrUnavailableNotice = SettingsUiFactory.CreateText(
                "VrUnavailableNotice",
                card,
                "VR 用の空間素材が無いため、現在は MR のみ利用できます。",
                20f,
                TextAlignmentOptions.MidlineLeft,
                font,
                SettingsUiFactory.TextMuted);
            m_VrUnavailableNotice.gameObject.SetActive(false);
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
            EnsureSkyboxAssigned();
            if (RenderSettings.skybox == null)
            {
                RefreshVisuals();
                return;
            }

            var passthrough = ResolvePassthrough();
            if (passthrough != null)
                passthrough.SetPassthrough(false);

            SyncSelectedSpaceFromRenderSettings();
            RefreshVisuals();
        }

        void SelectSpace(int index)
        {
            if (index < 0 || index >= m_SpaceButtons.Count)
                return;

            var material = m_SpaceButtons[index].SkyboxMaterial;
            if (material == null)
            {
                RefreshVisuals();
                return;
            }

            m_SelectedSpaceIndex = index;
            RenderSettings.skybox = material;
            DynamicGI.UpdateEnvironment();

            var passthrough = ResolvePassthrough();
            if (passthrough != null)
                passthrough.SetPassthrough(false);

            RefreshVisuals();
        }

        void EnsureSkyboxAssigned()
        {
            if (RenderSettings.skybox != null)
                return;

            if (m_SelectedSpaceIndex >= 0 && m_SelectedSpaceIndex < m_SpaceButtons.Count &&
                m_SpaceButtons[m_SelectedSpaceIndex].SkyboxMaterial != null)
            {
                RenderSettings.skybox = m_SpaceButtons[m_SelectedSpaceIndex].SkyboxMaterial;
                DynamicGI.UpdateEnvironment();
                return;
            }

            for (var i = 0; i < m_SpaceButtons.Count; i++)
            {
                if (m_SpaceButtons[i].SkyboxMaterial != null)
                {
                    m_SelectedSpaceIndex = i;
                    RenderSettings.skybox = m_SpaceButtons[i].SkyboxMaterial;
                    DynamicGI.UpdateEnvironment();
                    return;
                }
            }
        }

        void SyncSelectedSpaceFromRenderSettings()
        {
            var currentSkybox = RenderSettings.skybox;
            if (currentSkybox == null)
                return;

            for (var i = 0; i < m_SpaceButtons.Count; i++)
            {
                if (m_SpaceButtons[i].SkyboxMaterial == currentSkybox)
                {
                    m_SelectedSpaceIndex = i;
                    return;
                }
            }
        }

        void RefreshVisuals()
        {
            var passthrough = ResolvePassthrough();
            var isMr = passthrough == null || passthrough.isPassthroughEnabled;
            var canUseVr = HasAvailableSkybox();

            SettingsUiFactory.ApplyButtonStyle(m_MrButton, isMr);
            SettingsUiFactory.ApplyButtonStyle(m_VrButton, !isMr && canUseVr);

            if (m_VrButton != null)
                m_VrButton.interactable = canUseVr;
            if (m_VrUnavailableNotice != null)
            {
                var shouldShowNotice = !canUseVr;
                if (m_VrUnavailableNotice.gameObject.activeSelf != shouldShowNotice)
                {
                    m_VrUnavailableNotice.gameObject.SetActive(shouldShowNotice);
                    if (m_ContentRect != null)
                        LayoutRebuilder.ForceRebuildLayoutImmediate(m_ContentRect);
                }
            }

            for (var i = 0; i < m_SpaceButtons.Count; i++)
            {
                var item = m_SpaceButtons[i];
                SettingsUiFactory.ApplyButtonStyle(item.Button, IsSpaceSelected(item, isMr));
            }
        }

        bool HasAvailableSkybox()
        {
            if (RenderSettings.skybox != null)
                return true;

            for (var i = 0; i < m_SpaceButtons.Count; i++)
            {
                if (m_SpaceButtons[i].SkyboxMaterial != null)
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
