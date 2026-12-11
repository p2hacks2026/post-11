using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Nspire.Chat
{
    /// <summary>
    /// チャットウィンドウで使う絵 (角丸の板・枠線・× ・マイク) を、画像ファイルを使わずにその場で作る。
    /// どれも白で作り、Image.color で色を付ける。
    /// </summary>
    public static class NspireChatGraphics
    {
        // 角丸の絵は、角の半径をこの大きさ (テクセル) で作り、Image.pixelsPerUnitMultiplier で実際の半径に縮める。
        const int k_R = 32;
        static readonly Dictionary<string, Sprite> s_Cache = new Dictionary<string, Sprite>();

        /// <summary>角丸の板 (塗り) を Image に設定する。radius はキャンバス上の半径。</summary>
        public static void SetRounded(Image image, float radius)
        {
            image.sprite = Rounded(0f);
            image.type = Image.Type.Sliced;
            image.pixelsPerUnitMultiplier = k_R / Mathf.Max(0.5f, radius);
        }

        /// <summary>角丸の枠線を Image に設定する。radius と thickness はキャンバス上の大きさ。</summary>
        public static void SetRoundedRing(Image image, float radius, float thickness)
        {
            var mult = k_R / Mathf.Max(0.5f, radius);
            image.sprite = Rounded(thickness * mult);
            image.type = Image.Type.Sliced;
            image.fillCenter = false;
            image.pixelsPerUnitMultiplier = mult;
        }

        /// <summary>上の 2 つの角だけ丸い板 (タイトルバー用)。</summary>
        public static void SetTopRounded(Image image, float radius)
        {
            image.sprite = TopRounded();
            image.type = Image.Type.Sliced;
            image.pixelsPerUnitMultiplier = k_R / Mathf.Max(0.5f, radius);
        }

        static Sprite Rounded(float ringTexels)
        {
            var key = "r" + Mathf.RoundToInt(ringTexels * 4f);
            if (s_Cache.TryGetValue(key, out var cached) && cached) return cached;

            var n = k_R * 2 + 4;
            var tex = NewTexture(n, n);
            var px = new Color32[n * n];
            var half = n * 0.5f;
            for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var d = RoundedBoxDistance(new Vector2(x + 0.5f - half, y + 0.5f - half), new Vector2(half, half), k_R);
                float a;
                if (ringTexels <= 0f) a = Mathf.Clamp01(0.5f - d);
                else a = Mathf.Clamp01(0.5f - d) * Mathf.Clamp01(d + ringTexels + 0.5f);
                px[y * n + x] = new Color32(255, 255, 255, (byte)(a * 255f));
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            var b = k_R + 1;
            var sprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(b, b, b, b));
            sprite.name = "NspireRounded_" + key;
            s_Cache[key] = sprite;
            return sprite;
        }

        static Sprite TopRounded()
        {
            const string key = "top";
            if (s_Cache.TryGetValue(key, out var cached) && cached) return cached;
            var n = k_R * 2 + 4;
            var tex = NewTexture(n, n);
            var px = new Color32[n * n];
            var half = n * 0.5f;
            for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                var p = new Vector2(x + 0.5f - half, y + 0.5f - half);
                // 下半分は角を丸めない (四角)
                var d = p.y < 0f ? Mathf.Max(Mathf.Abs(p.x) - half, Mathf.Abs(p.y) - half) : RoundedBoxDistance(p, new Vector2(half, half), k_R);
                px[y * n + x] = new Color32(255, 255, 255, (byte)(Mathf.Clamp01(0.5f - d) * 255f));
            }
            tex.SetPixels32(px);
            tex.Apply(false, true);
            var b = k_R + 1;
            var sprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f, 0, SpriteMeshType.FullRect, new Vector4(b, b, b, b));
            sprite.name = "NspireTopRounded";
            s_Cache[key] = sprite;
            return sprite;
        }

        /// <summary>× (閉じる) の絵。細い線。</summary>
        public static Sprite Cross()
        {
            return Icon("cross", 64, p =>
            {
                var a = Segment(p, new Vector2(10, 10), new Vector2(54, 54));
                var b = Segment(p, new Vector2(10, 54), new Vector2(54, 10));
                return Mathf.Min(a, b) - 2.2f;
            });
        }

        /// <summary>マイクの絵 (線画)。</summary>
        public static Sprite Mic()
        {
            return Icon("mic", 64, p =>
            {
                // 本体: たてのカプセルの輪郭
                var capsule = Mathf.Abs(Segment(p, new Vector2(32, 30), new Vector2(32, 46)) - 8.5f);
                // 下の受け: U の字 (半径 15 の円の下半分) と、上へ伸びる両端
                var c = new Vector2(32, 33);
                var v = p - c;
                float arc;
                if (v.y <= 0f) arc = Mathf.Abs(v.magnitude - 15f);
                else arc = Mathf.Min(Segment(p, new Vector2(17, 33), new Vector2(17, 38)), Segment(p, new Vector2(47, 33), new Vector2(47, 38)));
                var stem = Segment(p, new Vector2(32, 18), new Vector2(32, 9));
                return Mathf.Min(capsule, Mathf.Min(arc, stem)) - 1.9f;
            });
        }

        /// <summary>塗りの丸 (考え中の点・録音中の印)。</summary>
        public static Sprite Dot()
        {
            return Icon("dot", 32, p => (p - new Vector2(16, 16)).magnitude - 14f);
        }

        delegate float Sdf(Vector2 p);

        static Sprite Icon(string key, int n, Sdf sdf)
        {
            if (s_Cache.TryGetValue(key, out var cached) && cached) return cached;
            var tex = NewTexture(n, n);
            var px = new Color32[n * n];
            for (var y = 0; y < n; y++)
            for (var x = 0; x < n; x++)
            {
                // 4x4 のサブサンプルでなめらかにする
                var a = 0f;
                for (var sy = 0; sy < 4; sy++)
                for (var sx = 0; sx < 4; sx++)
                {
                    var d = sdf(new Vector2(x + (sx + 0.5f) / 4f, y + (sy + 0.5f) / 4f));
                    a += d <= 0f ? 1f : 0f;
                }
                px[y * n + x] = new Color32(255, 255, 255, (byte)(a / 16f * 255f));
            }
            tex.SetPixels32(px);
            tex.Apply(true, true);
            var sprite = Sprite.Create(tex, new Rect(0, 0, n, n), new Vector2(0.5f, 0.5f), 100f);
            sprite.name = "NspireIcon_" + key;
            s_Cache[key] = sprite;
            return sprite;
        }

        static Texture2D NewTexture(int w, int h)
        {
            var tex = new Texture2D(w, h, TextureFormat.RGBA32, false) { wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear, hideFlags = HideFlags.DontSave };
            return tex;
        }

        static float RoundedBoxDistance(Vector2 p, Vector2 halfSize, float r)
        {
            var q = new Vector2(Mathf.Abs(p.x) - (halfSize.x - r), Mathf.Abs(p.y) - (halfSize.y - r));
            var outside = new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude;
            return outside + Mathf.Min(Mathf.Max(q.x, q.y), 0f) - r;
        }

        static float Segment(Vector2 p, Vector2 a, Vector2 b)
        {
            var pa = p - a;
            var ba = b - a;
            var h = Mathf.Clamp01(Vector2.Dot(pa, ba) / Vector2.Dot(ba, ba));
            return (pa - ba * h).magnitude;
        }
    }
}
