using System.Collections.Generic;
using KomariAR.FistGrab;
using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR
{
    /// <summary>
    /// 両手で同時につまむ(ピンチする)と、手の間隔に合わせてウィンドウを拡大縮小する。
    /// つまむ場所はどこでもよい(ウィンドウの上でも、何もない空中でも)。
    /// 対象は、どちらかの手で掴んでいるウィンドウ。掴んでいなければ、視線の正面にいちばん近いウィンドウ。
    /// シーンに 1 つ置く。
    /// </summary>
    [DisallowMultipleComponent]
    public class TwoHandScaler : MonoBehaviour
    {
        [Tooltip("視線の基準になる頭(カメラ)。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head;
        [Tooltip("両手の間隔がこれより狭いときは始めない [m](誤動作と極端な倍率を防ぐ)")]
        [SerializeField, Min(0.01f)] float m_MinHandDistance = 0.04f;

        readonly List<XRBaseInputInteractor> m_Left = new List<XRBaseInputInteractor>();
        readonly List<XRBaseInputInteractor> m_Right = new List<XRBaseInputInteractor>();
        float m_NextRescan;

        FloatingWindow m_Target;
        Transform m_LeftHand;
        Transform m_RightHand;
        float m_StartDistance;
        float m_StartRatio;

        /// <summary>いま拡大縮小の最中か。ページのタップやスクロールを止めるために使う。</summary>
        public static bool isScaling { get; private set; }

        void OnDisable()
        {
            StopScaling();
        }

        void Update()
        {
            // 手とコントローラーの切り替えでインタラクターが入れ替わるので、ときどき探し直す。
            if (Time.unscaledTime >= m_NextRescan)
            {
                m_NextRescan = Time.unscaledTime + 2f;
                Rescan();
            }

            var left = FindPinching(m_Left);
            var right = FindPinching(m_Right);

            if (m_Target != null)
            {
                if (left == null || right == null || m_LeftHand == null || m_RightHand == null)
                {
                    StopScaling();
                    return;
                }

                var ratio = Vector3.Distance(m_LeftHand.position, m_RightHand.position) / m_StartDistance;
                m_Target.scaleRatio = m_StartRatio * ratio;
                return;
            }

            if (left == null || right == null)
                return;

            var distance = Vector3.Distance(left.transform.position, right.transform.position);
            if (distance < m_MinHandDistance)
                return;

            var target = PickWindow(left, right);
            if (target == null)
                return;

            m_Target = target;
            m_LeftHand = left.transform;
            m_RightHand = right.transform;
            m_StartDistance = distance;
            m_StartRatio = target.scaleRatio;
            isScaling = true;
        }

        void StopScaling()
        {
            m_Target = null;
            m_LeftHand = null;
            m_RightHand = null;
            isScaling = false;
        }

        void Rescan()
        {
            m_Left.Clear();
            m_Right.Clear();
            foreach (var interactor in FindObjectsByType<XRBaseInputInteractor>(FindObjectsInactive.Include, FindObjectsSortMode.None))
            {
                if (interactor.handedness == InteractorHandedness.Left)
                    m_Left.Add(interactor);
                else if (interactor.handedness == InteractorHandedness.Right)
                    m_Right.Add(interactor);
            }
        }

        /// <summary>その手でいまつまんでいるインタラクター。つまんでいなければ null。</summary>
        static XRBaseInputInteractor FindPinching(List<XRBaseInputInteractor> hand)
        {
            foreach (var interactor in hand)
            {
                if (interactor == null || !interactor.isActiveAndEnabled)
                    continue;
                // 机の上(キーボードやマウスを触っている手)でのピンチは数えない。
                var desk = DeskPassthrough.instance;
                if (desk != null && desk.isActiveAndEnabled && desk.Contains(interactor.transform.position))
                    continue;
                // 掴む入力(selectInput)がグーに差し替えられた手では、ピンチ(uiPressInput)だけを見る。
                if (interactor is NearFarInteractor nearFar)
                {
                    if (nearFar.uiPressInput.ReadIsPerformed())
                        return interactor;
                    if (!(nearFar.selectInput.GetObjectReference() is FistGrabInput)
                        && nearFar.selectInput.ReadIsPerformed())
                        return interactor;
                    continue;
                }
                if (interactor.selectInput.ReadIsPerformed())
                    return interactor;
            }

            return null;
        }

        FloatingWindow PickWindow(XRBaseInputInteractor left, XRBaseInputInteractor right)
        {
            // どちらかの手で掴んでいるウィンドウがあれば、それを優先する。
            var grabbed = GrabbedWindow(left);
            if (grabbed == null)
                grabbed = GrabbedWindow(right);
            if (grabbed != null)
                return grabbed;

            // ウィンドウ以外(手元の窓の取っ手など)を掴んでいるときは、ウィンドウを拡大縮小しない。
            if (left.hasSelection || right.hasSelection)
                return null;

            var head = m_Head != null ? m_Head : (Camera.main != null ? Camera.main.transform : null);
            if (head == null)
                return FloatingWindow.all.Count > 0 ? FloatingWindow.all[0] : null;

            FloatingWindow best = null;
            var bestAngle = float.MaxValue;
            foreach (var window in FloatingWindow.all)
            {
                var angle = Vector3.Angle(head.forward, window.transform.position - head.position);
                if (angle < bestAngle)
                {
                    bestAngle = angle;
                    best = window;
                }
            }

            return best;
        }

        static FloatingWindow GrabbedWindow(XRBaseInputInteractor interactor)
        {
            foreach (var interactable in interactor.interactablesSelected)
            {
                var window = interactable.transform.GetComponentInParent<FloatingWindow>();
                if (window != null)
                    return window;
            }

            return null;
        }
    }
}
