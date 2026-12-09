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
    /// 手首の鍵マーク（ランドルト環）と視線の印で設定画面を開閉する仕組みをシーンに組み立てる。
    /// 実行時に Shader.Find を使わないよう、URP Unlit 半透明マテリアルを
    /// Assets/_Project/Generated/WristMenu/ にアセットとして生成してコンポーネントへ割り当てる。
    /// </summary>
    public static class WristMenuBuilder
    {
        const string k_GeneratedFolder = "Assets/_Project/Generated/WristMenu";
        const string k_RingMaterialPath = k_GeneratedFolder + "/WristKeyRing.mat";
        const string k_ProgressMaterialPath = k_GeneratedFolder + "/WristProgressArc.mat";
        const string k_ReticleMaterialPath = k_GeneratedFolder + "/GazeReticle.mat";
        const string k_UnlitShaderName = "Universal Render Pipeline/Unlit";

        // 進捗円弧は鍵の輪の面から 0.4 mm 手前（頭側 = ローカル -Z）へ置き、Z ファイティングを防ぐ。
        const float k_ProgressLocalZ = -0.0004f;

        /// <summary>
        /// 現在のシーンに Wrist Menu 一式を構築する。
        /// 頭（カメラ）は cam.transform、XR Hands の基準空間は rig 内の XROrigin から取得する。
        /// </summary>
        public static void Build(GameObject rig, Camera cam)
        {
            var ringMaterial = EnsureTransparentUnlitMaterial(
                k_RingMaterialPath,
                (int)RenderQueue.Transparent);
            var progressMaterial = EnsureTransparentUnlitMaterial(
                k_ProgressMaterialPath,
                (int)RenderQueue.Transparent + 1);
            var reticleMaterial = EnsureTransparentUnlitMaterial(
                k_ReticleMaterialPath,
                (int)RenderQueue.Transparent + 2);

            var root = new GameObject("Wrist Menu");

            // 1. 鍵の輪（C の字のランドルト環）＋外周の進捗円弧
            var ringGo = new GameObject("WristKeyRing");
            ringGo.transform.SetParent(root.transform, false);
            var ringFilter = ringGo.AddComponent<MeshFilter>();
            var ringRenderer = ConfigureRenderer(ringGo.AddComponent<MeshRenderer>(), ringMaterial);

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
            keyRingSo.FindProperty("m_RingMaterial").objectReferenceValue = ringMaterial;
            keyRingSo.FindProperty("m_ProgressMaterial").objectReferenceValue = progressMaterial;
            keyRingSo.ApplyModifiedPropertiesWithoutUndo();

            // 2. 視線の印（輪の面との交点に出る小さな円）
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
        static Material EnsureTransparentUnlitMaterial(string assetPath, int renderQueue)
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
            material.SetOverrideTag("RenderType", "Transparent");
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            material.DisableKeyword("_ALPHATEST_ON");
            material.renderQueue = renderQueue;

            EditorUtility.SetDirty(material);
            return material;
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
