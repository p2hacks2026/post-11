using System.IO;
using System.Linq;
using UnityEditor;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace KomariAR.EditorTools
{
    /// <summary>メニュー: KomariAR > Build > Build APK</summary>
    public static class KomariBuild
    {
        [MenuItem("KomariAR/Build/Build APK", priority = 100)]
        public static void BuildApkMenu() => BuildApk();

        /// <returns>ビルドに成功したら true。</returns>
        public static bool BuildApk()
        {
            if (EditorUserBuildSettings.activeBuildTarget != BuildTarget.Android)
            {
                Debug.LogError("[KomariAR] 先に KomariAR > Setup > 3. Switch Build Target To Android を実行してください。");
                return false;
            }

            var scenes = EditorBuildSettings.scenes.Where(s => s.enabled).Select(s => s.path).ToArray();
            if (scenes.Length == 0)
            {
                Debug.LogError("[KomariAR] ビルド対象のシーンがありません。KomariAR > Setup > 2 を実行してください。");
                return false;
            }

#if KOMARI_PICO_SDK
            if (KomariProjectSetup.ApplyPicoFeatureSettings())
            {
                AssetDatabase.SaveAssets();
                Debug.LogWarning("[KomariAR] PICO の設定(ハンドトラッキング・パススルー)が初期値に戻っていたので直してからビルドします。");
            }
#endif

            Directory.CreateDirectory(Path.GetDirectoryName(KomariPaths.ApkOutputPath));
            var report = BuildPipeline.BuildPlayer(new BuildPlayerOptions
            {
                scenes = scenes,
                locationPathName = KomariPaths.ApkOutputPath,
                target = BuildTarget.Android,
                targetGroup = BuildTargetGroup.Android,
                options = BuildOptions.None,
            });

            if (report.summary.result == BuildResult.Succeeded)
                Debug.Log($"[KomariAR] ビルド成功: {Path.GetFullPath(KomariPaths.ApkOutputPath)}");
            else
                Debug.LogError($"[KomariAR] ビルド失敗: {report.summary.result}(エラー {report.summary.totalErrors} 件)");

            return report.summary.result == BuildResult.Succeeded;
        }
    }
}
