using System;
using UnityEngine;

namespace Nspire.Character
{
    /// <summary>
    /// 右の袖の軽い物理。袖口に 6 本の柔らかい骨 (SleeveSoft_R_0..5) があり、
    /// ・腕の動きに少し遅れてついてくる (ばね＋慣性)
    /// ・袖の上の見本の点 (約 64 点) がカバン・フタ・ベルト・服に入りこんだら、その分だけ骨を押し出す
    /// ことで、袖が当たったところで「めり込まずに押されて変形」します。
    /// 当たり判定は 箱 (カバン本体 / フタ) ・カプセルの列 (ベルト) ・高さと向きごとの半径の表 (服) の簡単な形だけ。
    /// 必要なデータはビルダー (Tools > !nspire > Rebuild Character Assets) がメッシュから作ります。
    /// NspireCharacter.Tick の最後に呼ばれます。
    /// </summary>
    [DisallowMultipleComponent]
    public class NspireSleevePhysics : MonoBehaviour
    {
        [Serializable]
        public struct Probe
        {
            public int b0, b1, b2, b3;          // bones[] の番号 (-1 = なし)
            public float w0, w1, w2, w3;
            public Vector3 l0, l1, l2, l3;      // それぞれの骨から見た位置
        }

        [Header("骨 (ビルダーが設定)")]
        [Tooltip("0 = 腕, 1 = 体, 2.. = 柔らかい骨")] public Transform[] bones = new Transform[0];
        public int firstSoft = 2;
        public Transform bodyBone;
        public Transform lidBone;
        public Probe[] probes = new Probe[0];

        [Header("当たり判定の形 (ビルダーが設定, 骨のローカル座標)")]
        public Vector3 bagCenter; public Quaternion bagRotation = Quaternion.identity; public Vector3 bagHalf;
        [Tooltip("手を当てる面の箱 (カバン本体＋閉じたフタ, 体の骨のローカル, 向きは bagRotation)")] public Vector3 touchCenter, touchHalf;
        [Tooltip("手を当てる箱の角の丸み (体の骨のローカル)")] public float touchRound;
        [Tooltip("頭 (だ円体)。中心と半径は頭の骨のローカル")] public Transform headBone;
        public Vector3 headCenter, headSemi;
        [Tooltip("カバン本体の表面の点 (体の骨のローカル)。手がちょうど触れる位置を詰める")] public Vector3[] touchPointsBody = new Vector3[0];
        [Tooltip("フタの表面の点 (フタの骨のローカル)")] public Vector3[] touchPointsLid = new Vector3[0];
        [Tooltip("フタは うすい板 (天板＋まわりの壁) の箱の組み合わせ")] public Vector3[] lidCenters = new Vector3[0];
        public Vector3[] lidHalves = new Vector3[0];
        public Quaternion lidRotation = Quaternion.identity;
        public Vector3[] strapPoints = new Vector3[0];
        public float strapRadius;
        public Vector3 robeOrigin, robeUp = Vector3.up, robeRight = Vector3.right, robeForward = Vector3.forward;
        public float robeY0, robeDY = 0.004f;
        public int robeNY, robeNA = 16;
        public float[] robeR = new float[0];
        [Tooltip("見本の点どうしの間隔 (骨のローカル)。形をこの半分ふくらませて、点のすき間からのめり込みを防ぐ")] public float probeSpacing;
        [Tooltip("見本の点ごとに、最初から重なっている (= 判定しない) 形の印。1=カバン 2=フタ 4=ベルト 8=服")]
        public byte[] probeIgnore = new byte[0];
        [Tooltip("この番号から後ろの見本の点は袖の付け根 (柔らかい骨がない所)。当たると腕ごと押し返す")] public int rigidStart = int.MaxValue;

        [Header("動き")]
        public bool simulate = true;
        [Tooltip("元の形へ戻る強さ (/秒)")] public float stiffness = 30f;
        [Tooltip("ゆれの残りやすさ (0..1)")] [Range(0f, 1f)] public float damping = 0.82f;
        [Tooltip("元の形からずれられる最大 (m)")] public float maxOffset = 0.03f;
        [Tooltip("当たったときに離しておく すき間 (m)")] public float margin = 0.0008f;
        [Range(1, 8)] public int iterations = 4;
        [Tooltip("押し出しきれない重なりで手を引くときに数える形 (1=カバン 2=フタ 4=ベルト 8=服 16=頭)")] public byte residualMask = 31;

        /// <summary>袖を押し出しきれずに残った重なり (ワールド, 向き × 深さ)。キャラはこの分だけ手を引く。</summary>
        public Vector3 Residual { get; private set; }
        /// <summary>袖の付け根 (腕といっしょに動く所) の重なり (ワールド, 向き × 深さ)。キャラは腕ごと押し返す。</summary>
        public Vector3 RigidResidual { get; private set; }
        /// <summary>RigidResidual がいちばん深い点 (ワールド)。</summary>
        public Vector3 RigidContact { get; private set; }
        /// <summary>Residual がいちばん深い点 (ワールド)。</summary>
        public Vector3 ResidualContact { get; private set; }

        Vector3[] _rest, _p, _prev, _target, _tmpOld, _tmpDelta;
        Vector3 _stretchAxis; float _stretch, _stretchLen = 1f;   // 腕を伸ばしたぶん、袖も伸ばす (腕のローカル)
        Matrix4x4[] _m = new Matrix4x4[0];      // 骨の行列の写し (Transform を何度も読まないため)
        float[] _tmpCnt;
        bool _inited;
        // ワールドに直した当たり判定
        Vector3 _bagC, _bagX, _bagY, _bagZ, _bagH, _lidX, _lidY, _lidZ, _lidAll;
        Vector3[] _lidC = new Vector3[0], _lidH = new Vector3[0];
        Vector3[] _strapW;
        Vector3 _strapMin, _strapMax;
        float _strapR, _scale;
        Vector3 _robeO, _robeUp, _robeRight, _robeFwd;
        int[] _segs = new int[0]; int _segCount;      // 袖の近くにあるベルトの区間だけ
        Vector4[] _segSph = new Vector4[0];             // 区間を囲む球 (中心, 半径の 2 乗)。遠い区間をすぐ飛ばす
        bool _nearBag, _nearLid, _nearHead;
        Vector3 _headC, _headX, _headY, _headZ, _headS;

        int SoftCount => bones.Length - firstSoft;

        void Init()
        {
            if (_inited) return;
            _inited = true;
            int n = SoftCount;
            _rest = new Vector3[n]; _p = new Vector3[n]; _prev = new Vector3[n]; _target = new Vector3[n];
            _tmpOld = new Vector3[n]; _tmpDelta = new Vector3[n]; _tmpCnt = new float[n];
            for (int i = 0; i < n; i++)
            {
                var b = bones[firstSoft + i];
                _rest[i] = b.localPosition;
                _p[i] = _prev[i] = b.position;
            }
            _strapW = new Vector3[strapPoints.Length];
        }

        /// <summary>腕が急に飛んだとき (出てくる瞬間など) に、ゆれを消して元の形へ戻す。</summary>
        public void ResetPose()
        {
            Init();
            for (int i = 0; i < SoftCount; i++)
            {
                var b = bones[firstSoft + i];
                b.localPosition = _rest[i];
                _p[i] = _prev[i] = b.position;
            }
        }

        /// <summary>腕を伸ばした量 (腕のローカル, 手首の向き × 長さ)。袖の柔らかい骨も肩からの距離に応じて同じ向きへずらす。</summary>
        public void SetStretch(Vector3 handLocal, float amount)
        {
            _stretchLen = Mathf.Max(1e-6f, handLocal.magnitude);
            _stretchAxis = handLocal / _stretchLen;
            _stretch = amount;
        }

        void Targets()
        {
            for (int i = 0; i < SoftCount; i++)
            {
                var b = bones[firstSoft + i];
                b.localPosition = _stretch > 0f
                    ? _rest[i] + _stretchAxis * (_stretch * Mathf.Clamp01(Vector3.Dot(_rest[i], _stretchAxis) / _stretchLen))
                    : _rest[i];
                _target[i] = b.position;
            }
        }

        /// <summary>1 フレーム進める (ばね＋慣性 → 当たりの押し出し)。</summary>
        public void Step(float dt)
        {
            if (bones.Length <= firstSoft || dt <= 0f) return;
            Init();
            Residual = RigidResidual = Vector3.zero;
            int n = SoftCount;
            Targets();
            if (!simulate)
            {
                for (int i = 0; i < n; i++) { _p[i] = _prev[i] = _target[i]; bones[firstSoft + i].position = _p[i]; }
                return;
            }
            UpdateColliders();
            CullNear(_target);

            // ばね＋慣性
            float k = 1f - Mathf.Exp(-stiffness * dt);
            float maxOff = maxOffset * _scale;
            for (int i = 0; i < n; i++)
            {
                Vector3 v = (_p[i] - _prev[i]) * damping;
                _prev[i] = _p[i];
                Vector3 p = _p[i] + v;
                p += (_target[i] - p) * k;
                Vector3 d = p - _target[i];
                if (d.sqrMagnitude > maxOff * maxOff) p = _target[i] + d.normalized * maxOff;
                _p[i] = p;
            }
            Solve();
        }

        /// <summary>同じフレームの中で腕を動かし直したあとに、当たりだけをもう一度解く。</summary>
        public void Resolve()
        {
            if (bones.Length <= firstSoft || !_inited || !simulate) return;
            int n = SoftCount;
            var old = _tmpOld;
            for (int i = 0; i < n; i++) old[i] = _target[i];
            Targets();
            for (int i = 0; i < n; i++) { Vector3 d = _target[i] - old[i]; _p[i] += d; _prev[i] += d; }
            UpdateColliders();
            CullNear(_target);
            Solve();
        }

        void CacheMatrices()
        {
            if (_m.Length != bones.Length) _m = new Matrix4x4[bones.Length];
            for (int b = 0; b < bones.Length; b++) _m[b] = bones[b] ? bones[b].localToWorldMatrix : Matrix4x4.identity;
        }

        // 柔らかい骨は腕の子で、向きは腕と同じ。位置だけ差し替える
        void SetSoft(int i, Vector3 p) => _m[firstSoft + i].SetColumn(3, new Vector4(p.x, p.y, p.z, 1f));

        // 当たり: 見本の点が形の中に入っていたら、その点を動かす骨を (重みの割合で) 押し出す
        void Solve()
        {
            int n = SoftCount;
            float maxOff = maxOffset * _scale;
            var delta = _tmpDelta; var cnt = _tmpCnt;
            CacheMatrices();
            for (int i = 0; i < n; i++) SetSoft(i, _p[i]);
            // まず全部の点を 1 回だけ調べ、形から 6mm 以内にある点を選ぶ (遠い点は以後調べない)
            if (_active.Length < probes.Length) _active = new int[probes.Length];
            _activeCount = 0; _slack = 0.006f * _scale;
            for (int j = 0; j < probes.Length; j++)
            {
                ref Probe pr = ref probes[j];
                byte ign = j < probeIgnore.Length ? probeIgnore[j] : (byte)0;
                if (j >= rigidStart) ign |= 8;
                if (Deepest(Point(ref pr), ign, out _, out _)) _active[_activeCount++] = j;
            }
            _slack = 0f;
            bool any = _activeCount > 0;
            for (int it = 0; it < iterations && any; it++)
            {
                for (int i = 0; i < n; i++) { SetSoft(i, _p[i]); delta[i] = Vector3.zero; cnt[i] = 0f; }
                any = Gather(delta, cnt, out _);
                if (!any) break;
                float moved = 0f;
                for (int i = 0; i < n; i++)
                {
                    if (cnt[i] <= 0f) continue;
                    Vector3 d = delta[i] / Mathf.Max(1f, cnt[i]);
                    moved = Mathf.Max(moved, d.sqrMagnitude);
                    _p[i] += d;
                    _prev[i] += d * 0.8f;          // 押されたぶんは勢いにしない (はね返らない)
                    Vector3 off = _p[i] - _target[i];
                    if (off.sqrMagnitude > maxOff * maxOff) _p[i] = _target[i] + off.normalized * maxOff;
                }
                if (moved < 0.00002f * 0.00002f * _scale * _scale) break;   // ほとんど動かなくなったら終わり
            }
            for (int i = 0; i < n; i++) { bones[firstSoft + i].position = _p[i]; SetSoft(i, _p[i]); }
            // 押し出しきれずに残った重なり (腕ごと動かさないと直らない分)
            Gather(null, null, out var r); Residual = r;
        }

        bool Gather(Vector3[] delta, float[] cnt, out Vector3 resid)
        {
            bool any = false; resid = Vector3.zero;
            Vector3 rr = Vector3.zero, rc = Vector3.zero;
            for (int a = 0; a < _activeCount; a++)
            {
                int j = _active[a];
                if (delta != null && j >= rigidStart) continue;
                ref Probe pr = ref probes[j];
                Vector3 x = Point(ref pr);
                byte ign = j < probeIgnore.Length ? probeIgnore[j] : (byte)0;
                if (j >= rigidStart) ign |= 8;                 // 付け根と服の継ぎ目は数えない
                if (!Deepest(x, ign, out Vector3 nrm, out float depth)) continue;
                if (j >= rigidStart)
                {
                    if (depth * depth > rr.sqrMagnitude) { rr = nrm * depth; rc = x; }
                    continue;
                }
                float ws = 0f, w2 = 0f;
                Acc(pr.b0, pr.w0, ref ws, ref w2); Acc(pr.b1, pr.w1, ref ws, ref w2);
                Acc(pr.b2, pr.w2, ref ws, ref w2); Acc(pr.b3, pr.w3, ref ws, ref w2);
                if (ws < 0.15f || w2 < 1e-6f) continue;      // 肩の付け根 (柔らかくない所) は体との継ぎ目なので数えない
                if (depth * depth > resid.sqrMagnitude && (_lastHit & residualMask) != 0) { resid = nrm * depth; if (delta == null) ResidualContact = x; }
                any = true;
                if (delta == null) continue;
                Vector3 push = nrm * (depth / w2);
                Add(pr.b0, pr.w0, push, delta, cnt); Add(pr.b1, pr.w1, push, delta, cnt);
                Add(pr.b2, pr.w2, push, delta, cnt); Add(pr.b3, pr.w3, push, delta, cnt);
            }
            if (delta == null) { RigidResidual = rr; RigidContact = rc; }
            return any;
        }

        void Acc(int b, float w, ref float ws, ref float w2)
        {
            if (b < firstSoft || w <= 0f) return;
            ws += w; w2 += w * w;
        }

        void Add(int b, float w, Vector3 push, Vector3[] delta, float[] cnt)
        {
            if (b < firstSoft || w <= 0f) return;
            delta[b - firstSoft] += push * w;
            cnt[b - firstSoft] += 1f;
        }

        Vector3 Point(ref Probe p)
        {
            Vector3 x = Vector3.zero;
            if (p.b0 >= 0) x += _m[p.b0].MultiplyPoint3x4(p.l0) * p.w0;
            if (p.b1 >= 0) x += _m[p.b1].MultiplyPoint3x4(p.l1) * p.w1;
            if (p.b2 >= 0) x += _m[p.b2].MultiplyPoint3x4(p.l2) * p.w2;
            if (p.b3 >= 0) x += _m[p.b3].MultiplyPoint3x4(p.l3) * p.w3;
            return x;
        }

        /// <summary>カバンの箱 (ワールド)。手を当てる位置を出すのに使う。</summary>
        public bool GetBagBox(out Vector3 center, out Quaternion rotation, out Vector3 half)
        {
            center = default; rotation = Quaternion.identity; half = default;
            if (!bodyBone || bagHalf.x <= 0f) return false;
            center = bodyBone.TransformPoint(bagCenter);
            rotation = bodyBone.rotation * bagRotation;
            half = bagHalf * bodyBone.lossyScale.x;
            return true;
        }

        /// <summary>手を当てる箱 (カバン本体＋閉じたフタ, ワールド)。</summary>
        public bool GetTouchBox(out Vector3 center, out Quaternion rotation, out Vector3 half)
        {
            center = default; rotation = Quaternion.identity; half = default;
            if (!bodyBone || touchHalf.x <= 0f) return GetBagBox(out center, out rotation, out half);
            center = bodyBone.TransformPoint(touchCenter);
            rotation = bodyBone.rotation * bagRotation;
            half = touchHalf * bodyBone.lossyScale.x;
            return true;
        }

        /// <summary>半径 r の玉がカバン (本体＋閉じたフタ, 角は丸い) にちょうど触れるときの、p にいちばん近い玉の中心 (ワールド)。外向きの向きも返す。</summary>
        public bool TouchSurface(Vector3 p, float r, out Vector3 center, out Vector3 normal)
        {
            center = p; normal = Vector3.up;
            if (!GetTouchBox(out var c, out var q, out var h)) return false;
            float rc = Mathf.Min(touchRound * (bodyBone ? bodyBone.lossyScale.x : 1f), Mathf.Min(h.x, Mathf.Min(h.y, h.z)));
            Vector3 core = h - Vector3.one * rc;
            center = NspireCharacter.OnBagSurface(p, c, q, core, r + rc);
            Vector3 onCore = NspireCharacter.OnBagSurface(p, c, q, core, 0f);
            normal = (center - onCore).normalized;
            // 箱は外側に少し余裕があるので、実際の表面の点にちょうど触れるまで寄せる (最大 6mm)
            float maxIn = 0.006f * (bodyBone ? bodyBone.lossyScale.x : 1f), moved = 0f;
            for (int it = 0; it < 4; it++)
            {
                float d = NearestTouchPoint(center) - r;
                if (Mathf.Abs(d) < 0.00005f) break;
                float mv = Mathf.Clamp(d, -maxIn, maxIn - moved);
                if (mv <= 0f && d > 0f) break;
                center -= normal * mv; moved += mv;
            }
            return true;
        }

        float NearestTouchPoint(Vector3 x)
        {
            float best = float.MaxValue;
            if (bodyBone && touchPointsBody.Length > 0)
            {
                Vector3 l = bodyBone.InverseTransformPoint(x); float s = bodyBone.lossyScale.x;
                foreach (var p in touchPointsBody) { float d = (p - l).sqrMagnitude; if (d < best) best = d; }
                best = Mathf.Sqrt(best) * s;
            }
            if (lidBone && touchPointsLid.Length > 0)
            {
                Vector3 l = lidBone.InverseTransformPoint(x); float s = lidBone.lossyScale.x, b2 = float.MaxValue;
                foreach (var p in touchPointsLid) { float d = (p - l).sqrMagnitude; if (d < b2) b2 = d; }
                best = Mathf.Min(best, Mathf.Sqrt(b2) * s);
            }
            return best;
        }

        /// <summary>見本の点 j の今の位置 (確認用)。</summary>
        public Vector3 ProbePosition(int j) { CacheMatrices(); return Point(ref probes[j]); }

        /// <summary>点 x がどの形に入っているか (1=カバン 2=フタ 4=ベルト 8=服)。ビルダーと確認用。</summary>
        public byte OverlapMask(Vector3 x)
        {
            UpdateColliders();
            _nearBag = bagHalf.x > 0f; _nearLid = lidBone && _lidC.Length > 0;
            SelectSegments(Vector3.zero, float.PositiveInfinity);
            float m = (margin + probeSpacing * 0.5f) * _scale; byte r = 0;
            Vector3 n = Vector3.zero; float d;
            d = 0f; if (bagHalf.x > 0f) Box(x, _bagC, _bagX, _bagY, _bagZ, _bagH, m, ref n, ref d); if (d > 0f) r |= 1;
            d = 0f; if (_nearLid) for (int i = 0; i < _lidC.Length; i++) Box(x, _lidC[i], _lidX, _lidY, _lidZ, _lidH[i], m, ref n, ref d); if (d > 0f) r |= 2;
            d = 0f; if (_segCount > 0) Strap(x, m, ref n, ref d); if (d > 0f) r |= 4;
            d = 0f; if (robeNY > 1) Robe(x, m, ref n, ref d); if (d > 0f) r |= 8;
            d = 0f; if (headBone && headSemi.x > 0f) Head(x, m, ref n, ref d); if (d > 0f) r |= 16;
            return r;
        }

        void UpdateColliders()
        {
            if (_strapW == null) _strapW = new Vector3[strapPoints.Length];
            _scale = bodyBone ? bodyBone.lossyScale.x : 1f;
            if (bodyBone)
            {
                _bagC = bodyBone.TransformPoint(bagCenter);
                Quaternion r = bodyBone.rotation * bagRotation;
                _bagX = r * Vector3.right; _bagY = r * Vector3.up; _bagZ = r * Vector3.forward; _bagH = bagHalf * _scale;
                _robeO = bodyBone.TransformPoint(robeOrigin);
                _robeUp = bodyBone.TransformDirection(robeUp).normalized;
                _robeRight = bodyBone.TransformDirection(robeRight).normalized;
                _robeFwd = bodyBone.TransformDirection(robeForward).normalized;
                if (_strapW.Length != strapPoints.Length) _strapW = new Vector3[strapPoints.Length];
                _strapMin = Vector3.one * float.MaxValue; _strapMax = -_strapMin;
                for (int i = 0; i < strapPoints.Length; i++)
                {
                    _strapW[i] = bodyBone.TransformPoint(strapPoints[i]);
                    _strapMin = Vector3.Min(_strapMin, _strapW[i]); _strapMax = Vector3.Max(_strapMax, _strapW[i]);
                }
                _strapR = strapRadius * _scale;
            }
            if (headBone && headSemi.x > 0f)
            {
                _headC = headBone.TransformPoint(headCenter);
                Quaternion hr = headBone.rotation;
                _headX = hr * Vector3.right; _headY = hr * Vector3.up; _headZ = hr * Vector3.forward;
                _headS = headSemi * headBone.lossyScale.x;
            }
            if (lidBone)
            {
                if (_lidC.Length != lidCenters.Length) { _lidC = new Vector3[lidCenters.Length]; _lidH = new Vector3[lidCenters.Length]; }
                Quaternion r = lidBone.rotation * lidRotation;
                _lidX = r * Vector3.right; _lidY = r * Vector3.up; _lidZ = r * Vector3.forward;
                float ls = lidBone.lossyScale.x;
                _lidAll = Vector3.zero;
                for (int i = 0; i < lidCenters.Length; i++)
                {
                    _lidC[i] = lidBone.TransformPoint(lidCenters[i]); _lidH[i] = lidHalves[i] * ls;
                    _lidAll += _lidC[i] / lidCenters.Length;
                }
            }
        }

        // 袖のまわり (柔らかい骨の位置 ± 袖の大きさ) にある形だけを調べる
        void CullNear(Vector3[] pts)
        {
            Vector3 c = Vector3.zero;
            foreach (var p in pts) c += p;
            c /= Mathf.Max(1, pts.Length);
            float rad = 0.09f * _scale;
            _nearBag = bagHalf.x > 0f && (_bagC - c).magnitude < rad + _bagH.magnitude;
            _nearHead = headBone && headSemi.x > 0f && (_headC - c).magnitude < rad + _headS.magnitude;
            _nearLid = lidBone && _lidC.Length > 0 && (_lidAll - c).magnitude < rad + 0.04f * _scale;
            SelectSegments(c, rad);
        }

        // c から rad 以内にあるベルトの区間を選び、それぞれを囲む球も用意する
        void SelectSegments(Vector3 c, float rad)
        {
            if (_segs.Length < _strapW.Length) { _segs = new int[_strapW.Length]; _segSph = new Vector4[_strapW.Length]; }
            _segCount = 0;
            float sr = _strapR + margin * _scale + probeSpacing * 0.5f * _scale;
            for (int i = 0; i + 1 < _strapW.Length; i++)
            {
                Vector3 a = _strapW[i], ab = _strapW[i + 1] - a;
                if (!float.IsPositiveInfinity(rad))
                {
                    float t = Mathf.Clamp01(Vector3.Dot(c - a, ab) / Mathf.Max(1e-12f, ab.sqrMagnitude));
                    if ((a + ab * t - c).magnitude >= rad) continue;
                }
                Vector3 mid = a + ab * 0.5f; float br = ab.magnitude * 0.5f + sr;
                _segSph[_segCount] = new Vector4(mid.x, mid.y, mid.z, br * br);
                _segs[_segCount++] = i;
            }
        }

        byte _lastHit;
        float _slack;                 // 近くの点を選ぶときだけ形をさらにふくらませる
        int[] _active = new int[0]; int _activeCount;   // 形の近くにある見本の点 (これだけを何度も調べる)

        bool Deepest(Vector3 x, byte ign, out Vector3 nrm, out float depth)
        {
            nrm = Vector3.zero; depth = 0f; _lastHit = 0; float d0;
            float m = (margin + probeSpacing * 0.5f) * _scale + _slack;
            d0 = depth; if ((ign & 1) == 0 && _nearBag) Box(x, _bagC, _bagX, _bagY, _bagZ, _bagH, m, ref nrm, ref depth); if (depth > d0) _lastHit = 1;
            d0 = depth; if ((ign & 2) == 0 && _nearLid) for (int i = 0; i < _lidC.Length; i++) Box(x, _lidC[i], _lidX, _lidY, _lidZ, _lidH[i], m, ref nrm, ref depth); if (depth > d0) _lastHit = 2;
            d0 = depth; if ((ign & 4) == 0 && _segCount > 0) Strap(x, m, ref nrm, ref depth); if (depth > d0) _lastHit = 4;
            d0 = depth; if ((ign & 8) == 0 && robeNY > 1) Robe(x, m, ref nrm, ref depth); if (depth > d0) _lastHit = 8;
            d0 = depth; if ((ign & 16) == 0 && _nearHead) Head(x, m, ref nrm, ref depth); if (depth > d0) _lastHit = 16;
            return depth > 0f;
        }

        static void Box(Vector3 x, Vector3 c, Vector3 ax, Vector3 ay, Vector3 az, Vector3 h, float m, ref Vector3 nrm, ref float depth)
        {
            Vector3 d = x - c;
            float px = Vector3.Dot(d, ax), py = Vector3.Dot(d, ay), pz = Vector3.Dot(d, az);
            float ex = h.x + m - Mathf.Abs(px), ey = h.y + m - Mathf.Abs(py), ez = h.z + m - Mathf.Abs(pz);
            if (ex <= 0f || ey <= 0f || ez <= 0f) return;
            // いちばん近い面から外へ
            float pen; Vector3 n;
            if (ex <= ey && ex <= ez) { pen = ex; n = ax * Mathf.Sign(px); }
            else if (ey <= ez) { pen = ey; n = ay * Mathf.Sign(py); }
            else { pen = ez; n = az * Mathf.Sign(pz); }
            if (pen > depth) { depth = pen; nrm = n; }
        }

        void Strap(Vector3 x, float m, ref Vector3 nrm, ref float depth)
        {
            float r = _strapR + m;
            for (int k = 0; k < _segCount; k++)
            {
                Vector4 sp = _segSph[k];
                float ex = x.x - sp.x, ey = x.y - sp.y, ez = x.z - sp.z;
                if (ex * ex + ey * ey + ez * ez > sp.w) continue;
                int i = _segs[k];
                Vector3 a = _strapW[i], ab = _strapW[i + 1] - a;
                float t = Mathf.Clamp01(Vector3.Dot(x - a, ab) / Mathf.Max(1e-12f, ab.sqrMagnitude));
                Vector3 d = x - (a + ab * t);
                float dist = d.magnitude;
                if (dist >= r || dist < 1e-7f) continue;
                if (r - dist > depth) { depth = r - dist; nrm = d / dist; }
            }
        }

        // 頭のだ円体 (中心からの向きに沿った近似の深さ)
        void Head(Vector3 x, float m, ref Vector3 nrm, ref float depth)
        {
            Vector3 d = x - _headC;
            float lx = Vector3.Dot(d, _headX), ly = Vector3.Dot(d, _headY), lz = Vector3.Dot(d, _headZ);
            float ax = _headS.x + m, ay = _headS.y + m, az = _headS.z + m;
            float k = Mathf.Sqrt(lx * lx / (ax * ax) + ly * ly / (ay * ay) + lz * lz / (az * az));
            if (k >= 1f || k < 1e-5f) return;
            float pen = (1f / k - 1f) * d.magnitude;
            if (pen <= depth) return;
            Vector3 g = _headX * (lx / (ax * ax)) + _headY * (ly / (ay * ay)) + _headZ * (lz / (az * az));
            depth = pen; nrm = g.normalized;
        }

        /// <summary>半径 r の玉 (手) がカバン本体・フタにめり込んでいる量 (ワールド, 押し出す向き × 深さ)。</summary>
        public Vector3 BallPush(Vector3 c, float r)
        {
            UpdateColliders();
            Vector3 n = Vector3.zero; float d = 0f;
            if (bagHalf.x > 0f) Box(c, _bagC, _bagX, _bagY, _bagZ, _bagH, r, ref n, ref d);
            if (lidBone) for (int i = 0; i < _lidC.Length; i++) Box(c, _lidC[i], _lidX, _lidY, _lidZ, _lidH[i], r, ref n, ref d);
            return n * d;
        }

        void Robe(Vector3 x, float m, ref Vector3 nrm, ref float depth)
        {
            Vector3 d = x - _robeO;
            float y = Vector3.Dot(d, _robeUp);
            float fy = (y / _scale - robeY0) / robeDY;
            if (fy < 0f || fy > robeNY - 1) return;
            float rx = Vector3.Dot(d, _robeRight), rz = Vector3.Dot(d, _robeFwd);
            float rad = Mathf.Sqrt(rx * rx + rz * rz);
            if (rad < 1e-6f) return;
            float ang = Mathf.Atan2(rz, rx); if (ang < 0f) ang += 2f * Mathf.PI;
            float fa = ang / (2f * Mathf.PI) * robeNA;
            int y0 = Mathf.Min((int)fy, robeNY - 2), a0 = (int)fa % robeNA, a1 = (a0 + 1) % robeNA;
            float ty = fy - y0, ta = fa - (int)fa;
            float R0 = Mathf.Lerp(robeR[y0 * robeNA + a0], robeR[y0 * robeNA + a1], ta);
            float R1 = Mathf.Lerp(robeR[(y0 + 1) * robeNA + a0], robeR[(y0 + 1) * robeNA + a1], ta);
            float R = Mathf.Lerp(R0, R1, ty) * _scale;
            if (R <= 0f) return;
            float pen = R + m - rad;
            if (pen > 0f && pen > depth) { depth = pen; nrm = (_robeRight * rx + _robeFwd * rz) / rad; }
        }
    }
}
