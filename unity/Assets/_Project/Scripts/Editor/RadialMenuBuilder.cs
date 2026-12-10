using System;
using System.IO;
using KomariAR.RadialMenu;
using TMPro;
using UnityEditor;
using UnityEngine;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// 左手の親指と薬指で出す丸いメニュー（Issue #49）をシーンに組み立てる。
    /// 扇・円・アイコンはここでコードから Texture2D に描き、Assets/_Project/Generated/RadialMenu/ にアセットとして保存する。
    /// 見た目は World Space の uGUI（RawImage と TextMeshPro）。Raycaster を付けないので光線には当たらない。
    /// </summary>
    public static class RadialMenuBuilder
    {
        const string k_GeneratedFolder = "Assets/_Project/Generated/RadialMenu";
        const string k_DiscTexturePath = k_GeneratedFolder + "/RadialDisc.asset";
        const string k_SectorTexturePath = k_GeneratedFolder + "/RadialSector.asset";
        const string k_IconTexturePathFormat = k_GeneratedFolder + "/RadialIcon_{0}.asset";

        // Canvas は 560 px 四方を 0.0005 m/px で置き、直径 28 cm にする。
        const float k_CanvasSizePx = 560f;
        const float k_CanvasMetersPerPixel = 0.0005f;

        // 扇の内側と外側の半径（Canvas の半径 = 1）。中心の円は扇の内側より少し小さくする。
        const float k_SectorInnerRadius = 0.25f;
        const float k_SectorOuterRadius = 0.97f;
        // 扇どうしのすき間 [テクスチャの px]。
        const float k_SectorGapPx = 5f;
        const float k_CenterDiscDiameterPx = 112f;
        const float k_CursorDiameterPx = 20f;

        const int k_DiscTextureSize = 256;
        const int k_SectorTextureSize = 512;
        const int k_IconTextureSize = 128;

        // アイコンと文字を置く半径 [px] と、それぞれの縦のずれ [px]。
        const float k_ContentRadiusPx = 168f;
        const float k_IconSizePx = 64f;
        const float k_IconOffsetYPx = 20f;
        const float k_LabelOffsetYPx = -32f;
        const float k_LabelFontSize = 24f;
        const float k_SubLabelFontSize = 16f;
        const float k_SubLabelOffsetYPx = k_LabelOffsetYPx - 24f;

        static readonly Color k_BackgroundColor = new Color(0.06f, 0.07f, 0.10f, 0.62f);
        static readonly Color k_CenterColor = new Color(1f, 1f, 1f, 0.10f);
        static readonly Color k_CursorColor = new Color(1f, 0.86f, 0.55f, 0.95f);
        static readonly Color k_IconColor = new Color(1f, 1f, 1f, 0.92f);
        static readonly Color k_SubLabelColor = new Color(1f, 1f, 1f, 0.5f);

        // 上から時計回り（RadialMenuController.Item と同じ順）。アイコンが無い扇は null。
        static readonly string[] k_Labels = { "ブラウザ", "相談", null, "キャラクター", "ホワイトボード" };
        static readonly string[] k_IconNames = { "Browser", "Consult", null, "Character", "Whiteboard" };
        static readonly Func<Vector2, float>[] k_IconShapes =
        {
            BrowserIcon, ConsultIcon, null, CharacterIcon, WhiteboardIcon,
        };
        const int k_CharacterIndex = (int)RadialMenuController.Item.Character;

        public static void Build(GameObject rig, Camera cam)
        {
            EnsureFolder(k_GeneratedFolder);
            var discTexture = SaveTexture(DrawTexture(k_DiscTextureSize, p => Fill(p.magnitude - 1f, 2f / k_DiscTextureSize)), k_DiscTexturePath);
            var sectorTexture = SaveTexture(DrawTexture(k_SectorTextureSize, SectorShape), k_SectorTexturePath);
            var font = ConsultFontUtility.EnsureNotoSansJpFontAsset();

            var root = new GameObject("Radial Menu");
            var controller = root.AddComponent<RadialMenuController>();

            var audio = root.AddComponent<AudioSource>();
            audio.playOnAwake = false;
            audio.spatialBlend = 0f;
            audio.volume = 0.6f;

            var visual = new GameObject("Visual", typeof(RectTransform));
            visual.transform.SetParent(root.transform, false);
            var canvas = visual.AddComponent<Canvas>();
            canvas.renderMode = RenderMode.WorldSpace;
            canvas.worldCamera = cam;
            visual.AddComponent<CanvasScaler>().dynamicPixelsPerUnit = 4f;
            var canvasRect = (RectTransform)visual.transform;
            canvasRect.sizeDelta = new Vector2(k_CanvasSizePx, k_CanvasSizePx);
            canvasRect.localScale = Vector3.one * k_CanvasMetersPerPixel;
            canvasRect.localPosition = Vector3.zero;

            CreateImage("Background", canvasRect, discTexture, k_CanvasSizePx, k_BackgroundColor);

            var sectors = new RawImage[RadialMenuController.SectorCount];
            var contents = new RectTransform[RadialMenuController.SectorCount];
            var labels = new TMP_Text[RadialMenuController.SectorCount];
            for (var i = 0; i < RadialMenuController.SectorCount; i++)
            {
                var clockwiseDegrees = i * RadialMenuController.SectorAngleDegrees;
                // テクスチャの扇は上向き。uGUI の Z 回転は正で反時計回りなので、時計回りの角度は負にする。
                sectors[i] = CreateImage($"Sector{i}", canvasRect, sectorTexture, k_CanvasSizePx, Color.white);
                sectors[i].rectTransform.localEulerAngles = new Vector3(0f, 0f, -clockwiseDegrees);

                var radians = clockwiseDegrees * Mathf.Deg2Rad;
                var content = new GameObject($"Content{i}", typeof(RectTransform)).GetComponent<RectTransform>();
                content.SetParent(canvasRect, false);
                content.sizeDelta = Vector2.zero;
                content.anchoredPosition = new Vector2(Mathf.Sin(radians), Mathf.Cos(radians)) * k_ContentRadiusPx;
                contents[i] = content;

                if (k_IconShapes[i] != null)
                {
                    var iconPath = string.Format(k_IconTexturePathFormat, k_IconNames[i]);
                    var iconTexture = SaveTexture(DrawTexture(k_IconTextureSize, k_IconShapes[i]), iconPath);
                    var icon = CreateImage("Icon", content, iconTexture, k_IconSizePx, k_IconColor);
                    icon.rectTransform.anchoredPosition = new Vector2(0f, k_IconOffsetYPx);
                }

                if (k_Labels[i] != null)
                    labels[i] = CreateLabel("Label", content, k_Labels[i], k_LabelFontSize, k_LabelOffsetYPx, font);
            }

            // キャラクターは後で作るので「準備中」と小さく出す。
            CreateLabel("SubLabel", contents[k_CharacterIndex], "準備中", k_SubLabelFontSize, k_SubLabelOffsetYPx, font)
                .color = k_SubLabelColor;

            CreateImage("Center", canvasRect, discTexture, k_CenterDiscDiameterPx, k_CenterColor);
            var cursor = CreateImage("Cursor", canvasRect, discTexture, k_CursorDiameterPx, k_CursorColor);

            var so = new SerializedObject(controller);
            so.FindProperty("m_Visual").objectReferenceValue = visual;
            SetArray(so.FindProperty("m_Sectors"), sectors);
            SetArray(so.FindProperty("m_SectorContents"), contents);
            SetArray(so.FindProperty("m_Labels"), labels);
            so.FindProperty("m_Cursor").objectReferenceValue = cursor.rectTransform;
            so.FindProperty("m_AudioSource").objectReferenceValue = audio;
            so.FindProperty("m_Spawner").objectReferenceValue = UnityEngine.Object.FindFirstObjectByType<WindowSpawner>(FindObjectsInactive.Include);
            so.FindProperty("m_LeftInteractor").objectReferenceValue = FindLeftHandInteractor(rig);
            so.ApplyModifiedPropertiesWithoutUndo();

            // 出していない間は見た目を隠す（実行時は Awake でも隠す）。
            visual.SetActive(false);
            AssetDatabase.SaveAssets();
        }

        static NearFarInteractor FindLeftHandInteractor(GameObject rig)
        {
            if (rig != null)
            {
                foreach (var interactor in rig.GetComponentsInChildren<NearFarInteractor>(true))
                {
                    if (interactor.handedness == InteractorHandedness.Left && IsUnderHand(interactor.transform, rig.transform))
                        return interactor;
                }
            }

            Debug.LogWarning("[KomariAR] RadialMenuBuilder: 左手の NearFarInteractor が見つからないため、メニュー中の無効化をしません。");
            return null;
        }

        /// <summary>親に「Hand」を含み「Controller」を含まない（コントローラー用でない）か。FistGrabBuilder と同じ見分け方。</summary>
        static bool IsUnderHand(Transform target, Transform rigRoot)
        {
            for (var current = target.parent; current != null && current != rigRoot; current = current.parent)
            {
                if (current.name.IndexOf("Controller", StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
                if (current.name.IndexOf("Hand", StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
            }
            return false;
        }

        static void SetArray(SerializedProperty property, UnityEngine.Object[] values)
        {
            property.arraySize = values.Length;
            for (var i = 0; i < values.Length; i++)
                property.GetArrayElementAtIndex(i).objectReferenceValue = values[i];
        }

        static RawImage CreateImage(string name, RectTransform parent, Texture texture, float sizePx, Color color)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var image = go.AddComponent<RawImage>();
            image.texture = texture;
            image.color = color;
            image.raycastTarget = false;
            image.rectTransform.sizeDelta = new Vector2(sizePx, sizePx);
            return image;
        }

        static TextMeshProUGUI CreateLabel(string name, RectTransform parent, string text, float fontSize, float offsetY, TMP_FontAsset font)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.transform.SetParent(parent, false);
            var label = go.AddComponent<TextMeshProUGUI>();
            if (font != null)
                label.font = font;
            label.text = text;
            label.fontSize = fontSize;
            label.alignment = TextAlignmentOptions.Center;
            label.textWrappingMode = TextWrappingModes.NoWrap;
            label.raycastTarget = false;
            label.rectTransform.sizeDelta = new Vector2(200f, 32f);
            label.rectTransform.anchoredPosition = new Vector2(0f, offsetY);
            return label;
        }

        // ---- テクスチャ（白で形を描き、色は RawImage.color で付ける） ----

        /// <summary>
        /// 中心が原点・半径 1 の座標で形の覆う割合（0〜1）を返す関数から、白いテクスチャを描く。
        /// </summary>
        static Texture2D DrawTexture(int size, Func<Vector2, float> coverage)
        {
            var texture = new Texture2D(size, size, TextureFormat.RGBA32, true);
            var pixels = new Color32[size * size];
            for (var y = 0; y < size; y++)
            {
                for (var x = 0; x < size; x++)
                {
                    var p = new Vector2((x + 0.5f) / size * 2f - 1f, (y + 0.5f) / size * 2f - 1f);
                    var alpha = (byte)Mathf.RoundToInt(Mathf.Clamp01(coverage(p)) * 255f);
                    pixels[y * size + x] = new Color32(255, 255, 255, alpha);
                }
            }
            texture.SetPixels32(pixels);
            texture.wrapMode = TextureWrapMode.Clamp;
            texture.filterMode = FilterMode.Bilinear;
            texture.Apply(true);
            return texture;
        }

        /// <summary>同じ場所にあれば中身だけ差し替えて参照（GUID）を保つ。</summary>
        static Texture2D SaveTexture(Texture2D texture, string path)
        {
            var existing = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            if (existing == null)
            {
                AssetDatabase.CreateAsset(texture, path);
                return texture;
            }

            EditorUtility.CopySerialized(texture, existing);
            EditorUtility.SetDirty(existing);
            UnityEngine.Object.DestroyImmediate(texture);
            return existing;
        }

        /// <summary>符号付き距離（内側が負）から、境界をなめらかにした覆う割合にする。</summary>
        static float Fill(float signedDistance, float pixelSize)
        {
            return Mathf.Clamp01(0.5f - signedDistance / pixelSize);
        }

        /// <summary>線の中心からの距離から、太さ halfWidth の線の覆う割合にする。</summary>
        static float Stroke(float distance, float halfWidth, float pixelSize)
        {
            return Fill(distance - halfWidth, pixelSize);
        }

        /// <summary>真上を向いた 72° の扇（内側と外側の半径の間、両側にすき間）。</summary>
        static float SectorShape(Vector2 p)
        {
            var pixel = 2f / k_SectorTextureSize;
            var r = p.magnitude;
            var halfAngle = RadialMenuController.SectorAngleDegrees * 0.5f * Mathf.Deg2Rad;
            var angleFromUp = Mathf.Abs(Mathf.Atan2(p.x, p.y));
            // 扇の辺（中心から伸びる線）までの垂直距離。すき間の半分だけ内側へ寄せる。
            var sideDistance = angleFromUp >= halfAngle ? -r : r * Mathf.Sin(halfAngle - angleFromUp);
            var inside = Mathf.Min(Mathf.Min(r - k_SectorInnerRadius, k_SectorOuterRadius - r), sideDistance - k_SectorGapPx * 0.5f * pixel);
            return Fill(-inside, pixel);
        }

        // ---- アイコン（線で描く簡単な形） ----

        const float k_IconLineHalfWidth = 0.065f;
        const float k_IconPixel = 2f / k_IconTextureSize;

        static float Line(Vector2 p, Vector2 a, Vector2 b)
        {
            var ab = b - a;
            var t = Mathf.Clamp01(Vector2.Dot(p - a, ab) / ab.sqrMagnitude);
            return Stroke(Vector2.Distance(p, a + ab * t), k_IconLineHalfWidth, k_IconPixel);
        }

        static float RectOutline(Vector2 p, Vector2 min, Vector2 max)
        {
            var center = (min + max) * 0.5f;
            var half = (max - min) * 0.5f;
            var q = new Vector2(Mathf.Abs(p.x - center.x) - half.x, Mathf.Abs(p.y - center.y) - half.y);
            var outside = new Vector2(Mathf.Max(q.x, 0f), Mathf.Max(q.y, 0f)).magnitude;
            var signedDistance = outside + Mathf.Min(Mathf.Max(q.x, q.y), 0f);
            return Stroke(Mathf.Abs(signedDistance), k_IconLineHalfWidth, k_IconPixel);
        }

        static float Ring(Vector2 p, Vector2 center, float radius)
        {
            return Stroke(Mathf.Abs(Vector2.Distance(p, center) - radius), k_IconLineHalfWidth, k_IconPixel);
        }

        static float Dot(Vector2 p, Vector2 center, float radius)
        {
            return Fill(Vector2.Distance(p, center) - radius, k_IconPixel);
        }

        /// <summary>窓の枠と上の帯。</summary>
        static float BrowserIcon(Vector2 p)
        {
            var frame = RectOutline(p, new Vector2(-0.75f, -0.6f), new Vector2(0.75f, 0.6f));
            var bar = Line(p, new Vector2(-0.75f, 0.28f), new Vector2(0.75f, 0.28f));
            var buttons = Mathf.Max(Dot(p, new Vector2(-0.52f, 0.45f), 0.07f), Dot(p, new Vector2(-0.3f, 0.45f), 0.07f));
            return Mathf.Max(Mathf.Max(frame, bar), buttons);
        }

        /// <summary>吹き出しと 3 つの点。</summary>
        static float ConsultIcon(Vector2 p)
        {
            var center = new Vector2(0f, 0.12f);
            var radii = new Vector2(0.78f, 0.56f);
            var scaled = new Vector2((p.x - center.x) / radii.x, (p.y - center.y) / radii.y);
            var bubble = Stroke(Mathf.Abs(scaled.magnitude - 1f) * Mathf.Min(radii.x, radii.y), k_IconLineHalfWidth, k_IconPixel);
            var tail = Mathf.Max(
                Line(p, new Vector2(-0.4f, -0.36f), new Vector2(-0.58f, -0.82f)),
                Line(p, new Vector2(-0.58f, -0.82f), new Vector2(-0.05f, -0.44f)));
            var dots = Mathf.Max(Mathf.Max(
                Dot(p, new Vector2(-0.32f, 0.12f), 0.09f),
                Dot(p, new Vector2(0f, 0.12f), 0.09f)),
                Dot(p, new Vector2(0.32f, 0.12f), 0.09f));
            return Mathf.Max(Mathf.Max(bubble, tail), dots);
        }

        /// <summary>頭と肩。</summary>
        static float CharacterIcon(Vector2 p)
        {
            var head = Ring(p, new Vector2(0f, 0.36f), 0.3f);
            var shoulderCenter = new Vector2(0f, -0.8f);
            var shoulders = p.y >= shoulderCenter.y ? Ring(p, shoulderCenter, 0.62f) : 0f;
            return Mathf.Max(head, shoulders);
        }

        /// <summary>板と、板に書いた波線。</summary>
        static float WhiteboardIcon(Vector2 p)
        {
            var board = RectOutline(p, new Vector2(-0.8f, -0.52f), new Vector2(0.8f, 0.62f));
            var leg = Mathf.Max(
                Line(p, new Vector2(-0.4f, -0.52f), new Vector2(-0.55f, -0.88f)),
                Line(p, new Vector2(0.4f, -0.52f), new Vector2(0.55f, -0.88f)));
            var wave = Mathf.Max(Mathf.Max(
                Line(p, new Vector2(-0.5f, -0.1f), new Vector2(-0.2f, 0.28f)),
                Line(p, new Vector2(-0.2f, 0.28f), new Vector2(0.12f, -0.12f))),
                Line(p, new Vector2(0.12f, -0.12f), new Vector2(0.48f, 0.26f)));
            return Mathf.Max(Mathf.Max(board, leg), wave);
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
