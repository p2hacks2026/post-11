using UnityEngine;

namespace KomariAR.WristMenu
{
    /// <summary>
    /// 頭の正面光線（視線の代用）が鍵の輪の面と交わる点に出す小さな目のマーク。
    /// 輪が出ている間だけ表示し、光線が輪の面（有効範囲）から外れたら隠す。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class GazeReticle : MonoBehaviour
    {
        static readonly int k_BaseColorId = Shader.PropertyToID("_BaseColor");

        [Header("描画コンポーネント（WristMenuBuilder が設定）")]
        [SerializeField] MeshFilter m_MeshFilter = null;
        [SerializeField] MeshRenderer m_MeshRenderer = null;
        [SerializeField] Material m_ReticleMaterial = null;

        [Header("形と表示範囲 [m]")]
        // 元の直径 1 cm の点と同じ〜やや大きめの視認サイズ（横幅 1.3 cm・高さ約 0.8 cm）で目の輪郭と黒目を見分けやすくする。
        [Tooltip("目のマークの横半幅 [m]（既定 0.0065 m = 幅 1.3 cm）")]
        [SerializeField, Min(0.001f)] float m_Radius = 0.0065f;

        // 輪の面と完全に同一平面に置くと Z ファイティングが起きるため、頭側へ 1 mm 浮かせる。
        [Tooltip("輪の面から頭側へ浮かせるオフセット [m]（重なりちらつき防止）")]
        [SerializeField, Min(0f)] float m_PlaneLift = 0.001f;

        // 無限平面への投影で遠くの空間に印が飛ばないよう、輪の中心から 12 cm（半径の 6 倍）以内を有効範囲とする。
        // 輪へ視線を誘導する余裕を保ちつつ、大きく視線を外したら自然に消える距離。
        [Tooltip("輪の面上で印を表示する最大距離（輪の中心から）[m]")]
        [SerializeField, Min(0.02f)] float m_MaxPlaneDistance = 0.12f;

        [Header("色")]
        [Tooltip("通常時の印の色")]
        [SerializeField] Color m_NormalColor = new Color(0.92f, 0.96f, 1.00f, 0.90f);

        [Tooltip("輪の内側に入っているときの印の色")]
        [SerializeField] Color m_InsideColor = new Color(0.32f, 0.95f, 1.00f, 1.00f);

        Mesh m_QuadMesh;
        MaterialPropertyBlock m_PropertyBlock;
        bool m_IsHighlighted;
        float m_LastEasedAlpha;

        void Awake()
        {
            if (m_MeshFilter == null)
                m_MeshFilter = GetComponent<MeshFilter>();
            if (m_MeshRenderer == null)
                m_MeshRenderer = GetComponent<MeshRenderer>();

            if (m_ReticleMaterial != null && m_MeshRenderer != null)
                m_MeshRenderer.sharedMaterial = m_ReticleMaterial;

            var halfSize = m_Radius / WristMenuMeshUtility.EyeIconHalfWidthRatio;
            m_QuadMesh = WristMenuMeshUtility.CreateQuadMesh(halfSize, halfSize, "WristGazeEyeMesh");
            if (m_MeshFilter != null)
                m_MeshFilter.sharedMesh = m_QuadMesh;

            m_PropertyBlock = new MaterialPropertyBlock();
            Hide();
        }

        void OnDestroy()
        {
            if (m_QuadMesh != null)
                Destroy(m_QuadMesh);
        }

        /// <summary>
        /// 頭の正面光線と輪の面の交点を計算し、有効範囲内であれば印を配置・表示する。
        /// </summary>
        /// <returns>輪が表示中かつ光線が輪の面の有効範囲と交わっていれば true。</returns>
        public bool UpdateReticle(
            bool ringVisible,
            float ringVisibility,
            Vector3 headPosition,
            Vector3 headForward,
            Vector3 headUp,
            Vector3 ringCenter,
            Vector3 ringPlaneNormal,
            out float distanceFromRingCenter)
        {
            distanceFromRingCenter = float.PositiveInfinity;

            if (!ringVisible || ringVisibility <= 0.001f)
            {
                Hide();
                return false;
            }

            if (!WristMenuMath.TryIntersectRingPlane(
                    headPosition,
                    headForward,
                    ringCenter,
                    ringPlaneNormal,
                    out var hitPoint))
            {
                Hide();
                return false;
            }

            distanceFromRingCenter = Vector3.Distance(hitPoint, ringCenter);
            if (distanceFromRingCenter > m_MaxPlaneDistance)
            {
                Hide();
                return false;
            }

            var normal = ringPlaneNormal.normalized;
            var up = headUp.sqrMagnitude > 1e-8f ? headUp.normalized : Vector3.up;
            var position = hitPoint + normal * m_PlaneLift;
            // ローカル -Z が頭側（normal 方向）を向くように配置する。
            var rotation = Quaternion.LookRotation(-normal, up);
            transform.SetPositionAndRotation(position, rotation);

            m_LastEasedAlpha = WristMenuMath.SmoothStep01(ringVisibility);
            if (m_MeshRenderer != null)
            {
                m_MeshRenderer.enabled = true;
                ApplyColor();
            }

            return true;
        }

        /// <summary>輪の内側に入っているかどうかの強調状態を設定する。</summary>
        public void SetHighlighted(bool highlighted)
        {
            if (m_IsHighlighted == highlighted)
                return;

            m_IsHighlighted = highlighted;
            if (m_MeshRenderer != null && m_MeshRenderer.enabled)
                ApplyColor();
        }

        /// <summary>視線の印を非表示にする。</summary>
        public void Hide()
        {
            m_IsHighlighted = false;
            m_LastEasedAlpha = 0f;
            if (m_MeshRenderer != null)
                m_MeshRenderer.enabled = false;
        }

        void ApplyColor()
        {
            var color = m_IsHighlighted ? m_InsideColor : m_NormalColor;
            color.a *= m_LastEasedAlpha;
            m_PropertyBlock.SetColor(k_BaseColorId, color);
            m_MeshRenderer.SetPropertyBlock(m_PropertyBlock);
        }
    }
}
