using UnityEngine;

namespace Nspire.Character
{
    /// <summary>
    /// カバンの口 (source) から「ニュルン」と出てくる板。
    /// 上の辺から先に出て、口に近い部分ほど細くしぼられたまま曲がって付いてくる (Genie 風)。
    /// progress: 0 = カバンの中 / 1 = 出きった。表示する中身は material のテクスチャ。
    /// </summary>
    [RequireComponent(typeof(MeshFilter), typeof(MeshRenderer))]
    public class NspireGenieWindow : MonoBehaviour
    {
        public Transform source;
        public Vector2 size = new Vector2(0.22f, 0.15f);
        [Range(0f, 1f)] public float progress = 1f;
        [Tooltip("上の辺が先に出る度合い")] public float lead = 0.85f;
        [Tooltip("口から上へふくらんで曲がる強さ")] public float curve = 0.55f;
        [Tooltip("口の幅 (板の幅に対する割合)")] public float pinch = 0.05f;
        [Tooltip("出きったあとのプルンとしたゆれ")] public float jelly = 0.07f;
        public int columns = 6, rows = 28;

        Mesh _mesh;
        Vector3[] _v;
        float _jellyT = -1f;
        MeshRenderer _mr;

        public void Init(Material mat)
        {
            _mr = GetComponent<MeshRenderer>();
            _mr.sharedMaterial = mat;
            _mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
            _mesh = new Mesh { name = "NspireGenieWindow" };
            _mesh.MarkDynamic();
            int n = (columns + 1) * (rows + 1);
            _v = new Vector3[n];
            var uv = new Vector2[n];
            var nr = new Vector3[n];
            for (int r = 0; r <= rows; r++)
                for (int c = 0; c <= columns; c++)
                {
                    int i = r * (columns + 1) + c;
                    uv[i] = new Vector2((float)c / columns, (float)r / rows);
                    nr[i] = Vector3.back;
                }
            var tri = new int[columns * rows * 6];
            int k = 0;
            for (int r = 0; r < rows; r++)
                for (int c = 0; c < columns; c++)
                {
                    int a = r * (columns + 1) + c, b = a + 1, d = a + columns + 1, e = d + 1;
                    tri[k++] = a; tri[k++] = d; tri[k++] = b;
                    tri[k++] = b; tri[k++] = d; tri[k++] = e;
                }
            _mesh.vertices = _v;
            _mesh.uv = uv;
            _mesh.normals = nr;
            _mesh.triangles = tri;
            _mesh.bounds = new Bounds(Vector3.zero, Vector3.one * 2f);
            GetComponent<MeshFilter>().sharedMesh = _mesh;
            Evaluate(0f);
        }

        void OnDestroy()
        {
            if (_mesh) Destroy(_mesh);
        }

        /// <summary>頂点を progress に合わせて並べ直す。dt はプルンのゆれ用。</summary>
        public void Evaluate(float dt)
        {
            if (_mesh == null || !source) return;
            if (_mr) _mr.enabled = progress > 0.001f;

            // 出きったら、上下に伸びて左右にしぼむゆれ → 戻る
            if (progress >= 0.999f) { if (_jellyT < 0f) _jellyT = 0f; else _jellyT += dt; }
            else _jellyT = -1f;
            float j = _jellyT >= 0f ? jelly * Mathf.Exp(-5f * _jellyT) * Mathf.Sin(15f * _jellyT) : 0f;
            float W = size.x * (1f - j), H = size.y * (1f + j);

            Vector3 S = transform.InverseTransformPoint(source.position);
            for (int r = 0; r <= rows; r++)
            {
                float v = (float)r / rows;
                float t = Mathf.Clamp01(progress * (1f + lead) - (1f - v) * lead);
                float e = t * t * (3f - 2f * t);
                Vector3 ct = new Vector3(0f, (v - 0.5f) * H, 0f);
                Vector3 p1 = S + Vector3.up * ((ct - S).magnitude * curve);
                float u1 = 1f - e;
                Vector3 pos = u1 * u1 * S + 2f * u1 * e * p1 + e * e * ct;
                float w = W * Mathf.Lerp(pinch, 1f, Mathf.Pow(e, 1.6f));
                for (int c = 0; c <= columns; c++)
                    _v[r * (columns + 1) + c] = pos + Vector3.right * (((float)c / columns - 0.5f) * w);
            }
            _mesh.vertices = _v;
        }
    }
}
