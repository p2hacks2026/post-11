using System.IO;
using KomariAR.FistGrab;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// グー掴み入力・窓投げ・床割れ演出をシーンとプレハブへ組み込むビルダー。
    /// WindowPrototypeBuilder.BuildScene の BuildDeskPassthrough(cam) 直後から Build(rig, cam) を呼ぶ。
    /// </summary>
    public static class FistGrabBuilder
    {
        public const string GeneratedFolder = "Assets/_Project/Generated/FistGrab";
        public const string ShardMaterialPath = GeneratedFolder + "/WindowShatterShard.mat";

        const string k_UrpUnlitShaderName = "Universal Render Pipeline/Unlit";

        /// <summary>
        /// XR Rig の左右ハンド用 Near-Far Interactor へグー掴み入力を設定し、
        /// 破片用マテリアルアセットの生成と各窓プレハブへの WindowThrow / WindowShatter 設定を行う。
        /// </summary>
        public static void Build(GameObject rig, Camera cam)
        {
            var shardMaterial = EnsureShardMaterial();

            if (rig != null)
                ConfigureHandInteractors(rig);
            else
                Debug.LogWarning("[KomariAR] FistGrabBuilder: rig が null のため Near-Far Interactor の設定をスキップしました。");

            ConfigureWindowPrefabs(shardMaterial);
        }

        /// <summary>
        /// CreateWindowShell で作ったウィンドウ土台へ WindowThrow / WindowShatter を付与する。
        /// シーン構築の後半で作られる ConsultWindow にも確実に組み込むために使用する。
        /// ConsultWindow はこの呼び出しの後に CloseButton を非表示にするため、プレハブ上の m_CanShatter は
        /// true のまま保存されるが、実行時は WindowShatter.canShatter が m_CloseButton.activeSelf を見て false になる。
        /// </summary>
        public static void AttachToWindowShell(
            GameObject root,
            XRGrabInteractable grab,
            FloatingWindow window,
            RectTransform canvasRect,
            GameObject closeButton)
        {
            if (root == null)
                return;

            var shardMaterial = EnsureShardMaterial();
            AttachComponents(root, grab, window, canvasRect, closeButton, shardMaterial);
        }

        /// <summary>
        /// 破片用の URP Unlit 半透明（両面描画）マテリアルをアセットとして作成・取得する。
        /// </summary>
        public static Material EnsureShardMaterial()
        {
            var shader = Shader.Find(k_UrpUnlitShaderName);
            if (shader == null)
            {
                Debug.LogError($"[KomariAR] FistGrabBuilder: シェーダーが見つかりません: {k_UrpUnlitShaderName}");
                return null;
            }

            var material = AssetDatabase.LoadAssetAtPath<Material>(ShardMaterialPath);
            if (material == null)
            {
                EnsureFolder(GeneratedFolder);
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, ShardMaterialPath);
            }
            else if (material.shader != shader)
            {
                material.shader = shader;
            }

            // URP Unlit の Transparent + 両面描画（破片が回転しても裏側が消えないようにする）。
            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            material.SetInt("_SrcBlendAlpha", (int)BlendMode.One);
            material.SetInt("_DstBlendAlpha", (int)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetInt("_Cull", (int)CullMode.Off);
            material.SetFloat("_AlphaClip", 0f);
            material.SetColor("_BaseColor", Color.white);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHATEST_ON");
            material.SetOverrideTag("RenderType", "Transparent");
            material.renderQueue = (int)RenderQueue.Transparent;
            EditorUtility.SetDirty(material);
            return material;
        }

        static void ConfigureHandInteractors(GameObject rig)
        {
            var configuredCount = 0;
            var interactors = rig.GetComponentsInChildren<NearFarInteractor>(true);
            foreach (var interactor in interactors)
            {
                if (interactor == null)
                    continue;
                if (interactor.handedness != InteractorHandedness.Left &&
                    interactor.handedness != InteractorHandedness.Right)
                {
                    continue;
                }
                if (!IsHandInteractor(interactor.transform, rig.transform))
                    continue;

                var fistInput = interactor.GetComponent<FistGrabInput>();
                if (fistInput == null)
                    fistInput = interactor.gameObject.AddComponent<FistGrabInput>();

                var inputSo = new SerializedObject(fistInput);
                inputSo.FindProperty("m_Handedness").intValue = (int)interactor.handedness;
                inputSo.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(fistInput);

                // selectInput のみをグー入力（Object Reference）に差し替え、uiPressInput（ピンチ）は触らない。
                var interactorSo = new SerializedObject(interactor);
                var selectInputProp = interactorSo.FindProperty("m_SelectInput");
                if (selectInputProp != null)
                {
                    var modeProp = selectInputProp.FindPropertyRelative("m_InputSourceMode");
                    var objProp = selectInputProp.FindPropertyRelative("m_ObjectReferenceObject");
                    if (modeProp != null && objProp != null)
                    {
                        modeProp.intValue = (int)XRInputButtonReader.InputSourceMode.ObjectReference;
                        objProp.objectReferenceValue = fistInput;
                        interactorSo.ApplyModifiedPropertiesWithoutUndo();
                        PrefabUtility.RecordPrefabInstancePropertyModifications(interactor);
                        EditorUtility.SetDirty(interactor);
                        configuredCount++;
                    }
                    else
                    {
                        Debug.LogWarning($"[KomariAR] FistGrabBuilder: m_SelectInput の内部プロパティが見つかりません ({interactor.name})。");
                    }
                }
            }

            if (configuredCount < 2)
            {
                Debug.LogWarning(
                    $"[KomariAR] FistGrabBuilder: 左右ハンド用の NearFarInteractor の設定件数が想定未満です（{configuredCount} 件）。");
            }
        }

        static bool IsHandInteractor(Transform interactorTransform, Transform rigRoot)
        {
            var current = interactorTransform.parent;
            while (current != null && current != rigRoot)
            {
                var name = current.name;
                if (name.IndexOf("Controller", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return false;
                if (name.IndexOf("Hand", System.StringComparison.OrdinalIgnoreCase) >= 0)
                    return true;
                current = current.parent;
            }
            return false;
        }

        static void ConfigureWindowPrefabs(Material shardMaterial)
        {
            var prefabPaths = new[]
            {
                KomariPaths.WindowPrefabPath,
                KomariPaths.BrowserPrefabPath,
                KomariPaths.MacDisplayPrefabPath,
                KomariPaths.MacPanelPrefabPath,
                KomariPaths.ConsultWindowPrefabPath,
            };

            foreach (var path in prefabPaths)
            {
                if (AssetDatabase.LoadAssetAtPath<GameObject>(path) == null)
                    continue;

                var contents = PrefabUtility.LoadPrefabContents(path);
                try
                {
                    var grab = contents.GetComponent<XRGrabInteractable>();
                    var window = contents.GetComponent<FloatingWindow>();
                    var canvas = contents.GetComponentInChildren<Canvas>(true);
                    var canvasRect = canvas != null ? canvas.transform as RectTransform : null;
                    var closeTransform = FindChild(contents.transform, "CloseButton");
                    var closeButton = closeTransform != null ? closeTransform.gameObject : null;

                    AttachComponents(contents, grab, window, canvasRect, closeButton, shardMaterial);
                    PrefabUtility.SaveAsPrefabAsset(contents, path);
                }
                finally
                {
                    PrefabUtility.UnloadPrefabContents(contents);
                }
            }
        }

        static void AttachComponents(
            GameObject root,
            XRGrabInteractable grab,
            FloatingWindow window,
            RectTransform canvasRect,
            GameObject closeButton,
            Material shardMaterial)
        {
            if (grab == null)
                grab = root.GetComponent<XRGrabInteractable>();
            if (window == null)
                window = root.GetComponent<FloatingWindow>();
            if (canvasRect == null)
            {
                var canvas = root.GetComponentInChildren<Canvas>(true);
                if (canvas != null)
                    canvasRect = canvas.transform as RectTransform;
            }

            var shatter = root.GetComponent<WindowShatter>();
            if (shatter == null)
                shatter = root.AddComponent<WindowShatter>();

            var canShatter = closeButton != null && closeButton.activeSelf;
            var shatterSo = new SerializedObject(shatter);
            shatterSo.FindProperty("m_Window").objectReferenceValue = window;
            shatterSo.FindProperty("m_CanvasRect").objectReferenceValue = canvasRect;
            shatterSo.FindProperty("m_CloseButton").objectReferenceValue = closeButton;
            shatterSo.FindProperty("m_ShardMaterial").objectReferenceValue = shardMaterial;
            shatterSo.FindProperty("m_CanShatter").boolValue = canShatter;
            shatterSo.ApplyModifiedPropertiesWithoutUndo();

            var windowThrow = root.GetComponent<WindowThrow>();
            if (windowThrow == null)
                windowThrow = root.AddComponent<WindowThrow>();

            var throwSo = new SerializedObject(windowThrow);
            throwSo.FindProperty("m_Grab").objectReferenceValue = grab;
            throwSo.FindProperty("m_CanvasRect").objectReferenceValue = canvasRect;
            throwSo.FindProperty("m_Shatter").objectReferenceValue = shatter;
            throwSo.ApplyModifiedPropertiesWithoutUndo();
        }

        static Transform FindChild(Transform parent, string childName)
        {
            foreach (var t in parent.GetComponentsInChildren<Transform>(true))
            {
                if (t.name == childName)
                    return t;
            }
            return null;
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
