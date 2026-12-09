using System.IO;
using System.Linq;
using TMPro;
using UnityEditor;
using UnityEditor.Events;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.Events;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Attachment;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Transformers;
using UnityEngine.XR.Interaction.Toolkit.UI;
#if KOMARI_PICO_SDK
using Unity.XR.PXR;
#endif

namespace KomariAR.EditorTools
{
    /// <summary>
    /// FloatingWindow プレハブと WindowPrototype シーンをコードから生成する。
    /// 手作業の Inspector 設定を無くし、誰の環境でも同じものを作り直せるようにするためのもの。
    /// メニュー: KomariAR > Setup > 2. Build Window Prefab And Scene
    /// </summary>
    public static class WindowPrototypeBuilder
    {
        // ウィンドウ: 800x600 px のキャンバスを 0.0005 倍 = 幅 0.4m x 高さ 0.3m
        const float k_CanvasWidth = 800f;
        const float k_CanvasHeight = 600f;
        const float k_CanvasScale = 0.0005f;
        const float k_Border = 6f;
        const float k_TitleBarHeight = 72f;

        // ブラウザ: Web ページ部分は 1024x640(テクスチャ 1280x800 と同じ 16:10)
        const float k_WebWidth = 1024f;
        const float k_WebHeight = 640f;
        const float k_ToolbarHeight = 64f;
        const float k_BrowserWidth = k_WebWidth + k_Border * 2f;
        const float k_BrowserHeight = k_WebHeight + k_ToolbarHeight + k_TitleBarHeight + k_Border * 2f;

        // Mac の画面: 映像部分の幅 2000 px = 1.0m。高さは映像の縦横比に合わせて実行時に決まる。
        const float k_MacImageWidth = 2000f;
        // 操作パネル
        const float k_PanelWidth = 760f;
        const float k_PanelHeight = 400f;
        // 手元の窓(机の上の、現実が見える範囲)[m]
        const float k_DeskWidth = 0.8f;
        const float k_DeskDepth = 0.4f;

        // 音声認識モデル(Assets/StreamingAssets からの相対パス)
        const string k_WhisperModelPath = "Whisper/ggml-base.bin";

        static readonly Color k_ToolbarColor = new Color(0.13f, 0.15f, 0.19f, 1f);
        static readonly Color k_ButtonNormal = new Color(0.28f, 0.32f, 0.40f, 1f);
        static readonly Color k_ButtonHighlighted = new Color(0.40f, 0.48f, 0.60f, 1f);
        static readonly Color k_ButtonPressed = new Color(0.15f, 0.55f, 0.85f, 1f);

        static readonly Color k_BodyColor = new Color(0.09f, 0.10f, 0.13f, 0.94f);
        static readonly Color k_TitleBarColor = new Color(0.17f, 0.19f, 0.24f, 1f);
        static readonly Color k_FrameColor = new Color(1f, 1f, 1f, 0.25f);

        [MenuItem("KomariAR/Setup/0. Run Full Setup", priority = 0)]
        public static void RunFullSetup()
        {
            if (EnsureTmpEssentials())
            {
                Debug.LogWarning("[KomariAR] TMP Essential Resources をインポートしました。インポート完了後に、もう一度このメニューを実行してください。");
                return;
            }

            KomariProjectSetup.ApplyProjectSettings();
            BuildPrefabAndScene();
        }

        [MenuItem("KomariAR/Setup/2. Build Window Prefab And Scene", priority = 2)]
        public static void BuildPrefabAndSceneMenu() => BuildPrefabAndScene(true);

        /// <param name="askToSave">開いているシーンに未保存の変更があるとき、保存するか確認する。</param>
        public static void BuildPrefabAndScene(bool askToSave = true)
        {
            if (EnsureTmpEssentials())
            {
                Debug.LogWarning("[KomariAR] TMP Essential Resources をインポートしました。インポート完了後に、もう一度このメニューを実行してください。");
                return;
            }

            if (askToSave && !Application.isBatchMode && !EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo())
                return;

            var prefab = BuildWindowPrefab();
            var browserPrefab = BuildBrowserPrefab();
            var macDisplayPrefab = BuildMacDisplayPrefab();
            var macPanelPrefab = BuildMacPanelPrefab();
            BuildScene(prefab, browserPrefab, macDisplayPrefab, macPanelPrefab);
            AssetDatabase.SaveAssets();
            Debug.Log($"[KomariAR] 生成完了: {KomariPaths.WindowPrefabPath} / {KomariPaths.BrowserPrefabPath} / {KomariPaths.MacDisplayPrefabPath} / {KomariPaths.ScenePath}");
        }

        /// <summary>バッチモード用: Unity -batchmode -executeMethod KomariAR.EditorTools.WindowPrototypeBuilder.BatchImportTmp</summary>
        public static void BatchImportTmp()
        {
            // パッケージのインポートは非同期なので、-quit を付けずに起動し、完了コールバックで終了する。
            if (AssetDatabase.IsValidFolder(KomariPaths.TmpEssentialsFolder))
            {
                EditorApplication.Exit(0);
                return;
            }

            AssetDatabase.importPackageCompleted += _ => EditorApplication.Exit(0);
            AssetDatabase.importPackageFailed += (_, error) =>
            {
                Debug.LogError("[KomariAR] TMP Essential Resources のインポートに失敗: " + error);
                EditorApplication.Exit(1);
            };
            AssetDatabase.ImportPackage(KomariPaths.TmpEssentialsPackage, false);
        }

        /// <summary>バッチモード用: Unity -batchmode -executeMethod KomariAR.EditorTools.WindowPrototypeBuilder.BatchSetup</summary>
        public static void BatchSetup()
        {
            KomariProjectSetup.ApplyProjectSettings();
            BuildPrefabAndScene();
        }

        /// <returns>インポートを開始した場合 true(完了を待ってから再実行が必要)。</returns>
        static bool EnsureTmpEssentials()
        {
            if (AssetDatabase.IsValidFolder(KomariPaths.TmpEssentialsFolder))
                return false;

            AssetDatabase.ImportPackage(KomariPaths.TmpEssentialsPackage, false);
            AssetDatabase.Refresh();
            return !AssetDatabase.IsValidFolder(KomariPaths.TmpEssentialsFolder);
        }

        // ------------------------------------------------------------------
        // プレハブ
        // ------------------------------------------------------------------

        /// <summary>掴める枠・タイトルバー・閉じるボタンまでを備えた、中身が空のウィンドウ。</summary>
        sealed class WindowShell
        {
            public GameObject root;
            public BoxCollider grabCollider;
            public RectTransform canvasRect;
            public RectTransform body;
            public FloatingWindow window;
        }

        static WindowShell CreateWindowShell(string name, float canvasWidth, float canvasHeight, Sprite rounded)
        {
            // ルート: スケール 1 のまま(倍率 0.5〜3 の基準になる)。掴む判定はここに置く。
            var root = new GameObject(name);

            var body = root.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;

            // 掴む当たり判定。キャンバス面(z=0)より少し奥に置き、ボタンの上では UI のヒットが先に勝つようにする。
            var box = root.AddComponent<BoxCollider>();
            box.size = new Vector3(canvasWidth * k_CanvasScale, canvasHeight * k_CanvasScale, 0.01f);
            box.center = new Vector3(0f, 0f, 0.007f);

            var transformer = root.AddComponent<XRGeneralGrabTransformer>();
            transformer.allowOneHandedScaling = false;
            transformer.allowTwoHandedScaling = true;
            transformer.allowTwoHandedRotation = XRGeneralGrabTransformer.TwoHandedRotationMode.TwoHandedAverage;
            transformer.clampScaling = true;
            transformer.minimumScaleRatio = 0.5f;
            transformer.maximumScaleRatio = 3f;

            var grab = root.AddComponent<XRGrabInteractable>();
            grab.selectMode = InteractableSelectMode.Multiple; // 両手で同時に掴めるようにする
            grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
            grab.useDynamicAttach = true; // 掴んだ位置関係を保つ(手元に吸い付かせない)
            grab.matchAttachPosition = true;
            grab.matchAttachRotation = true;
            grab.snapToColliderVolume = false;
            grab.farAttachMode = InteractableFarAttachMode.Far; // 遠くから掴んでも手元に引き寄せない
            grab.trackPosition = true;
            grab.trackRotation = true;
            grab.trackScale = true;
            grab.throwOnDetach = false;
            grab.smoothPosition = true;
            grab.smoothRotation = true;
            grab.addDefaultGrabTransformers = false;

            // キャンバス
            var canvasGo = CreateUIObject("Canvas", root.transform);
            var canvas = canvasGo.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvasGo.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 4f;
            canvasGo.AddComponent<TrackedDeviceGraphicRaycaster>();
            var canvasRect = (RectTransform)canvasGo.transform;
            canvasRect.sizeDelta = new Vector2(canvasWidth, canvasHeight);
            canvasRect.localScale = Vector3.one * k_CanvasScale;
            canvasRect.localPosition = Vector3.zero;

            // 枠(ハイライト用)。本体より一回り大きく、はみ出た部分が枠線に見える。
            var frame = CreateImage("Frame", canvasRect, rounded, k_FrameColor);
            Stretch(frame.rectTransform, 0f, 0f, 0f, 0f);

            var bodyImage = CreateImage("Body", canvasRect, rounded, k_BodyColor);
            Stretch(bodyImage.rectTransform, k_Border, k_Border, k_Border, k_Border);

            // タイトルバー
            var titleBar = CreateImage("TitleBar", bodyImage.rectTransform, rounded, k_TitleBarColor);
            var titleRect = titleBar.rectTransform;
            titleRect.anchorMin = new Vector2(0f, 1f);
            titleRect.anchorMax = new Vector2(1f, 1f);
            titleRect.pivot = new Vector2(0.5f, 1f);
            titleRect.offsetMin = new Vector2(0f, -k_TitleBarHeight);
            titleRect.offsetMax = new Vector2(0f, 0f);

            var title = CreateText("Title", titleRect, "Reference", 30f, TextAlignmentOptions.MidlineLeft);
            Stretch(title.rectTransform, 24f, 300f, 0f, 0f);
            title.fontStyle = FontStyles.Bold;
            title.textWrappingMode = TextWrappingModes.NoWrap;
            title.overflowMode = TextOverflowModes.Ellipsis;

            var closeButton = CreateButton("CloseButton", titleRect, rounded, "X", 30f,
                new Color(0.80f, 0.25f, 0.25f, 1f), new Color(1f, 0.45f, 0.45f, 1f), new Color(0.55f, 0.10f, 0.10f, 1f));
            AnchorRight(closeButton.GetComponent<RectTransform>(), 12f, new Vector2(64f, 52f));

            var faceButton = CreateButton("FaceUserButton", titleRect, rounded, "Face me: OFF", 20f,
                k_ButtonNormal, k_ButtonHighlighted, k_ButtonPressed);
            AnchorRight(faceButton.GetComponent<RectTransform>(), 88f, new Vector2(190f, 52f));
            var faceLabel = faceButton.GetComponentInChildren<TextMeshProUGUI>();

            // ウィンドウ制御
            var window = root.AddComponent<FloatingWindow>();
            var so = new SerializedObject(window);
            so.FindProperty("m_Grab").objectReferenceValue = grab;
            so.FindProperty("m_Transformer").objectReferenceValue = transformer;
            so.FindProperty("m_Canvas").objectReferenceValue = canvas;
            so.FindProperty("m_Frame").objectReferenceValue = frame;
            so.FindProperty("m_TitleLabel").objectReferenceValue = title;
            so.FindProperty("m_FaceUserLabel").objectReferenceValue = faceLabel;
            so.ApplyModifiedPropertiesWithoutUndo();

            UnityEventTools.AddPersistentListener(closeButton.onClick, new UnityAction(window.Close));
            UnityEventTools.AddPersistentListener(faceButton.onClick, new UnityAction(window.ToggleFaceUser));

            FistGrabBuilder.AttachToWindowShell(root, grab, window, canvasRect, closeButton.gameObject);

            return new WindowShell
            {
                root = root,
                grabCollider = box,
                canvasRect = canvasRect,
                body = bodyImage.rectTransform,
                window = window,
            };
        }

        static GameObject BuildWindowPrefab()
        {
            EnsureFolder(Path.GetDirectoryName(KomariPaths.WindowPrefabPath));

            var rounded = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            var dummySprite = EnsureDummyImage();
            var shell = CreateWindowShell("FloatingWindow", k_CanvasWidth, k_CanvasHeight, rounded);

            // 本文エリア(ダミーのテキストと画像)
            var content = CreateUIObject("Content", shell.body);
            var contentRect = (RectTransform)content.transform;
            Stretch(contentRect, 24f, 24f, k_TitleBarHeight + 16f, 24f);

            var bodyText = CreateText("BodyText", contentRect,
                "This is a placeholder card.\n\n" +
                "- Pinch to grab and move\n" +
                "- Pinch with both hands to resize\n" +
                "- Poke or pinch the X to close",
                24f, TextAlignmentOptions.TopLeft);
            var bodyTextRect = bodyText.rectTransform;
            bodyTextRect.anchorMin = new Vector2(0f, 0f);
            bodyTextRect.anchorMax = new Vector2(0.56f, 1f);
            bodyTextRect.offsetMin = Vector2.zero;
            bodyTextRect.offsetMax = new Vector2(-12f, 0f);
            bodyText.textWrappingMode = TextWrappingModes.Normal;

            var dummy = CreateImage("DummyImage", contentRect, dummySprite, Color.white);
            dummy.type = Image.Type.Simple;
            dummy.preserveAspect = true;
            var dummyRect = dummy.rectTransform;
            dummyRect.anchorMin = new Vector2(0.56f, 0f);
            dummyRect.anchorMax = new Vector2(1f, 1f);
            dummyRect.offsetMin = new Vector2(12f, 0f);
            dummyRect.offsetMax = Vector2.zero;

            var prefab = PrefabUtility.SaveAsPrefabAsset(shell.root, KomariPaths.WindowPrefabPath);
            Object.DestroyImmediate(shell.root);
            return prefab;
        }

        // ------------------------------------------------------------------
        // ブラウザのプレハブ
        // ------------------------------------------------------------------

        static GameObject BuildBrowserPrefab()
        {
            EnsureFolder(Path.GetDirectoryName(KomariPaths.BrowserPrefabPath));

            var rounded = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            var shell = CreateWindowShell("BrowserWindow", k_BrowserWidth, k_BrowserHeight, rounded);
            shell.window.title = "Browser";

            // 掴めるのはタイトルバーとツールバーの帯だけ。ページの上でのピンチはページの操作(タップ・スクロール)にする。
            var gripHeight = k_Border + k_TitleBarHeight + k_ToolbarHeight;
            shell.grabCollider.size = new Vector3(k_BrowserWidth * k_CanvasScale, gripHeight * k_CanvasScale, 0.01f);
            shell.grabCollider.center = new Vector3(0f, (k_BrowserHeight - gripHeight) * 0.5f * k_CanvasScale, 0.007f);

            // ツールバー
            var toolbar = CreateImage("Toolbar", shell.body, null, k_ToolbarColor);
            var toolbarRect = toolbar.rectTransform;
            toolbarRect.anchorMin = new Vector2(0f, 1f);
            toolbarRect.anchorMax = new Vector2(1f, 1f);
            toolbarRect.pivot = new Vector2(0.5f, 1f);
            toolbarRect.offsetMin = new Vector2(0f, -(k_TitleBarHeight + k_ToolbarHeight));
            toolbarRect.offsetMax = new Vector2(0f, -k_TitleBarHeight);

            var x = 12f;
            var backButton = CreateToolbarButton("BackButton", toolbarRect, rounded, "<", 30f, 64f, ref x);
            var forwardButton = CreateToolbarButton("ForwardButton", toolbarRect, rounded, ">", 30f, 64f, ref x);
            var reloadButton = CreateToolbarButton("ReloadButton", toolbarRect, rounded, "Reload", 20f, 104f, ref x);
            var homeButton = CreateToolbarButton("HomeButton", toolbarRect, rounded, "Home", 20f, 92f, ref x);

            // 右側: 音声入力と Enter
            const float enterButtonWidth = 92f;
            const float micButtonWidth = 128f;
            var enterButton = CreateButton("EnterButton", toolbarRect, rounded, "Enter", 20f,
                k_ButtonNormal, k_ButtonHighlighted, k_ButtonPressed);
            AnchorRight(enterButton.GetComponent<RectTransform>(), 12f, new Vector2(enterButtonWidth, 48f));
            var micButton = CreateButton("MicButton", toolbarRect, rounded, "Mic", 20f,
                k_ButtonNormal, k_ButtonHighlighted, k_ButtonPressed);
            AnchorRight(micButton.GetComponent<RectTransform>(), 12f + enterButtonWidth + 8f, new Vector2(micButtonWidth, 48f));

            var urlLabel = CreateText("Url", toolbarRect, "https://www.google.com/", 20f, TextAlignmentOptions.MidlineLeft);
            Stretch(urlLabel.rectTransform, x + 8f, enterButtonWidth + micButtonWidth + 36f, 0f, 0f);
            urlLabel.color = new Color(0.78f, 0.82f, 0.90f, 1f);
            urlLabel.textWrappingMode = TextWrappingModes.NoWrap;
            urlLabel.overflowMode = TextOverflowModes.Ellipsis;

            // Web ページ
            var pageGo = CreateUIObject("Page", shell.body);
            Stretch((RectTransform)pageGo.transform, 0f, 0f, k_TitleBarHeight + k_ToolbarHeight, 0f);
            pageGo.AddComponent<RawImage>();
            var web = pageGo.AddComponent<WebViewSurface>();

            var browser = shell.root.AddComponent<WebBrowserWindow>();
            var so = new SerializedObject(browser);
            so.FindProperty("m_Window").objectReferenceValue = shell.window;
            so.FindProperty("m_Web").objectReferenceValue = web;
            so.FindProperty("m_UrlLabel").objectReferenceValue = urlLabel;
            so.FindProperty("m_BackButton").objectReferenceValue = backButton;
            so.FindProperty("m_ForwardButton").objectReferenceValue = forwardButton;
            so.FindProperty("m_ReloadButton").objectReferenceValue = reloadButton;
            so.FindProperty("m_HomeButton").objectReferenceValue = homeButton;
            so.FindProperty("m_MicButton").objectReferenceValue = micButton;
            so.FindProperty("m_MicLabel").objectReferenceValue = micButton.GetComponentInChildren<TextMeshProUGUI>();
            so.FindProperty("m_MicBackground").objectReferenceValue = micButton.targetGraphic;
            so.FindProperty("m_EnterButton").objectReferenceValue = enterButton;
            so.ApplyModifiedPropertiesWithoutUndo();

            var prefab = PrefabUtility.SaveAsPrefabAsset(shell.root, KomariPaths.BrowserPrefabPath);
            Object.DestroyImmediate(shell.root);
            return prefab;
        }

        // ------------------------------------------------------------------
        // Mac の画面のプレハブ
        // ------------------------------------------------------------------

        static GameObject BuildMacDisplayPrefab()
        {
            EnsureFolder(Path.GetDirectoryName(KomariPaths.MacDisplayPrefabPath));

            var rounded = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            var chromeHeight = k_TitleBarHeight + k_Border * 2f;
            var width = k_MacImageWidth + k_Border * 2f;
            var height = Mathf.Round(k_MacImageWidth * 9f / 16f) + chromeHeight;
            var shell = CreateWindowShell("MacDisplayWindow", width, height, rounded);
            shell.window.title = "Mac";

            // 掴めるのはタイトルバーの帯だけ。映像の上でのピンチは Mac のクリック / ドラッグにする。
            var gripHeight = k_Border + k_TitleBarHeight;
            shell.grabCollider.size = new Vector3(width * k_CanvasScale, gripHeight * k_CanvasScale, 0.01f);
            shell.grabCollider.center = new Vector3(0f, (height - gripHeight) * 0.5f * k_CanvasScale, 0.007f);

            var screenGo = CreateUIObject("Screen", shell.body);
            Stretch((RectTransform)screenGo.transform, 0f, 0f, k_TitleBarHeight, 0f);
            var image = screenGo.AddComponent<RawImage>();
            image.material = EnsureMaterial(KomariPaths.MacDisplayMaterialPath, "KomariAR/MacDisplay");
            var surface = screenGo.AddComponent<MacDisplaySurface>();

            var so = new SerializedObject(surface);
            so.FindProperty("m_Window").objectReferenceValue = shell.window;
            so.FindProperty("m_CanvasRect").objectReferenceValue = shell.canvasRect;
            so.FindProperty("m_GrabCollider").objectReferenceValue = shell.grabCollider;
            so.FindProperty("m_ChromeHeight").floatValue = chromeHeight;
            so.FindProperty("m_GripHeight").floatValue = gripHeight;
            so.ApplyModifiedPropertiesWithoutUndo();

            var prefab = PrefabUtility.SaveAsPrefabAsset(shell.root, KomariPaths.MacDisplayPrefabPath);
            Object.DestroyImmediate(shell.root);
            return prefab;
        }

        static GameObject BuildMacPanelPrefab()
        {
            EnsureFolder(Path.GetDirectoryName(KomariPaths.MacPanelPrefabPath));

            var rounded = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            var shell = CreateWindowShell("MacLinkPanel", k_PanelWidth, k_PanelHeight, rounded);
            shell.window.title = "Mac link";

            // 閉じると出し直す手段が無いので、閉じるボタンは出さない。
            var close = FindChild(shell.root.transform, "CloseButton");
            if (close != null)
                close.gameObject.SetActive(false);

            var status = CreateText("Status", shell.body, "Waiting for the Mac...", 24f, TextAlignmentOptions.TopLeft);
            Stretch(status.rectTransform, 24f, 24f, k_TitleBarHeight + 16f, 104f);
            status.textWrappingMode = TextWrappingModes.Normal;

            // 下に 3 つ並べる。
            const float margin = 20f, gap = 12f, buttonHeight = 64f;
            var buttonWidth = (k_PanelWidth - k_Border * 2f - margin * 2f - gap * 2f) / 3f;
            var x = margin;
            Button AddPanelButton(string name, string text)
            {
                var button = CreateButton(name, shell.body, rounded, text, 22f, k_ButtonNormal, k_ButtonHighlighted, k_ButtonPressed);
                var rect = button.GetComponent<RectTransform>();
                rect.anchorMin = Vector2.zero;
                rect.anchorMax = Vector2.zero;
                rect.pivot = Vector2.zero;
                rect.sizeDelta = new Vector2(buttonWidth, buttonHeight);
                rect.anchoredPosition = new Vector2(x, margin);
                x += buttonWidth + gap;
                return button;
            }

            var addButton = AddPanelButton("AddDisplayButton", "+ Display");
            var deskButton = AddPanelButton("DeskButton", "Desk view: ON");
            var handButton = AddPanelButton("HandClickButton", "Hand clicks: ON");

            var panel = shell.root.AddComponent<MacLinkPanel>();
            var so = new SerializedObject(panel);
            so.FindProperty("m_StatusLabel").objectReferenceValue = status;
            so.FindProperty("m_AddDisplayButton").objectReferenceValue = addButton;
            so.FindProperty("m_DeskButton").objectReferenceValue = deskButton;
            so.FindProperty("m_DeskLabel").objectReferenceValue = deskButton.GetComponentInChildren<TextMeshProUGUI>();
            so.FindProperty("m_HandClickButton").objectReferenceValue = handButton;
            so.FindProperty("m_HandClickLabel").objectReferenceValue = handButton.GetComponentInChildren<TextMeshProUGUI>();
            so.ApplyModifiedPropertiesWithoutUndo();

            var prefab = PrefabUtility.SaveAsPrefabAsset(shell.root, KomariPaths.MacPanelPrefabPath);
            Object.DestroyImmediate(shell.root);
            return prefab;
        }

        /// <summary>相談の窓プレハブを生成し、シーンに配置する。</summary>
        static void BuildConsultWindow(Camera cam, VoiceInput voice)
        {
            var rounded = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            var shell = CreateWindowShell("ConsultWindow", ConsultWindowFactory.WindowWidth, ConsultWindowFactory.WindowHeight, rounded);
            ConsultWindowFactory.BuildAndPlace(shell.root, shell.body, shell.window, rounded, cam, voice);
        }

        /// <summary>手元だけ現実が見える窓をシーンに作る(机の上のキーボードとマウス用)。</summary>
        static void BuildDeskPassthrough(Camera cam)
        {
            var root = new GameObject("Desk Passthrough");

            var body = root.AddComponent<Rigidbody>();
            body.isKinematic = true;
            body.useGravity = false;

            var transformer = root.AddComponent<XRGeneralGrabTransformer>();
            transformer.allowOneHandedScaling = false;
            transformer.allowTwoHandedScaling = true; // 取っ手を両手でグーでつかんで広げると大きくなる
            transformer.clampScaling = true;
            transformer.minimumScaleRatio = 0.4f;
            transformer.maximumScaleRatio = 2.5f;

            var grab = root.AddComponent<XRGrabInteractable>();
            grab.selectMode = InteractableSelectMode.Multiple;
            grab.movementType = XRBaseInteractable.MovementType.Instantaneous;
            grab.useDynamicAttach = true;
            grab.matchAttachPosition = true;
            grab.matchAttachRotation = true;
            grab.snapToColliderVolume = false;
            grab.farAttachMode = InteractableFarAttachMode.Far;
            grab.trackPosition = true;
            grab.trackRotation = true;
            grab.trackScale = true;
            grab.throwOnDetach = false;
            grab.smoothPosition = true;
            grab.smoothRotation = true;
            grab.addDefaultGrabTransformers = false;

            // くり抜く面: 上向きの四角。当たり判定は付けない(この上で手を動かしても何も掴まない)。
            var hole = GameObject.CreatePrimitive(PrimitiveType.Quad);
            hole.name = "Hole";
            Object.DestroyImmediate(hole.GetComponent<Collider>());
            hole.transform.SetParent(root.transform, false);
            hole.transform.localRotation = Quaternion.Euler(90f, 0f, 0f);
            hole.transform.localScale = new Vector3(k_DeskWidth, k_DeskDepth, 1f);
            var holeRenderer = hole.GetComponent<MeshRenderer>();
            holeRenderer.sharedMaterial = EnsureMaterial(KomariPaths.DeskCutoutMaterialPath, "KomariAR/PassthroughCutout");
            holeRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            holeRenderer.receiveShadows = false;

            // 取っ手: 奥の縁の細い棒。ここをつまんで窓を動かす。当たり判定は見た目より大きくする。
            var handle = GameObject.CreatePrimitive(PrimitiveType.Cube);
            handle.name = "Handle";
            handle.transform.SetParent(root.transform, false);
            handle.transform.localPosition = new Vector3(0f, 0f, k_DeskDepth * 0.5f + 0.02f);
            handle.transform.localScale = new Vector3(0.3f, 0.012f, 0.025f);
            handle.GetComponent<BoxCollider>().size = new Vector3(1.1f, 5f, 2.6f);
            var handleMaterial = EnsureMaterial(KomariPaths.DeskHandleMaterialPath, "Universal Render Pipeline/Unlit");
            if (handleMaterial != null)
            {
                handleMaterial.SetColor("_BaseColor", new Color(0.85f, 0.9f, 1f, 1f));
                EditorUtility.SetDirty(handleMaterial);
            }
            var handleRenderer = handle.GetComponent<MeshRenderer>();
            handleRenderer.sharedMaterial = handleMaterial;
            handleRenderer.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            handleRenderer.receiveShadows = false;

            var desk = root.AddComponent<DeskPassthrough>();
            var so = new SerializedObject(desk);
            so.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            so.FindProperty("m_Grab").objectReferenceValue = grab;
            so.FindProperty("m_Width").floatValue = k_DeskWidth;
            so.FindProperty("m_Depth").floatValue = k_DeskDepth;
            so.ApplyModifiedPropertiesWithoutUndo();
        }

        static Button CreateToolbarButton(string name, RectTransform toolbar, Sprite sprite, string text, float fontSize, float width, ref float x)
        {
            var button = CreateButton(name, toolbar, sprite, text, fontSize, k_ButtonNormal, k_ButtonHighlighted, k_ButtonPressed);
            var rect = button.GetComponent<RectTransform>();
            rect.anchorMin = new Vector2(0f, 0.5f);
            rect.anchorMax = new Vector2(0f, 0.5f);
            rect.pivot = new Vector2(0f, 0.5f);
            rect.sizeDelta = new Vector2(width, 48f);
            rect.anchoredPosition = new Vector2(x, 0f);
            x += width + 8f;
            return button;
        }

        // ------------------------------------------------------------------
        // シーン
        // ------------------------------------------------------------------

        static void BuildScene(GameObject windowPrefab, GameObject browserPrefab, GameObject macDisplayPrefab, GameObject macPanelPrefab)
        {
            EnsureFolder(Path.GetDirectoryName(KomariPaths.ScenePath));

            var rigPrefab = FindPrefab(KomariPaths.HandsRigPrefabName);
            if (rigPrefab == null)
            {
                Debug.LogError("[KomariAR] 'XR Origin Hands (XR Rig)' が見つかりません。XR Interaction Toolkit の Starter Assets と Hands Interaction Demo サンプルをインポートしてください。");
                return;
            }

            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            // 背景: 360 度の HDR パノラマをスカイボックスにする。パススルーをオフにしている間に見える。
            var skybox = EnsureSkyboxMaterial();
            if (skybox != null)
                RenderSettings.skybox = skybox;

            // ライト(手のメッシュ表示用。UI は Unlit なので無くても見える)
            var lightGo = new GameObject("Directional Light");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1f;
            light.shadows = LightShadows.None;
            lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);

            // XR Origin(ハンドトラッキング用。左右の手に Near-Far / Poke / ピンチ入り)
            var rig = (GameObject)PrefabUtility.InstantiatePrefab(rigPrefab, scene);
            rig.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);

            // MR なので移動系(テレポート・重力など)は使わない。重力で XR Origin が落ちるのも防ぐ。
            var locomotion = FindChild(rig.transform, "Locomotion");
            if (locomotion != null)
                locomotion.gameObject.SetActive(false);

            var cam = rig.GetComponentInChildren<Camera>(true);
            if (cam != null)
            {
                // シーンの初期値。実行時は PassthroughController.Start で MR（透明背景）に切り替わり、VR 選択時に空を描く。
                cam.clearFlags = skybox != null ? CameraClearFlags.Skybox : CameraClearFlags.SolidColor;
                cam.backgroundColor = new Color(0f, 0f, 0f, 0f);
                cam.nearClipPlane = 0.05f;
                // PICO: URP + パススルーではポストプロセスを切る必要がある。
                var camData = cam.GetUniversalAdditionalCameraData();
                camData.renderPostProcessing = false;
                EditorUtility.SetDirty(camData);
                EditorUtility.SetDirty(cam);
            }

            var passthrough = rig.AddComponent<PassthroughController>();
            var passthroughSo = new SerializedObject(passthrough);
            passthroughSo.FindProperty("m_Camera").objectReferenceValue = cam;
            // 起動時は MR（パススルー有効）を基本とする。VR への切り替え時にスカイボックスを表示する。
            passthroughSo.FindProperty("m_EnableOnStart").boolValue = true;
            passthroughSo.ApplyModifiedPropertiesWithoutUndo();

#if KOMARI_PICO_SDK
            // PICO SDK の必須コンポーネント(パススルーの有効化とアプリ復帰時の再設定を行う)
            if (rig.GetComponent<PXR_Manager>() == null)
                rig.AddComponent<PXR_Manager>();
#endif

            // 手の見た目: SagyoHands の手を Camera Offset の下に置く(ハンドトラッキングに追従する)。
            // 背景を出している間は現実の手が見えないので、これが自分の手になる。
            var handsPrefab = AssetDatabase.LoadAssetAtPath<GameObject>(KomariPaths.HandsVisualPrefabPath);
            if (handsPrefab != null)
            {
                var origin = rig.GetComponentInChildren<Unity.XR.CoreUtils.XROrigin>(true);
                var handsParent = origin != null && origin.CameraFloorOffsetObject != null
                    ? origin.CameraFloorOffsetObject.transform
                    : rig.transform;
                var hands = (GameObject)PrefabUtility.InstantiatePrefab(handsPrefab, scene);
                hands.transform.SetParent(handsParent, false);
                hands.transform.localPosition = Vector3.zero;
                hands.transform.localRotation = Quaternion.identity;
            }
            else
            {
                Debug.LogWarning($"[KomariAR] 手のプレハブが見つかりません: {KomariPaths.HandsVisualPrefabPath}(関節のデバッグ表示で代用します)");
            }

            // XR Hands サンプルの Hand Visualizer: 手のメッシュは使わない。
            // 関節のデバッグ表示は、SagyoHands の手が無いときだけ出す(二重表示を防ぐ)。
            foreach (var behaviour in rig.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (behaviour == null || behaviour.GetType().Name != "HandVisualizer")
                    continue;

                var visualizerSo = new SerializedObject(behaviour);
                var debugJoints = visualizerSo.FindProperty("m_DebugDrawJoints");
                var drawMeshes = visualizerSo.FindProperty("m_DrawMeshes");
                if (debugJoints != null)
                    debugJoints.boolValue = handsPrefab == null;
                if (drawMeshes != null)
                    drawMeshes.boolValue = false;
                visualizerSo.ApplyModifiedPropertiesWithoutUndo();
            }

            // UI 入力(Poke とピンチのレイで uGUI のボタンを押せるようにする)
            if (Object.FindFirstObjectByType<EventSystem>(FindObjectsInactive.Include) == null)
            {
                var eventSystem = new GameObject("EventSystem");
                eventSystem.AddComponent<EventSystem>();
                eventSystem.AddComponent<XRUIInputModule>();
            }

            // 起動時に正面へブラウザを 1 枚、左右にテスト用ウィンドウを 1 枚ずつ出す。
            var spawnerGo = new GameObject("Window Spawner");
            var spawner = spawnerGo.AddComponent<WindowSpawner>();
            var spawnerSo = new SerializedObject(spawner);
            spawnerSo.FindProperty("m_WindowPrefab").objectReferenceValue = windowPrefab.GetComponent<FloatingWindow>();
            spawnerSo.FindProperty("m_BrowserPrefab").objectReferenceValue = browserPrefab.GetComponent<FloatingWindow>();
            spawnerSo.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            // 正面は Mac の画面に空ける: ブラウザは左へ、テスト用のカードは出さない。
            spawnerSo.FindProperty("m_BrowserYaw").floatValue = -62f;
            spawnerSo.FindProperty("m_SpawnOnStart").boolValue = false;
            spawnerSo.ApplyModifiedPropertiesWithoutUndo();

            // 目の前の Mac の画面(Mac で KomariMacLink.app を動かしておく)。操作パネルは左下に出る。
            var macGo = new GameObject("Mac Link");
            var mac = macGo.AddComponent<MacLink>();
            var macSo = new SerializedObject(mac);
            macSo.FindProperty("m_DisplayPrefab").objectReferenceValue = macDisplayPrefab.GetComponent<FloatingWindow>();
            macSo.FindProperty("m_PanelPrefab").objectReferenceValue = macPanelPrefab.GetComponent<FloatingWindow>();
            macSo.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            macSo.ApplyModifiedPropertiesWithoutUndo();

            // 手元だけ現実が見える窓(キーボードとマウス用)
            BuildDeskPassthrough(cam);
            SettingsBuilder.Build(rig, cam);
            WristMenuBuilder.Build(rig, cam);
            ContextSettingsBuilder.Build(rig, cam);
            FistGrabBuilder.Build(rig, cam);

            // 両手でつまんで拡大縮小(どこをつまんでも効く)
            var scalerGo = new GameObject("Two Hand Scaler");
            var scaler = scalerGo.AddComponent<TwoHandScaler>();
            var scalerSo = new SerializedObject(scaler);
            scalerSo.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            scalerSo.ApplyModifiedPropertiesWithoutUndo();

            // 音声入力(端末内で動く Whisper)。ブラウザのマイクボタンから使う。
            var voiceGo = new GameObject("Voice Input");
            var whisper = voiceGo.AddComponent<Whisper.WhisperManager>();
            whisper.language = "ja";
            var whisperSo = new SerializedObject(whisper);
            whisperSo.FindProperty("modelPath").stringValue = k_WhisperModelPath;
            whisperSo.FindProperty("isModelPathInStreamingAssets").boolValue = true;
            whisperSo.FindProperty("initOnAwake").boolValue = true;
            whisperSo.ApplyModifiedPropertiesWithoutUndo();
            var voice = voiceGo.AddComponent<VoiceInput>();
            var voiceSo = new SerializedObject(voice);
            voiceSo.FindProperty("m_Whisper").objectReferenceValue = whisper;
            voiceSo.ApplyModifiedPropertiesWithoutUndo();

            // 相談の窓（正面やや右側・他の窓と重ならない位置に配置）
            BuildConsultWindow(cam, voice);

            // エディタ確認用シミュレータ。EditorOnly タグなので実機ビルドには含まれない。
            var simulatorPrefab = FindPrefab(KomariPaths.SimulatorPrefabName);
            if (simulatorPrefab != null)
            {
                var simulator = (GameObject)PrefabUtility.InstantiatePrefab(simulatorPrefab, scene);
                simulator.tag = "EditorOnly";
            }
            else
            {
                Debug.LogWarning("[KomariAR] 'XR Interaction Simulator' サンプルが見つからないため、シミュレータは配置していません。");
            }

            EditorSceneManager.SaveScene(scene, KomariPaths.ScenePath);

            // ビルド対象シーンの先頭にする。
            var scenes = EditorBuildSettings.scenes.Where(s => s.path != KomariPaths.ScenePath).ToList();
            foreach (var other in scenes)
                other.enabled = false;
            scenes.Insert(0, new EditorBuildSettingsScene(KomariPaths.ScenePath, true));
            EditorBuildSettings.scenes = scenes.ToArray();
        }

        // ------------------------------------------------------------------
        // ヘルパー
        // ------------------------------------------------------------------

        static GameObject FindPrefab(string prefabName)
        {
            return AssetDatabase.FindAssets(prefabName + " t:Prefab")
                .Select(AssetDatabase.GUIDToAssetPath)
                .Where(p => Path.GetFileNameWithoutExtension(p) == prefabName)
                .OrderBy(p => p.StartsWith("Assets/") ? 0 : 1)
                .Select(AssetDatabase.LoadAssetAtPath<GameObject>)
                .FirstOrDefault(p => p != null);
        }

        static Transform FindChild(Transform parent, string childName)
        {
            return parent.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == childName);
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

        /// <summary>背景の HDR パノラマを取り込み、スカイボックス用マテリアルを作る。画像が無ければ null。</summary>
        static Material EnsureSkyboxMaterial()
        {
            var importer = AssetImporter.GetAtPath(KomariPaths.SkyboxTexturePath) as TextureImporter;
            if (importer == null)
            {
                Debug.LogWarning($"[KomariAR] 背景画像が見つかりません: {KomariPaths.SkyboxTexturePath}");
                return null;
            }

            // 既定の最大サイズ 2048 では VR で見るとぼやけるので、元の解像度(8K)まで使う。
            const int maxSize = 8192;
            if (importer.textureShape != TextureImporterShape.Texture2D || importer.maxTextureSize != maxSize ||
                importer.mipmapEnabled || importer.wrapModeV != TextureWrapMode.Clamp)
            {
                importer.textureShape = TextureImporterShape.Texture2D;
                importer.maxTextureSize = maxSize;
                importer.mipmapEnabled = false;
                importer.wrapModeU = TextureWrapMode.Repeat;
                importer.wrapModeV = TextureWrapMode.Clamp;
                importer.SaveAndReimport();
            }

            var texture = AssetDatabase.LoadAssetAtPath<Texture2D>(KomariPaths.SkyboxTexturePath);
            var shader = Shader.Find("Skybox/Panoramic");
            if (texture == null || shader == null)
            {
                Debug.LogError("[KomariAR] 背景画像または Skybox/Panoramic シェーダーを読み込めませんでした。");
                return null;
            }

            var material = AssetDatabase.LoadAssetAtPath<Material>(KomariPaths.SkyboxMaterialPath);
            if (material == null)
            {
                EnsureFolder(Path.GetDirectoryName(KomariPaths.SkyboxMaterialPath));
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, KomariPaths.SkyboxMaterialPath);
            }

            // 向きや明るさ(_Rotation / _Exposure)はマテリアル側で調整できるよう、ここでは上書きしない。
            material.shader = shader;
            material.SetTexture("_MainTex", texture);
            EditorUtility.SetDirty(material);
            return material;
        }

        /// <summary>指定したシェーダーのマテリアルを用意する(あれば使い回す。色などの調整は残る)。</summary>
        static Material EnsureMaterial(string path, string shaderName)
        {
            var shader = Shader.Find(shaderName);
            if (shader == null)
            {
                Debug.LogError($"[KomariAR] シェーダーが見つかりません: {shaderName}");
                return null;
            }

            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                EnsureFolder(Path.GetDirectoryName(path));
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, path);
            }
            else if (material.shader != shader)
            {
                material.shader = shader;
                EditorUtility.SetDirty(material);
            }

            return material;
        }

        static Sprite EnsureDummyImage()
        {
            var existing = AssetDatabase.LoadAssetAtPath<Sprite>(KomariPaths.DummyImagePath);
            if (existing != null)
                return existing;

            EnsureFolder(Path.GetDirectoryName(KomariPaths.DummyImagePath));

            // 4:3 のグラデーション + 格子模様のダミー画像
            const int width = 256, height = 192;
            var texture = new Texture2D(width, height, TextureFormat.RGBA32, false);
            var top = new Color(0.20f, 0.55f, 0.95f);
            var bottom = new Color(0.95f, 0.45f, 0.65f);
            for (var y = 0; y < height; y++)
            {
                for (var x = 0; x < width; x++)
                {
                    var color = Color.Lerp(bottom, top, (float)y / (height - 1));
                    if ((x / 32 + y / 32) % 2 == 0)
                        color *= 0.88f;
                    color.a = 1f;
                    texture.SetPixel(x, y, color);
                }
            }
            texture.Apply();
            File.WriteAllBytes(KomariPaths.DummyImagePath, texture.EncodeToPNG());
            Object.DestroyImmediate(texture);

            AssetDatabase.ImportAsset(KomariPaths.DummyImagePath);
            var importer = (TextureImporter)AssetImporter.GetAtPath(KomariPaths.DummyImagePath);
            importer.textureType = TextureImporterType.Sprite;
            importer.spriteImportMode = SpriteImportMode.Single;
            importer.mipmapEnabled = true;
            importer.SaveAndReimport();

            return AssetDatabase.LoadAssetAtPath<Sprite>(KomariPaths.DummyImagePath);
        }

        static GameObject CreateUIObject(string name, Transform parent)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = LayerMask.NameToLayer("UI");
            go.transform.SetParent(parent, false);
            return go;
        }

        static Image CreateImage(string name, Transform parent, Sprite sprite, Color color)
        {
            var go = CreateUIObject(name, parent);
            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            image.color = color;
            // 背景はレイを受けない: ボタン以外の場所ではピンチが「ウィンドウを掴む」になる。
            image.raycastTarget = false;
            return image;
        }

        static TextMeshProUGUI CreateText(string name, Transform parent, string text, float size, TextAlignmentOptions alignment)
        {
            var go = CreateUIObject(name, parent);
            var label = go.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = size;
            label.alignment = alignment;
            label.color = Color.white;
            label.raycastTarget = false;
            return label;
        }

        static Button CreateButton(string name, Transform parent, Sprite sprite, string text, float fontSize,
            Color normal, Color highlighted, Color pressed)
        {
            var image = CreateImage(name, parent, sprite, Color.white);
            image.raycastTarget = true;

            var button = image.gameObject.AddComponent<Button>();
            button.targetGraphic = image;
            button.transition = Selectable.Transition.ColorTint;
            var colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = highlighted;
            colors.pressedColor = pressed;
            colors.selectedColor = normal;
            colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.4f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.05f;
            button.colors = colors;

            var navigation = button.navigation;
            navigation.mode = Navigation.Mode.None;
            button.navigation = navigation;

            var label = CreateText("Label", image.transform, text, fontSize, TextAlignmentOptions.Center);
            Stretch(label.rectTransform, 0f, 0f, 0f, 0f);
            label.fontStyle = FontStyles.Bold;
            return button;
        }

        /// <summary>親いっぱいに広げ、各辺からの余白を指定する。</summary>
        static void Stretch(RectTransform rect, float left, float right, float top, float bottom)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        /// <summary>親の右端・上下中央に固定サイズで置く。</summary>
        static void AnchorRight(RectTransform rect, float rightMargin, Vector2 size)
        {
            rect.anchorMin = new Vector2(1f, 0.5f);
            rect.anchorMax = new Vector2(1f, 0.5f);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.sizeDelta = size;
            rect.anchoredPosition = new Vector2(-rightMargin, 0f);
        }
    }
}
