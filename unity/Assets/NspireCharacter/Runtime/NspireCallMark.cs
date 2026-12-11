using System.Collections.Generic;
using UnityEngine;

namespace Nspire.Character
{
    /// <summary>
    /// 呼ばれたときに床 (机・壁) から出てくる「！」。NspireHatch.Call() が動かす。
    /// 床からぴょこんと生える → ぷるぷる → フタの上へ跳ねて浮かぶ (その下からキャラがのぞく) → ぽんと消える。
    /// 床より下は穴のまわりのマスクで隠れるので、何もない床から生えてくるように見える。
    /// 形はその場で作る (画像もモデルも不要)。
    /// </summary>
    [DisallowMultipleComponent]
    public class NspireCallMark : MonoBehaviour
    {
        public NspireHatch hatch;
        public Material material;
        [Tooltip("「！」の高さ (m)")] public float height = 0.10f;
        [Tooltip("穴のふちからユーザー側へ離す距離 (m)。ここの床から生える")] public float frontGap = 0.05f;
        [Tooltip("フタの上に浮かぶ高さ (床から「！」の下まで, m)")] public float hoverHeight = 0.25f;

        [Header("タイミング (秒)")]
        public float riseTime = 0.4f;
        [Tooltip("生えてからぷるぷるしている時間")] public float wiggleTime = 0.5f;
        [Tooltip("フタの上へ跳ねる時間")] public float hopTime = 0.45f;
        [Tooltip("ぷるぷるの角度 (度)")] public float wiggleAngle = 14f;
        public float popTime = 0.22f;

        Transform _body;
        float _t, _pop;
        bool _playing, _popping;

        /// <summary>出始めから、跳ねて上に移るまでの秒数 (ここでフタが開き始める)。</summary>
        public float LeadTime => riseTime + wiggleTime;
        public bool IsPlaying => _playing;

        public void Play()
        {
            Build();
            _t = 0f;
            _popping = false;
            _playing = true;
            _body.gameObject.SetActive(true);
            Pose();
        }

        /// <summary>ぽんと消える。</summary>
        public void Pop()
        {
            if (!_playing || _popping) return;
            _popping = true;
            _pop = 0f;
        }

        public void HideImmediate()
        {
            _playing = _popping = false;
            if (_body) _body.gameObject.SetActive(false);
        }

        void Awake()
        {
            if (!hatch) hatch = GetComponentInParent<NspireHatch>();
        }

        void OnDisable() => HideImmediate();

        void LateUpdate()
        {
            if (!_playing) return;
            _t += Time.deltaTime;
            if (_popping)
            {
                _pop += Time.deltaTime / Mathf.Max(0.01f, popTime);
                if (_pop >= 1f) { HideImmediate(); return; }
            }
            Pose();
        }

        void Pose()
        {
            var h = hatch.transform;
            bool wall = Mathf.Abs(Vector3.Dot(h.up, Vector3.up)) < 0.7f;
            float edge = hatch.holeSize * 0.5f;

            // 生える: 床の下から、少し行きすぎて戻る
            float r = Mathf.Clamp01(_t / Mathf.Max(0.01f, riseTime));
            float rise = BackOut(r, 2.2f);
            // ぷるぷる
            float wt = _t - riseTime * 0.8f;
            float wig = wt > 0f ? Mathf.Sin(wt * 26f) * Mathf.Exp(-5f * wt) * wiggleAngle : 0f;
            // 跳ねる
            float k = Mathf.Clamp01((_t - LeadTime) / Mathf.Max(0.01f, hopTime));
            float e = k * k * (3f - 2f * k);
            // 跳ねる直前に縮んで、跳んでいる間は伸びる
            float crouch = Mathf.Clamp01(1f - Mathf.Abs(_t - (LeadTime - 0.06f)) / 0.1f);
            float stretch = 0.22f * Mathf.Sin(r * Mathf.PI) - 0.2f * crouch + 0.18f * Mathf.Sin(k * Mathf.PI);

            Vector3 pos;
            if (wall)
            {
                // 壁: フタの上の壁から手前へ出てきて、そのまま浮かぶ
                pos = h.position - h.forward * (edge + 0.03f) + h.up * Mathf.LerpUnclamped(-0.03f, 0.07f, rise);
            }
            else
            {
                Vector3 from = h.position + h.forward * (edge + frontGap) + h.up * (-height * 1.15f * (1f - rise));
                Vector3 to = h.position + h.forward * 0.03f + h.up * hoverHeight;
                pos = Vector3.Lerp(from, to, e) + h.up * (0.07f * Mathf.Sin(k * Mathf.PI));
            }
            float hover = Mathf.Max(0f, _t - LeadTime - hopTime);
            pos += Vector3.up * (0.006f * Mathf.Sin(hover * 5f) * Mathf.Clamp01(hover * 2f));

            float s = 1f;
            if (_popping) s = _pop < 0.35f ? 1f + 0.25f * (_pop / 0.35f) : 1.25f * (1f - (_pop - 0.35f) / 0.65f);
            // ユーザーから見て左右にゆれるように、ユーザーの方を向ける
            var eye = hatch.character ? hatch.character.ResolveLookTarget() : null;
            Vector3 toUser = eye ? Vector3.ProjectOnPlane(eye.position - pos, Vector3.up) : h.forward;
            if (toUser.sqrMagnitude < 1e-6f) toUser = Vector3.forward;
            _body.SetPositionAndRotation(pos, Quaternion.LookRotation(toUser.normalized, Vector3.up) * Quaternion.Euler(0f, 0f, wig));
            float n = 1f / Mathf.Sqrt(1f + stretch);
            _body.localScale = new Vector3(n, 1f + stretch, n) * Mathf.Max(0.001f, s * height);
        }

        static float BackOut(float x, float s) { x -= 1f; return 1f + (s + 1f) * x * x * x + s * x * x; }

        // ---- 形: 上が太い棒 + 丸い点 (高さ 1, 下が原点)
        void Build()
        {
            if (_body) return;
            var go = new GameObject("CallMark") { hideFlags = HideFlags.DontSave };
            go.transform.SetParent(transform, false);
            _body = go.transform;
            var v = new List<Vector3>(); var nr = new List<Vector3>(); var tri = new List<int>();
            Round(v, nr, tri, 0.115f, 0.115f, 0.115f, 0.115f);       // 点
            Round(v, nr, tri, 0.335f + 0.07f, 0.07f, 1f - 0.135f, 0.135f);   // 棒
            var m = new Mesh { name = "NspireCallMark" };
            m.SetVertices(v); m.SetNormals(nr); m.SetTriangles(tri, 0);
            m.RecalculateBounds();
            go.AddComponent<MeshFilter>().sharedMesh = m;
            var mr = go.AddComponent<MeshRenderer>();
            mr.sharedMaterial = material;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        void OnDestroy()
        {
            if (_body) Destroy(_body.GetComponent<MeshFilter>().sharedMesh);
        }

        // 両端が丸い、太さの変わる棒 (y0 に半径 r0, y1 に半径 r1 の玉をつないだ形)
        static void Round(List<Vector3> v, List<Vector3> nr, List<int> tri, float y0, float r0, float y1, float r1)
        {
            const int Seg = 24, Cap = 8;
            float d = y1 - y0, slope = d > 1e-5f ? Mathf.Asin(Mathf.Clamp((r0 - r1) / d, -1f, 1f)) : 0f;   // 側面の法線のかたむき
            int b = v.Count, rows = 0;
            for (int c = 0; c < 2; c++)
                for (int i = 0; i <= Cap; i++)
                {
                    float a = c == 0 ? Mathf.Lerp(-Mathf.PI / 2f, slope, (float)i / Cap) : Mathf.Lerp(slope, Mathf.PI / 2f, (float)i / Cap);
                    float y = c == 0 ? y0 : y1, r = c == 0 ? r0 : r1;
                    for (int s = 0; s <= Seg; s++)
                    {
                        float p = 2f * Mathf.PI * s / Seg;
                        var n = new Vector3(Mathf.Cos(a) * Mathf.Cos(p), Mathf.Sin(a), Mathf.Cos(a) * Mathf.Sin(p));
                        nr.Add(n); v.Add(new Vector3(0f, y, 0f) + n * r);
                    }
                    rows++;
                }
            for (int i = 0; i < rows - 1; i++)
                for (int s = 0; s < Seg; s++)
                {
                    int p = b + i * (Seg + 1) + s, q = p + Seg + 1;
                    tri.Add(p); tri.Add(q); tri.Add(p + 1);
                    tri.Add(p + 1); tri.Add(q); tri.Add(q + 1);
                }
        }
    }
}
