using System.IO;
using KomariAR.Settings;
using KomariAR.WristMenu;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.Rendering;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// 手首の鍵マーク（ランドルト環＋半透明の歯車）と視線の印（目のマーク）で設定画面を開閉する仕組みをシーンに組み立てる。
    /// 実行時に Shader.Find を使わないよう、URP Unlit 半透明マテリアルとアイコン PNG テクスチャを
    /// Assets/_Project/Generated/WristMenu/ にアセットとして生成してコンポーネントへ割り当てる。
    /// </summary>
    public static class WristMenuBuilder
    {
        const string k_GeneratedFolder = "Assets/_Project/Generated/WristMenu";
        const string k_RingMaterialPath = k_GeneratedFolder + "/WristKeyRing.mat";
        const string k_ProgressMaterialPath = k_GeneratedFolder + "/WristProgressArc.mat";
        const string k_GearTexturePath = k_GeneratedFolder + "/WristGearIcon.png";
        const string k_GearMaterialPath = k_GeneratedFolder + "/WristGearIcon.mat";
        const string k_ReticleTexturePath = k_GeneratedFolder + "/GazeReticleEye.png";
        const string k_ReticleMaterialPath = k_GeneratedFolder + "/GazeReticle.mat";
        const string k_UnlitShaderName = "Universal Render Pipeline/Unlit";

        // PICO 4 Ultra で輪郭が滑らかに見えるよう 256 px の SDF アンチエイリアス PNG を生成する。
        const int k_IconTextureSize = 256;
        const float k_AaHalfPixels = 1.25f;

        // 歯車アイコンの形状定数（正規化座標 [-1, 1] 基準）
        const int k_GearToothCount = 8;
        const float k_GearRootRadius = 0.68f;
        const float k_GearHoleRadius = 0.30f;
        const float k_GearToothHalfWidthRoot = 0.145f;
        const float k_GearToothHalfWidthTip = 0.105f;
        const float k_GearToothCornerRadius = 0.030f;
        const float k_GearRootFillet = 0.035f;

        // 目アイコンの形状定数（正規化座標 [-1, 1] 基準）
        const float k_EyeHalfHeight = 0.54f;
        const float k_EyeCornerSmooth = 0.045f;
        const float k_EyeOutlineWidth = 0.12f;
        const float k_EyePupilRadius = 0.31f;
        const float k_EyeScleraAlpha = 0.78f;

        // 進捗円弧は鍵の輪の面から 0.4 mm 手前（頭側 = ローカル -Z）へ置き、Z ファイティングを防ぐ。
        const float k_ProgressLocalZ = -0.0004f;

        /// <summary>
        /// 現在のシーンに Wrist Menu 一式を構築する。
        /// 頭（カメラ）は cam.transform、XR Hands の基準空間は rig 内の XROrigin から取得する。
        /// </summary>
        public static void Build(GameObject rig, Camera cam)
        {
            var gearTexture = EnsureIconTexture(k_GearTexturePath, SampleGearPixel);
            var eyeTexture = EnsureIconTexture(k_ReticleTexturePath, SampleEyePixel);

            var gearMaterial = EnsureTransparentUnlitMaterial(
                k_GearMaterialPath,
                (int)RenderQueue.Transparent,
                gearTexture);
            var ringMaterial = EnsureTransparentUnlitMaterial(
                k_RingMaterialPath,
                (int)RenderQueue.Transparent + 1);
            var progressMaterial = EnsureTransparentUnlitMaterial(
                k_ProgressMaterialPath,
                (int)RenderQueue.Transparent + 2);
            var reticleMaterial = EnsureTransparentUnlitMaterial(
                k_ReticleMaterialPath,
                (int)RenderQueue.Transparent + 3,
                eyeTexture);

            var root = new GameObject("Wrist Menu");

            // 1. 鍵の輪（C の字のランドルト環）＋内側の半透明歯車＋外周の進捗円弧
            var ringGo = new GameObject("WristKeyRing");
            ringGo.transform.SetParent(root.transform, false);
            var ringFilter = ringGo.AddComponent<MeshFilter>();
            var ringRenderer = ConfigureRenderer(ringGo.AddComponent<MeshRenderer>(), ringMaterial);

            var gearGo = new GameObject("GearIcon");
            gearGo.transform.SetParent(ringGo.transform, false);
            gearGo.transform.localPosition = Vector3.zero;
            var gearFilter = gearGo.AddComponent<MeshFilter>();
            var gearRenderer = ConfigureRenderer(gearGo.AddComponent<MeshRenderer>(), gearMaterial);

            var progressGo = new GameObject("ProgressArc");
            progressGo.transform.SetParent(ringGo.transform, false);
            progressGo.transform.localPosition = new Vector3(0f, 0f, k_ProgressLocalZ);
            var progressFilter = progressGo.AddComponent<MeshFilter>();
            var progressRenderer = ConfigureRenderer(progressGo.AddComponent<MeshRenderer>(), progressMaterial);

            var keyRing = ringGo.AddComponent<WristKeyRing>();
            var keyRingSo = new SerializedObject(keyRing);
            keyRingSo.FindProperty("m_RingMeshFilter").objectReferenceValue = ringFilter;
            keyRingSo.FindProperty("m_RingRenderer").objectReferenceValue = ringRenderer;
            keyRingSo.FindProperty("m_ProgressMeshFilter").objectReferenceValue = progressFilter;
            keyRingSo.FindProperty("m_ProgressRenderer").objectReferenceValue = progressRenderer;
            keyRingSo.FindProperty("m_GearMeshFilter").objectReferenceValue = gearFilter;
            keyRingSo.FindProperty("m_GearRenderer").objectReferenceValue = gearRenderer;
            keyRingSo.FindProperty("m_RingMaterial").objectReferenceValue = ringMaterial;
            keyRingSo.FindProperty("m_ProgressMaterial").objectReferenceValue = progressMaterial;
            keyRingSo.FindProperty("m_GearMaterial").objectReferenceValue = gearMaterial;
            keyRingSo.ApplyModifiedPropertiesWithoutUndo();

            // 2. 視線の印（輪の面との交点に出る小さな目のマーク）
            var reticleGo = new GameObject("GazeReticle");
            reticleGo.transform.SetParent(root.transform, false);
            var reticleFilter = reticleGo.AddComponent<MeshFilter>();
            var reticleRenderer = ConfigureRenderer(reticleGo.AddComponent<MeshRenderer>(), reticleMaterial);

            var gazeReticle = reticleGo.AddComponent<GazeReticle>();
            var reticleSo = new SerializedObject(gazeReticle);
            reticleSo.FindProperty("m_MeshFilter").objectReferenceValue = reticleFilter;
            reticleSo.FindProperty("m_MeshRenderer").objectReferenceValue = reticleRenderer;
            reticleSo.FindProperty("m_ReticleMaterial").objectReferenceValue = reticleMaterial;
            reticleSo.ApplyModifiedPropertiesWithoutUndo();

            // 3. 制御コンポーネント（XR Hands 読み取り・ジェスチャー判定・滞留トリガー）
            var trackingSpace = ResolveTrackingSpace(rig);
            var trigger = root.AddComponent<WristMenuTrigger>();
            var triggerSo = new SerializedObject(trigger);
            triggerSo.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            triggerSo.FindProperty("m_TrackingSpace").objectReferenceValue = trackingSpace;
            triggerSo.FindProperty("m_KeyRing").objectReferenceValue = keyRing;
            triggerSo.FindProperty("m_GazeReticle").objectReferenceValue = gazeReticle;
            triggerSo.ApplyModifiedPropertiesWithoutUndo();

            ConnectSettingsMenu(trigger);
        }

        /// <summary>
        /// 輪に印を入れたら設定画面を開閉する。設定画面は SettingsBuilder が先にシーンへ置いている。
        /// 手首から開けるので、仮の「設定」ボタンは出さない。
        /// </summary>
        static void ConnectSettingsMenu(WristMenuTrigger trigger)
        {
            var menu = Object.FindFirstObjectByType<SettingsMenu>(FindObjectsInactive.Include);
            if (menu == null)
            {
                Debug.LogWarning("[KomariAR] SettingsMenu が見つからないため、手首の輪を設定画面につなげませんでした。");
                return;
            }

            var triggerSo = new SerializedObject(trigger);
            triggerSo.FindProperty("m_SettingsMenu").objectReferenceValue = menu;
            triggerSo.ApplyModifiedPropertiesWithoutUndo();

            UnityEventTools.AddPersistentListener(trigger.triggered, menu.Toggle);
            var menuSo = new SerializedObject(menu);
            menuSo.FindProperty("m_ShowTemporaryButton").boolValue = false;
            menuSo.ApplyModifiedPropertiesWithoutUndo();
        }

        static Transform ResolveTrackingSpace(GameObject rig)
        {
            if (rig == null)
                return null;

            var origin = rig.GetComponentInChildren<XROrigin>(true);
            if (origin == null)
                return rig.transform;

            return origin.CameraFloorOffsetObject != null
                ? origin.CameraFloorOffsetObject.transform
                : origin.transform;
        }

        static MeshRenderer ConfigureRenderer(MeshRenderer renderer, Material material)
        {
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            renderer.enabled = false;
            return renderer;
        }

        /// <summary>
        /// URP Unlit の半透明マテリアルをアセットとして用意する。
        /// ビルド時にシェーダーが取り除かれないよう AssetDatabase.CreateAsset で保存する。
        /// </summary>
        static Material EnsureTransparentUnlitMaterial(string assetPath, int renderQueue, Texture2D baseMap = null)
        {
            var shader = Shader.Find(k_UnlitShaderName);
            if (shader == null)
            {
                Debug.LogError($"[KomariAR] シェーダーが見つかりません: {k_UnlitShaderName}");
                return null;
            }

            var material = AssetDatabase.LoadAssetAtPath<Material>(assetPath);
            if (material == null)
            {
                EnsureFolder(Path.GetDirectoryName(assetPath));
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, assetPath);
            }
            else if (material.shader != shader)
            {
                material.shader = shader;
            }

            // URP Unlit の Surface Type = Transparent（アルファブレンド・両面描画・ZWrite オフ）
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetFloat("_SrcBlend", (float)BlendMode.SrcAlpha);
            material.SetFloat("_DstBlend", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_SrcBlendAlpha", (float)BlendMode.One);
            material.SetFloat("_DstBlendAlpha", (float)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetFloat("_Cull", 0f);
            material.SetFloat("_AlphaClip", 0f);
            material.SetColor("_BaseColor", Color.white);
            material.SetTexture("_BaseMap", baseMap);
            material.SetTextureScale("_BaseMap", Vector2.one);
            material.SetTextureOffset("_BaseMap", Vector2.zero);
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            material.DisableKeyword("_ALPHATEST_ON");
            material.renderQueue = renderQueue;

            EditorUtility.SetDirty(material);
            return material;
        }

        /// <summary>
        /// SDF によるアンチエイリアス済みアイコン PNG を生成して Texture2D アセットとしてインポートする。
        /// </summary>
        static Texture2D EnsureIconTexture(string assetPath, System.Func<float, float, float, Color> pixelSampler)
        {
            EnsureFolder(Path.GetDirectoryName(assetPath));

            var aaHalf = k_AaHalfPixels * (2f / k_IconTextureSize);
            var pixels = new Color[k_IconTextureSize * k_IconTextureSize];
            for (var y = 0; y < k_IconTextureSize; y++)
            {
                var v = ((y + 0.5f) / k_IconTextureSize) * 2f - 1f;
                var rowOffset = y * k_IconTextureSize;
                for (var x = 0; x < k_IconTextureSize; x++)
                {
                    var u = ((x + 0.5f) / k_IconTextureSize) * 2f - 1f;
                    pixels[rowOffset + x] = pixelSampler(u, v, aaHalf);
                }
            }

            var texture = new Texture2D(k_IconTextureSize, k_IconTextureSize, TextureFormat.RGBA32, mipChain: false);
            texture.SetPixels(pixels);
            texture.Apply(updateMipmaps: false, makeNoLongerReadable: false);
            var pngBytes = texture.EncodeToPNG();
            Object.DestroyImmediate(texture);

            File.WriteAllBytes(assetPath, pngBytes);
            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);

            var importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer != null)
            {
                importer.textureType = TextureImporterType.Default;
                importer.textureShape = TextureImporterShape.Texture2D;
                importer.sRGBTexture = true;
                importer.alphaSource = TextureImporterAlphaSource.FromInput;
                importer.alphaIsTransparency = true;
                importer.mipmapEnabled = true;
                importer.filterMode = FilterMode.Trilinear;
                importer.anisoLevel = 4;
                importer.wrapMode = TextureWrapMode.Clamp;
                importer.npotScale = TextureImporterNPOTScale.None;
                importer.maxTextureSize = k_IconTextureSize;
                importer.textureCompression = TextureImporterCompression.Uncompressed;
                importer.SaveAndReimport();
            }

            return AssetDatabase.LoadAssetAtPath<Texture2D>(assetPath);
        }

        /// <summary>
        /// 8 枚歯のシンプルな歯車シルエットを白 RGB＋アンチエイリアス済みアルファで生成する。
        /// 透明ピクセルも白 RGB に保ち、バイリニア補間やミップマップでの暗縁を防ぐ。
        /// </summary>
        static Color SampleGearPixel(float u, float v, float aaHalf)
        {
            var r = Mathf.Sqrt(u * u + v * v);
            var theta = Mathf.Atan2(v, u);
            const float sector = Mathf.PI * 2f / k_GearToothCount;
            var foldedAngle = Mathf.Repeat(theta + sector * 0.5f, sector) - sector * 0.5f;

            var px = r * Mathf.Cos(foldedAngle);
            var py = Mathf.Abs(r * Mathf.Sin(foldedAngle));

            var x0 = k_GearRootRadius - 0.08f;
            var x1 = WristMenuMeshUtility.GearIconRadiusRatio - k_GearToothCornerRadius;
            var w0 = k_GearToothHalfWidthRoot - k_GearToothCornerRadius;
            var w1 = k_GearToothHalfWidthTip - k_GearToothCornerRadius;

            var p = new Vector2(px, py);
            var a = new Vector2(x0, w0);
            var b = new Vector2(x1, w1);
            var c = new Vector2(x1, 0f);
            var d = new Vector2(x0, 0f);

            var dTop = DistanceToSegment(p, a, b);
            var dRight = DistanceToSegment(p, b, c);
            var dLeft = DistanceToSegment(p, d, a);
            var unsignedDist = Mathf.Min(dTop, Mathf.Min(dRight, dLeft));

            var tSlope = (px - x0) / (x1 - x0);
            var edgeY = Mathf.Lerp(w0, w1, tSlope);
            var insideTooth = px >= x0 && px <= x1 && py <= edgeY;
            var dTooth = (insideTooth ? -unsignedDist : unsignedDist) - k_GearToothCornerRadius;

            var dBody = r - k_GearRootRadius;
            var dOuter = SmoothMin(dBody, dTooth, k_GearRootFillet);
            var dGear = Mathf.Max(dOuter, k_GearHoleRadius - r);

            var alpha = 1f - SmoothStep(-aaHalf, aaHalf, dGear);
            return new Color(1f, 1f, 1f, alpha);
        }

        /// <summary>
        /// 目の輪郭（緩やかなアーモンド楕円）・白目・濃い黒目をアンチエイリアス付きで生成する。
        /// 外側の透明領域は白 RGB にして縁のにじみを防ぎ、_BaseColor 乗算で通常色・強調色を反映できる。
        /// </summary>
        static Color SampleEyePixel(float u, float v, float aaHalf)
        {
            const float rx = WristMenuMeshUtility.EyeIconHalfWidthRatio;
            const float ry = k_EyeHalfHeight;
            const float arcRadius = (rx * rx + ry * ry) / (2f * ry);
            const float arcCenterY = arcRadius - ry;

            var dUpper = Mathf.Sqrt(u * u + (v + arcCenterY) * (v + arcCenterY)) - arcRadius;
            var dLower = Mathf.Sqrt(u * u + (v - arcCenterY) * (v - arcCenterY)) - arcRadius;
            var dEye = SmoothMax(dUpper, dLower, k_EyeCornerSmooth);

            var r = Mathf.Sqrt(u * u + v * v);
            var dPupil = r - k_EyePupilRadius;

            var eyeMask = 1f - SmoothStep(-aaHalf, aaHalf, dEye);
            var contourMask = SmoothStep(-k_EyeOutlineWidth - aaHalf, -k_EyeOutlineWidth + aaHalf, dEye);
            var pupilMask = 1f - SmoothStep(-aaHalf, aaHalf, dPupil);

            var scleraRgb = new Color(0.94f, 0.97f, 1.00f, 1f);
            var pupilRgb = new Color(0.08f, 0.14f, 0.22f, 1f);

            var innerRgb = Color.Lerp(scleraRgb, Color.white, contourMask);
            var innerAlpha = Mathf.Lerp(k_EyeScleraAlpha, 1f, contourMask);

            var finalRgb = Color.Lerp(innerRgb, pupilRgb, pupilMask);
            var finalAlpha = Mathf.Lerp(innerAlpha, 1f, pupilMask) * eyeMask;
            return new Color(finalRgb.r, finalRgb.g, finalRgb.b, finalAlpha);
        }

        static float SmoothStep(float edge0, float edge1, float x)
        {
            var t = Mathf.Clamp01((x - edge0) / (edge1 - edge0));
            return t * t * (3f - 2f * t);
        }

        static float SmoothMin(float a, float b, float k)
        {
            var h = Mathf.Clamp01(0.5f + 0.5f * (b - a) / k);
            return Mathf.Lerp(b, a, h) - k * h * (1f - h);
        }

        static float SmoothMax(float a, float b, float k)
        {
            return -SmoothMin(-a, -b, k);
        }

        static float DistanceToSegment(Vector2 p, Vector2 a, Vector2 b)
        {
            var pa = p - a;
            var ba = b - a;
            var denom = Vector2.Dot(ba, ba);
            var h = denom > 1e-8f ? Mathf.Clamp01(Vector2.Dot(pa, ba) / denom) : 0f;
            return (pa - ba * h).magnitude;
        }

        static void EnsureFolder(string folder)
        {
            if (string.IsNullOrEmpty(folder))
                return;

            folder = folder.Replace('\\', '/');
            if (AssetDatabase.IsValidFolder(folder))
                return;

            var parent = Path.GetDirectoryName(folder);
            if (string.IsNullOrEmpty(parent))
                return;

            parent = parent.Replace('\\', '/');
            EnsureFolder(parent);
            AssetDatabase.CreateFolder(parent, Path.GetFileName(folder));
        }
    }
}
