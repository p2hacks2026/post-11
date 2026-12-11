using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using UnityEngine;

namespace Nspire.Character.Editor
{
    /// <summary>
    /// NspireSleevePhysics に必要なデータ (袖の見本の点・カバン / フタの箱・ベルトの線・服の半径の表) を
    /// メッシュと dims.json から作る。キャラはバインドポーズ (読み込んだままの姿勢) で渡すこと。
    /// </summary>
    public static class NspireSleeveSetup
    {
        const int ProbeCount = 400, RigidCount = 48;

        public static void Setup(NspireSleevePhysics sp, NspireCharacter c, Transform model, string dimsPath)
        {
            SkinnedMeshRenderer smr = null;
            foreach (var r in model.GetComponentsInChildren<SkinnedMeshRenderer>(true))
                if (r.name == "Nspire_Body") smr = r;
            var arm = Find(model, "Arm_R");
            var body = Find(model, "Body");
            if (!smr || !arm || !body) { Debug.LogWarning("[NSP] 袖の物理: 骨かメッシュが見つかりません"); return; }
            var soft = new List<Transform>();
            for (int k = 0; ; k++) { var t = Find(model, $"SleeveSoft_R_{k}"); if (!t) break; soft.Add(t); }
            if (soft.Count == 0) { Debug.LogWarning("[NSP] 袖の物理: SleeveSoft_R_* がありません (Blender から書き出し直してください)"); return; }

            var list = new List<Transform> { arm, body }; list.AddRange(soft);
            sp.bones = list.ToArray();
            sp.firstSoft = 2;
            sp.bodyBone = body;
            sp.lidBone = c.bagFlap;

            var mesh = smr.sharedMesh;
            var sb = smr.bones;
            var bind = mesh.bindposes;
            var verts = mesh.vertices;
            var bw = mesh.boneWeights;
            int nV = verts.Length;
            var map = new int[sb.Length];
            for (int i = 0; i < sb.Length; i++) map[i] = sb[i] ? list.IndexOf(sb[i]) : -1;
            int iFlap = System.Array.FindIndex(sb, b => b && b.name == "BagFlap");
            int iBody = System.Array.FindIndex(sb, b => b == body);

            Vector3 World(int v)
            {
                var w = bw[v]; Vector3 p = Vector3.zero;
                void A(int bi, float ww) { if (ww > 0f) p += sb[bi].localToWorldMatrix.MultiplyPoint3x4(bind[bi].MultiplyPoint3x4(verts[v])) * ww; }
                A(w.boneIndex0, w.weight0); A(w.boneIndex1, w.weight1); A(w.boneIndex2, w.weight2); A(w.boneIndex3, w.weight3);
                return p;
            }
            float Wt(int v, int bi)
            {
                var w = bw[v]; float s = 0f;
                if (w.boneIndex0 == bi) s += w.weight0; if (w.boneIndex1 == bi) s += w.weight1;
                if (w.boneIndex2 == bi) s += w.weight2; if (w.boneIndex3 == bi) s += w.weight3;
                return s;
            }
            var wp = new Vector3[nV];
            for (int v = 0; v < nV; v++) wp[v] = World(v);

            // 右手の玉の半径 (カバンに「ちょうど触れる」位置を出すため)
            int iBall = c.handBallRight ? System.Array.IndexOf(sb, c.handBallRight) : -1;
            if (iBall >= 0)
            {
                float sum = 0f; int cntB = 0; Vector3 bc = c.handBallRight.position;
                for (int v = 0; v < nV; v++) if (Wt(v, iBall) > 0.9f) { sum += (wp[v] - bc).magnitude; cntB++; }
                if (cntB > 0) c.handBallRadius = sum / cntB / c.transform.lossyScale.x;
            }

            // ---- 頂点の分類 (マテリアル) ----
            var matOf = new string[nV];
            for (int s = 0; s < mesh.subMeshCount && s < smr.sharedMaterials.Length; s++)
            {
                string mn = smr.sharedMaterials[s] ? smr.sharedMaterials[s].name : "";
                foreach (var t in mesh.GetTriangles(s)) matOf[t] = mn;
            }
            bool IsBagMat(string m) => m == "Nspire_BagBody" || m == "Nspire_Clasp";
            // 頭 (肌の部分) をだ円体にする
            int iHead = c.head ? System.Array.IndexOf(sb, c.head) : -1;
            if (iHead >= 0)
            {
                Vector3 mn = Vector3.one * float.MaxValue, mx = -mn; int cnt = 0;
                for (int v = 0; v < nV; v++)
                {
                    if (matOf[v] != "Nspire_Skin" || Wt(v, iHead) < 0.99f) continue;
                    Vector3 l = c.head.InverseTransformPoint(wp[v]);
                    mn = Vector3.Min(mn, l); mx = Vector3.Max(mx, l); cnt++;
                }
                if (cnt > 0) { sp.headBone = c.head; sp.headCenter = (mn + mx) * 0.5f; sp.headSemi = (mx - mn) * 0.5f; }
            }


            // ---- カバンの向き ----
            c.GetBagFrame(out var bx, out var bf, out var bu);
            Quaternion frame = Quaternion.LookRotation(bf, bu);
            void BoxOf(List<Vector3> pts, out Vector3 center, out Vector3 half)
            {
                Vector3 ax = frame * Vector3.right, ay = frame * Vector3.up, az = frame * Vector3.forward;
                Vector3 mn = Vector3.one * float.MaxValue, mx = -mn;
                foreach (var p in pts)
                {
                    var q = new Vector3(Vector3.Dot(p, ax), Vector3.Dot(p, ay), Vector3.Dot(p, az));
                    mn = Vector3.Min(mn, q); mx = Vector3.Max(mx, q);
                }
                var cq = (mn + mx) * 0.5f;
                center = ax * cq.x + ay * cq.y + az * cq.z;
                half = (mx - mn) * 0.5f;
            }
            var bagPts = new List<Vector3>(); var lidPts = new List<Vector3>(); var robePts = new List<Vector3>();
            var kind = new byte[nV];      // 1 = カバン本体, 2 = フタ
            for (int v = 0; v < nV; v++)
            {
                if (iFlap >= 0 && Wt(v, iFlap) > 0.99f) { lidPts.Add(wp[v]); kind[v] = 2; continue; }
                if (matOf[v] == null) continue;
                if (IsBagMat(matOf[v]) && Wt(v, iBody) > 0.99f) { bagPts.Add(wp[v]); kind[v] = 1; continue; }
                if (matOf[v] == "Nspire_BagStrap") continue;
                if (Wt(v, iBody) > 0.99f) robePts.Add(wp[v]);
            }
            float sc = body.lossyScale.x;
            if (bagPts.Count > 0)
            {
                BoxOf(bagPts, out var cc, out var hh);
                sp.bagCenter = body.InverseTransformPoint(cc);
                sp.bagRotation = Quaternion.Inverse(body.rotation) * frame;
                sp.bagHalf = hh / sc;
                // 手を当てる面: 本体と閉じたフタをまとめた箱 (フタは本体より上・横に出ている)
                var all = new List<Vector3>(bagPts); all.AddRange(lidPts);
                BoxOf(all, out var ca, out var ha);
                sp.touchCenter = body.InverseTransformPoint(ca);
                sp.touchHalf = ha / sc;
                // 角の丸み: すべての頂点が「角を丸めた箱」の中に入る、いちばん大きな丸み
                Quaternion inv = Quaternion.Inverse(frame);
                var loc = new Vector3[all.Count];
                for (int i = 0; i < all.Count; i++) loc[i] = inv * (all[i] - ca);
                bool Inside(float rc)
                {
                    Vector3 hh2 = ha - Vector3.one * rc;
                    foreach (var l in loc)
                    {
                        Vector3 d = new Vector3(Mathf.Max(0f, Mathf.Abs(l.x) - hh2.x), Mathf.Max(0f, Mathf.Abs(l.y) - hh2.y), Mathf.Max(0f, Mathf.Abs(l.z) - hh2.z));
                        if (d.magnitude > rc + 1e-5f) return false;
                    }
                    return true;
                }
                float lo = 0f, hi = Mathf.Min(ha.x, Mathf.Min(ha.y, ha.z));
                for (int it = 0; it < 24; it++) { float mid = (lo + hi) * 0.5f; if (Inside(mid)) lo = mid; else hi = mid; }
                sp.touchRound = lo / sc;

                // 手がちょうど触れる位置を詰めるための、カバンとフタの表面の点 (約 2.5mm おき)
                float step = 0.0025f * sc;
                var tris = mesh.triangles;
                var grid = new HashSet<Vector3Int>();
                var bodyPts = new List<Vector3>(); var flapPts = new List<Vector3>();
                var rnd = new System.Random(7);
                for (int t = 0; t + 2 < tris.Length; t += 3)
                {
                    int i0 = tris[t], i1 = tris[t + 1], i2 = tris[t + 2];
                    byte k = kind[i0];
                    if (k == 0 || kind[i1] != k || kind[i2] != k) continue;
                    Vector3 p0 = wp[i0], p1 = wp[i1], p2 = wp[i2];
                    float area = Vector3.Cross(p1 - p0, p2 - p0).magnitude * 0.5f;
                    int n = 1 + (int)(area / (step * step) * 4f);
                    for (int j = 0; j < n; j++)
                    {
                        float a1 = (float)rnd.NextDouble(), a2 = (float)rnd.NextDouble();
                        if (a1 + a2 > 1f) { a1 = 1f - a1; a2 = 1f - a2; }
                        Vector3 p = p0 + (p1 - p0) * a1 + (p2 - p0) * a2;
                        var key = new Vector3Int(Mathf.FloorToInt(p.x / step), Mathf.FloorToInt(p.y / step), Mathf.FloorToInt(p.z / step));
                        if (!grid.Add(key)) continue;
                        if (k == 1) bodyPts.Add(body.InverseTransformPoint(p)); else flapPts.Add(c.bagFlap.InverseTransformPoint(p));
                    }
                }
                sp.touchPointsBody = bodyPts.ToArray(); sp.touchPointsLid = flapPts.ToArray();
                Debug.Log($"[NSP] 手を当てる面: {ha * 2000f / sc} mm, 角の丸み {lo * 1000f / sc:0.0} mm, 表面の点 {bodyPts.Count}+{flapPts.Count}");
            }
            if (lidPts.Count > 0 && c.bagFlap)
            {
                // フタはうすい殻: 天板 (上から 4.5mm) と、まわりの 4 枚の壁 (厚さ 3.5mm)
                BoxOf(lidPts, out var cc, out var hh);
                Vector3 ax = frame * Vector3.right, ay = frame * Vector3.up, az = frame * Vector3.forward;
                const float plate = 0.0045f, wall = 0.0035f;
                var cs = new List<Vector3>(); var hs = new List<Vector3>();
                void Add(Vector3 offLocal, Vector3 half) { cs.Add(cc + ax * offLocal.x + ay * offLocal.y + az * offLocal.z); hs.Add(half); }
                Add(new Vector3(0f, hh.y - plate * 0.5f, 0f), new Vector3(hh.x, plate * 0.5f, hh.z));
                Add(new Vector3(-hh.x + wall * 0.5f, 0f, 0f), new Vector3(wall * 0.5f, hh.y, hh.z));
                Add(new Vector3(hh.x - wall * 0.5f, 0f, 0f), new Vector3(wall * 0.5f, hh.y, hh.z));
                Add(new Vector3(0f, 0f, -hh.z + wall * 0.5f), new Vector3(hh.x, hh.y, wall * 0.5f));
                Add(new Vector3(0f, 0f, hh.z - wall * 0.5f), new Vector3(hh.x, hh.y, wall * 0.5f));
                float ls = c.bagFlap.lossyScale.x;
                sp.lidCenters = new Vector3[cs.Count]; sp.lidHalves = new Vector3[cs.Count];
                for (int i = 0; i < cs.Count; i++) { sp.lidCenters[i] = c.bagFlap.InverseTransformPoint(cs[i]); sp.lidHalves[i] = hs[i] / ls; }
                sp.lidRotation = Quaternion.Inverse(c.bagFlap.rotation) * frame;
            }

            // ---- ベルト (dims.json の中心線を、骨の位置合わせでワールドへ) ----
            var strap = ReadStrap(dimsPath, model, out float strapR);
            sp.strapPoints = new Vector3[strap.Count];
            for (int i = 0; i < strap.Count; i++) sp.strapPoints[i] = body.InverseTransformPoint(strap[i]);
            sp.strapRadius = strapR / sc;

            // ---- 服: 高さ × 向きごとの外側の半径 ----
            var root = c.transform;
            Vector3 origin = c.head ? c.head.position : body.position;
            Vector3 up = root.up, right = root.right, fwd = root.forward;
            float dy = 0.004f; int na = 24;
            float ymin = float.MaxValue, ymax = float.MinValue;
            foreach (var p in robePts) { float y = Vector3.Dot(p - origin, up); ymin = Mathf.Min(ymin, y); ymax = Mathf.Max(ymax, y); }
            int ny = robePts.Count > 0 ? Mathf.CeilToInt((ymax - ymin) / dy) + 1 : 0;
            var R = new float[ny * na];
            foreach (var p in robePts)
            {
                var d = p - origin;
                float y = Vector3.Dot(d, up), rx = Vector3.Dot(d, right), rz = Vector3.Dot(d, fwd);
                float ang = Mathf.Atan2(rz, rx); if (ang < 0f) ang += 2f * Mathf.PI;
                int iy = Mathf.Clamp(Mathf.RoundToInt((y - ymin) / dy), 0, ny - 1);
                int ia = Mathf.RoundToInt(ang / (2f * Mathf.PI) * na) % na;
                float rad = Mathf.Sqrt(rx * rx + rz * rz);
                R[iy * na + ia] = Mathf.Max(R[iy * na + ia], rad);
            }
            // 頂点がなかった向きは、となりの向きで埋める
            for (int iy = 0; iy < ny; iy++)
                for (int pass = 0; pass < na; pass++)
                {
                    bool changed = false;
                    for (int ia = 0; ia < na; ia++)
                        if (R[iy * na + ia] <= 0f)
                        {
                            float a = R[iy * na + (ia + na - 1) % na], b = R[iy * na + (ia + 1) % na];
                            float m = Mathf.Max(a, b); if (m > 0f) { R[iy * na + ia] = m; changed = true; }
                        }
                    if (!changed) break;
                }
            for (int i = 0; i < R.Length; i++) R[i] /= sc;
            sp.robeOrigin = body.InverseTransformPoint(origin);
            sp.robeUp = body.InverseTransformDirection(up);
            sp.robeRight = body.InverseTransformDirection(right);
            sp.robeForward = body.InverseTransformDirection(fwd);
            sp.robeY0 = ymin / sc; sp.robeDY = dy / sc; sp.robeNY = ny; sp.robeNA = na; sp.robeR = R;

            // ---- 袖の見本の点: 柔らかい骨の影響がある頂点から、なるべく散らばるように 400 点 (＋付け根 48 点) ----
            var cand = new List<int>();
            for (int v = 0; v < nV; v++)
            {
                var w = bw[v]; float softW = 0f; bool ok = true;
                void C(int bi, float ww) { if (ww <= 0f) return; int m = map[bi]; if (m < 0) ok = false; else if (m >= 2) softW += ww; }
                C(w.boneIndex0, w.weight0); C(w.boneIndex1, w.weight1); C(w.boneIndex2, w.weight2); C(w.boneIndex3, w.weight3);
                if (ok && softW >= 0.15f) cand.Add(v);
            }
            // 袖の付け根: 腕の骨が主で、柔らかい骨がほとんど効かない頂点
            var rigidCand = new List<int>();
            for (int v = 0; v < nV; v++)
            {
                var w = bw[v]; float softW = 0f, armW = 0f; bool ok = true;
                void C(int bi, float ww) { if (ww <= 0f) return; int m = map[bi]; if (m < 0) ok = false; else if (m >= 2) softW += ww; else if (m == 0) armW += ww; }
                C(w.boneIndex0, w.weight0); C(w.boneIndex1, w.weight1); C(w.boneIndex2, w.weight2); C(w.boneIndex3, w.weight3);
                if (ok && softW < 0.15f && armW >= 0.5f) rigidCand.Add(v);
            }
            var chosen = new List<int>();
            void Sample(List<int> cs, int want)
            {
                if (cs.Count == 0) return;
                var dist = new float[cs.Count];
                for (int i = 0; i < dist.Length; i++) dist[i] = float.MaxValue;
                int cur = 0;
                for (int k = 0; k < Mathf.Min(want, cs.Count); k++)
                {
                    chosen.Add(cs[cur]);
                    int best = 0; float bd = -1f;
                    for (int i = 0; i < cs.Count; i++)
                    {
                        dist[i] = Mathf.Min(dist[i], (wp[cs[i]] - wp[cs[cur]]).sqrMagnitude);
                        if (dist[i] > bd) { bd = dist[i]; best = i; }
                    }
                    cur = best;
                }
            }
            Sample(cand, ProbeCount);
            int softProbes = chosen.Count;
            Sample(rigidCand, RigidCount);
            sp.rigidStart = softProbes;
            var probes = new NspireSleevePhysics.Probe[chosen.Count];
            for (int k = 0; k < chosen.Count; k++)
            {
                int v = chosen[k]; var w = bw[v];
                var pr = new NspireSleevePhysics.Probe { b0 = -1, b1 = -1, b2 = -1, b3 = -1 };
                int slot = 0; float tot = 0f;
                void P(int bi, float ww)
                {
                    if (ww <= 0f) return;
                    int m = map[bi]; Vector3 l = bind[bi].MultiplyPoint3x4(verts[v]);
                    switch (slot++)
                    {
                        case 0: pr.b0 = m; pr.w0 = ww; pr.l0 = l; break;
                        case 1: pr.b1 = m; pr.w1 = ww; pr.l1 = l; break;
                        case 2: pr.b2 = m; pr.w2 = ww; pr.l2 = l; break;
                        default: pr.b3 = m; pr.w3 = ww; pr.l3 = l; break;
                    }
                    tot += ww;
                }
                P(w.boneIndex0, w.weight0); P(w.boneIndex1, w.weight1); P(w.boneIndex2, w.weight2); P(w.boneIndex3, w.weight3);
                if (tot > 0f) { pr.w0 /= tot; pr.w1 /= tot; pr.w2 /= tot; pr.w3 /= tot; }
                probes[k] = pr;
            }
            sp.probes = probes;
            // 点どうしの間隔 (いちばん近い点までの距離の平均)
            float spc = 0f;
            for (int k = 0; k < softProbes; k++)
            {
                float best = float.MaxValue;
                for (int q = 0; q < softProbes; q++) if (q != k) best = Mathf.Min(best, (wp[chosen[k]] - wp[chosen[q]]).magnitude);
                spc += best;
            }
            sp.probeSpacing = softProbes > 1 ? spc / softProbes / sc : 0f;
            // 最初 (読み込んだ姿勢) から服に埋まっている点 (袖の付け根の継ぎ目) は、服とは判定しない
            sp.probeIgnore = new byte[probes.Length];
            int ign = 0;
            var ignBits = new int[4];
            for (int k = 0; k < probes.Length; k++)
            {
                sp.probeIgnore[k] = (byte)(sp.OverlapMask(wp[chosen[k]]) & 8);   // 服との継ぎ目だけ (カバン・ベルトは最初から当たっていても押し出す)
                if (sp.probeIgnore[k] != 0) ign++;
                for (int b = 0; b < 4; b++) if ((sp.probeIgnore[k] & (1 << b)) != 0) ignBits[b]++;
            }
            Debug.Log($"[NSP] 袖の物理: 見本 {softProbes} 点＋付け根 {probes.Length - softProbes} 点 (間隔 {sp.probeSpacing * sc * 1000f:0.0}mm, 最初から重なり {ign}: カバン{ignBits[0]} フタ{ignBits[1]} ベルト{ignBits[2]} 服{ignBits[3]}), ベルト {strap.Count} 点, 服 {ny}x{na}, カバン {bagPts.Count} / フタ {lidPts.Count} / 服 {robePts.Count} 頂点");
        }

        static List<Vector3> ReadStrap(string path, Transform model, out float radius)
        {
            var pts = new List<Vector3>(); radius = 0f;
            if (!File.Exists(path)) return pts;
            string j = File.ReadAllText(path);
            var inv = System.Globalization.CultureInfo.InvariantCulture;
            Vector3 V(string s) { var a = s.Split(','); return new Vector3(float.Parse(a[0].Trim(), inv), float.Parse(a[1].Trim(), inv), float.Parse(a[2].Trim(), inv)); }
            var rm = Regex.Match(j, "\"strap_radius\"\\s*:\\s*(?<v>[-0-9.eE]+)");
            if (rm.Success) radius = float.Parse(rm.Groups["v"].Value, inv);
            var sl = Regex.Match(j, "\"strap_line\"\\s*:\\s*\\[(?<v>(\\s*\\[[^\\]]*\\]\\s*,?)*)\\]");
            var line = new List<Vector3>();
            if (sl.Success) foreach (Match m in Regex.Matches(sl.Groups["v"].Value, "\\[(?<p>[^\\]]*)\\]")) line.Add(V(m.Groups["p"].Value));
            // 骨の位置で、書き出し座標 → ワールド の対応を求める (軸の入れかえ候補から誤差の小さいもの)
            var bm = Regex.Match(j, "\"bones\"\\s*:\\s*\\{(?<v>[^\\}]*)\\}");
            var ex = new List<Vector3>(); var wo = new List<Vector3>();
            if (bm.Success)
                foreach (Match m in Regex.Matches(bm.Groups["v"].Value, "\"(?<n>[^\"]+)\"\\s*:\\s*\\[(?<p>[^\\]]*)\\]"))
                {
                    var t = Find(model, m.Groups["n"].Value);
                    if (t) { ex.Add(V(m.Groups["p"].Value)); wo.Add(t.position); }
                }
            if (ex.Count < 3 || line.Count < 2) return pts;
            System.Func<Vector3, Vector3>[] cands =
            {
                e => new Vector3(-e.x, e.z, -e.y), e => new Vector3(e.x, e.z, e.y),
                e => new Vector3(-e.x, e.z, e.y), e => new Vector3(e.x, e.z, -e.y),
            };
            float bestErr = float.MaxValue; System.Func<Vector3, Vector3> best = null;
            float bestS = 1f; Vector3 bestT = Vector3.zero;
            foreach (var M in cands)
            {
                Vector3 ce = Vector3.zero, cw = Vector3.zero;
                for (int i = 0; i < ex.Count; i++) { ce += M(ex[i]); cw += wo[i]; }
                ce /= ex.Count; cw /= ex.Count;
                float num = 0f, den = 0f;
                for (int i = 0; i < ex.Count; i++) { var a = M(ex[i]) - ce; num += Vector3.Dot(a, wo[i] - cw); den += a.sqrMagnitude; }
                float s = den > 0f ? num / den : 1f;
                Vector3 t = cw - ce * s;
                float err = 0f;
                for (int i = 0; i < ex.Count; i++) err = Mathf.Max(err, (M(ex[i]) * s + t - wo[i]).magnitude);
                if (err < bestErr) { bestErr = err; best = M; bestS = s; bestT = t; }
            }
            Debug.Log($"[NSP] 袖の物理: 書き出し座標の対応 誤差 {bestErr * 1000f:0.000} mm, 倍率 {bestS:0.0000}");
            foreach (var e in line) pts.Add(best(e) * bestS + bestT);
            radius *= bestS;
            return pts;
        }

        static Transform Find(Transform t, string name)
        {
            if (t.name == name) return t;
            foreach (Transform ch in t) { var r = Find(ch, name); if (r) return r; }
            return null;
        }
    }
}
