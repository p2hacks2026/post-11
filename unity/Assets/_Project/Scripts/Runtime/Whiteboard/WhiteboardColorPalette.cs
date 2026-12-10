using UnityEngine;

namespace KomariAR.Whiteboard
{
    /// <summary>
    /// ホワイトボードで使う 5 色のペン定義。
    /// </summary>
    public enum WhiteboardPenColor
    {
        Black = 0,
        Red = 1,
        Blue = 2,
        Green = 3,
        Orange = 4,
    }

    /// <summary>
    /// 5 色のペンの色値と表示名・アセット名を提供する。
    /// </summary>
    public static class WhiteboardColorPalette
    {
        public const int ColorCount = 5;

        static readonly Color[] s_Colors =
        {
            new Color(0.10f, 0.10f, 0.12f, 1f), // 黒
            new Color(0.86f, 0.16f, 0.16f, 1f), // 赤
            new Color(0.14f, 0.42f, 0.88f, 1f), // 青
            new Color(0.13f, 0.62f, 0.28f, 1f), // 緑
            new Color(0.95f, 0.48f, 0.08f, 1f), // オレンジ
        };

        static readonly string[] s_AssetKeys =
        {
            "Black",
            "Red",
            "Blue",
            "Green",
            "Orange",
        };

        static readonly string[] s_DisplayNames =
        {
            "黒",
            "赤",
            "青",
            "緑",
            "オレンジ",
        };

        public static Color GetColor(WhiteboardPenColor color)
        {
            var index = ClampIndex(color);
            return s_Colors[index];
        }

        public static string GetAssetKey(WhiteboardPenColor color)
        {
            var index = ClampIndex(color);
            return s_AssetKeys[index];
        }

        public static string GetDisplayName(WhiteboardPenColor color)
        {
            var index = ClampIndex(color);
            return s_DisplayNames[index];
        }

        static int ClampIndex(WhiteboardPenColor color)
        {
            var index = (int)color;
            if (index < 0 || index >= ColorCount)
                return 0;
            return index;
        }
    }
}
