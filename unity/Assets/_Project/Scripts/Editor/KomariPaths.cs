namespace KomariAR.EditorTools
{
    static class KomariPaths
    {
        public const string Root = "Assets/_Project";
        public const string ScenePath = Root + "/Scenes/WindowPrototype.unity";
        public const string WindowPrefabPath = Root + "/Prefabs/FloatingWindow.prefab";
        public const string BrowserPrefabPath = Root + "/Prefabs/BrowserWindow.prefab";
        public const string DummyImagePath = Root + "/Textures/DummyImage.png";

        // Mac の画面を映すウィンドウと操作パネル
        public const string MacDisplayPrefabPath = Root + "/Prefabs/MacDisplayWindow.prefab";
        public const string MacPanelPrefabPath = Root + "/Prefabs/MacLinkPanel.prefab";
        public const string MonitorMenuPrefabPath = Root + "/Prefabs/MonitorMenu.prefab";
        public const string ConsultWindowPrefabPath = Root + "/Prefabs/ConsultWindow.prefab";
        public const string ConsultFontSourcePath = Root + "/Fonts/NotoSansJP/NotoSansJP[wght].ttf";
        public const string ConsultTmpFontPath = Root + "/Fonts/NotoSansJP/NotoSansJP-Dynamic.asset";
        public const string MacDisplayMaterialPath = Root + "/Materials/MacDisplay.mat";

        // 相談を見せるキャラクター（穴から出てくる）
        public const string NspireHatchPrefabPath = "Assets/NspireCharacter/Prefabs/NspireHatch.prefab";

        // 背景(360 度の HDR パノラマ)。画像を差し替えるときは SkyboxTexturePath を変える。
        public const string SkyboxTexturePath = Root + "/Textures/Skybox/meadow_2_8k.hdr";
        public const string SkyboxMaterialPath = Root + "/Materials/Skybox.mat";

        // 手の見た目(SagyoHands)。アバター風にするなら "Assets/SagyoHands/Avatar/Prefabs/AvatarHands.prefab"。
        public const string HandsVisualPrefabPath = "Assets/SagyoHands/Ghost/Prefabs/GhostHands.prefab";

        public const string HandsRigPrefabName = "XR Origin Hands (XR Rig)";
        public const string SimulatorPrefabName = "XR Interaction Simulator";
        public const string InputActionsName = "XRI Default Input Actions";

        public const string TmpEssentialsPackage = "Packages/com.unity.ugui/Package Resources/TMP Essential Resources.unitypackage";
        public const string TmpEssentialsFolder = "Assets/TextMesh Pro";

        public const string AndroidPackageName = "com.komariar.windowprototype";
        public const string ApkOutputPath = "Builds/KomariAR-WindowPrototype.apk";
    }
}
