using System;
using System.IO;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// Noto Sans JP の TTF から TextMesh Pro 動的フォントアセットを生成・検証する。
    /// Android 実機ビルドで日本語グリフが動的生成されるよう sourceFontFile と includeFontData を維持する。
    /// </summary>
    public static class ConsultFontUtility
    {
        const int k_SamplingPointSize = 48;
        const int k_AtlasPadding = 6;
        const int k_AtlasSize = 1024;

        public static TMP_FontAsset EnsureNotoSansJpFontAsset()
        {
            var sourceFont = LoadAndConfigureSourceFont();
            if (sourceFont == null)
            {
                Debug.LogError($"[KomariAR] 日本語フォントが見つかりません: {KomariPaths.ConsultFontSourcePath}");
                return null;
            }

            var existing = AssetDatabase.LoadAssetAtPath<TMP_FontAsset>(KomariPaths.ConsultTmpFontPath);
            if (existing != null)
            {
                EnsureDynamicSettings(existing, sourceFont);
                return existing;
            }

            var fontAsset = TMP_FontAsset.CreateFontAsset(
                sourceFont,
                k_SamplingPointSize,
                k_AtlasPadding,
                GlyphRenderMode.SDFAA,
                k_AtlasSize,
                k_AtlasSize,
                AtlasPopulationMode.Dynamic,
                true);

            if (fontAsset == null)
                throw new InvalidOperationException($"TMP_FontAsset.CreateFontAsset returned null for {KomariPaths.ConsultFontSourcePath}");

            fontAsset.name = "NotoSansJP-Dynamic";
            EnsureDynamicSettings(fontAsset, sourceFont);

            EnsureFolder(Path.GetDirectoryName(KomariPaths.ConsultTmpFontPath));
            AssetDatabase.CreateAsset(fontAsset, KomariPaths.ConsultTmpFontPath);
            AttachSubAssets(fontAsset);

            EditorUtility.SetDirty(fontAsset);
            AssetDatabase.SaveAssets();
            return fontAsset;
        }

        static Font LoadAndConfigureSourceFont()
        {
            var importer = AssetImporter.GetAtPath(KomariPaths.ConsultFontSourcePath) as TrueTypeFontImporter;
            if (importer == null)
            {
                AssetDatabase.ImportAsset(KomariPaths.ConsultFontSourcePath, ImportAssetOptions.ForceSynchronousImport);
                importer = AssetImporter.GetAtPath(KomariPaths.ConsultFontSourcePath) as TrueTypeFontImporter;
            }

            if (importer != null && !importer.includeFontData)
            {
                importer.includeFontData = true;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Font>(KomariPaths.ConsultFontSourcePath);
        }

        static void EnsureDynamicSettings(TMP_FontAsset fontAsset, Font sourceFont)
        {
            var dirty = false;
            if (fontAsset.sourceFontFile != sourceFont)
            {
                var serializedFont = new SerializedObject(fontAsset);
                var sourceProp = serializedFont.FindProperty("m_SourceFontFile");
                if (sourceProp != null)
                {
                    sourceProp.objectReferenceValue = sourceFont;
                    serializedFont.ApplyModifiedPropertiesWithoutUndo();
                    dirty = true;
                }
            }

            if (fontAsset.atlasPopulationMode != AtlasPopulationMode.Dynamic)
            {
                fontAsset.atlasPopulationMode = AtlasPopulationMode.Dynamic;
                dirty = true;
            }

            if (!fontAsset.isMultiAtlasTexturesEnabled)
            {
                fontAsset.isMultiAtlasTexturesEnabled = true;
                dirty = true;
            }

            if (dirty)
                EditorUtility.SetDirty(fontAsset);
        }

        static void AttachSubAssets(TMP_FontAsset fontAsset)
        {
            if (fontAsset.atlasTextures != null)
            {
                for (var i = 0; i < fontAsset.atlasTextures.Length; i++)
                {
                    var atlas = fontAsset.atlasTextures[i];
                    if (atlas != null && !AssetDatabase.Contains(atlas))
                    {
                        atlas.name = $"NotoSansJP-Atlas-{i}";
                        AssetDatabase.AddObjectToAsset(atlas, fontAsset);
                    }
                }
            }

            if (fontAsset.material != null && !AssetDatabase.Contains(fontAsset.material))
            {
                fontAsset.material.name = "NotoSansJP-Material";
                AssetDatabase.AddObjectToAsset(fontAsset.material, fontAsset);
            }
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
