using System.Collections.Generic;
using KomariAR.FistGrab;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR
{
    /// <summary>
    /// PC の画面の窓（MacDisplaySurface を持つ窓。Mac・Windows とも）を頭の移動と回転に合わせて視界内に置く。
    /// つかんで動かした窓や後から開いた窓は、その位置を基準に追従する。
    /// 設定の「開発者」タブから入れる。保存はせず、起動するたびに切に戻る。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class PcScreenFollow : MonoBehaviour
    {
        sealed class Follower
        {
            public FloatingWindow Window;
            public XRGrabInteractable Grab;
            public WindowThrow Throw;
            public RectTransform CanvasRect;
            public Vector3 ViewOffset;
            public Vector3 FollowedHeadPosition;
            public bool Moving;
            public bool Held;
        }

        [Tooltip("頭（メインカメラ）。空なら Camera.main")]
        [SerializeField] Transform m_Head;

        [Tooltip("置き場所から水平にこれ以上ずれたら動き始める [m]。読もうと身を乗り出す・振り向くときの頭の揺れ（10〜15 cm）では動かさない")]
        [SerializeField, Min(0f)] float m_HorizontalStartDistance = 0.25f;

        [Tooltip("置き場所から上下にこれ以上ずれたら動き始める [m]。座る・立つでは追い、うなずく程度では動かさない")]
        [SerializeField, Min(0f)] float m_VerticalStartDistance = 0.2f;

        [Tooltip("置き場所にここまで近づいたら止まる [m]")]
        [SerializeField, Min(0f)] float m_StopDistance = 0.01f;

        [Tooltip("追いつく速さ。大きいほど早く追いつく")]
        [SerializeField, Min(0.1f)] float m_FollowSpeed = 6f;

        [Tooltip("これ以上離れたら（トラッキングのやり直しなど）なめらかに動かさず一度に置き直す [m]")]
        [SerializeField, Min(0.5f)] float m_SnapDistance = 3f;

        const float k_WindowScanIntervalSeconds = 0.5f;
        const float k_MinViewDepth = 0.35f;
        static readonly Rect k_VisibleViewport = new Rect(0.08f, 0.08f, 0.84f, 0.84f);

        readonly List<Follower> m_Followers = new List<Follower>();
        readonly Vector3[] m_FrustumCorners = new Vector3[4];
        Camera m_Camera;
        bool m_IsFollowing;
        int m_LastWindowCount;
        float m_NextWindowScan;

        /// <summary>PC の画面の窓をついてこさせるか。入れた瞬間の位置関係を保つ。</summary>
        public bool isFollowing
        {
            get => m_IsFollowing;
            set
            {
                if (m_IsFollowing == value)
                    return;

                m_IsFollowing = value;
                m_Followers.Clear();
                if (value)
                {
                    var camera = ResolveCamera();
                    if (camera != null)
                        AddNewWindows(camera.transform);
                }
                Debug.Log($"[KomariAR] PC の画面の追従: {(value ? "入" : "切")}（窓 {m_Followers.Count} 枚）");
            }
        }

        /// <summary>いまついてこさせている窓の枚数。</summary>
        public int followingCount => m_Followers.Count;

        void OnEnable() => Application.onBeforeRender += OnBeforeRender;

        void OnDisable() => Application.onBeforeRender -= OnBeforeRender;

        void LateUpdate()
        {
            if (!m_IsFollowing)
                return;

            var camera = ResolveCamera();
            if (camera == null)
                return;

            var head = camera.transform;
            RemoveGoneWindows();
            if (FloatingWindow.all.Count != m_LastWindowCount || Time.unscaledTime >= m_NextWindowScan)
                AddNewWindows(head);

            var factor = 1f - Mathf.Exp(-m_FollowSpeed * Time.unscaledDeltaTime);
            foreach (var follower in m_Followers)
                UpdateFollowAnchor(follower, head, factor);
            PlaceWindowsInView(camera);
        }

        // XR のカメラ姿勢は LateUpdate の後にも更新される。描画前に最新の向きを反映する。
        [BeforeRenderOrder(1000)]
        void OnBeforeRender()
        {
            if (m_IsFollowing && m_Camera != null)
                PlaceWindowsInView(m_Camera);
        }

        void UpdateFollowAnchor(Follower follower, Transform head, float factor)
        {
            // つかんでいる間と、投げて飛んでいる間は手と投げの動きに任せ、止まったところで位置関係を取り直す。
            if (IsMovedByHand(follower))
            {
                follower.Held = true;
                follower.Moving = false;
                return;
            }
            if (follower.Held)
            {
                follower.Held = false;
                CaptureAnchor(follower, head);
                return;
            }

            var headPosition = head.position;
            var toTarget = headPosition - follower.FollowedHeadPosition;
            if (toTarget.sqrMagnitude > m_SnapDistance * m_SnapDistance)
            {
                follower.FollowedHeadPosition = headPosition;
                follower.Moving = false;
                return;
            }

            if (!follower.Moving && IsWalkedAway(toTarget))
                follower.Moving = true;
            if (!follower.Moving)
                return;

            follower.FollowedHeadPosition = Vector3.Lerp(follower.FollowedHeadPosition, headPosition, factor);
            if (Vector3.Distance(follower.FollowedHeadPosition, headPosition) <= m_StopDistance)
                follower.Moving = false;
        }

        static void CaptureAnchor(Follower follower, Transform head)
        {
            follower.FollowedHeadPosition = head.position;
            var offset = head.InverseTransformDirection(follower.Window.transform.position - head.position);
            // 背後にあった窓も、同じくらいの距離で手前から読める位置に出す。
            if (offset.z <= 0f)
                offset.z = offset.magnitude;
            follower.ViewOffset = offset;
        }

        void PlaceWindowsInView(Camera camera)
        {
            if (m_Followers.Count == 0)
                return;

            GetViewSlopes(camera, out var min, out var max);
            var minDepth = Mathf.Max(k_MinViewDepth, camera.nearClipPlane + 0.05f);
            camera.transform.GetPositionAndRotation(out var headPosition, out var headRotation);
            var inverseRotation = Quaternion.Inverse(headRotation);
            foreach (var follower in m_Followers)
            {
                if (follower.Window == null || !follower.Window.isActiveAndEnabled || follower.Held || IsMovedByHand(follower))
                    continue;

                var translationLag = inverseRotation * (follower.FollowedHeadPosition - headPosition);
                var offset = follower.ViewOffset + translationLag;
                var canvas = follower.CanvasRect;
                var size = canvas != null
                    ? Vector2.Scale(canvas.rect.size, canvas.lossyScale)
                    : Vector2.zero;
                offset = FitInView(offset, size, min, max, minDepth);
                follower.Window.transform.SetPositionAndRotation(headPosition + headRotation * offset, headRotation);
            }
        }

        void GetViewSlopes(Camera camera, out Vector2 min, out Vector2 max)
        {
            // 深さ 1 m での視錐台の範囲。XR では両目から見える共通範囲を使う。
            if (camera.stereoEnabled)
            {
                camera.CalculateFrustumCorners(k_VisibleViewport, 1f, Camera.MonoOrStereoscopicEye.Left, m_FrustumCorners);
                Vector2 leftMin = m_FrustumCorners[0];
                Vector2 leftMax = m_FrustumCorners[2];
                camera.CalculateFrustumCorners(k_VisibleViewport, 1f, Camera.MonoOrStereoscopicEye.Right, m_FrustumCorners);
                min = Vector2.Max(leftMin, m_FrustumCorners[0]);
                max = Vector2.Min(leftMax, m_FrustumCorners[2]);
                if (min.x < max.x && min.y < max.y)
                    return;
            }

            camera.CalculateFrustumCorners(k_VisibleViewport, 1f, Camera.MonoOrStereoscopicEye.Mono, m_FrustumCorners);
            min = m_FrustumCorners[0];
            max = m_FrustumCorners[2];
        }

        static Vector3 FitInView(Vector3 offset, Vector2 size, Vector2 min, Vector2 max, float minDepth)
        {
            var span = max - min;
            // 窓が近すぎるときは、拡大率を保ったまま枠が入る距離まで下げる。
            var fitDepth = Mathf.Max(size.x / span.x, size.y / span.y);
            offset.z = Mathf.Max(offset.z, Mathf.Max(minDepth, fitDepth));
            var halfSize = size * 0.5f;
            var minPosition = min * offset.z + halfSize;
            var maxPosition = max * offset.z - halfSize;
            offset.x = Mathf.Clamp(offset.x, minPosition.x, maxPosition.x);
            offset.y = Mathf.Clamp(offset.y, minPosition.y, maxPosition.y);
            return offset;
        }

        static bool IsMovedByHand(Follower follower)
        {
            return (follower.Grab != null && follower.Grab.isSelected)
                   || (follower.Throw != null && follower.Throw.isFlying);
        }

        /// <summary>歩く・座る・立つで置き場所から離れたか。身を乗り出す程度の頭の位置の揺れは含めない。</summary>
        bool IsWalkedAway(Vector3 toTarget)
        {
            var horizontal = new Vector2(toTarget.x, toTarget.z).magnitude;
            return horizontal > m_HorizontalStartDistance || Mathf.Abs(toTarget.y) > m_VerticalStartDistance;
        }

        /// <summary>閉じた窓と隠した窓を外す。隠した窓がまた出たら、そのときの位置関係で追い直す。</summary>
        void RemoveGoneWindows()
        {
            for (var i = m_Followers.Count - 1; i >= 0; i--)
            {
                var window = m_Followers[i].Window;
                if (window == null || !window.isActiveAndEnabled)
                    m_Followers.RemoveAt(i);
            }
        }

        void AddNewWindows(Transform head)
        {
            m_NextWindowScan = Time.unscaledTime + k_WindowScanIntervalSeconds;
            var windows = FloatingWindow.all;
            m_LastWindowCount = windows.Count;
            for (var i = 0; i < windows.Count; i++)
            {
                var window = windows[i];
                if (window == null || IsFollowing(window) || window.GetComponentInChildren<MacDisplaySurface>() == null)
                    continue;

                var follower = new Follower
                {
                    Window = window,
                    Grab = window.GetComponent<XRGrabInteractable>(),
                    Throw = window.GetComponent<WindowThrow>(),
                    CanvasRect = window.GetComponentInChildren<Canvas>()?.transform as RectTransform,
                };
                CaptureAnchor(follower, head);
                m_Followers.Add(follower);
            }
        }

        bool IsFollowing(FloatingWindow window)
        {
            foreach (var follower in m_Followers)
            {
                if (follower.Window == window)
                    return true;
            }
            return false;
        }

        Camera ResolveCamera()
        {
            if (m_Camera != null)
                return m_Camera;

            if (m_Head != null)
                m_Head.TryGetComponent(out m_Camera);
            if (m_Camera == null)
                m_Camera = Camera.main;
            return m_Camera;
        }
    }
}
