using System.Collections.Generic;
using KomariAR.FistGrab;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR
{
    /// <summary>
    /// PC の画面の窓（MacDisplaySurface を持つ窓。Mac・Windows とも）を、歩いたぶんだけ平行移動させてついてこさせる。発表のスピーカーノート用。
    /// 窓の向きは変えないので、振り返ってスクリーンを見ても、ノートは観客側に残る。
    /// 入れた瞬間の頭と窓の位置関係を保ち、つかんで動かして離すと、その位置関係で保ち直す。
    /// 入れている間に増えた窓も、出てきた位置との位置関係でついてくる。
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
            public Vector3 Offset;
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

        /// <summary>新しく出た窓を探す間隔 [秒]。窓が増えるのはまれなので毎フレームは探さない。</summary>
        const float k_WindowScanIntervalSeconds = 0.5f;

        readonly List<Follower> m_Followers = new List<Follower>();
        bool m_IsFollowing;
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
                    AddNewWindows();
                Debug.Log($"[KomariAR] PC の画面の追従: {(value ? "入" : "切")}（窓 {m_Followers.Count} 枚）");
            }
        }

        /// <summary>いまついてこさせている窓の枚数。</summary>
        public int followingCount => m_Followers.Count;

        void LateUpdate()
        {
            if (!m_IsFollowing)
                return;

            var head = ResolveHead();
            if (head == null)
                return;

            RemoveGoneWindows();
            if (Time.unscaledTime >= m_NextWindowScan)
                AddNewWindows();

            var headPosition = head.position;
            var factor = 1f - Mathf.Exp(-m_FollowSpeed * Time.unscaledDeltaTime);
            foreach (var follower in m_Followers)
                Follow(follower, headPosition, factor);
        }

        void Follow(Follower follower, Vector3 headPosition, float factor)
        {
            var windowTransform = follower.Window.transform;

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
                follower.Offset = windowTransform.position - headPosition;
                return;
            }

            var target = headPosition + follower.Offset;
            var toTarget = target - windowTransform.position;
            if (toTarget.magnitude > m_SnapDistance)
            {
                windowTransform.position = target;
                follower.Moving = false;
                return;
            }

            if (!follower.Moving && IsWalkedAway(toTarget))
                follower.Moving = true;
            if (!follower.Moving)
                return;

            windowTransform.position = Vector3.Lerp(windowTransform.position, target, factor);
            if (Vector3.Distance(windowTransform.position, target) <= m_StopDistance)
                follower.Moving = false;
        }

        static bool IsMovedByHand(Follower follower)
        {
            return (follower.Grab != null && follower.Grab.isSelected)
                   || (follower.Throw != null && follower.Throw.isFlying);
        }

        /// <summary>歩く・座る・立つで置き場所から離れたか。身を乗り出す・振り向く程度の頭の揺れは含めない。</summary>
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

        void AddNewWindows()
        {
            m_NextWindowScan = Time.unscaledTime + k_WindowScanIntervalSeconds;

            var head = ResolveHead();
            if (head == null)
                return;

            var windows = FloatingWindow.all;
            for (var i = 0; i < windows.Count; i++)
            {
                var window = windows[i];
                if (window == null || IsFollowing(window) || window.GetComponentInChildren<MacDisplaySurface>() == null)
                    continue;

                m_Followers.Add(new Follower
                {
                    Window = window,
                    Grab = window.GetComponent<XRGrabInteractable>(),
                    Throw = window.GetComponent<WindowThrow>(),
                    Offset = window.transform.position - head.position,
                });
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

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }
    }
}
