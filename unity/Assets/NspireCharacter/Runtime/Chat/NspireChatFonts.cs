using System;
using System.IO;
using TMPro;
using UnityEngine;
using UnityEngine.TextCore.LowLevel;

namespace Nspire.Chat
{
    /// <summary>
    /// チャットの日本語フォント。端末 (OS) に入っている日本語フォントから TextMesh Pro のフォントをその場で作る。
    /// フォントファイルをプロジェクトに入れなくて済む。TMP の全体設定 (フォールバック) は変えない
    /// (アプリ側の日本語フォントの仕組みとぶつからないように、チャットの文字にだけ使う)。
    /// </summary>
    public static class NspireChatFonts
    {
        // 上にあるものほど優先。ファイル名にこの文字列を含むフォントを使う。
        static readonly string[] k_Candidates =
        {
            "NotoSansCJK",          // Android (PICO)
            "NotoSansJP",
            "ヒラギノ角ゴシック W5",  // macOS (エディター)
            "ヒラギノ角ゴシック W4",
            "ヒラギノ角ゴシック W3",
            "YuGothM",              // Windows (エディター)
            "meiryo",
            "DroidSansFallback",
        };

        /// <summary>文字の太さ (0 = フォントのまま)。細い字は離れて見ると灰色にかすむので少し太らせる。</summary>
        public static float faceDilate = 0.1f;

        /// <summary>文字のふちのくっきりさ (0 = フォントのまま)。上げると小さい字でも黒くはっきり見える。</summary>
        public static float sharpness = 0.6f;

        const string k_Probe = "相談するなんでものるよ！考え中";
        static TMP_FontAsset s_Font;
        static bool s_Tried;

        /// <summary>日本語が出せるフォント。見つからなければ null (TMP の既定のフォントのまま)。</summary>
        public static TMP_FontAsset Get()
        {
            if (s_Font) return s_Font;
            // エディターでは再生の終わりに作ったフォントが消えるので、消えていたら作り直す
            if (s_Tried && ReferenceEquals(s_Font, null)) return null;
            s_Font = null;
            s_Tried = true;

            string[] paths;
            try { paths = Font.GetPathsToOSFonts(); }
            catch (Exception e)
            {
                Debug.LogWarning("[NspireChat] OS のフォント一覧を取れませんでした: " + e.Message);
                return null;
            }

            foreach (var candidate in k_Candidates)
            foreach (var path in paths)
            {
                // macOS のファイル名は濁点が分かれた形 (NFD) なので、そろえてから比べる
                var file = Path.GetFileName(path).Normalize(System.Text.NormalizationForm.FormC);
                if (file.IndexOf(candidate.Normalize(System.Text.NormalizationForm.FormC), StringComparison.OrdinalIgnoreCase) < 0) continue;
                try
                {
                    var font = TMP_FontAsset.CreateFontAsset(path, 0, 72, 7, GlyphRenderMode.SDFAA, 2048, 2048);
                    if (!font) continue;
                    font.name = "NspireChat (" + Path.GetFileNameWithoutExtension(path) + ")";
                    font.hideFlags = HideFlags.DontSave;
                    font.isMultiAtlasTexturesEnabled = true;
                    if (!font.TryAddCharacters(k_Probe, out _))
                    {
                        UnityEngine.Object.DestroyImmediate(font);
                        continue;
                    }
                    // このマテリアルはここで作ったチャット専用のものなので、変えてもアプリ側の文字には影響しない
                    if (font.material && faceDilate != 0f)
                        font.material.SetFloat(ShaderUtilities.ID_FaceDilate, faceDilate);
                    if (font.material && sharpness != 0f)
                        font.material.SetFloat(ShaderUtilities.ID_Sharpness, sharpness);
                    s_Font = font;
                    Debug.Log("[NspireChat] 日本語フォント: " + path);
                    return s_Font;
                }
                catch (Exception e)
                {
                    Debug.LogWarning("[NspireChat] フォントを読めませんでした (" + path + "): " + e.Message);
                }
            }

            Debug.LogWarning("[NspireChat] 日本語フォントが見つかりません。NspireChatWindow.fontOverride に日本語の TMP フォントを入れてください。");
            return null;
        }
    }
}
