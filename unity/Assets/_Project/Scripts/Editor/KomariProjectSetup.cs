using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.XR.Management;
using UnityEditor.XR.Management.Metadata;
using UnityEngine;
using UnityEngine.InputSystem;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.XR.Management;
#if KOMARI_PICO_SDK
using Unity.XR.PXR;
#endif

namespace KomariAR.EditorTools
{
    /// <summary>
    /// PICO 4 Ultra 向けのプロジェクト設定をまとめて適用する(何度実行しても同じ結果になる)。
    /// メニュー: KomariAR > Setup
    /// </summary>
    public static class KomariProjectSetup
    {
        const string k_PicoLoaderType = "Unity.XR.PXR.PXR_Loader";

        [MenuItem("KomariAR/Setup/1. Apply Project Settings (PICO 4 Ultra)", priority = 1)]
        public static void ApplyProjectSettings()
        {
            ApplyPlayerSettings();
            ApplyUrpSettings();
            ApplyXrSettings();
            PatchInputActionsForPico();
            AssetDatabase.SaveAssets();
            Debug.Log("[KomariAR] プロジェクト設定を適用しました。");
        }

        [MenuItem("KomariAR/Setup/3. Switch Build Target To Android", priority = 3)]
        public static void SwitchToAndroid()
        {
            if (EditorUserBuildSettings.activeBuildTarget == BuildTarget.Android)
            {
                Debug.Log("[KomariAR] すでに Android が選択されています。");
                return;
            }

            if (!BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android))
            {
                Debug.LogError("[KomariAR] Android Build Support が入っていません。Unity Hub の Installs > モジュールを加える から追加してください。");
                return;
            }

            EditorUserBuildSettings.SwitchActiveBuildTarget(BuildTargetGroup.Android, BuildTarget.Android);
        }

        static void ApplyPlayerSettings()
        {
            var android = NamedBuildTarget.Android;

            PlayerSettings.SetScriptingBackend(android, ScriptingImplementation.IL2CPP);
            PlayerSettings.Android.targetArchitectures = AndroidArchitecture.ARM64;
            PlayerSettings.Android.minSdkVersion = AndroidSdkVersions.AndroidApiLevel29;
            PlayerSettings.Android.applicationEntry = AndroidApplicationEntry.Activity;
            PlayerSettings.defaultInterfaceOrientation = UIOrientation.LandscapeLeft;
            PlayerSettings.SetUseDefaultGraphicsAPIs(BuildTarget.Android, false);
            PlayerSettings.SetGraphicsAPIs(BuildTarget.Android, new[] { GraphicsDeviceType.Vulkan });
            PlayerSettings.colorSpace = ColorSpace.Linear;
            PlayerSettings.runInBackground = true;
            PlayerSettings.Android.forceInternetPermission = true; // ブラウザウィンドウ(WebView)用
            PlayerSettings.allowUnsafeCode = true; // PICO SDK の検証ルールが要求する

            // テンプレート既定のパッケージ名のままなら置き換える。
            var id = PlayerSettings.GetApplicationIdentifier(android);
            if (string.IsNullOrEmpty(id) || id.Contains("template") || id.Contains("DefaultCompany"))
                PlayerSettings.SetApplicationIdentifier(android, KomariPaths.AndroidPackageName);

            // PICO SDK は Vulkan + Development Build の組み合わせを検証エラーにする。
            EditorUserBuildSettings.development = false;
        }

        static void ApplyUrpSettings()
        {
            // Android で使われる品質レベルの URP アセットを対象にする。
            var assets = new System.Collections.Generic.List<RenderPipelineAsset>();
            QualitySettings.GetAllRenderPipelineAssetsForPlatform("Android", ref assets);

            foreach (var urp in assets.OfType<UniversalRenderPipelineAsset>().Distinct())
            {
                // HDR のカラーバッファにはアルファが無く、パススルーが真っ黒になる。
                urp.supportsHDR = false;
                urp.msaaSampleCount = 4;
                urp.renderScale = 1f;
                EditorUtility.SetDirty(urp);
            }
        }

        static void ApplyXrSettings()
        {
#if KOMARI_PICO_SDK
            // XR Plug-in Management: Android で PICO ローダーを有効にする。
            if (!EditorBuildSettings.TryGetConfigObject(XRGeneralSettings.k_SettingsKey, out XRGeneralSettingsPerBuildTarget perTarget) || perTarget == null)
            {
                perTarget = ScriptableObject.CreateInstance<XRGeneralSettingsPerBuildTarget>();
                Directory.CreateDirectory("Assets/XR");
                AssetDatabase.CreateAsset(perTarget, "Assets/XR/XRGeneralSettingsPerBuildTarget.asset");
                EditorBuildSettings.AddConfigObject(XRGeneralSettings.k_SettingsKey, perTarget, true);
            }

            if (perTarget.ManagerSettingsForBuildTarget(BuildTargetGroup.Android) == null)
                perTarget.CreateDefaultManagerSettingsForBuildTarget(BuildTargetGroup.Android);

            var manager = perTarget.ManagerSettingsForBuildTarget(BuildTargetGroup.Android);
            var alreadyAssigned = manager.activeLoaders.Any(l => l != null && l.GetType().FullName == k_PicoLoaderType);
            if (!alreadyAssigned && !XRPackageMetadataStore.AssignLoader(manager, k_PicoLoaderType, BuildTargetGroup.Android))
                Debug.LogError("[KomariAR] PICO ローダーを有効にできませんでした。Project Settings > XR Plug-in Management > Android で PICO にチェックを入れてください。");

            var general = perTarget.SettingsForBuildTarget(BuildTargetGroup.Android);
            if (general != null)
            {
                general.InitManagerOnStart = true;
                EditorUtility.SetDirty(general);
            }
            EditorUtility.SetDirty(manager);
            EditorUtility.SetDirty(perTarget);

            ApplyPicoFeatureSettings();
#else
            Debug.LogWarning("[KomariAR] PICO Unity Integration SDK (com.unity.xr.picoxr) が見つかりません。Packages/manifest.json を確認してください。");
#endif
        }

#if KOMARI_PICO_SDK
        /// <summary>
        /// PICO 固有設定: ハンドトラッキング(手のみ)とパススルー。ビルド時に AndroidManifest へ反映される。
        /// PICO SDK は Library の無い初回起動などで設定ファイルを読めないと、初期値で上書きする。
        /// 初期値のままビルドするとコントローラ専用のアプリになるので、ビルド直前にも呼ぶ。
        /// </summary>
        /// <returns>設定がずれていて直したら true。</returns>
        public static bool ApplyPicoFeatureSettings()
        {
            var pico = PXR_ProjectSetting.GetProjectConfig();
            if (pico.handTracking && pico.handTrackingSupportType == HandTrackingSupport.HandsOnly && pico.videoSeeThrough)
                return false;

            pico.handTracking = true;
            pico.handTrackingSupportType = HandTrackingSupport.HandsOnly;
            pico.videoSeeThrough = true;
            EditorUtility.SetDirty(pico);
            return true;
        }
#endif

        /// <summary>
        /// XRI 標準の入力アクションは &lt;MetaAimHand&gt; と &lt;XRHandDevice&gt; にしかバインドされていない。
        /// PICO SDK の手はピンチとエイムを &lt;PicoAimHand&gt; で出すので、同じ形のバインディングを追加する。
        /// </summary>
        [MenuItem("KomariAR/Setup/Advanced/Patch XRI Input Actions For PICO Hands", priority = 50)]
        public static void PatchInputActionsForPico()
        {
            var guid = AssetDatabase.FindAssets(KomariPaths.InputActionsName + " t:InputActionAsset")
                .FirstOrDefault(g => Path.GetFileNameWithoutExtension(AssetDatabase.GUIDToAssetPath(g)) == KomariPaths.InputActionsName
                                     && AssetDatabase.GUIDToAssetPath(g).StartsWith("Assets/"));
            if (guid == null)
            {
                Debug.LogError("[KomariAR] 'XRI Default Input Actions' が見つかりません。XR Interaction Toolkit の Starter Assets サンプルをインポートしてください。");
                return;
            }

            var path = AssetDatabase.GUIDToAssetPath(guid);
            var asset = InputActionAsset.FromJson(File.ReadAllText(path));
            asset.name = KomariPaths.InputActionsName;

            var added = 0;
            foreach (var map in asset.actionMaps)
            {
                foreach (var action in map.actions)
                {
                    var metaPaths = action.bindings
                        .Select(b => b.path)
                        .Where(p => p != null && p.StartsWith("<MetaAimHand>") && !p.EndsWith("/aimFlags"))
                        .ToArray();

                    foreach (var metaPath in metaPaths)
                    {
                        var picoPath = metaPath.Replace("<MetaAimHand>", "<PicoAimHand>");
                        if (action.bindings.Any(b => b.path == picoPath))
                            continue;
                        action.AddBinding(picoPath);
                        added++;
                    }
                }
            }

            if (added > 0)
            {
                File.WriteAllText(path, asset.ToJson());
                AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceUpdate);
            }

            Object.DestroyImmediate(asset);
            Debug.Log($"[KomariAR] XRI 入力アクションに PICO の手用バインディングを {added} 件追加しました({path})。");
        }
    }
}
