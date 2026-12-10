using KomariAR.Settings;
using UnityEditor;
using UnityEngine;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// シーンに ContextClient と ContextSettingsPage（ISettingsPage）を配置するビルダー。
    /// タブは SettingsMenu が開いたときに集めて並べる。
    /// </summary>
    public static class ContextSettingsBuilder
    {
        public static void Build(GameObject rig, Camera cam)
        {
            var font = ConsultFontUtility.EnsureNotoSansJpFontAsset();
            // 設定画面の枠と同じ角丸を使う(SettingsBuilder が先に作っている)。
            var rounded = SettingsBuilder.EnsureRoundedSprite();

            var settingsGo = new GameObject("Context Settings");
            var client = settingsGo.AddComponent<ContextClient>();
            var page = settingsGo.AddComponent<ContextSettingsPage>();

            var pageSo = new SerializedObject(page);
            pageSo.FindProperty("m_Client").objectReferenceValue = client;
            pageSo.FindProperty("m_Font").objectReferenceValue = font;
            pageSo.FindProperty("m_RoundedSprite").objectReferenceValue = rounded;
            pageSo.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
