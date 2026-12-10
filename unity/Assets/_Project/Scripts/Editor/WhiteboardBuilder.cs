using System.Collections.Generic;
using System.IO;
using System.Linq;
using KomariAR.FistGrab;
using KomariAR.Whiteboard;
using TMPro;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.Events;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.Rendering;
using UnityEngine.UI;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.EditorTools
{
    /// <summary>
    /// ホワイトボードのプレハブ（Assets/_Project/Prefabs/WhiteboardWindow.prefab）、
    /// 5 色ペンのアセット（Assets/_Project/Generated/Whiteboard/）、
    /// およびシーン上の WhiteboardSpawner / WhiteboardPenGrabber を組み立てるビルダー。
    /// </summary>
    public static class WhiteboardBuilder
    {
        public const string WhiteboardPrefabPath = "Assets/_Project/Prefabs/WhiteboardWindow.prefab";
        public const string GeneratedFolder = "Assets/_Project/Generated/Whiteboard";
        public const string PenPrefabPath = GeneratedFolder + "/WhiteboardPen.prefab";

        const string k_UrpLitShaderName = "Universal Render Pipeline/Lit";
        const string k_UrpUnlitShaderName = "Universal Render Pipeline/Unlit";

        // キャンバス: 1800 x 1164 px × 0.0005 = 外寸 0.90 m × 0.582 m
        // 描画エリア: 1772 x 1064 px × 0.0005 = 0.886 m × 0.532 m（横 80〜100 cm × 縦 50〜60 cm）
        const float k_CanvasWidth = 1800f;
        const float k_CanvasHeight = 1164f;
        const float k_CanvasScale = 0.0005f;
        const float k_Border = 6f;
        const float k_TitleBarHeight = 72f;
        const float k_BoardPadding = 8f;

        // ペン寸法（全長 14.0 cm = y: -0.070 .. +0.070）
        const float k_PenHalfLength = 0.070f;
        const float k_PenTipHeight = 0.025f;
        const float k_PenTipRadius = 0.0065f;
        const float k_DrawIndicatorRadius = 0.0035f;
        const float k_EraseIndicatorInnerRadius = 0.0195f;
        const float k_EraseIndicatorOuterRadius = 0.022f;

        static readonly Color k_BoardWhiteColor = new Color(0.97f, 0.97f, 0.98f, 1f);
        static readonly Color k_ClearNormal = new Color(0.28f, 0.34f, 0.44f, 1f);
        static readonly Color k_ClearHighlighted = new Color(0.40f, 0.50f, 0.64f, 1f);
        static readonly Color k_ClearPressed = new Color(0.18f, 0.48f, 0.78f, 1f);
        static readonly Color k_PenEraserColor = new Color(0.88f, 0.89f, 0.92f, 1f);
        static readonly Color k_PenFerruleColor = new Color(0.65f, 0.68f, 0.72f, 1f);
        static readonly Color k_EraseIndicatorColor = new Color(0.92f, 0.30f, 0.30f, 0.70f);

        /// <summary>
        /// ホワイトボード用プレハブ・アセットを生成し、現在のシーンへ WhiteboardSpawner と WhiteboardPenGrabber を配置する。
        /// </summary>
        public static void Build(GameObject rig, Camera cam)
        {
            EnsureFolder(GeneratedFolder);

            var penBodyMaterials = EnsurePenBodyMaterials();
            var strokeMaterials = EnsureStrokeMaterials();
            var eraserMaterial = EnsureLitMaterial(GeneratedFolder + "/PenEraser.mat", k_PenEraserColor, 0.2f);
            var ferruleMaterial = EnsureLitMaterial(GeneratedFolder + "/PenFerrule.mat", k_PenFerruleColor, 0.6f);
            var eraseIndicatorMaterial = EnsureTransparentUnlitMaterial(
                GeneratedFolder + "/EraserIndicator.mat",
                k_EraseIndicatorColor,
                (int)RenderQueue.Transparent + 2);

            var tipConeMesh = EnsureConeMesh(GeneratedFolder + "/PenTipCone.asset", k_PenTipRadius, k_PenTipHeight, 20);
            var drawDiscMesh = EnsureDiscMesh(GeneratedFolder + "/DrawIndicatorDisc.asset", k_DrawIndicatorRadius, 16);
            var eraseRingMesh = EnsureRingMesh(
                GeneratedFolder + "/EraserIndicatorRing.asset",
                k_EraseIndicatorInnerRadius,
                k_EraseIndicatorOuterRadius,
                32);

            var boardPrefab = BuildWhiteboardPrefab(strokeMaterials);
            var penPrefab = BuildPenPrefab(
                penBodyMaterials[0],
                eraserMaterial,
                ferruleMaterial,
                strokeMaterials[0],
                eraseIndicatorMaterial,
                tipConeMesh,
                drawDiscMesh,
                eraseRingMesh);

            BuildSceneManager(rig, cam, boardPrefab, penPrefab, penBodyMaterials, strokeMaterials);
        }

        [MenuItem("KomariAR/Whiteboard/Spawn Whiteboard In Front (PlayMode)", priority = 100)]
        static void SpawnWhiteboardInFrontMenu()
        {
            var spawner = Object.FindFirstObjectByType<WhiteboardSpawner>(FindObjectsInactive.Include);
            if (spawner == null)
            {
                Debug.LogWarning("[KomariAR] WhiteboardSpawner がシーンに見つかりません。");
                return;
            }
            spawner.SpawnInFront();
        }

        [MenuItem("KomariAR/Whiteboard/Spawn Whiteboard In Front (PlayMode)", true)]
        static bool ValidateSpawnWhiteboardInFrontMenu() => Application.isPlaying;

        // ------------------------------------------------------------------
        // ホワイトボードプレハブ
        // ------------------------------------------------------------------

        static GameObject BuildWhiteboardPrefab(Material[] strokeMaterials)
        {
            EnsureFolder(Path.GetDirectoryName(WhiteboardPrefabPath));

            var rounded = AssetDatabase.GetBuiltinExtraResource<Sprite>("UI/Skin/UISprite.psd");
            var font = ConsultFontUtility.EnsureNotoSansJpFontAsset();
            var shell = WindowPrototypeBuilder.CreateWindowShell("WhiteboardWindow", k_CanvasWidth, k_CanvasHeight, rounded);
            shell.window.title = "ホワイトボード";

            // 描く面の白い板（Body 内のタイトルバーより下）。
            var boardImageGo = new GameObject("DrawingBoard", typeof(RectTransform));
            boardImageGo.layer = LayerMask.NameToLayer("UI");
            boardImageGo.transform.SetParent(shell.body, false);
            var boardRect = (RectTransform)boardImageGo.transform;
            Stretch(boardRect, k_BoardPadding, k_BoardPadding, k_TitleBarHeight + k_BoardPadding, k_BoardPadding);
            var boardImage = boardImageGo.AddComponent<Image>();
            boardImage.color = k_BoardWhiteColor;
            boardImage.raycastTarget = false;

            // 線の描画座標系（スケール 1、白い板の中央に配置）。
            var innerWidthPx = k_CanvasWidth - k_Border * 2f - k_BoardPadding * 2f;
            var innerHeightPx = k_CanvasHeight - k_Border * 2f - k_TitleBarHeight - k_BoardPadding * 2f;
            var bodyHalfHeightPx = (k_CanvasHeight - k_Border * 2f) * 0.5f;
            var boardTopPx = bodyHalfHeightPx - k_TitleBarHeight - k_BoardPadding;
            var boardBottomPx = -bodyHalfHeightPx + k_BoardPadding;
            var surfaceCenterLocalY = (boardTopPx + boardBottomPx) * 0.5f * k_CanvasScale;

            var surfaceRootGo = new GameObject("SurfaceRoot");
            surfaceRootGo.transform.SetParent(shell.root.transform, false);
            surfaceRootGo.transform.localPosition = new Vector3(0f, surfaceCenterLocalY, 0f);
            surfaceRootGo.transform.localRotation = Quaternion.identity;
            surfaceRootGo.transform.localScale = Vector3.one;

            var surface = shell.root.AddComponent<WhiteboardSurface>();
            var surfaceSo = new SerializedObject(surface);
            surfaceSo.FindProperty("m_Window").objectReferenceValue = shell.window;
            surfaceSo.FindProperty("m_SurfaceRoot").objectReferenceValue = surfaceRootGo.transform;
            surfaceSo.FindProperty("m_SurfaceWidth").floatValue = innerWidthPx * k_CanvasScale;
            surfaceSo.FindProperty("m_SurfaceHeight").floatValue = innerHeightPx * k_CanvasScale;
            SetMaterialArray(surfaceSo.FindProperty("m_StrokeMaterials"), strokeMaterials);
            surfaceSo.ApplyModifiedPropertiesWithoutUndo();

            ConfigureTitleBar(shell.root.transform, rounded, font, surface);

            var prefab = PrefabUtility.SaveAsPrefabAsset(shell.root, WhiteboardPrefabPath);
            Object.DestroyImmediate(shell.root);
            return prefab;
        }

        static void ConfigureTitleBar(Transform root, Sprite rounded, TMP_FontAsset font, WhiteboardSurface surface)
        {
            var titleBar = FindChild(root, "TitleBar") as RectTransform;
            if (titleBar != null)
            {
                // 既存の FaceUserButton を左へずらし、閉じる（×）ボタンのすぐ左隣へ「全部消す」ボタンを置く。
                var faceButton = FindChild(titleBar, "FaceUserButton") as RectTransform;
                if (faceButton != null)
                    AnchorRight(faceButton, 256f, new Vector2(190f, 52f));

                var clearButton = CreateButton(
                    "ClearAllButton",
                    titleBar,
                    rounded,
                    "全部消す",
                    22f,
                    k_ClearNormal,
                    k_ClearHighlighted,
                    k_ClearPressed,
                    font);
                AnchorRight((RectTransform)clearButton.transform, 88f, new Vector2(156f, 52f));
                UnityEventTools.AddPersistentListener(clearButton.onClick, new UnityAction(surface.ClearAll));

                var titleTransform = FindChild(titleBar, "Title") as RectTransform;
                if (titleTransform != null)
                    Stretch(titleTransform, 24f, 464f, 0f, 0f);
            }

            if (font != null)
            {
                foreach (var label in root.GetComponentsInChildren<TMP_Text>(true))
                    label.font = font;
            }
        }

        // ------------------------------------------------------------------
        // ペンプレハブ（XRGrabInteractable なし・重力なし）
        // ------------------------------------------------------------------

        static GameObject BuildPenPrefab(
            Material defaultBodyMaterial,
            Material eraserMaterial,
            Material ferruleMaterial,
            Material defaultIndicatorMaterial,
            Material eraseIndicatorMaterial,
            Mesh tipConeMesh,
            Mesh drawDiscMesh,
            Mesh eraseRingMesh)
        {
            var root = new GameObject("WhiteboardPen");

            // 本体軸（長さ 8.5 cm、直径 1.3 cm、y: -0.040 .. +0.045）
            var shaftRenderer = CreatePrimitivePart(
                "Shaft",
                root.transform,
                PrimitiveType.Cylinder,
                new Vector3(0f, 0.0025f, 0f),
                new Vector3(0.013f, 0.0425f, 0.013f),
                defaultBodyMaterial);

            // ペン先の円錐（長さ 2.5 cm、y: +0.045 .. +0.070）
            var tipGo = new GameObject("Tip");
            tipGo.transform.SetParent(root.transform, false);
            tipGo.transform.localPosition = new Vector3(0f, 0.045f, 0f);
            tipGo.AddComponent<MeshFilter>().sharedMesh = tipConeMesh;
            var tipRenderer = ConfigureRenderer(tipGo.AddComponent<MeshRenderer>(), defaultBodyMaterial);

            // 軸と消しゴムの境目リング（y: -0.046 .. -0.040）
            CreatePrimitivePart(
                "Ferrule",
                root.transform,
                PrimitiveType.Cylinder,
                new Vector3(0f, -0.043f, 0f),
                new Vector3(0.0138f, 0.003f, 0.0138f),
                ferruleMaterial);

            // 後ろの消しゴム（長さ 2.4 cm、y: -0.070 .. -0.046）
            CreatePrimitivePart(
                "Eraser",
                root.transform,
                PrimitiveType.Cylinder,
                new Vector3(0f, -0.058f, 0f),
                new Vector3(0.0144f, 0.012f, 0.0144f),
                eraserMaterial);

            var tipPoint = new GameObject("TipPoint").transform;
            tipPoint.SetParent(root.transform, false);
            tipPoint.localPosition = new Vector3(0f, k_PenHalfLength, 0f);

            var eraserPoint = new GameObject("EraserPoint").transform;
            eraserPoint.SetParent(root.transform, false);
            eraserPoint.localPosition = new Vector3(0f, -k_PenHalfLength, 0f);

            // 描いている・消しているときの手応え用の小さな印（板の面に表示）。
            var drawIndicatorGo = new GameObject("DrawIndicator");
            drawIndicatorGo.transform.SetParent(root.transform, false);
            drawIndicatorGo.AddComponent<MeshFilter>().sharedMesh = drawDiscMesh;
            var drawIndicatorRenderer = ConfigureRenderer(drawIndicatorGo.AddComponent<MeshRenderer>(), defaultIndicatorMaterial);
            drawIndicatorGo.SetActive(false);

            var eraseIndicatorGo = new GameObject("EraseIndicator");
            eraseIndicatorGo.transform.SetParent(root.transform, false);
            eraseIndicatorGo.AddComponent<MeshFilter>().sharedMesh = eraseRingMesh;
            ConfigureRenderer(eraseIndicatorGo.AddComponent<MeshRenderer>(), eraseIndicatorMaterial);
            eraseIndicatorGo.SetActive(false);

            var pen = root.AddComponent<WhiteboardPen>();
            var penSo = new SerializedObject(pen);
            penSo.FindProperty("m_Color").enumValueIndex = (int)WhiteboardPenColor.Black;
            penSo.FindProperty("m_TipPoint").objectReferenceValue = tipPoint;
            penSo.FindProperty("m_EraserPoint").objectReferenceValue = eraserPoint;
            penSo.FindProperty("m_ShaftRenderer").objectReferenceValue = shaftRenderer;
            penSo.FindProperty("m_TipRenderer").objectReferenceValue = tipRenderer;
            penSo.FindProperty("m_DrawIndicator").objectReferenceValue = drawIndicatorGo.transform;
            penSo.FindProperty("m_DrawIndicatorRenderer").objectReferenceValue = drawIndicatorRenderer;
            penSo.FindProperty("m_EraseIndicator").objectReferenceValue = eraseIndicatorGo.transform;
            penSo.ApplyModifiedPropertiesWithoutUndo();

            var prefab = PrefabUtility.SaveAsPrefabAsset(root, PenPrefabPath);
            Object.DestroyImmediate(root);
            return prefab;
        }

        // ------------------------------------------------------------------
        // シーン配置
        // ------------------------------------------------------------------

        static void BuildSceneManager(
            GameObject rig,
            Camera cam,
            GameObject boardPrefab,
            GameObject penPrefab,
            Material[] penBodyMaterials,
            Material[] strokeMaterials)
        {
            var managerGo = new GameObject("Whiteboard Manager");

            var spawner = managerGo.AddComponent<WhiteboardSpawner>();
            var spawnerSo = new SerializedObject(spawner);
            spawnerSo.FindProperty("m_WhiteboardPrefab").objectReferenceValue = boardPrefab.GetComponent<WhiteboardSurface>();
            spawnerSo.FindProperty("m_PenPrefab").objectReferenceValue = penPrefab.GetComponent<WhiteboardPen>();
            SetMaterialArray(spawnerSo.FindProperty("m_PenBodyMaterials"), penBodyMaterials);
            SetMaterialArray(spawnerSo.FindProperty("m_PenIndicatorMaterials"), strokeMaterials);
            spawnerSo.FindProperty("m_Head").objectReferenceValue = cam != null ? cam.transform : null;
            spawnerSo.ApplyModifiedPropertiesWithoutUndo();

            var grabber = managerGo.AddComponent<WhiteboardPenGrabber>();
            var grabberSo = new SerializedObject(grabber);
            grabberSo.FindProperty("m_TrackingSpace").objectReferenceValue = ResolveTrackingSpace(rig);

            FistGrabInput leftFist = null;
            FistGrabInput rightFist = null;
            var leftInteractors = new List<XRBaseInteractor>();
            var rightInteractors = new List<XRBaseInteractor>();
            CollectHandReferences(rig, ref leftFist, ref rightFist, leftInteractors, rightInteractors);

            grabberSo.FindProperty("m_LeftFistInput").objectReferenceValue = leftFist;
            grabberSo.FindProperty("m_RightFistInput").objectReferenceValue = rightFist;
            SetInteractorArray(grabberSo.FindProperty("m_LeftSuppressedInteractors"), leftInteractors);
            SetInteractorArray(grabberSo.FindProperty("m_RightSuppressedInteractors"), rightInteractors);
            grabberSo.ApplyModifiedPropertiesWithoutUndo();
        }

        static void CollectHandReferences(
            GameObject rig,
            ref FistGrabInput leftFist,
            ref FistGrabInput rightFist,
            List<XRBaseInteractor> leftInteractors,
            List<XRBaseInteractor> rightInteractors)
        {
            if (rig == null)
                return;

            foreach (var fistInput in rig.GetComponentsInChildren<FistGrabInput>(true))
            {
                if (fistInput == null)
                    continue;
                if (fistInput.handedness == InteractorHandedness.Left && leftFist == null)
                    leftFist = fistInput;
                else if (fistInput.handedness == InteractorHandedness.Right && rightFist == null)
                    rightFist = fistInput;
            }

            foreach (var interactor in rig.GetComponentsInChildren<XRBaseInteractor>(true))
            {
                if (interactor == null)
                    continue;
                if (!(interactor is NearFarInteractor) && !(interactor is XRPokeInteractor))
                    continue;
                if (!IsHandInteractor(interactor.transform, rig.transform))
                    continue;

                if (interactor.handedness == InteractorHandedness.Left)
                    leftInteractors.Add(interactor);
                else if (interactor.handedness == InteractorHandedness.Right)
                    rightInteractors.Add(interactor);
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

        // ------------------------------------------------------------------
        // マテリアル・メッシュアセット生成
        // ------------------------------------------------------------------

        static Material[] EnsurePenBodyMaterials()
        {
            var materials = new Material[WhiteboardColorPalette.ColorCount];
            for (var i = 0; i < WhiteboardColorPalette.ColorCount; i++)
            {
                var color = (WhiteboardPenColor)i;
                var path = $"{GeneratedFolder}/PenBody_{WhiteboardColorPalette.GetAssetKey(color)}.mat";
                materials[i] = EnsureLitMaterial(path, WhiteboardColorPalette.GetColor(color), 0.35f);
            }
            return materials;
        }

        static Material[] EnsureStrokeMaterials()
        {
            var materials = new Material[WhiteboardColorPalette.ColorCount];
            for (var i = 0; i < WhiteboardColorPalette.ColorCount; i++)
            {
                var color = (WhiteboardPenColor)i;
                var path = $"{GeneratedFolder}/Stroke_{WhiteboardColorPalette.GetAssetKey(color)}.mat";
                materials[i] = EnsureOpaqueUnlitMaterial(path, WhiteboardColorPalette.GetColor(color));
            }
            return materials;
        }

        static Material EnsureLitMaterial(string path, Color color, float smoothness)
        {
            var shader = Shader.Find(k_UrpLitShaderName) ?? Shader.Find(k_UrpUnlitShaderName);
            var material = LoadOrCreateMaterial(path, shader);
            if (material == null)
                return null;

            material.SetColor("_BaseColor", color);
            if (material.HasProperty("_Smoothness"))
                material.SetFloat("_Smoothness", smoothness);
            EditorUtility.SetDirty(material);
            return material;
        }

        static Material EnsureOpaqueUnlitMaterial(string path, Color color)
        {
            var shader = Shader.Find(k_UrpUnlitShaderName);
            var material = LoadOrCreateMaterial(path, shader);
            if (material == null)
                return null;

            material.SetFloat("_Surface", 0f);
            material.SetInt("_Cull", (int)CullMode.Off);
            material.SetColor("_BaseColor", color);
            material.DisableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHATEST_ON");
            material.SetOverrideTag("RenderType", "Opaque");
            material.renderQueue = (int)RenderQueue.Geometry;
            EditorUtility.SetDirty(material);
            return material;
        }

        static Material EnsureTransparentUnlitMaterial(string path, Color color, int renderQueue)
        {
            var shader = Shader.Find(k_UrpUnlitShaderName);
            var material = LoadOrCreateMaterial(path, shader);
            if (material == null)
                return null;

            material.SetFloat("_Surface", 1f);
            material.SetFloat("_Blend", 0f);
            material.SetInt("_SrcBlend", (int)BlendMode.SrcAlpha);
            material.SetInt("_DstBlend", (int)BlendMode.OneMinusSrcAlpha);
            material.SetInt("_SrcBlendAlpha", (int)BlendMode.One);
            material.SetInt("_DstBlendAlpha", (int)BlendMode.OneMinusSrcAlpha);
            material.SetFloat("_ZWrite", 0f);
            material.SetInt("_Cull", (int)CullMode.Off);
            material.SetFloat("_AlphaClip", 0f);
            material.SetColor("_BaseColor", color);
            material.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
            material.DisableKeyword("_ALPHAPREMULTIPLY_ON");
            material.DisableKeyword("_ALPHATEST_ON");
            material.SetOverrideTag("RenderType", "Transparent");
            material.renderQueue = renderQueue;
            EditorUtility.SetDirty(material);
            return material;
        }

        static Material LoadOrCreateMaterial(string path, Shader shader)
        {
            if (shader == null)
            {
                Debug.LogError($"[KomariAR] WhiteboardBuilder: シェーダーが見つかりません ({path})");
                return null;
            }

            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material == null)
            {
                EnsureFolder(Path.GetDirectoryName(path));
                material = new Material(shader);
                AssetDatabase.CreateAsset(material, path);
            }
            else if (material.shader != shader)
            {
                material.shader = shader;
            }
            return material;
        }

        /// <summary>ペン先用の円錐メッシュ（底面 y=0、頂点 y=height）をアセットとして生成する。</summary>
        static Mesh EnsureConeMesh(string assetPath, float radius, float height, int segments)
        {
            var mesh = LoadOrCreateMesh(assetPath, "PenTipCone");
            var vertices = new List<Vector3>(segments * 3 + 2);
            var triangles = new List<int>(segments * 6);

            // 側面（頂点法線を滑らかにするため側面ごとに頂点を分ける）。
            var apex = new Vector3(0f, height, 0f);
            for (var i = 0; i < segments; i++)
            {
                var a0 = (i / (float)segments) * Mathf.PI * 2f;
                var a1 = ((i + 1) / (float)segments) * Mathf.PI * 2f;
                var p0 = new Vector3(Mathf.Cos(a0) * radius, 0f, Mathf.Sin(a0) * radius);
                var p1 = new Vector3(Mathf.Cos(a1) * radius, 0f, Mathf.Sin(a1) * radius);

                var baseIdx = vertices.Count;
                vertices.Add(apex);
                vertices.Add(p1);
                vertices.Add(p0);
                triangles.Add(baseIdx);
                triangles.Add(baseIdx + 1);
                triangles.Add(baseIdx + 2);
            }

            // 底面キャップ。
            var bottomCenterIdx = vertices.Count;
            vertices.Add(Vector3.zero);
            for (var i = 0; i < segments; i++)
            {
                var a = (i / (float)segments) * Mathf.PI * 2f;
                vertices.Add(new Vector3(Mathf.Cos(a) * radius, 0f, Mathf.Sin(a) * radius));
            }
            for (var i = 0; i < segments; i++)
            {
                var next = (i + 1) % segments;
                triangles.Add(bottomCenterIdx);
                triangles.Add(bottomCenterIdx + 1 + i);
                triangles.Add(bottomCenterIdx + 1 + next);
            }

            mesh.Clear();
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            EditorUtility.SetDirty(mesh);
            return mesh;
        }

        /// <summary>描画中インジケーター用の小さな円盤メッシュ（XY 平面）をアセットとして生成する。</summary>
        static Mesh EnsureDiscMesh(string assetPath, float radius, int segments)
        {
            var mesh = LoadOrCreateMesh(assetPath, "DrawIndicatorDisc");
            var vertices = new Vector3[segments + 1];
            var triangles = new int[segments * 3];

            vertices[0] = Vector3.zero;
            for (var i = 0; i < segments; i++)
            {
                var angle = (i / (float)segments) * Mathf.PI * 2f;
                vertices[i + 1] = new Vector3(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius, 0f);
                var next = (i + 1) % segments;
                triangles[i * 3] = 0;
                triangles[i * 3 + 1] = next + 1;
                triangles[i * 3 + 2] = i + 1;
            }

            mesh.Clear();
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            EditorUtility.SetDirty(mesh);
            return mesh;
        }

        /// <summary>消しゴム範囲を示すリングメッシュ（XY 平面）をアセットとして生成する。</summary>
        static Mesh EnsureRingMesh(string assetPath, float innerRadius, float outerRadius, int segments)
        {
            var mesh = LoadOrCreateMesh(assetPath, "EraserIndicatorRing");
            var vertices = new Vector3[segments * 2];
            var triangles = new int[segments * 6];

            for (var i = 0; i < segments; i++)
            {
                var angle = (i / (float)segments) * Mathf.PI * 2f;
                var cos = Mathf.Cos(angle);
                var sin = Mathf.Sin(angle);
                vertices[i * 2] = new Vector3(cos * innerRadius, sin * innerRadius, 0f);
                vertices[i * 2 + 1] = new Vector3(cos * outerRadius, sin * outerRadius, 0f);

                var next = (i + 1) % segments;
                var i0 = i * 2;
                var i1 = i * 2 + 1;
                var n0 = next * 2;
                var n1 = next * 2 + 1;

                var t = i * 6;
                triangles[t] = i0;
                triangles[t + 1] = n1;
                triangles[t + 2] = i1;
                triangles[t + 3] = i0;
                triangles[t + 4] = n0;
                triangles[t + 5] = n1;
            }

            mesh.Clear();
            mesh.vertices = vertices;
            mesh.triangles = triangles;
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            EditorUtility.SetDirty(mesh);
            return mesh;
        }

        static Mesh LoadOrCreateMesh(string assetPath, string meshName)
        {
            var mesh = AssetDatabase.LoadAssetAtPath<Mesh>(assetPath);
            if (mesh == null)
            {
                EnsureFolder(Path.GetDirectoryName(assetPath));
                mesh = new Mesh { name = meshName };
                AssetDatabase.CreateAsset(mesh, assetPath);
            }
            return mesh;
        }

        // ------------------------------------------------------------------
        // ヘルパー
        // ------------------------------------------------------------------

        static MeshRenderer CreatePrimitivePart(
            string name,
            Transform parent,
            PrimitiveType primitiveType,
            Vector3 localPosition,
            Vector3 localScale,
            Material material)
        {
            var go = GameObject.CreatePrimitive(primitiveType);
            go.name = name;
            go.transform.SetParent(parent, false);
            go.transform.localPosition = localPosition;
            go.transform.localRotation = Quaternion.identity;
            go.transform.localScale = localScale;

            var collider = go.GetComponent<Collider>();
            if (collider != null)
                Object.DestroyImmediate(collider);

            return ConfigureRenderer(go.GetComponent<MeshRenderer>(), material);
        }

        static MeshRenderer ConfigureRenderer(MeshRenderer renderer, Material material)
        {
            renderer.sharedMaterial = material;
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = false;
            renderer.lightProbeUsage = LightProbeUsage.Off;
            renderer.reflectionProbeUsage = ReflectionProbeUsage.Off;
            return renderer;
        }

        static Button CreateButton(
            string name,
            RectTransform parent,
            Sprite sprite,
            string text,
            float fontSize,
            Color normal,
            Color highlighted,
            Color pressed,
            TMP_FontAsset font)
        {
            var go = new GameObject(name, typeof(RectTransform));
            go.layer = LayerMask.NameToLayer("UI");
            go.transform.SetParent(parent, false);

            var image = go.AddComponent<Image>();
            image.sprite = sprite;
            image.type = Image.Type.Sliced;
            image.color = Color.white;
            image.raycastTarget = true;

            var button = go.AddComponent<Button>();
            button.targetGraphic = image;
            button.transition = Selectable.Transition.ColorTint;
            var colors = button.colors;
            colors.normalColor = normal;
            colors.highlightedColor = highlighted;
            colors.pressedColor = pressed;
            colors.selectedColor = normal;
            colors.disabledColor = new Color(normal.r, normal.g, normal.b, 0.4f);
            colors.colorMultiplier = 1f;
            colors.fadeDuration = 0.05f;
            button.colors = colors;

            var navigation = button.navigation;
            navigation.mode = Navigation.Mode.None;
            button.navigation = navigation;

            var labelGo = new GameObject("Label", typeof(RectTransform));
            labelGo.layer = LayerMask.NameToLayer("UI");
            labelGo.transform.SetParent(go.transform, false);
            var label = labelGo.AddComponent<TextMeshProUGUI>();
            label.text = text;
            label.fontSize = fontSize;
            label.alignment = TextAlignmentOptions.Center;
            label.color = Color.white;
            label.fontStyle = FontStyles.Bold;
            label.raycastTarget = false;
            if (font != null)
                label.font = font;
            Stretch(label.rectTransform, 6f, 6f, 0f, 0f);

            return button;
        }

        static void SetMaterialArray(SerializedProperty arrayProp, Material[] materials)
        {
            if (arrayProp == null || materials == null)
                return;

            arrayProp.arraySize = materials.Length;
            for (var i = 0; i < materials.Length; i++)
                arrayProp.GetArrayElementAtIndex(i).objectReferenceValue = materials[i];
        }

        static void SetInteractorArray(SerializedProperty arrayProp, List<XRBaseInteractor> interactors)
        {
            if (arrayProp == null || interactors == null)
                return;

            arrayProp.arraySize = interactors.Count;
            for (var i = 0; i < interactors.Count; i++)
                arrayProp.GetArrayElementAtIndex(i).objectReferenceValue = interactors[i];
        }

        static Transform FindChild(Transform parent, string childName)
        {
            return parent.GetComponentsInChildren<Transform>(true).FirstOrDefault(t => t.name == childName);
        }

        static void Stretch(RectTransform rect, float left, float right, float top, float bottom)
        {
            rect.anchorMin = Vector2.zero;
            rect.anchorMax = Vector2.one;
            rect.pivot = new Vector2(0.5f, 0.5f);
            rect.offsetMin = new Vector2(left, bottom);
            rect.offsetMax = new Vector2(-right, -top);
        }

        static void AnchorRight(RectTransform rect, float rightMargin, Vector2 size)
        {
            rect.anchorMin = new Vector2(1f, 0.5f);
            rect.anchorMax = new Vector2(1f, 0.5f);
            rect.pivot = new Vector2(1f, 0.5f);
            rect.sizeDelta = size;
            rect.anchoredPosition = new Vector2(-rightMargin, 0f);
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

    /// <summary>
    /// Inspector 上から PlayMode 中に SpawnInFront() を直接確認できるようにするカスタムエディター。
    /// </summary>
    [CustomEditor(typeof(WhiteboardSpawner))]
    sealed class WhiteboardSpawnerEditor : Editor
    {
        public override void OnInspectorGUI()
        {
            DrawDefaultInspector();
            EditorGUILayout.Space(6f);

            var spawner = (WhiteboardSpawner)target;
            using (new EditorGUI.DisabledScope(!Application.isPlaying))
            {
                if (GUILayout.Button("正面にホワイトボードを出す (SpawnInFront)"))
                    spawner.SpawnInFront();
            }

            if (!Application.isPlaying)
                EditorGUILayout.HelpBox("PlayMode 中に上のボタンまたはメニュー（KomariAR > Whiteboard）から SpawnInFront() を確認できます。", MessageType.Info);
        }
    }
}
