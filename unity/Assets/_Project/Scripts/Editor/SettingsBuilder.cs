using System.IO;
using KomariAR.Settings;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.UI;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// 設定画面（SettingsMenu、仮の開くボタン、標準タブ群、VR 空間カタログ）をシーンに組み立てる。
    /// WindowPrototypeBuilder.BuildScene から呼び出される。
    /// </summary>
    public static class SettingsBuilder
    {
        const string k_GeneratedFolder = KomariPaths.Root + "/Generated/Settings";
        const string k_RoundedSpritePath = k_GeneratedFolder + "/SettingsRounded.png";
        const string k_VrSpaceCatalogPath = k_GeneratedFolder + "/VrSpaceCatalog.asset";
        const string k_DefaultSpaceName = "草原の空";

        const float k_TempButtonWidth = 188f;
        const float k_TempButtonHeight = 92f;
        const float k_CloseButtonSize = 88f;

        /// <summary>設定画面システム一式を現在のシーンへ配置する。</summary>
        public static void Build(GameObject rig, Camera cam)
        {
            EnsureFolder(k_GeneratedFolder);

            var font = ConsultFontUtility.EnsureNotoSansJpFontAsset();
            var roundedSprite = EnsureRoundedSprite();
            var catalog = EnsureVrSpaceCatalog();
            var passthrough = ResolvePassthrough(rig);

            var root = new GameObject("Settings System");
            var menu = root.AddComponent<SettingsMenu>();

            var panelParts = BuildPanel(root.transform, cam, font, roundedSprite);
            var tempParts = BuildTemporaryButton(root.transform, cam, menu, font, roundedSprite);

            BuildDefaultPages(root.transform, passthrough, catalog, font, roundedSprite);

            var menuSo = new SerializedObject(menu);
            menuSo.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            menuSo.FindProperty("m_PanelRoot").objectReferenceValue = panelParts.PanelRoot;
            menuSo.FindProperty("m_PanelCanvas").objectReferenceValue = panelParts.Canvas;
            menuSo.FindProperty("m_TabListContent").objectReferenceValue = panelParts.TabListContent;
            menuSo.FindProperty("m_PageContainer").objectReferenceValue = panelParts.PageContainer;
            menuSo.FindProperty("m_CloseButton").objectReferenceValue = panelParts.CloseButton;
            menuSo.FindProperty("m_Font").objectReferenceValue = font;
            menuSo.FindProperty("m_RoundedSprite").objectReferenceValue = roundedSprite;
            menuSo.FindProperty("m_ShowTemporaryButton").boolValue = true;
            menuSo.FindProperty("m_TemporaryButtonRoot").objectReferenceValue = tempParts.Root;
            menuSo.ApplyModifiedPropertiesWithoutUndo();

            panelParts.PanelRoot.SetActive(false);
        }

        struct PanelParts
        {
            public GameObject PanelRoot;
            public Canvas Canvas;
            public RectTransform TabListContent;
            public RectTransform PageContainer;
            public Button CloseButton;
        }

        struct TemporaryButtonParts
        {
            public GameObject Root;
        }

        static PanelParts BuildPanel(Transform parent, Camera cam, TMP_FontAsset font, Sprite roundedSprite)
        {
            var panelGo = SettingsUiFactory.CreateUIObject("Settings Panel", parent);
            var canvas = ConfigureWorldSpaceCanvas(
                panelGo,
                cam,
                SettingsUiFactory.PanelWidth,
                SettingsUiFactory.PanelHeight);
            var canvasRect = (RectTransform)panelGo.transform;

            // 外枠（微かなハイライト縁取り）
            var frame = SettingsUiFactory.CreateImage(
                "Frame",
                canvasRect,
                roundedSprite,
                SettingsUiFactory.FrameColor,
                raycastTarget: false,
                pixelsPerUnitMultiplier: 1f);
            SettingsUiFactory.Stretch(frame.rectTransform, 0f, 0f, 0f, 0f);

            // 本体（濃い半透明の角丸板。背景を raycastTarget=true にして背後の窓へ誤爆させない）
            var background = SettingsUiFactory.CreateImage(
                "Background",
                canvasRect,
                roundedSprite,
                SettingsUiFactory.PanelBackground,
                raycastTarget: true,
                pixelsPerUnitMultiplier: 1.15f);
            SettingsUiFactory.Stretch(
                background.rectTransform,
                SettingsUiFactory.FrameBorder,
                SettingsUiFactory.FrameBorder,
                SettingsUiFactory.FrameBorder,
                SettingsUiFactory.FrameBorder);

            var closeButton = BuildHeader(background.rectTransform, font, roundedSprite);
            var (tabListContent, contentArea) = BuildBody(background.rectTransform, roundedSprite);

            return new PanelParts
            {
                PanelRoot = panelGo,
                Canvas = canvas,
                TabListContent = tabListContent,
                PageContainer = contentArea,
                CloseButton = closeButton,
            };
        }

        static Button BuildHeader(RectTransform backgroundRect, TMP_FontAsset font, Sprite roundedSprite)
        {
            // ヘッダー本体は背景板の角丸をそのまま活かし、下辺の区切り線で分離する。
            var headerGo = SettingsUiFactory.CreateUIObject("Header", backgroundRect);
            var headerRect = (RectTransform)headerGo.transform;
            headerRect.anchorMin = new Vector2(0f, 1f);
            headerRect.anchorMax = new Vector2(1f, 1f);
            headerRect.pivot = new Vector2(0.5f, 1f);
            headerRect.offsetMin = new Vector2(0f, -SettingsUiFactory.HeaderHeight);
            headerRect.offsetMax = Vector2.zero;

            var accentBar = SettingsUiFactory.CreateImage(
                "AccentBar",
                headerRect,
                roundedSprite,
                SettingsUiFactory.AccentNormal,
                raycastTarget: false,
                pixelsPerUnitMultiplier: 3f);
            var accentRect = accentBar.rectTransform;
            accentRect.anchorMin = new Vector2(0f, 0.5f);
            accentRect.anchorMax = new Vector2(0f, 0.5f);
            accentRect.pivot = new Vector2(0f, 0.5f);
            accentRect.sizeDelta = new Vector2(8f, 44f);
            accentRect.anchoredPosition = new Vector2(28f, 0f);

            var title = SettingsUiFactory.CreateText(
                "Title",
                headerRect,
                "設定",
                36f,
                TextAlignmentOptions.MidlineLeft,
                font,
                SettingsUiFactory.TextPrimary,
                FontStyles.Bold);
            title.textWrappingMode = TextWrappingModes.NoWrap;
            SettingsUiFactory.Stretch(title.rectTransform, 52f, k_CloseButtonSize + 36f, 0f, 0f);

            var (closeButton, _) = SettingsUiFactory.CreateButton(
                "CloseButton",
                headerRect,
                roundedSprite,
                "×",
                38f,
                font,
                accent: false,
                labelAlignment: TextAlignmentOptions.Center,
                pixelsPerUnitMultiplier: 1.6f);
            SettingsUiFactory.ApplyButtonColors(
                closeButton,
                SettingsUiFactory.CloseNormal,
                SettingsUiFactory.CloseHighlighted,
                SettingsUiFactory.ClosePressed);
            var closeRect = closeButton.GetComponent<RectTransform>();
            closeRect.anchorMin = new Vector2(1f, 0.5f);
            closeRect.anchorMax = new Vector2(1f, 0.5f);
            closeRect.pivot = new Vector2(1f, 0.5f);
            closeRect.sizeDelta = new Vector2(k_CloseButtonSize, k_CloseButtonSize);
            closeRect.anchoredPosition = new Vector2(-12f, 0f);

            var headerDivider = SettingsUiFactory.CreateImage(
                "HeaderDivider",
                backgroundRect,
                null,
                SettingsUiFactory.DividerColor);
            var headerDividerRect = headerDivider.rectTransform;
            headerDividerRect.anchorMin = new Vector2(0f, 1f);
            headerDividerRect.anchorMax = new Vector2(1f, 1f);
            headerDividerRect.pivot = new Vector2(0.5f, 1f);
            headerDividerRect.offsetMin = new Vector2(16f, -(SettingsUiFactory.HeaderHeight + 2f));
            headerDividerRect.offsetMax = new Vector2(-16f, -SettingsUiFactory.HeaderHeight);

            return closeButton;
        }

        static (RectTransform tabListContent, RectTransform contentArea) BuildBody(
            RectTransform backgroundRect,
            Sprite roundedSprite)
        {
            var bodyGo = SettingsUiFactory.CreateUIObject("Body", backgroundRect);
            var bodyRect = (RectTransform)bodyGo.transform;
            SettingsUiFactory.Stretch(bodyRect, 0f, 0f, SettingsUiFactory.HeaderHeight + 2f, 0f);

            var sidebar = SettingsUiFactory.CreateImage(
                "Sidebar",
                bodyRect,
                roundedSprite,
                SettingsUiFactory.SidebarBackground,
                raycastTarget: false,
                pixelsPerUnitMultiplier: 1.4f);
            var sidebarRect = sidebar.rectTransform;
            sidebarRect.anchorMin = new Vector2(0f, 0f);
            sidebarRect.anchorMax = new Vector2(0f, 1f);
            sidebarRect.pivot = new Vector2(0f, 0.5f);
            sidebarRect.offsetMin = new Vector2(12f, 12f);
            sidebarRect.offsetMax = new Vector2(12f + SettingsUiFactory.SidebarWidth, -12f);

            var tabScroll = SettingsUiFactory.CreateVerticalScrollView(
                "TabScrollView",
                sidebarRect,
                roundedSprite,
                contentSpacing: 12f,
                contentPadding: new RectOffset(14, 14, 16, 16),
                scrollbarWidth: 12f);

            var verticalDivider = SettingsUiFactory.CreateImage(
                "SidebarDivider",
                bodyRect,
                null,
                SettingsUiFactory.DividerColor);
            var vDivRect = verticalDivider.rectTransform;
            vDivRect.anchorMin = new Vector2(0f, 0f);
            vDivRect.anchorMax = new Vector2(0f, 1f);
            vDivRect.pivot = new Vector2(0f, 0.5f);
            var dividerX = 12f + SettingsUiFactory.SidebarWidth + 12f;
            vDivRect.offsetMin = new Vector2(dividerX, 16f);
            vDivRect.offsetMax = new Vector2(dividerX + 2f, -16f);

            var contentAreaGo = SettingsUiFactory.CreateUIObject("ContentArea", bodyRect);
            var contentAreaRect = (RectTransform)contentAreaGo.transform;
            SettingsUiFactory.Stretch(contentAreaRect, dividerX + 20f, 20f, 18f, 18f);

            return (tabScroll.Content, contentAreaRect);
        }

        static TemporaryButtonParts BuildTemporaryButton(
            Transform parent,
            Camera cam,
            SettingsMenu menu,
            TMP_FontAsset font,
            Sprite roundedSprite)
        {
            var root = SettingsUiFactory.CreateUIObject("Temporary Settings Button", parent);
            var canvas = ConfigureWorldSpaceCanvas(root, cam, k_TempButtonWidth, k_TempButtonHeight);
            var canvasRect = (RectTransform)root.transform;

            var frame = SettingsUiFactory.CreateImage(
                "Frame",
                canvasRect,
                roundedSprite,
                SettingsUiFactory.FrameColor,
                raycastTarget: false,
                pixelsPerUnitMultiplier: 1.6f);
            SettingsUiFactory.Stretch(frame.rectTransform, 0f, 0f, 0f, 0f);

            var (button, label) = SettingsUiFactory.CreateButton(
                "OpenSettingsButton",
                canvasRect,
                roundedSprite,
                "設定",
                26f,
                font,
                accent: false,
                labelAlignment: TextAlignmentOptions.Center,
                pixelsPerUnitMultiplier: 1.85f);
            SettingsUiFactory.Stretch(button.GetComponent<RectTransform>(), 3f, 3f, 3f, 3f);
            SettingsUiFactory.Stretch(label.rectTransform, 32f, 14f, 4f, 4f);

            var accentDot = SettingsUiFactory.CreateImage(
                "AccentDot",
                button.transform,
                roundedSprite,
                SettingsUiFactory.AccentNormal,
                raycastTarget: false,
                pixelsPerUnitMultiplier: 3f);
            var dotRect = accentDot.rectTransform;
            dotRect.anchorMin = new Vector2(0f, 0.5f);
            dotRect.anchorMax = new Vector2(0f, 0.5f);
            dotRect.pivot = new Vector2(0f, 0.5f);
            dotRect.sizeDelta = new Vector2(14f, 14f);
            dotRect.anchoredPosition = new Vector2(18f, 0f);

            var controller = root.AddComponent<TemporarySettingsButton>();
            var so = new SerializedObject(controller);
            so.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            so.FindProperty("m_SettingsMenu").objectReferenceValue = menu;
            so.FindProperty("m_Canvas").objectReferenceValue = canvas;
            so.FindProperty("m_Button").objectReferenceValue = button;
            so.FindProperty("m_AccentDot").objectReferenceValue = accentDot;
            so.ApplyModifiedPropertiesWithoutUndo();

            return new TemporaryButtonParts { Root = root };
        }

        static void BuildDefaultPages(
            Transform parent,
            PassthroughController passthrough,
            VrSpaceCatalog catalog,
            TMP_FontAsset font,
            Sprite roundedSprite)
        {
            var pagesRoot = new GameObject("Pages");
            pagesRoot.transform.SetParent(parent, false);

            // 表示タブ (Order 20)
            var displayGo = new GameObject("DisplaySettingsPage");
            displayGo.transform.SetParent(pagesRoot.transform, false);
            var displayPage = displayGo.AddComponent<DisplaySettingsPage>();
            var displaySo = new SerializedObject(displayPage);
            displaySo.FindProperty("m_Passthrough").objectReferenceValue = passthrough;
            displaySo.FindProperty("m_Catalog").objectReferenceValue = catalog;
            displaySo.FindProperty("m_Font").objectReferenceValue = font;
            displaySo.FindProperty("m_RoundedSprite").objectReferenceValue = roundedSprite;
            displaySo.ApplyModifiedPropertiesWithoutUndo();

            // 接続タブ (Order 25: Mac / Windows の PC / 未接続で中身を出し分ける)
            var connectionGo = new GameObject("ConnectionSettingsPage");
            connectionGo.transform.SetParent(pagesRoot.transform, false);
            var connectionSo = new SerializedObject(connectionGo.AddComponent<ConnectionSettingsPage>());
            connectionSo.FindProperty("m_Font").objectReferenceValue = font;
            connectionSo.FindProperty("m_RoundedSprite").objectReferenceValue = roundedSprite;
            connectionSo.ApplyModifiedPropertiesWithoutUndo();

            // マニュアルタブ (Order 30)
            var manualGo = new GameObject("ManualSettingsPage");
            manualGo.transform.SetParent(pagesRoot.transform, false);
            var manualPage = manualGo.AddComponent<ManualSettingsPage>();
            var manualSo = new SerializedObject(manualPage);
            manualSo.FindProperty("m_Font").objectReferenceValue = font;
            manualSo.FindProperty("m_RoundedSprite").objectReferenceValue = roundedSprite;
            manualSo.ApplyModifiedPropertiesWithoutUndo();

            // モデルタブ (Order 40: 準備中)
            BuildPlaceholderPage(pagesRoot.transform, "ModelSettingsPage", "モデル", 40, font, roundedSprite);

            // 見た目タブ (Order 50: 準備中)
            BuildPlaceholderPage(pagesRoot.transform, "AppearanceSettingsPage", "見た目", 50, font, roundedSprite);
        }

        static void BuildPlaceholderPage(
            Transform parent,
            string objectName,
            string title,
            int order,
            TMP_FontAsset font,
            Sprite roundedSprite)
        {
            var go = new GameObject(objectName);
            go.transform.SetParent(parent, false);
            var page = go.AddComponent<PlaceholderSettingsPage>();
            var so = new SerializedObject(page);
            so.FindProperty("m_Title").stringValue = title;
            so.FindProperty("m_Order").intValue = order;
            so.FindProperty("m_Message").stringValue = "準備中";
            so.FindProperty("m_Font").objectReferenceValue = font;
            so.FindProperty("m_RoundedSprite").objectReferenceValue = roundedSprite;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static Canvas ConfigureWorldSpaceCanvas(GameObject target, Camera cam, float width, float height)
        {
            var canvas = target.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = cam;

            var scaler = target.AddComponent<CanvasScaler>();
            scaler.dynamicPixelsPerUnit = 4f;

            target.AddComponent<TrackedDeviceGraphicRaycaster>();

            var rect = (RectTransform)target.transform;
            rect.sizeDelta = new Vector2(width, height);
            rect.localScale = Vector3.one * SettingsUiFactory.CanvasScale;
            rect.localPosition = Vector3.zero;
            return canvas;
        }

        static VrSpaceCatalog EnsureVrSpaceCatalog()
        {
            var skyboxMaterial = AssetDatabase.LoadAssetAtPath<Material>(KomariPaths.SkyboxMaterialPath);
            if (RenderSettings.skybox == null && skyboxMaterial != null)
                RenderSettings.skybox = skyboxMaterial;

            var catalog = AssetDatabase.LoadAssetAtPath<VrSpaceCatalog>(k_VrSpaceCatalogPath);
            var created = false;
            if (catalog == null)
            {
                catalog = ScriptableObject.CreateInstance<VrSpaceCatalog>();
                AssetDatabase.CreateAsset(catalog, k_VrSpaceCatalogPath);
                created = true;
            }

            var so = new SerializedObject(catalog);
            var entriesProp = so.FindProperty("m_Entries");
            if (skyboxMaterial != null && (created || entriesProp.arraySize == 0))
            {
                entriesProp.arraySize = 1;
                var first = entriesProp.GetArrayElementAtIndex(0);
                first.FindPropertyRelative("displayName").stringValue = k_DefaultSpaceName;
                first.FindPropertyRelative("skyboxMaterial").objectReferenceValue = skyboxMaterial;
                so.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(catalog);
            }
            else if (skyboxMaterial != null && entriesProp.arraySize > 0)
            {
                var first = entriesProp.GetArrayElementAtIndex(0);
                var matProp = first.FindPropertyRelative("skyboxMaterial");
                if (matProp.objectReferenceValue == null)
                {
                    matProp.objectReferenceValue = skyboxMaterial;
                    so.ApplyModifiedPropertiesWithoutUndo();
                    EditorUtility.SetDirty(catalog);
                }
            }

            return catalog;
        }

        internal static Sprite EnsureRoundedSprite()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Sprite>(k_RoundedSpritePath);
            if (existing != null)
                return existing;

            const int size = 128;
            const float radius = 22f;
            const float border = 24f;
            var half = (size - 1) * 0.5f;
            var inner = half - radius - 1f;

            var texture = new Texture2D(size, size, TextureFormat.RGBA32, false);
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var dx = Mathf.Max(Mathf.Abs(x - half) - inner, 0f);
                    var dy = Mathf.Max(Mathf.Abs(y - half) - inner, 0f);
                    var dist = Mathf.Sqrt(dx * dx + dy * dy) - radius;
                    var alpha = Mathf.Clamp01(0.5f - dist);
                    texture.SetPixel(x, y, new Color(1f, 1f, 1f, alpha));
                }
            }
            texture.Apply();

            File.WriteAllBytes(k_RoundedSpritePath, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);

            AssetDatabase.ImportAsset(k_RoundedSpritePath, ImportAssetOptions.ForceSynchronousImport);
            var importer = AssetImporter.GetAtPath(k_RoundedSpritePath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Sprite;
                importer.spriteImportMode = SpriteImportMode.Single;
                importer.spritePixelsPerUnit = 100f;
                importer.spriteBorder = new Vector4(border, border, border, border);
                importer.alphaIsTransparency = true;
                importer.mipmapEnabled = false;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.SaveAndReimport();
            }

            var sprite = AssetDatabase.LoadAssetAtPath<Sprite>(k_RoundedSpritePath);
            return sprite != null
                ? sprite
                : AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
        }

        static PassthroughController ResolvePassthrough(GameObject rig)
        {
            if (rig != null)
            {
                var onRig = rig.GetComponentInChildren<PassthroughController>(true);
                if (onRig != null)
                    return onRig;
            }
            return Object.FindFirstObjectByType<PassthroughController>(FindObjectsInactive.Include);
        }

        static void EnsureFolder(string folder)
        {
            folder = folder.Replace('\\', '/');
            if (AssetDatabase.IsValidFolder(folder))
                return;

            var parent = Path.GetDirectoryName(folder).Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
