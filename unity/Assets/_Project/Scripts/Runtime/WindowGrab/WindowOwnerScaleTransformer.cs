using UnityEngine;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;
using UnityEngine.XR.Interaction.Toolkit.Transformers;

namespace KomariAR.WindowGrab
{
    /// <summary>
    /// ウィンドウ専用の掴み変換。
    /// 片手で掴んでいる間は先につかんだ手（占有者）だけで位置と向きを動かし、
    /// 両手で掴むと位置と向きを固定したまま両手の距離比で大きさを変える。
    /// 片方の手を離すと残った手との相対姿勢を取り直し、窓が跳ねずに片手移動へ戻る。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WindowOwnerScaleTransformer : XRBaseGrabTransformer
    {
        enum GrabMode
        {
            None,
            OneHandMove,
            TwoHandResize,
        }

        // 連続的なサイズ変更で毎フレームログが出ないよう、この倍率変化ごとに 1 行だけ出力する。
        const float k_ScaleLogStep = 0.1f;
        const float k_ScaleBoundaryEpsilon = 0.005f;

        [Header("拡大縮小（生成時の大きさに対する倍率）")]
        [SerializeField, Min(0.01f)] float m_MinScaleRatio = 0.5f;
        [SerializeField, Min(0.01f)] float m_MaxScaleRatio = 3f;
        [Tooltip("両手の間隔がこれより狭いときは基準を取らない [m]（誤動作と極端な倍率を防ぐ）")]
        [SerializeField, Min(0.01f)] float m_MinHandDistance = 0.04f;

        static int s_ActiveScalingCount;

        XRGrabInteractable m_LinkedInteractable;
        Vector3 m_BaseScale = Vector3.one;
        bool m_HasCapturedBaseScale;

        GrabMode m_Mode = GrabMode.None;
        bool m_IsCountingAsScaling;

        // 片手移動（占有者のアタッチ姿勢から見たウィンドウの相対姿勢）
        IXRSelectInteractor m_OwnerInteractor;
        Vector3 m_OwnerLocalPosOffset;
        Quaternion m_OwnerLocalRotOffset = Quaternion.identity;

        // 両手拡大縮小（位置・向き固定、開始時の手間隔と倍率を基準にする）
        Pose m_LockedPose;
        bool m_HasResizeBaseline;
        float m_StartHandDistance;
        float m_StartScaleRatio = 1f;
        float m_LastLoggedScaleRatio = 1f;

        /// <summary>いずれかのウィンドウが両手での大きさ調整中か。ページへのタッチ・クリック抑止に使う。</summary>
        public static bool isScaling => s_ActiveScalingCount > 0;

        /// <summary>最小倍率（生成時の大きさに対する比）。</summary>
        public float minimumScaleRatio
        {
            get => m_MinScaleRatio;
            set => m_MinScaleRatio = Mathf.Max(0.01f, value);
        }

        /// <summary>最大倍率（生成時の大きさに対する比）。</summary>
        public float maximumScaleRatio
        {
            get => m_MaxScaleRatio;
            set => m_MaxScaleRatio = Mathf.Max(m_MinScaleRatio, value);
        }

        /// <summary>両手での拡大縮小を開始する最小の手間隔 [m]。</summary>
        public float minHandDistance
        {
            get => m_MinHandDistance;
            set => m_MinHandDistance = Mathf.Max(0.01f, value);
        }

        protected override RegistrationMode registrationMode => RegistrationMode.SingleAndMultiple;

        void Awake()
        {
            CaptureBaseScaleIfNeeded();
        }

        void OnValidate()
        {
            if (m_MaxScaleRatio < m_MinScaleRatio)
                m_MaxScaleRatio = m_MinScaleRatio;
        }

        void OnDisable()
        {
            EndAllGrab(logIfTwoHand: false);
        }

        protected override void OnDestroy()
        {
            UnbindLastSelectExited();
            EndAllGrab(logIfTwoHand: false);
            base.OnDestroy();
        }

        public override void OnLink(XRGrabInteractable grabInteractable)
        {
            base.OnLink(grabInteractable);
            CaptureBaseScaleIfNeeded();
            UnbindLastSelectExited();
            m_LinkedInteractable = grabInteractable;
            if (m_LinkedInteractable != null)
                m_LinkedInteractable.lastSelectExited.AddListener(OnLastSelectExited);
        }

        public override void OnUnlink(XRGrabInteractable grabInteractable)
        {
            UnbindLastSelectExited();
            EndAllGrab(logIfTwoHand: false);
            base.OnUnlink(grabInteractable);
        }

        public override void OnGrab(XRGrabInteractable grabInteractable)
        {
            base.OnGrab(grabInteractable);
            CaptureBaseScaleIfNeeded();
        }

        public override void OnGrabCountChanged(
            XRGrabInteractable grabInteractable,
            Pose targetPose,
            Vector3 localScale)
        {
            base.OnGrabCountChanged(grabInteractable, targetPose, localScale);
            if (grabInteractable == null)
                return;

            CaptureBaseScaleIfNeeded();

            var interactors = grabInteractable.interactorsSelecting;
            var count = interactors.Count;

            if (count == 0)
            {
                EndAllGrab(logIfTwoHand: true);
                return;
            }

            if (count == 1)
            {
                EnterOneHandMove(grabInteractable, interactors[0]);
                return;
            }

            EnterTwoHandResize(grabInteractable, interactors[0], interactors[1], localScale);
        }

        public override void Process(
            XRGrabInteractable grabInteractable,
            XRInteractionUpdateOrder.UpdatePhase updatePhase,
            ref Pose targetPose,
            ref Vector3 localScale)
        {
            if (grabInteractable == null)
                return;

            switch (updatePhase)
            {
                case XRInteractionUpdateOrder.UpdatePhase.Dynamic:
                case XRInteractionUpdateOrder.UpdatePhase.OnBeforeRender:
                    break;
                default:
                    return;
            }

            var interactors = grabInteractable.interactorsSelecting;
            var count = interactors.Count;
            if (count == 0)
                return;

            if (count == 1)
            {
                // イベント順の差異に備え、占有者が未設定または入れ替わっていればここで同期する。
                if (m_Mode != GrabMode.OneHandMove || m_OwnerInteractor != interactors[0])
                    EnterOneHandMove(grabInteractable, interactors[0]);

                ProcessOneHandMove(grabInteractable, ref targetPose);
                return;
            }

            if (m_Mode != GrabMode.TwoHandResize)
                EnterTwoHandResize(grabInteractable, interactors[0], interactors[1], localScale);

            ProcessTwoHandResize(interactors[0], interactors[1], ref targetPose, ref localScale);
        }

        void OnLastSelectExited(SelectExitEventArgs args)
        {
            EndAllGrab(logIfTwoHand: true);
        }

        void EnterOneHandMove(XRGrabInteractable grabInteractable, IXRSelectInteractor owner)
        {
            var wasTwoHand = m_Mode == GrabMode.TwoHandResize;
            SetScalingActive(false);

            m_Mode = GrabMode.OneHandMove;
            m_OwnerInteractor = owner;
            m_HasResizeBaseline = false;

            // 現在の窓の姿勢と残った手のアタッチ姿勢から相対姿勢を取り直し、切り替え時に窓が跳ねないようにする。
            var windowTransform = grabInteractable.transform;
            var attachPose = GetAttachPose(owner, grabInteractable);
            var invAttachRot = Quaternion.Inverse(attachPose.rotation);
            m_OwnerLocalPosOffset = invAttachRot * (windowTransform.position - attachPose.position);
            m_OwnerLocalRotOffset = invAttachRot * windowTransform.rotation;

            if (wasTwoHand)
            {
                var ratio = GetScaleRatio(windowTransform.localScale);
                m_LastLoggedScaleRatio = ratio;
                Debug.Log($"[KomariAR] WindowResize モード変更: window={gameObject.name} 両手→片手 scale={ratio:F2}x");
            }
        }

        void EnterTwoHandResize(
            XRGrabInteractable grabInteractable,
            IXRSelectInteractor first,
            IXRSelectInteractor second,
            Vector3 localScale)
        {
            var wasOneHand = m_Mode == GrabMode.OneHandMove;
            var alreadyTwoHand = m_Mode == GrabMode.TwoHandResize;

            m_Mode = GrabMode.TwoHandResize;
            SetScalingActive(true);

            // 大きさ調整中は窓の中心位置と向きを動かさない。
            if (!alreadyTwoHand)
            {
                var windowTransform = grabInteractable.transform;
                m_LockedPose = new Pose(windowTransform.position, windowTransform.rotation);
            }

            var currentRatio = GetScaleRatio(localScale);
            var distance = GetHandDistance(first, second);
            if (distance >= m_MinHandDistance)
            {
                m_StartHandDistance = distance;
                m_StartScaleRatio = currentRatio;
                m_HasResizeBaseline = true;
            }
            else
            {
                m_HasResizeBaseline = false;
            }

            if (!alreadyTwoHand)
            {
                m_LastLoggedScaleRatio = currentRatio;
                var transition = wasOneHand ? "片手→両手" : "開始→両手";
                Debug.Log($"[KomariAR] WindowResize モード変更: window={gameObject.name} {transition} scale={currentRatio:F2}x");
            }
        }

        void ProcessOneHandMove(XRGrabInteractable grabInteractable, ref Pose targetPose)
        {
            if (m_OwnerInteractor == null)
                return;

            var attachPose = GetAttachPose(m_OwnerInteractor, grabInteractable);
            targetPose.position = attachPose.position + attachPose.rotation * m_OwnerLocalPosOffset;
            targetPose.rotation = attachPose.rotation * m_OwnerLocalRotOffset;
        }

        void ProcessTwoHandResize(
            IXRSelectInteractor first,
            IXRSelectInteractor second,
            ref Pose targetPose,
            ref Vector3 localScale)
        {
            // 位置と向きは開始時のまま固定し、大きさだけを変える。
            targetPose = m_LockedPose;

            var currentDistance = GetHandDistance(first, second);
            if (!m_HasResizeBaseline)
            {
                if (currentDistance < m_MinHandDistance)
                    return;

                m_StartHandDistance = currentDistance;
                m_StartScaleRatio = GetScaleRatio(localScale);
                m_HasResizeBaseline = true;
                return;
            }

            if (m_StartHandDistance <= 1e-4f)
                return;

            var targetRatio = Mathf.Clamp(
                m_StartScaleRatio * (currentDistance / m_StartHandDistance),
                m_MinScaleRatio,
                m_MaxScaleRatio);

            localScale = m_BaseScale * targetRatio;
            LogScaleIfChanged(targetRatio);
        }

        void EndAllGrab(bool logIfTwoHand)
        {
            var wasTwoHand = m_Mode == GrabMode.TwoHandResize;
            SetScalingActive(false);

            m_Mode = GrabMode.None;
            m_OwnerInteractor = null;
            m_HasResizeBaseline = false;

            if (logIfTwoHand && wasTwoHand)
            {
                var ratio = GetScaleRatio(transform.localScale);
                m_LastLoggedScaleRatio = ratio;
                Debug.Log($"[KomariAR] WindowResize モード変更: window={gameObject.name} 両手→解放 scale={ratio:F2}x");
            }
        }

        void LogScaleIfChanged(float currentRatio)
        {
            var delta = Mathf.Abs(currentRatio - m_LastLoggedScaleRatio);
            var hitBoundary = (Mathf.Approximately(currentRatio, m_MinScaleRatio) ||
                               Mathf.Approximately(currentRatio, m_MaxScaleRatio)) &&
                              delta >= k_ScaleBoundaryEpsilon;

            if (delta < k_ScaleLogStep && !hitBoundary)
                return;

            m_LastLoggedScaleRatio = currentRatio;
            Debug.Log($"[KomariAR] WindowResize 倍率変更: window={gameObject.name} scale={currentRatio:F2}x");
        }

        void CaptureBaseScaleIfNeeded()
        {
            if (m_HasCapturedBaseScale)
                return;

            var currentLocalScale = transform.localScale;
            m_BaseScale = Mathf.Abs(currentLocalScale.x) > 1e-4f ? currentLocalScale : Vector3.one;
            m_HasCapturedBaseScale = true;
        }

        float GetScaleRatio(Vector3 currentScale)
        {
            CaptureBaseScaleIfNeeded();
            return Mathf.Abs(m_BaseScale.x) > 1e-4f ? currentScale.x / m_BaseScale.x : 1f;
        }

        void SetScalingActive(bool active)
        {
            if (m_IsCountingAsScaling == active)
                return;

            m_IsCountingAsScaling = active;
            s_ActiveScalingCount = Mathf.Max(0, s_ActiveScalingCount + (active ? 1 : -1));
        }

        void UnbindLastSelectExited()
        {
            if (m_LinkedInteractable != null)
            {
                m_LinkedInteractable.lastSelectExited.RemoveListener(OnLastSelectExited);
                m_LinkedInteractable = null;
            }
        }

        static Pose GetAttachPose(IXRSelectInteractor interactor, XRGrabInteractable grabInteractable)
        {
            var attach = interactor.GetAttachTransform(grabInteractable);
            if (attach == null)
                attach = interactor.transform;
            return new Pose(attach.position, attach.rotation);
        }

        static float GetHandDistance(IXRSelectInteractor first, IXRSelectInteractor second)
        {
            // 遠くから光線で掴んだ場合でも両手の間隔に素直に追従させるため、手の位置を使う。
            // Near-Far Interactor の Transform はリグによって手と一緒に動かないことがあるため、
            // 取れるときは XR Hands の手のひらの位置（投げと同じ元）を使う。
            return Vector3.Distance(GetHandPosition(first), GetHandPosition(second));
        }

        static Vector3 GetHandPosition(IXRSelectInteractor interactor)
        {
            if (interactor is Component component)
            {
                var fistInput = component.GetComponent<KomariAR.FistGrab.FistGrabInput>();
                if (fistInput != null && fistInput.TryGetPalmWorldPosition(out var palm))
                    return palm;
            }

            return interactor.transform.position;
        }
    }
}
