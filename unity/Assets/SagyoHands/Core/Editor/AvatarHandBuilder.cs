using System;
using System.Collections.Generic;
using System.Linq;
using Unity.XR.CoreUtils;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.XR.Hands;

namespace Sagyo.Hands.EditorTools
{
    /// <summary>
    /// メニュー「Tools > Sagyo Hands」。
    ///  ・シーンに手を追加: XR Origin の下に AvatarHands プレハブを置き、XR Hands サンプルのデバッグ表示を切る
    ///  ・手モデルを再生成: XR Hands の HandVisualizer サンプルの手 (LeftHand.fbx / RightHand.fbx) を
    ///    アバター風に整形して Meshes / Prefabs / Materials を作り直す。リグ (ボーンの名前と軸) は元のまま。
    /// </summary>
    public static class AvatarHandBuilder
    {
        // ---- 形の調整値 (指の太さの倍率。根元 → 先) ----
        const float ProximalA = 0.95f, ProximalB = 0.89f;
        const float IntermediateA = 0.89f, IntermediateB = 0.85f;
        const float DistalA = 0.85f, DistalB = 0.76f;
        const float ThumbProximalA = 0.96f, ThumbProximalB = 0.90f;
        const float ThumbDistalA = 0.90f, ThumbDistalB = 0.80f;
        const float FingerLength = 1.06f;      // 指を少し長く
        const float CuffLength = 0.065f;       // 袖口の長さ (m)

        static readonly string[] Fingers = { "Index", "Middle", "Ring", "Little" };

        static string Root()
        {
            foreach (var guid in AssetDatabase.FindAssets("AvatarHandBuilder t:MonoScript"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                const string tail = "/Core/Editor/AvatarHandBuilder.cs";
                if (path.EndsWith(tail)) return path.Substring(0, path.Length - tail.Length);
            }
            throw new Exception("SagyoHands フォルダが見つかりません。");
        }

        // ------------------------------------------------------------------ scene setup
        [MenuItem("Tools/Sagyo Hands/シーンに手を追加 (アバター風)")]
        public static void AddAvatarToScene() => AddToScene("/Avatar/Prefabs/AvatarHands.prefab");

        [MenuItem("Tools/Sagyo Hands/シーンに手を追加 (透明ホワイト)")]
        public static void AddGhostToScene() => AddToScene("/Ghost/Prefabs/GhostHands.prefab");

        static void AddToScene(string prefabPath)
        {
            var prefab = AssetDatabase.LoadAssetAtPath<GameObject>(Root() + prefabPath);
            if (prefab == null) throw new Exception(prefabPath + " が見つかりません (この種類のフォルダが入っていません)。");

            var origin = UnityEngine.Object.FindAnyObjectByType<XROrigin>();
            Transform parent = null;
            if (origin != null)
                parent = origin.CameraFloorOffsetObject != null ? origin.CameraFloorOffsetObject.transform : origin.transform;
            else
                Debug.LogWarning("[Sagyo Hands] シーンに XR Origin がありません。ルートに置きます。");

            // すでに別の種類の手が置いてあれば入れ替える
            GameObject go = null;
            var seen = new HashSet<GameObject>();
            foreach (var d in UnityEngine.Object.FindObjectsByType<AvatarHandDriver>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                var r = PrefabUtility.GetOutermostPrefabInstanceRoot(d.gameObject);
                if (r == null) r = d.gameObject;
                if (!seen.Add(r)) continue;
                if (PrefabUtility.GetCorrespondingObjectFromSource(r) == prefab) go = r;
                else Undo.DestroyObjectImmediate(r);
            }
            if (go == null)
            {
                go = (GameObject)PrefabUtility.InstantiatePrefab(prefab);
                Undo.RegisterCreatedObjectUndo(go, "Add Hands");
                if (parent != null) go.transform.SetParent(parent, false);
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
            }

            // XR Hands サンプルの HandVisualizer が出す手メッシュ / デバッグ関節を消す (二重表示防止)
            int changed = 0;
            foreach (var mb in UnityEngine.Object.FindObjectsByType<MonoBehaviour>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (mb == null || mb.GetType().Name != "HandVisualizer") continue;
                var so = new SerializedObject(mb);
                foreach (var prop in new[] { "m_DrawMeshes", "m_DebugDrawJoints" })
                {
                    var p = so.FindProperty(prop);
                    if (p != null && p.boolValue) { p.boolValue = false; changed++; }
                }
                so.ApplyModifiedProperties();
            }
            EditorSceneManager.MarkSceneDirty(go.scene);
            Selection.activeGameObject = go;
            Debug.Log("[Sagyo Hands] 手を配置しました" + (changed > 0 ? "。サンプルの Hand Visualizer の表示を " + changed + " 項目オフにしました。" : "。"));
        }

        // ------------------------------------------------------------------ regenerate
        [MenuItem("Tools/Sagyo Hands/手モデルを再生成 (要 XR Hands HandVisualizer サンプル)")]
        public static void BuildAll()
        {
            string root = Root();
            foreach (var v in new[] { "Avatar", "Ghost" })
            {
                if (!AssetDatabase.IsValidFolder(root + "/" + v)) AssetDatabase.CreateFolder(root, v);
                foreach (var f in new[] { "Meshes", "Materials", "Prefabs" })
                    if (!AssetDatabase.IsValidFolder(root + "/" + v + "/" + f)) AssetDatabase.CreateFolder(root + "/" + v, f);
            }

            var skin = BuildMaterials(root, out var cuff);
            Pair(root + "/Avatar/Prefabs/AvatarHands.prefab", "AvatarHands",
                BuildHand(root, true, false, skin, cuff), BuildHand(root, false, false, skin, cuff));

            // 透明ホワイト (システム標準の手に近い見た目)
            var ghost = MatAt(root + "/Ghost/Materials/HandGhost_White.mat", "Sagyo/GhostHand", m =>
            {
                m.SetColor("_FillColor", new Color(0.93f, 0.95f, 0.98f, 0.16f));
                m.SetFloat("_EdgePower", 2.0f); m.SetFloat("_EdgeWidth", 0.5f);
                m.SetColor("_EdgeColor", new Color(1f, 1f, 1f, 0.95f));
                m.renderQueue = (int)UnityEngine.Rendering.RenderQueue.Transparent;
            });
            Pair(root + "/Ghost/Prefabs/GhostHands.prefab", "GhostHands",
                BuildHand(root, true, true, ghost, null), BuildHand(root, false, true, ghost, null));
            AssetDatabase.SaveAssets();
            Debug.Log("[Sagyo Hands] 手モデルを生成しました: " + root);
        }

        static void Pair(string path, string name, GameObject left, GameObject right)
        {
            var both = new GameObject(name);
            ((GameObject)PrefabUtility.InstantiatePrefab(left)).transform.SetParent(both.transform, false);
            ((GameObject)PrefabUtility.InstantiatePrefab(right)).transform.SetParent(both.transform, false);
            PrefabUtility.SaveAsPrefabAsset(both, path);
            UnityEngine.Object.DestroyImmediate(both);
        }

        static Material Mat(string root, string name, Action<Material> setup) =>
            MatAt(root + "/Avatar/Materials/" + name + ".mat", "Sagyo/AvatarHand", m =>
            {
                setup(m);
                m.SetShaderPassEnabled("SRPDefaultUnlit", m.GetFloat("_OutlineWidth") > 0.001f);
            });

        static Material MatAt(string path, string shaderName, Action<Material> setup)
        {
            var shader = Shader.Find(shaderName);
            if (shader == null) throw new Exception("Shader '" + shaderName + "' が見つかりません。");
            var m = AssetDatabase.LoadAssetAtPath<Material>(path);
            bool isNew = m == null;
            if (isNew) m = new Material(shader); else m.shader = shader;
            setup(m);
            m.enableInstancing = true;
            if (isNew) AssetDatabase.CreateAsset(m, path); else EditorUtility.SetDirty(m);
            return m;
        }

        static Color C(float r, float g, float b) => new Color(r, g, b, 1);

        static Material BuildMaterials(string root, out Material cuff)
        {
            // 標準: lilToon の肌設定に近い、やわらかい影 + 細い輪郭線
            var skin = Mat(root, "HandSkin_VRC", m =>
            {
                m.SetColor("_BaseColor", C(1.00f, 0.89f, 0.84f));
                m.SetColor("_ShadeColor", C(1.00f, 0.80f, 0.77f));
                m.SetColor("_Shade2Color", C(0.95f, 0.72f, 0.72f));
                m.SetFloat("_ShadeBorder", 0.48f); m.SetFloat("_ShadeBlur", 0.12f);
                m.SetFloat("_RimStrength", 0.25f);
                m.SetFloat("_NailStrength", 0.6f);
                m.SetColor("_OutlineColor", C(0.45f, 0.26f, 0.24f));
                m.SetFloat("_OutlineWidth", 0.7f);
            });
            // 線画タイプ: ベタ塗り + 太めの黒い輪郭線
            Mat(root, "HandSkin_Line", m =>
            {
                m.SetColor("_BaseColor", C(0.89f, 0.69f, 0.56f));
                m.SetColor("_ShadeColor", C(0.90f, 0.80f, 0.78f));
                m.SetColor("_Shade2Color", C(0.90f, 0.80f, 0.78f));
                m.SetFloat("_ShadeBorder", 0.30f); m.SetFloat("_ShadeBlur", 0.01f);
                m.SetFloat("_Shade2Border", 0.0f); m.SetFloat("_Shade2Blur", 0.01f);
                m.SetFloat("_RimStrength", 0f);
                m.SetFloat("_NailStrength", 0f);
                m.SetColor("_OutlineColor", C(0.13f, 0.08f, 0.07f));
                m.SetFloat("_OutlineWidth", 1.5f);
            });
            // やわらかタイプ: 輪郭線なし + 色白 + 爪あり
            Mat(root, "HandSkin_Soft", m =>
            {
                m.SetColor("_BaseColor", C(1.00f, 0.91f, 0.87f));
                m.SetColor("_ShadeColor", C(1.00f, 0.82f, 0.80f));
                m.SetColor("_Shade2Color", C(0.96f, 0.74f, 0.76f));
                m.SetFloat("_ShadeBorder", 0.50f); m.SetFloat("_ShadeBlur", 0.25f);
                m.SetFloat("_RimStrength", 0.35f);
                m.SetFloat("_NailStrength", 0.9f);
                m.SetFloat("_OutlineWidth", 0f);
            });
            cuff = Mat(root, "HandCuff", m =>
            {
                m.SetColor("_BaseColor", C(0.96f, 0.93f, 0.87f));
                m.SetColor("_ShadeColor", C(0.86f, 0.83f, 0.88f));
                m.SetColor("_Shade2Color", C(0.76f, 0.72f, 0.80f));
                m.SetFloat("_RimStrength", 0.1f);
                m.SetFloat("_NailStrength", 0f);
                m.SetColor("_OutlineColor", C(0.36f, 0.31f, 0.33f));
                m.SetFloat("_OutlineWidth", 0.7f);
            });
            return skin;
        }

        static string FindSample(string file)
        {
            string stem = System.IO.Path.GetFileNameWithoutExtension(file);
            foreach (var guid in AssetDatabase.FindAssets(stem + " t:Model"))
            {
                var path = AssetDatabase.GUIDToAssetPath(guid);
                if (path.EndsWith("/" + file)) return path;
            }
            throw new Exception(file + " が見つかりません。Package Manager > XR Hands > Samples > HandVisualizer をインポートしてください。");
        }

        struct Seg { public bool valid; public Vector3 a, dir; public float len, s0, s1, stretch0; }

        static GameObject BuildHand(string root, bool left, bool ghost, Material skin, Material cuffMat)
        {
            string name = (ghost ? "GhostHand_" : "AvatarHand_") + (left ? "L" : "R");
            string dir = root + (ghost ? "/Ghost" : "/Avatar");
            var src = AssetDatabase.LoadAssetAtPath<GameObject>(FindSample(left ? "LeftHand.fbx" : "RightHand.fbx"));
            var inst = UnityEngine.Object.Instantiate(src);
            inst.transform.SetPositionAndRotation(Vector3.zero, Quaternion.identity);
            var srcSmr = inst.GetComponentInChildren<SkinnedMeshRenderer>();
            var mesh = UnityEngine.Object.Instantiate(srcSmr.sharedMesh);
            mesh.name = name;
            var bones = srcSmr.bones;
            var bind = mesh.bindposes;
            var meshToWorld = srcSmr.transform.localToWorldMatrix;

            var index = new Dictionary<string, int>();
            for (int i = 0; i < bones.Length; i++) index[bones[i].name.Substring(2)] = i;      // "L_IndexTip" -> "IndexTip"
            Vector3 BonePos(int i) => bind[i].inverse.MultiplyPoint3x4(Vector3.zero);          // メッシュ空間でのボーン位置

            // ---- 1) 指を細く・先細りにする (ボーン軸からの距離を縮める)
            var segs = new Seg[bones.Length];
            void Add(string bone, string next, float s0, float s1)
            {
                int b = index[bone], n = index[next];
                Vector3 a = BonePos(b), d = BonePos(n) - a;
                segs[b] = new Seg { valid = true, a = a, dir = d.normalized, len = d.magnitude, s0 = s0, s1 = s1 };
            }
            void AddTip(string tip, string distal)
            {
                var s = segs[index[distal]];
                segs[index[tip]] = new Seg { valid = true, a = BonePos(index[tip]), dir = s.dir, len = s.len, s0 = s.s1, s1 = s.s1 * 0.9f };
            }
            foreach (var f in Fingers)
            {
                Add(f + "Proximal", f + "Intermediate", ProximalA, ProximalB);
                Add(f + "Intermediate", f + "Distal", IntermediateA, IntermediateB);
                Add(f + "Distal", f + "Tip", DistalA, DistalB);
                AddTip(f + "Tip", f + "Distal");
            }
            Add("ThumbProximal", "ThumbDistal", ThumbProximalA, ThumbProximalB);
            Add("ThumbDistal", "ThumbTip", ThumbDistalA, ThumbDistalB);
            AddTip("ThumbTip", "ThumbDistal");

            var original = mesh.vertices;
            var verts = (Vector3[])original.Clone();
            var weights = mesh.boneWeights;
            for (int i = 0; i < verts.Length; i++)
            {
                var w = weights[i];
                Vector3 acc = Vector3.zero; float sum = 0;
                void Acc(int b, float wt)
                {
                    if (wt <= 0) return;
                    sum += wt;
                    var s = segs[b];
                    if (!s.valid) { acc += original[i] * wt; return; }
                    float t = Vector3.Dot(original[i] - s.a, s.dir) / s.len;
                    Vector3 q = s.a + s.dir * (t * s.len);
                    float k = ghost ? 1f : Mathf.Lerp(s.s0, s.s1, Mathf.Clamp01(t));
                    acc += (q + (original[i] - q) * k) * wt;
                }
                Acc(w.boneIndex0, w.weight0); Acc(w.boneIndex1, w.weight1); Acc(w.boneIndex2, w.weight2); Acc(w.boneIndex3, w.weight3);
                if (sum > 0) verts[i] = acc / sum;
            }

            // ---- 2) なめらかな法線 (UV の継ぎ目で割れないよう、同じ位置の頂点はまとめる)
            var tris = mesh.triangles;
            float q5 = 1f / Mathf.Max(1e-9f, mesh.bounds.size.magnitude * 1e-5f);
            Vector3Int Key(Vector3 p) => new Vector3Int(Mathf.RoundToInt(p.x * q5), Mathf.RoundToInt(p.y * q5), Mathf.RoundToInt(p.z * q5));
            var accN = new Dictionary<Vector3Int, Vector3>();
            for (int t = 0; t < tris.Length; t += 3)
            {
                Vector3 n = Vector3.Cross(verts[tris[t + 1]] - verts[tris[t]], verts[tris[t + 2]] - verts[tris[t]]);
                for (int k = 0; k < 3; k++)
                {
                    var key = Key(original[tris[t + k]]);
                    accN.TryGetValue(key, out var cur);
                    accN[key] = cur + n;
                }
            }
            var normals = new Vector3[verts.Length];
            for (int i = 0; i < verts.Length; i++) normals[i] = accN[Key(original[i])].normalized;

            // ---- 3) 爪マスク (頂点カラー R): 指先の、手の甲側
            var colors = new Color[verts.Length];
            Vector3 wristPos = BonePos(index["Wrist"]);
            Vector3 backDir = (wristPos - BonePos(index["MiddleProximal"])).normalized;
            float dEnd = original.Max(p => Vector3.Dot(p - wristPos, backDir));
            var nailBones = new Dictionary<int, int>();   // bone index -> distal bone index
            foreach (var f in Fingers.Concat(new[] { "Thumb" }))
            {
                nailBones[index[f + "Distal"]] = index[f + "Distal"];
                nailBones[index[f + "Tip"]] = index[f + "Distal"];
            }
            for (int i = 0; i < verts.Length; i++)
            {
                var w = weights[i];
                float m = 0;
                void Nail(int b, float wt)
                {
                    if (wt <= 0 || !nailBones.TryGetValue(b, out int distal)) return;
                    var s = segs[distal];
                    Vector3 up = bind[distal].inverse.MultiplyVector(Vector3.up).normalized;
                    float t = Vector3.Dot(original[i] - s.a, s.dir) / s.len;
                    float along = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.28f, 0.48f, t)) * (1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.97f, 1.12f, t)));
                    float dorsal = Mathf.SmoothStep(0, 1, Mathf.InverseLerp(0.45f, 0.75f, Vector3.Dot(normals[i], up)));
                    m += wt * along * dorsal;
                }
                Nail(w.boneIndex0, w.weight0); Nail(w.boneIndex1, w.weight1); Nail(w.boneIndex2, w.weight2); Nail(w.boneIndex3, w.weight3);
                // G = 手首フェード (透明ホワイト用): 手首の切り口に向かって 1 → 0
                float dw = Vector3.Dot(original[i] - wristPos, backDir);
                float fade = 1 - Mathf.SmoothStep(0, 1, Mathf.InverseLerp(dEnd - 0.060f, dEnd - 0.004f, dw));
                colors[i] = new Color(ghost ? 0 : Mathf.Clamp01(m), fade, 0, 1);
            }

            mesh.vertices = verts;
            mesh.normals = normals;
            mesh.colors = colors;
            mesh.tangents = null;
            mesh.RecalculateBounds();
            mesh = SaveMesh(mesh, dir + "/Meshes/" + name + ".asset");

            // ---- 4) プレハブ組み立て (ボーン階層は FBX のものをそのまま使う)
            var go = new GameObject(name);
            var wrist = bones[index["Wrist"]];
            wrist.SetParent(go.transform, true);

            // 指を少し長く: 指のボーンをローカルで伸ばす (回転だけ流すドライバーなのでこの体型が保たれる)
            foreach (var f in Fingers)
                foreach (var j in new[] { "Proximal", "Intermediate", "Distal" })
                    bones[index[f + j]].localScale = new Vector3(1, 1, 1);
            if (!ghost && !Mathf.Approximately(FingerLength, 1f))
                foreach (var f in Fingers)
                    bones[index[f + "Proximal"]].localScale = Vector3.one * FingerLength;

            var meshGo = new GameObject("HandMesh");
            meshGo.transform.SetParent(go.transform, false);
            var smr = meshGo.AddComponent<SkinnedMeshRenderer>();
            smr.sharedMesh = mesh;
            smr.bones = bones;
            smr.rootBone = wrist;
            smr.sharedMaterial = skin;
            smr.updateWhenOffscreen = true;
            Quiet(smr);

            // ---- 5) 袖口 (手首の切り口を隠す。透明ホワイトは手首フェードなので不要)
            if (!ghost)
            {
                var cuffMesh = SaveMesh(BuildCuff(name + "_Cuff", verts, meshToWorld, wrist, bones[index["MiddleProximal"]]), dir + "/Meshes/" + name + "_Cuff.asset");
                var cuffGo = new GameObject("Cuff");
                cuffGo.transform.SetParent(wrist, false);
                cuffGo.AddComponent<MeshFilter>().sharedMesh = cuffMesh;
                var cuffR = cuffGo.AddComponent<MeshRenderer>();
                cuffR.sharedMaterial = cuffMat;
                Quiet(cuffR);
            }

            var driver = go.AddComponent<AvatarHandDriver>();
            driver.handedness = left ? Handedness.Left : Handedness.Right;
            driver.wrist = wrist;
            driver.joints = new Transform[0];
            driver.EnsureJoints();

            UnityEngine.Object.DestroyImmediate(inst);
            var prefab = PrefabUtility.SaveAsPrefabAsset(go, dir + "/Prefabs/" + name + ".prefab");
            UnityEngine.Object.DestroyImmediate(go);
            return prefab;
        }

        static void Quiet(Renderer r)
        {
            r.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            r.receiveShadows = false;
            r.lightProbeUsage = UnityEngine.Rendering.LightProbeUsage.Off;
            r.reflectionProbeUsage = UnityEngine.Rendering.ReflectionProbeUsage.Off;
        }

        static Mesh SaveMesh(Mesh mesh, string path)
        {
            var existing = AssetDatabase.LoadAssetAtPath<Mesh>(path);
            if (existing == null) { AssetDatabase.CreateAsset(mesh, path); return mesh; }
            string n = mesh.name;
            EditorUtility.CopySerialized(mesh, existing);
            existing.name = n;
            EditorUtility.SetDirty(existing);
            return existing;
        }

        static Mesh BuildCuff(string name, Vector3[] handVerts, Matrix4x4 meshToWorld, Transform wrist, Transform middle)
        {
            Vector3 wp = wrist.position;
            Vector3 back = (wp - middle.position).normalized;          // 前腕方向
            Vector3 u = Vector3.ProjectOnPlane(wrist.right, back).normalized;
            Vector3 v = Vector3.Cross(back, u);

            var world = handVerts.Select(p => meshToWorld.MultiplyPoint3x4(p)).ToArray();
            float dEnd = world.Max(p => Vector3.Dot(p - wp, back));
            var section = world.Where(p => Vector3.Dot(p - wp, back) > dEnd - 0.030f).ToArray();
            Vector3 avg = section.Aggregate(Vector3.zero, (a, p) => a + p) / section.Length;
            Vector3 c0 = avg - back * Vector3.Dot(avg - wp, back);     // 軸上 (d = 0) の中心
            float ru = section.Max(p => Mathf.Abs(Vector3.Dot(p - c0, u)));
            float rv = section.Max(p => Mathf.Abs(Vector3.Dot(p - c0, v)));

            const int N = 28;
            var vs = new List<Vector3>(); var ts = new List<int>();
            int Ring(float d, float s)
            {
                int start = vs.Count;
                for (int i = 0; i < N; i++)
                {
                    float a = i * Mathf.PI * 2 / N;
                    vs.Add(c0 + back * d + u * (ru * s * Mathf.Cos(a)) + v * (rv * s * Mathf.Sin(a)));
                }
                return start;
            }
            void Tri(int a, int b, int c, Vector3 outward)
            {
                Vector3 n = Vector3.Cross(vs[b] - vs[a], vs[c] - vs[a]);
                if (Vector3.Dot(n, outward) < 0) { ts.Add(a); ts.Add(c); ts.Add(b); } else { ts.Add(a); ts.Add(b); ts.Add(c); }
            }
            void Strip(int r0, int r1, Func<Vector3, Vector3> outward)
            {
                for (int i = 0; i < N; i++)
                {
                    int j = (i + 1) % N;
                    Vector3 o = outward((vs[r0 + i] + vs[r1 + j]) * 0.5f);
                    Tri(r0 + i, r0 + j, r1 + j, o);
                    Tri(r0 + i, r1 + j, r1 + i, o);
                }
            }
            Vector3 Radial(Vector3 p) => Vector3.ProjectOnPlane(p - c0, back);

            float d0 = dEnd - 0.030f, d3 = dEnd - 0.030f + CuffLength;
            // 手側のふち (肌との隙間をふさぐ)
            Strip(Ring(d0 + 0.002f, 0.90f), Ring(d0, 1.14f), p => -back);
            // 本体 (少し広がる)
            int b0 = Ring(d0, 1.14f), b1 = Ring(d0 + 0.012f, 1.24f), b2 = Ring(Mathf.Lerp(d0, d3, 0.6f), 1.34f), b3 = Ring(d3, 1.42f);
            Strip(b0, b1, Radial); Strip(b1, b2, Radial); Strip(b2, b3, Radial);
            // 腕側のふた
            int capRing = Ring(d3, 1.42f);
            int center = vs.Count; vs.Add(c0 + back * d3);
            for (int i = 0; i < N; i++) Tri(capRing + i, capRing + (i + 1) % N, center, back);

            var mesh = new Mesh { name = name };
            mesh.SetVertices(vs.Select(p => wrist.InverseTransformPoint(p)).ToList());
            mesh.SetTriangles(ts, 0);
            mesh.SetColors(Enumerable.Repeat(new Color(0, 0, 0, 1), vs.Count).ToList());
            mesh.RecalculateNormals();
            mesh.RecalculateBounds();
            return mesh;
        }
    }
}
