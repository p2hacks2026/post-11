using System.Collections;
using UnityEngine;

namespace KomariAR
{
    /// <summary>
    /// ユーザーの正面にウィンドウを生成する。
    /// テスト用に起動時に数枚出すほか、Spawn() を呼べば任意のタイミングで追加できる
    /// (将来 AI がヒントを出すときの入口)。
    /// </summary>
    public class WindowSpawner : MonoBehaviour
    {
        [Header("生成するもの")]
        [SerializeField] FloatingWindow m_WindowPrefab;
        [Tooltip("生成位置の基準になる頭(カメラ)。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head;

        [Header("位置")]
        [Tooltip("頭からウィンドウまでの水平距離 [m]")]
        [SerializeField, Min(0.1f)] float m_Distance = 0.6f;
        [Tooltip("目線からの高さのずれ [m]。マイナスで目線より下")]
        [SerializeField] float m_HeightOffset = -0.1f;
        [Tooltip("複数枚出すときの、隣り合うウィンドウの角度差 [度]")]
        [SerializeField, Range(0f, 90f)] float m_AngleStep = 50f;

        [Header("ブラウザ")]
        [SerializeField] FloatingWindow m_BrowserPrefab;
        [Tooltip("起動時に正面へブラウザを 1 枚出す")]
        [SerializeField] bool m_SpawnBrowserOnStart = true;
        [SerializeField, Min(0.1f)] float m_BrowserDistance = 0.65f;
        [SerializeField] float m_BrowserHeightOffset = -0.05f;
        [Tooltip("起動時のブラウザの方向 [度]。0 で正面、マイナスで左")]
        [SerializeField] float m_BrowserYaw;

        [Header("起動時のテスト生成")]
        [SerializeField] bool m_SpawnOnStart = true;
        [SerializeField, Range(0, 9)] int m_InitialCount = 2;
        [SerializeField] string[] m_InitialTitles = { "Reference A", "Reference B", "Reference C" };
        [Tooltip("頭の位置が取れるまで待つ最大時間 [秒]")]
        [SerializeField, Min(0f)] float m_TrackingWaitTimeout = 3f;

        IEnumerator Start()
        {
            var spawnBrowser = m_SpawnBrowserOnStart && m_BrowserPrefab != null;
            var spawnCards = m_SpawnOnStart && m_InitialCount > 0;
            if (!spawnBrowser && !spawnCards)
                yield break;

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
            if (spawnBrowser)
                SpawnBrowser(m_BrowserYaw);
            if (spawnCards)
                SpawnRow(m_InitialCount, spawnBrowser && Mathf.Approximately(m_BrowserYaw, 0f) ? 1 : 0);
        }

        /// <summary>ユーザーの正面にブラウザウィンドウを 1 枚生成する。</summary>
        public FloatingWindow SpawnBrowser(float yawOffsetDegrees = 0f)
        {
            return SpawnPrefab(m_BrowserPrefab, yawOffsetDegrees, null, m_BrowserDistance, m_BrowserHeightOffset);
        }

        /// <summary>指定した位置にブラウザウィンドウを 1 枚生成する(向きは頭の方へ向ける)。</summary>
        public FloatingWindow SpawnBrowserAt(Vector3 position)
        {
            if (m_BrowserPrefab == null)
            {
                Debug.LogWarning("[KomariAR] WindowSpawner: 生成するプレハブが未設定です。", this);
                return null;
            }
            var head = ResolveHead();
            var headPosition = head != null ? head.position : transform.position;
            var facing = position - headPosition;
            if (facing.sqrMagnitude < 1e-6f)
                facing = Vector3.forward;
            return Instantiate(m_BrowserPrefab, position, Quaternion.LookRotation(facing.normalized, Vector3.up));
        }

        /// <summary>
        /// 正面を中心に、左右へ扇状に count 枚並べて生成する。
        /// firstSlot を 1 にすると正面(ブラウザの場所)を空けて左右から並べる。
        /// </summary>
        public void SpawnRow(int count, int firstSlot = 0)
        {
            for (var i = 0; i < count; i++)
            {
                // 0, +1, -1, +2, -2 ... の順に正面から外側へ並べる。
                var order = i + firstSlot;
                var slot = (order + 1) / 2 * ((order % 2 == 1) ? 1 : -1);
                var title = (m_InitialTitles != null && i < m_InitialTitles.Length) ? m_InitialTitles[i] : null;
                Spawn(slot * m_AngleStep, title);
            }
        }

        /// <summary>
        /// ユーザーの正面(yawOffsetDegrees だけ左右に振った方向)にウィンドウを1枚生成する。
        /// </summary>
        public FloatingWindow Spawn(float yawOffsetDegrees = 0f, string title = null)
        {
            return SpawnPrefab(m_WindowPrefab, yawOffsetDegrees, title, m_Distance, m_HeightOffset);
        }

        FloatingWindow SpawnPrefab(FloatingWindow prefab, float yawOffsetDegrees, string title, float distance, float heightOffset)
        {
            if (prefab == null)
            {
                Debug.LogWarning("[KomariAR] WindowSpawner: 生成するプレハブが未設定です。", this);
                return null;
            }

            var head = ResolveHead();
            var headPosition = head != null ? head.position : transform.position;
            var headForward = head != null ? head.forward : transform.forward;

            // 視線の上下に左右されないよう、水平面に投影した正面方向を使う。
            var flatForward = Vector3.ProjectOnPlane(headForward, Vector3.up);
            if (flatForward.sqrMagnitude < 1e-6f)
                flatForward = Vector3.forward;
            flatForward.Normalize();

            var direction = Quaternion.AngleAxis(yawOffsetDegrees, Vector3.up) * flatForward;
            var position = headPosition + direction * distance + Vector3.up * heightOffset;
            var rotation = Quaternion.LookRotation((position - headPosition).normalized, Vector3.up);

            var window = Instantiate(prefab, position, rotation);
            if (!string.IsNullOrEmpty(title))
                window.title = title;
            return window;
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }
    }
}
