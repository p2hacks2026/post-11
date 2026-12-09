using System.Collections;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR
{
    /// <summary>
    /// 手元だけ現実が見える「窓」。机の上のキーボードとマウスを、VR の背景をくり抜いて見えるようにする。
    /// 窓の面(KomariAR/PassthroughCutout シェーダー)が画面のアルファを 0 にし、そこにパススルーの映像が出る。
    /// 起動時に頭の少し前・下に水平に置く。奥の縁にある取っ手をグーでつかむと動かせ、両手でグーでつかむと大きさを変えられる。
    /// 動かした場所は覚えておき、次の起動でも同じ場所(頭から見た相対位置)に出す。
    /// </summary>
    [DisallowMultipleComponent]
    public class DeskPassthrough : MonoBehaviour
    {
        const string k_PrefsKey = "KomariAR.DeskPassthrough";

        [Tooltip("位置の基準になる頭(カメラ)。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head;
        [SerializeField] XRGrabInteractable m_Grab;

        [Header("大きさ(スケール 1 のとき)[m]")]
        [SerializeField, Min(0.05f)] float m_Width = 0.8f;
        [SerializeField, Min(0.05f)] float m_Depth = 0.4f;

        [Header("最初の置き場所(頭から見て)[m]")]
        [SerializeField] float m_Forward = 0.42f;
        [SerializeField] float m_Down = 0.48f;
        [Tooltip("頭の位置が取れるまで待つ最大時間 [秒]")]
        [SerializeField, Min(0f)] float m_TrackingWaitTimeout = 3f;

        [Header("手がここにある間は、Mac の画面へのクリックを止める")]
        [Tooltip("窓の面から上にこの高さまでを「机の上」とみなす [m]")]
        [SerializeField, Min(0f)] float m_HandHeight = 0.25f;
        [SerializeField, Min(0f)] float m_Margin = 0.08f;

        Vector3 m_AnchorPosition;
        Vector3 m_AnchorForward = Vector3.forward;

        public static DeskPassthrough instance { get; private set; }

        /// <summary>有効な窓の数。1 つでもあれば PassthroughController がパススルーの映像を有効にする。</summary>
        public static int activeCount { get; private set; }

        void Awake()
        {
            instance = this;
        }

        void OnEnable()
        {
            activeCount++;
            if (m_Grab != null)
                m_Grab.selectExited.AddListener(OnReleased);
        }

        void OnDisable()
        {
            activeCount--;
            if (m_Grab != null)
                m_Grab.selectExited.RemoveListener(OnReleased);
        }

        void OnDestroy()
        {
            if (instance == this)
                instance = null;
        }

        IEnumerator Start()
        {
            // トラッキング開始前はカメラが原点にいるので、頭の位置が入るまで少し待つ。
            var deadline = Time.realtimeSinceStartup + m_TrackingWaitTimeout;
            while (Time.realtimeSinceStartup < deadline)
            {
                var head = ResolveHead();
                if (head != null && head.localPosition.sqrMagnitude > 1e-6f)
                    break;
                yield return null;
            }

            yield return null;
            Place();
        }

        /// <summary>オン/オフを切り替える(操作パネルのボタンから呼ばれる)。</summary>
        public void Toggle() => gameObject.SetActive(!gameObject.activeSelf);

        /// <summary>その位置(手など)が、窓の上の「机の上」の範囲に入っているか。</summary>
        public bool Contains(Vector3 worldPosition)
        {
            var local = transform.InverseTransformPoint(worldPosition);
            var scale = Mathf.Max(transform.lossyScale.x, 1e-4f);
            return Mathf.Abs(local.x) <= m_Width * 0.5f + m_Margin / scale
                && Mathf.Abs(local.z) <= m_Depth * 0.5f + m_Margin / scale
                && local.y >= -m_Margin / scale
                && local.y <= m_HandHeight / scale;
        }

        void Place()
        {
            var head = ResolveHead();
            m_AnchorPosition = head != null ? head.position : Vector3.up * 1.2f;
            var forward = head != null ? Vector3.ProjectOnPlane(head.forward, Vector3.up) : Vector3.forward;
            m_AnchorForward = forward.sqrMagnitude > 1e-6f ? forward.normalized : Vector3.forward;

            // 既定: 頭の少し前・下に、水平に置く。前に動かしたことがあれば、そのときの相対位置にする。
            var offset = new Vector3(0f, -m_Down, m_Forward);
            var yaw = 0f;
            var pitch = 0f;
            var scale = 1f;
            var saved = PlayerPrefs.GetString(k_PrefsKey, string.Empty).Split(',');
            if (saved.Length == 6
                && float.TryParse(saved[0], out var x) && float.TryParse(saved[1], out var y) && float.TryParse(saved[2], out var z)
                && float.TryParse(saved[3], out var savedYaw) && float.TryParse(saved[4], out var savedPitch)
                && float.TryParse(saved[5], out var savedScale))
            {
                offset = new Vector3(x, y, z);
                yaw = savedYaw;
                pitch = savedPitch;
                scale = Mathf.Clamp(savedScale, 0.3f, 3f);
            }

            var frame = Quaternion.LookRotation(m_AnchorForward, Vector3.up);
            transform.SetPositionAndRotation(m_AnchorPosition + frame * offset, frame * Quaternion.Euler(pitch, yaw, 0f));
            transform.localScale = Vector3.one * scale;
        }

        void OnReleased(SelectExitEventArgs args)
        {
            if (m_Grab.isSelected)
                return;

            // 机は水平なので、横への傾き(ロール)は捨てて置き直す。
            var frame = Quaternion.LookRotation(m_AnchorForward, Vector3.up);
            var local = Quaternion.Inverse(frame) * transform.rotation;
            var euler = local.eulerAngles;
            var pitch = Mathf.DeltaAngle(0f, euler.x);
            var yaw = Mathf.DeltaAngle(0f, euler.y);
            transform.rotation = frame * Quaternion.Euler(pitch, yaw, 0f);

            var offset = Quaternion.Inverse(frame) * (transform.position - m_AnchorPosition);
            PlayerPrefs.SetString(k_PrefsKey, string.Join(",",
                offset.x.ToString("F4"), offset.y.ToString("F4"), offset.z.ToString("F4"),
                yaw.ToString("F2"), pitch.ToString("F2"), transform.localScale.x.ToString("F3")));
            PlayerPrefs.Save();
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }
    }
}
