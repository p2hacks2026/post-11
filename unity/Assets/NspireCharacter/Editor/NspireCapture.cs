using System.IO;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace Nspire.Character.Editor
{
    /// <summary>
    /// 確認用: デモシーンで「出てくる → 表情 → 帰る」と「壁に置いた場合」を PNG に書き出す。
    /// 出力先: コマンドライン引数 -nspireOut <dir>、なければ プロジェクト/Temp/NspireCapture
    /// </summary>
    public static class NspireCapture
    {
        [MenuItem("Tools/!nspire/Capture Preview Images")]
        public static void Capture()
        {
            if (!NspireBuilder.ConfirmLeaveScene()) return;
            string outDir = Path.Combine(Directory.GetCurrentDirectory(), "Temp/NspireCapture");
            var args = System.Environment.GetCommandLineArgs();
            for (int i = 0; i < args.Length - 1; i++) if (args[i] == "-nspireOut") outDir = args[i + 1];
            Directory.CreateDirectory(outDir);

            var guid = AssetDatabase.FindAssets("NspireDemo t:Scene");
            EditorSceneManager.OpenScene(AssetDatabase.GUIDToAssetPath(guid[0]));
            var hatch = Object.FindAnyObjectByType<NspireHatch>();
            var cam = Camera.main;
            var ch = hatch.character;

            // バッチ実行ではフレームが進まないので、描画ごとにスキン (骨) を計算し直させる
            foreach (var smr in Object.FindObjectsByType<SkinnedMeshRenderer>(FindObjectsInactive.Include, FindObjectsSortMode.None))
                smr.forceMatrixRecalculationPerRender = true;
            // めり込み確認用: スキン後の体を部位ごとに OBJ で書き出す (Blender で当たりを数える)
            SkinnedMeshRenderer bodySmr = null;
            foreach (var r in ch.GetComponentsInChildren<SkinnedMeshRenderer>(true)) if (r.name == "Nspire_Body") bodySmr = r;
            string[] cat = null; int[] tris = null;
            if (bodySmr)
            {
                var sm = bodySmr.sharedMesh; var bw = sm.boneWeights; var bn = bodySmr.bones;
                cat = new string[sm.vertexCount];
                float W(int v, System.Func<string, bool> f)
                {
                    var w = bw[v]; float s = 0f;
                    if (f(bn[w.boneIndex0].name)) s += w.weight0; if (f(bn[w.boneIndex1].name)) s += w.weight1;
                    if (f(bn[w.boneIndex2].name)) s += w.weight2; if (f(bn[w.boneIndex3].name)) s += w.weight3;
                    return s;
                }
                var matOf = new string[sm.vertexCount];
                for (int si = 0; si < sm.subMeshCount; si++) foreach (var t in sm.GetTriangles(si)) matOf[t] = bodySmr.sharedMaterials[si].name;
                for (int v = 0; v < cat.Length; v++)
                {
                    if (W(v, n => n == "Hand_R" || n == "HandBall_R") > 0.5f) cat[v] = "hand";
                    else if (W(v, n => n == "Arm_R" || n.StartsWith("SleeveSoft_R")) > 0.5f) cat[v] = "sleeve";
                    else if (W(v, n => n == "BagFlap") > 0.99f) cat[v] = "lid";
                    else if (matOf[v] == "Nspire_BagStrap") cat[v] = "strap";
                    else if (W(v, n => n == "Body") > 0.99f) cat[v] = (matOf[v] == "Nspire_BagBody" || matOf[v] == "Nspire_Clasp") ? "bag" : "robe";
                    else if (W(v, n => n == "Head") > 0.99f) cat[v] = "head";
                }
                tris = sm.triangles;
            }
            void DumpObj(string name)
            {
                if (!bodySmr) return;
                var m = new Mesh(); bodySmr.BakeMesh(m, true);
                var vs = m.vertices;
                var sbo = new System.Text.StringBuilder();
                var inv = System.Globalization.CultureInfo.InvariantCulture;
                foreach (var v in vs) sbo.Append("v ").Append(v.x.ToString("0.######", inv)).Append(' ').Append(v.y.ToString("0.######", inv)).Append(' ').Append(v.z.ToString("0.######", inv)).Append('\n');
                foreach (var g in new[] { "sleeve", "hand", "lid", "bag", "strap", "robe", "head" })
                {
                    sbo.Append("o ").Append(g).Append('\n');
                    for (int t = 0; t < tris.Length; t += 3)
                        if (cat[tris[t]] == g && cat[tris[t + 1]] == g && cat[tris[t + 2]] == g)
                            sbo.Append("f ").Append(tris[t] + 1).Append(' ').Append(tris[t + 1] + 1).Append(' ').Append(tris[t + 2] + 1).Append('\n');
                }
                File.WriteAllText(Path.Combine(outDir, name + ".obj"), sbo.ToString());
                Object.DestroyImmediate(m);
            }
            void Shot(string name)
            {
                for (int k = 0; k < 3; k++) ch.Tick(1f / 60f);
                var rt = new RenderTexture(900, 900, 24);
                cam.targetTexture = rt;
                cam.Render();
                RenderTexture.active = rt;
                var tex = new Texture2D(900, 900, TextureFormat.RGB24, false);
                tex.ReadPixels(new Rect(0, 0, 900, 900), 0, 0);
                tex.Apply();
                File.WriteAllBytes(Path.Combine(outDir, name + ".png"), tex.EncodeToPNG());
                if ((name.StartsWith("bag_") || name.StartsWith("think_") || name.StartsWith("touch_") || name.StartsWith("arms_")) && !name.EndsWith("_up")) DumpObj(name);
                RenderTexture.active = null;
                cam.targetTexture = null;
                Object.DestroyImmediate(rt);
                Object.DestroyImmediate(tex);
            }

            foreach (var t in new[] { 0.15f, 0.3f, 0.9f, 1.4f, 1.8f, 2.4f })
            {
                hatch.PreviewOpen(t);
                Shot($"open_{t:0.00}");
            }
            ch.SetExpression(NspireExpression.Nikkori); Shot("expr_nikkori");
            ch.SetExpression(NspireExpression.Gyu); Shot("expr_gyu");
            ch.SetExpression(NspireExpression.Maru);
            // 手のぶらぶら (0.4 秒ごと)
            for (int k = 0; k < 6; k++)
            {
                for (int j = 0; j < 24; j++) ch.Tick(1f / 60f);
                Shot($"arms_{k}");
            }
            // バイバイ (0.25 秒ごと)
            ch.SetExpression(NspireExpression.Nikkori);
            ch.StartWave(2.2f);
            for (int k = 0; k < 10; k++)
            {
                for (int j = 0; j < 15; j++) ch.Tick(1f / 60f);
                Shot($"wave_{k}");
            }
            for (int j = 0; j < 60; j++) ch.Tick(1f / 60f);

            // 考えるしぐさ (ふつうの顔で下を向く)
            ch.SetExpression(NspireExpression.Maru);
            ch.SetThinking(true);
            for (int k = 0; k < 10; k++)
            {
                for (int j = 0; j < 30; j++) ch.Tick(1f / 60f);
                Shot($"think_{k}");
            }
            ch.SetThinking(false);
            for (int j = 0; j < 60; j++) ch.Tick(1f / 60f);

            // 触る: 左右の手としっぽをいろいろな向きに引っ張った姿勢 / 頭を寄せた姿勢 (めり込みの確認)
            {
                int ti = 0;
                foreach (var dir in new[] { new Vector3(1f, 0.3f, 0.5f), new Vector3(0.3f, 0.6f, 1f), new Vector3(0.2f, -1f, 0.5f), new Vector3(0.6f, 1f, 0f), new Vector3(0.6f, 0f, -1f), new Vector3(-1f, 0f, 0.6f) })
                {
                    var rt = ch.transform;
                    ch.touchArmWeightLeft = ch.touchArmWeightRight = ch.touchTailWeight = 1f;
                    ch.touchArmTargetRight = ch.armRight.position + rt.rotation * dir.normalized * 0.15f;
                    ch.touchArmTargetLeft = ch.armLeft.position + rt.rotation * Vector3.Scale(dir.normalized, new Vector3(-1f, 1f, 1f)) * 0.15f;
                    ch.touchTailTarget = rt.TransformPoint(0.1f, 0.02f, 0.05f);
                    ch.touchHead = Quaternion.AngleAxis(9f, rt.rotation * (ti % 2 == 0 ? Vector3.forward : Vector3.right));
                    for (int j = 0; j < 40; j++) ch.Tick(1f / 60f);
                    Shot($"touch_{ti++}");
                }
                ch.ClearTouch();
                for (int j = 0; j < 60; j++) ch.Tick(1f / 60f);
            }

            // カバン: ゴソゴソ → 1 枚ずつニュルンと取り出す → しまう
            var bag = ch.GetComponent<NspireBagPresenter>();
            var loop = Object.FindAnyObjectByType<NspireDemoLoop>();
            if (bag && loop && loop.windowTextures != null && loop.windowTextures.Length >= 3)
            {
                void Run(float sec)
                {
                    for (float t = 0f; t < sec; t += 1f / 60f) { bag.Tick(1f / 60f); ch.Tick(1f / 60f); bag.LateTick(1f / 60f); }
                }
                void BagShot(string n)
                {
                    Run(1f / 60f); Shot(n); bag.LateTick(0f);
                    // カバンのアップ (キャラの右前から)
                    var cp = cam.transform.position; var cr = cam.transform.rotation; float fov = cam.fieldOfView;
                    var root = ch.transform;
                    Vector3 mouth = ch.bagMouth ? ch.bagMouth.position : root.position;
                    cam.transform.position = mouth + root.right * 0.16f + root.forward * 0.24f + Vector3.up * 0.06f;
                    cam.transform.LookAt(mouth + Vector3.up * 0.03f);
                    cam.fieldOfView = 45f;
                    Shot(n + "_up");
                    cam.transform.SetPositionAndRotation(cp, cr); cam.fieldOfView = fov;
                }
                ch.SetExpression(NspireExpression.Maru);
                bag.StartSearch();
                for (int k = 0; k < 8; k++) { Run(0.25f); BagShot($"bag_search_{k}"); }
                bag.ShowWindows(loop.windowTextures);
                bag.EndSearch();
                Run(0.3f);
                for (int k = 0; k < 12; k++) { Run(0.13f); BagShot($"bag_emerge_{k}"); }
                Run(1.6f); BagShot("bag_three");
                bag.HideAll();
                for (int k = 0; k < 6; k++) { Run(0.2f); BagShot($"bag_hide_{k}"); }
                Run(1.5f);
                ch.reachWeight = 0f; ch.headLookWeight = 0f; ch.flapAngle = 0f;
            }
            foreach (var t in new[] { 0.3f, 0.8f, 1.3f, 1.75f, 2.0f })
            {
                hatch.PreviewClose(t);
                Shot($"close_{t:0.00}");
            }

            // 横から (穴のまわりで体が隠れているか)
            var p0 = cam.transform.position; var r0 = cam.transform.rotation;
            cam.transform.position = new Vector3(0.8f, 1.05f, -0.45f);
            cam.transform.LookAt(new Vector3(0f, NspireBuilder.DeskHeight + 0.12f, 0f));
            hatch.PreviewOpen(1.4f); Shot("side_rising");
            hatch.PreviewOpen(2.4f); Shot("side_open");
            cam.transform.SetPositionAndRotation(p0, r0);

            // 壁に置いた場合
            hatch.PlaceOnPlane(new Vector3(0f, 1.0f, 0.3f), new Vector3(0f, 0f, -1f), cam.transform);
            cam.transform.position = new Vector3(0.35f, 1.15f, -0.75f);
            cam.transform.LookAt(new Vector3(0f, 0.98f, 0.2f));
            hatch.PreviewOpen(1.4f); Shot("wall_rising");
            hatch.PreviewOpen(2.4f); Shot("wall_open");
            Debug.Log("[NSP] capture done: " + outDir);
        }
    }
}
