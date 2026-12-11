using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace Nspire.Character.Editor
{
    /// <summary>
    /// モデル (FBX) から、マテリアル・プレハブ・デモシーンを作り直す。
    /// メニュー: Tools > !nspire > Rebuild Character Assets
    /// FBX を Blender から書き出し直したときに実行する。
    /// </summary>
    public static class NspireBuilder
    {
        const string CharFbx = "Nspire_Character.fbx";
        const string LidFbx = "Nspire_HatchLid.fbx";

        static string Root
        {
            get
            {
                foreach (var g in AssetDatabase.FindAssets("Nspire_Character t:Model"))
                {
                    var p = AssetDatabase.GUIDToAssetPath(g);
                    if (p.EndsWith("/Models/" + CharFbx)) return p.Substring(0, p.Length - ("/Models/" + CharFbx).Length);
                }
                throw new System.Exception("Models/Nspire_Character.fbx が見つかりません");
            }
        }

        [MenuItem("Tools/!nspire/Rebuild Character Assets")]
        public static void BuildAll()
        {
            if (!ConfirmLeaveScene()) return;
            string root = Root;
            foreach (var sub in new[] { "Materials", "Prefabs", "Demo" }) EnsureFolder(root, sub);
            var mats = BuildMaterials(root);
            ConfigureModel($"{root}/Models/{CharFbx}", mats);
            ConfigureModel($"{root}/Models/{LidFbx}", mats);
            var dims = ReadDims($"{root}/Models/dims.json");
            var charPrefab = BuildCharacterPrefab(root);
            var hatchPrefab = BuildHatchPrefab(root, charPrefab, mats, dims);
            BuildDemoScene(root, hatchPrefab, mats);
            AssetDatabase.SaveAssets();
            Debug.Log("[NSP] Rebuild done: " + root);
        }

        /// <summary>開いているシーンに保存していない変更があれば、保存するか聞く。やめるときは false。</summary>
        internal static bool ConfirmLeaveScene() =>
            Application.isBatchMode || EditorSceneManager.SaveCurrentModifiedScenesIfUserWantsTo();

        static void EnsureFolder(string root, string sub)
        {
            if (!AssetDatabase.IsValidFolder($"{root}/{sub}")) AssetDatabase.CreateFolder(root, sub);
        }

        // ------------------------------------------------------------------ materials
        static Dictionary<string, Material> BuildMaterials(string root)
        {
            var result = new Dictionary<string, Material>();
            string json = File.ReadAllText($"{root}/Models/materials.json");
            var rx = new Regex("\"(?<n>[^\"]+)\"\\s*:\\s*\\{\\s*\"color\"\\s*:\\s*\\[(?<c>[^\\]]+)\\]\\s*,\\s*\"roughness\"\\s*:\\s*(?<r>[-0-9.eE]+)\\s*,\\s*\"metallic\"\\s*:\\s*(?<m>[-0-9.eE]+)");
            var lit = Shader.Find("Universal Render Pipeline/Lit");
            foreach (Match mt in rx.Matches(json))
            {
                var c = mt.Groups["c"].Value.Split(',');
                var lin = new Color(F(c[0]), F(c[1]), F(c[2]), 1f);
                float rough = F(mt.Groups["r"].Value), metal = F(mt.Groups["m"].Value);
                var m = GetOrCreateMat($"{root}/Materials/{mt.Groups["n"].Value}.mat", lit);
                m.SetColor("_BaseColor", lin.gamma);           // Blender の色はリニア → Unity の色は sRGB で指定
                m.SetFloat("_Smoothness", Mathf.Clamp01(1f - rough) * 0.7f);
                m.SetFloat("_Metallic", metal);
                EditorUtility.SetDirty(m);
                result[mt.Groups["n"].Value] = m;
            }
            var lid = GetOrCreateMat($"{root}/Materials/Nspire_HatchLid.mat", lit);
            lid.SetColor("_BaseColor", new Color(0.92f, 0.92f, 0.9f));
            lid.SetFloat("_Smoothness", 0.25f);
            result["Nspire_HatchLid"] = lid;

            var pit = GetOrCreateMat($"{root}/Materials/Nspire_HolePit.mat", Shader.Find("Universal Render Pipeline/Unlit"));
            pit.SetColor("_BaseColor", new Color(0.05f, 0.05f, 0.06f));
            result["Nspire_HolePit"] = pit;

            var mask = GetOrCreateMat($"{root}/Materials/Nspire_DepthMask.mat", Shader.Find("Nspire/DepthMask"));
            mask.renderQueue = (int)RenderQueue.Geometry - 10;
            result["Nspire_DepthMask"] = mask;

            var win = GetOrCreateMat($"{root}/Materials/Nspire_Window.mat", Shader.Find("Universal Render Pipeline/Unlit"));
            win.SetColor("_BaseColor", Color.white);
            win.SetFloat("_Cull", 0f);                               // 裏からも見える (ニュルンと曲がる途中で裏が見えるため)
            result["Nspire_Window"] = win;

            var demo = GetOrCreateMat($"{root}/Demo/Nspire_DemoDesk.mat", lit);
            demo.SetColor("_BaseColor", new Color(0.62f, 0.55f, 0.47f));
            demo.SetFloat("_Smoothness", 0.2f);
            demo.renderQueue = (int)RenderQueue.Geometry - 10;     // マスクと同じ順番で描く (下にいるキャラを隠す)
            result["Nspire_DemoDesk"] = demo;
            foreach (var m in result.Values) EditorUtility.SetDirty(m);
            AssetDatabase.SaveAssets();
            return result;
        }

        static float F(string s) => float.Parse(s.Trim(), System.Globalization.CultureInfo.InvariantCulture);

        static Material GetOrCreateMat(string path, Shader shader)
        {
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (!m)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                m = new Material(shader);
                AssetDatabase.CreateAsset(m, path);
            }
            else if (m.shader != shader) m.shader = shader;
            return m;
        }

        // ------------------------------------------------------------------ model import
        static void ConfigureModel(string path, Dictionary<string, Material> mats)
        {
            var imp = (ModelImporter)AssetImporter.GetAtPath(path);
            imp.importCameras = false;
            imp.importLights = false;
            imp.importAnimation = false;
            // スキン (骨) を残すため Generic。Avatar は作らない (動きはスクリプトで骨を直接回す)
            imp.animationType = ModelImporterAnimationType.Generic;
            imp.avatarSetup = ModelImporterAvatarSetup.NoAvatar;
            imp.optimizeGameObjects = false;
            imp.importBlendShapes = false;
            imp.isReadable = false;
            imp.meshCompression = ModelImporterMeshCompression.Off;
            imp.materialImportMode = ModelImporterMaterialImportMode.ImportViaMaterialDescription;
            imp.materialLocation = ModelImporterMaterialLocation.InPrefab;
            foreach (var kv in mats)
                imp.AddRemap(new AssetImporter.SourceAssetIdentifier(typeof(Material), kv.Key), kv.Value);
            imp.SaveAndReimport();
        }

        // ------------------------------------------------------------------ dims
        class Dims
        {
            public float lidSize = 0.2622f, lidThickness = 0.0298f, lidTopBelow = 0.0051f, hover = 0.2954f, height = 0.25f;
        }

        static Dims ReadDims(string path)
        {
            var d = new Dims();
            if (!File.Exists(path)) return d;
            string j = File.ReadAllText(path);
            var ls = Regex.Match(j, "\"lid_size\"\\s*:\\s*\\[(?<v>[^\\]]+)\\]");
            if (ls.Success)
            {
                var v = ls.Groups["v"].Value.Split(',');
                d.lidSize = F(v[0]);
                d.lidThickness = F(v[2]);
            }
            d.lidTopBelow = Num(j, "lid_top_below_floor", d.lidTopBelow);
            d.hover = Num(j, "hover_tail_tip_above_floor", d.hover);
            d.height = Num(j, "char_height", d.height);
            return d;
        }

        static float Num(string j, string key, float def)
        {
            var m = Regex.Match(j, "\"" + key + "\"\\s*:\\s*(?<v>[-0-9.eE]+)");
            return m.Success ? F(m.Groups["v"].Value) : def;
        }

        // ------------------------------------------------------------------ prefabs
        static GameObject BuildCharacterPrefab(string root)
        {
            var model = AssetDatabase.LoadAssetAtPath<GameObject>($"{root}/Models/{CharFbx}");
            var go = new GameObject("NspireCharacter");
            var visual = new GameObject("Visual").transform;
            visual.SetParent(go.transform, false);
            var inst = (GameObject)PrefabUtility.InstantiatePrefab(model, visual);
            inst.name = "Model";

            var c = go.AddComponent<NspireCharacter>();
            c.visual = visual;
            c.eyesMaru = Find(inst.transform, "Nspire_Eyes_Maru")?.gameObject;
            c.eyesNikkori = Find(inst.transform, "Nspire_Eyes_Nikkori")?.gameObject;
            c.eyesGyu = Find(inst.transform, "Nspire_Eyes_Gyu")?.gameObject;
            c.tailBones = new[] { Find(inst.transform, "Tail_1"), Find(inst.transform, "Tail_2"), Find(inst.transform, "Tail_3") };
            c.armLeft = Find(inst.transform, "Arm_L");
            c.armRight = Find(inst.transform, "Arm_R");
            c.handLeft = Find(inst.transform, "Hand_L");
            c.handRight = Find(inst.transform, "Hand_R");
            c.bagFlap = Find(inst.transform, "BagFlap");
            c.bagMouth = Find(inst.transform, "BagMouth");
            c.bagFlapAxis = Find(inst.transform, "BagFlapAxis");
            c.bagFront = Find(inst.transform, "BagFront");
            c.head = Find(inst.transform, "Head");
            c.handBallRight = Find(inst.transform, "HandBall_R");
            c.handBallLeft = Find(inst.transform, "HandBall_L");
            go.AddComponent<NspireTouch>().character = c;
            var bag = go.AddComponent<NspireBagPresenter>();
            bag.character = c;
            bag.windowMaterial = AssetDatabase.LoadAssetAtPath<Material>($"{root}/Materials/Nspire_Window.mat");
            foreach (var an in inst.GetComponentsInChildren<Animator>(true)) Object.DestroyImmediate(an);
            foreach (var smr in inst.GetComponentsInChildren<SkinnedMeshRenderer>(true))
            {
                smr.updateWhenOffscreen = false;
                smr.localBounds = new Bounds(Vector3.zero, new Vector3(0.7f, 0.7f, 0.7f)); // しっぽが揺れても消えないよう広めに
                smr.skinnedMotionVectors = false;
                // 体は袖口がなめらかに曲がるよう 4 本 (袖の付け根で 体・腕・袖口 2 本)、目は 2 本
                smr.quality = smr.name == "Nspire_Body" ? SkinQuality.Bone4 : SkinQuality.Bone2;
            }
            // 右の袖の物理 (当たったところで押されて変形)
            var sleeve = go.AddComponent<NspireSleevePhysics>();
            c.sleevePhysics = sleeve;
            NspireSleeveSetup.Setup(sleeve, c, inst.transform, $"{root}/Models/dims.json");
            c.SetExpression(NspireExpression.Maru);
            var path = $"{root}/Prefabs/NspireCharacter.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            return prefab;
        }

        static GameObject BuildHatchPrefab(string root, GameObject charPrefab, Dictionary<string, Material> mats, Dims d)
        {
            var go = new GameObject("NspireHatch");
            var hinge = new GameObject("LidHinge").transform;
            hinge.SetParent(go.transform, false);
            hinge.localPosition = new Vector3(0f, -d.lidTopBelow, -d.lidSize * 0.5f);
            var lidModel = AssetDatabase.LoadAssetAtPath<GameObject>($"{root}/Models/{LidFbx}");
            var lid = (GameObject)PrefabUtility.InstantiatePrefab(lidModel, hinge);
            lid.name = "Lid";

            var ch = (GameObject)PrefabUtility.InstantiatePrefab(charPrefab, go.transform);
            ch.name = "Character";
            ch.transform.localPosition = new Vector3(0f, -0.27f, 0f);

            var h = go.AddComponent<NspireHatch>();
            h.character = ch.GetComponent<NspireCharacter>();
            h.lidHinge = hinge;
            h.holeSize = d.lidSize + 0.004f;
            h.hoverHeight = d.hover;
            h.characterHeight = d.height;
            h.depthMaskMaterial = mats["Nspire_DepthMask"];
            h.pitMaterial = mats["Nspire_HolePit"];
            h.callMark = go.AddComponent<NspireCallMark>();
            h.callMark.hatch = h;
            h.callMark.material = mats["Nspire_Mark"];
            var path = $"{root}/Prefabs/NspireHatch.prefab";
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, path);
            Object.DestroyImmediate(go);
            return prefab;
        }

        static Transform Find(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform c in t)
            {
                var r = Find(c, name);
                if (r) return r;
            }
            return null;
        }

        // ------------------------------------------------------------------ demo scene
        public const float DeskHeight = 0.75f;

        // 仮のウィンドウの絵 (タイトルバー + 画像の枠 + 文字の行)
        static Texture[] BuildDemoWindowTextures(string root)
        {
            var accents = new[] { new Color(0.40f, 0.62f, 0.95f), new Color(0.98f, 0.68f, 0.36f), new Color(0.47f, 0.80f, 0.56f) };
            var list = new List<Texture>();
            for (int k = 0; k < accents.Length; k++)
            {
                const int W = 512, H = 352;
                var tex = new Texture2D(W, H, TextureFormat.RGBA32, false);
                var px = new Color[W * H];
                Color bg = new Color(0.98f, 0.98f, 0.97f), bar = new Color(0.16f, 0.15f, 0.32f), line = new Color(0.78f, 0.79f, 0.82f), edge = new Color(0.55f, 0.56f, 0.62f);
                for (int y = 0; y < H; y++)
                    for (int x = 0; x < W; x++)
                    {
                        int yy = H - 1 - y;                       // 上から数えた行
                        Color c = bg;
                        if (yy < 44) c = bar;
                        if (yy >= 14 && yy < 30)
                            for (int d = 0; d < 3; d++)
                                if ((x - (24 + d * 24)) * (x - (24 + d * 24)) + (yy - 22) * (yy - 22) < 49) c = new Color(1f, 1f, 1f, 1f) * (0.55f + 0.15f * d);
                        if (yy >= 18 && yy < 26 && x > 110 && x < 300) c = new Color(0.45f, 0.44f, 0.62f);
                        if (yy >= 68 && yy < 300 && x >= 24 && x < 236)    // 画像の枠
                        {
                            float g = (float)(yy - 68) / 232f;
                            c = Color.Lerp(accents[k], accents[k] * 0.65f, g);
                            if ((x - 130) * (x - 130) + (yy - 150) * (yy - 150) < 900) c = Color.white * 0.95f;
                        }
                        for (int r = 0; r < 7; r++)                              // 文字の行
                        {
                            int ly = 76 + r * 32, len = r % 3 == 2 ? 140 : 220;
                            if (yy >= ly && yy < ly + 12 && x >= 260 && x < 260 + len) c = r == 0 ? accents[k] * 0.8f : line;
                        }
                        if (x < 3 || x >= W - 3 || y < 3 || y >= H - 3) c = edge;
                        px[y * W + x] = c;
                    }
                tex.SetPixels(px);
                tex.Apply();
                string path = $"{root}/Demo/Nspire_DemoWindow_{k + 1}.png";
                File.WriteAllBytes(path, tex.EncodeToPNG());
                Object.DestroyImmediate(tex);
                AssetDatabase.ImportAsset(path);
                var ti = (TextureImporter)AssetImporter.GetAtPath(path);
                ti.wrapMode = TextureWrapMode.Clamp;
                ti.mipmapEnabled = true;
                ti.SaveAndReimport();
                list.Add(AssetDatabase.LoadAssetAtPath<Texture2D>(path));
            }
            return list.ToArray();
        }

        static void BuildDemoScene(string root, GameObject hatchPrefab, Dictionary<string, Material> mats)
        {
            var scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);

            var camGo = new GameObject("Main Camera");
            camGo.tag = "MainCamera";
            var cam = camGo.AddComponent<Camera>();
            cam.clearFlags = CameraClearFlags.SolidColor;
            cam.backgroundColor = new Color(0.78f, 0.8f, 0.84f);
            cam.nearClipPlane = 0.02f;
            cam.fieldOfView = 50f;
            camGo.transform.position = new Vector3(0f, 1.36f, -1.05f);
            camGo.transform.LookAt(new Vector3(0f, DeskHeight + 0.33f, 0f));

            var lightGo = new GameObject("Directional Light");
            var light = lightGo.AddComponent<Light>();
            light.type = LightType.Directional;
            light.intensity = 1.2f;
            light.shadows = LightShadows.Soft;
            lightGo.transform.rotation = Quaternion.Euler(50f, -30f, 0f);
            RenderSettings.ambientMode = AmbientMode.Flat;
            RenderSettings.ambientLight = new Color(0.55f, 0.56f, 0.6f);

            var hatch = (GameObject)PrefabUtility.InstantiatePrefab(hatchPrefab);
            // 手前 (= forward) をカメラ側 (-Z) に向ける。フタは奥に開く
            hatch.transform.SetPositionAndRotation(new Vector3(0f, DeskHeight, 0f), Quaternion.Euler(0f, 180f, 0f));
            var h = hatch.GetComponent<NspireHatch>();
            h.surfaceMaterialOverride = mats["Nspire_DemoDesk"];   // デモでは机の面として見せる (本番は透明マスク)
            h.maskSize = 1.2f;

            var loop = new GameObject("DemoLoop").AddComponent<NspireDemoLoop>();
            loop.hatch = h;
            loop.windowTextures = BuildDemoWindowTextures(root);

            EditorSceneManager.SaveScene(scene, $"{root}/Demo/NspireDemo.unity");
        }
    }
}
