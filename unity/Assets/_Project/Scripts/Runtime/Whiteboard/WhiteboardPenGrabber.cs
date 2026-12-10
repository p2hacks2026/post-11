using System.Collections.Generic;
using KomariAR.FistGrab;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.Whiteboard
{
    /// <summary>
    /// 左右の手のグー（FistGrabInput）または 3 本指（親指・人差し指・中指をくっつける）で
    /// 近くのホワイトボードペンを持ち、手に合わせて動かすコンポーネント。
    /// ペンを持っている間はその手の Near-Far Interactor（および Poke Interactor）を一時無効化し、
    /// 窓をつかんだり光線でボタンを押したりしないようにする。
    /// FistGrabInput の直後に動くため、ペンを掴んだフレームから窓掴みを確実に抑止できる。
    /// </summary>
    [DisallowMultipleComponent]
    [DefaultExecutionOrder(XRInteractionUpdateOrder.k_XRInputDeviceButtonReader + 1)]
    public sealed class WhiteboardPenGrabber : MonoBehaviour
    {
        static readonly List<XRHandSubsystem> s_Subsystems = new List<XRHandSubsystem>();

        [Header("シーン参照（WhiteboardBuilder が設定）")]
        [SerializeField] Transform m_TrackingSpace = null;
        [SerializeField] FistGrabInput m_LeftFistInput = null;
        [SerializeField] FistGrabInput m_RightFistInput = null;
        [SerializeField] XRBaseInteractor[] m_LeftSuppressedInteractors = null;
        [SerializeField] XRBaseInteractor[] m_RightSuppressedInteractors = null;

        [Header("ペン把持のしきい値")]
        [Tooltip("手のひらまたは 3 本指先の中点が、ペンの軸からこの距離 [m] 以内なら掴める（既定 5.5 cm）")]
        [SerializeField, Range(0.02f, 0.12f)] float m_GrabDistanceMeters = 0.055f;
        [Tooltip("3 本指の掴みに入る最大指先間距離 [m]（既定 2.5 cm）")]
        [SerializeField, Range(0.01f, 0.06f)] float m_ThreeFingerEnterDistance = ThreeFingerPinchDetector.DefaultEnterDistanceMeters;
        [Tooltip("3 本指の掴みを離す最大指先間距離 [m]（ヒステリシス、既定 3.5 cm）")]
        [SerializeField, Range(0.015f, 0.08f)] float m_ThreeFingerExitDistance = ThreeFingerPinchDetector.DefaultExitDistanceMeters;
        [Tooltip("3 本指掴み開始に必要な連続フレーム数")]
        [SerializeField, Min(1)] int m_ThreeFingerEnterConfirmFrames = ThreeFingerPinchDetector.DefaultEnterConfirmFrames;
        [Tooltip("3 本指掴み中の指遮蔽猶予時間 [秒]")]
        [SerializeField, Min(0f)] float m_TrackingLossGraceSeconds = ThreeFingerPinchDetector.DefaultTrackingLossGraceSeconds;

        sealed class HandState
        {
            public InteractorHandedness handedness;
            public FistGrabInput fistInput;
            public XRBaseInteractor[] interactors;
            public bool[] interactorWasEnabled;
            public bool interactorsSuppressed;
            public readonly ThreeFingerPinchDetector threeFingerDetector = new ThreeFingerPinchDetector();
            public WhiteboardPen heldPen;
            public Vector3 localPenPosition;
            public Quaternion localPenRotation;
            public bool prevFistPerformed;
            public bool prevThreeFingerPerformed;
        }

        readonly HandState m_LeftHand = new HandState { handedness = InteractorHandedness.Left };
        readonly HandState m_RightHand = new HandState { handedness = InteractorHandedness.Right };

        XRHandSubsystem m_HandSubsystem;
        float m_NextSubsystemSearchTime;
        float m_NextTrackingSpaceSearchTime;

        void Awake()
        {
            InitializeHandState(m_LeftHand, m_LeftFistInput, m_LeftSuppressedInteractors);
            InitializeHandState(m_RightHand, m_RightFistInput, m_RightSuppressedInteractors);
            ApplyDetectorConfig();
        }

        void OnValidate()
        {
            if (m_ThreeFingerExitDistance < m_ThreeFingerEnterDistance)
                m_ThreeFingerExitDistance = m_ThreeFingerEnterDistance;
            ApplyDetectorConfig();
        }

        void OnDisable()
        {
            ReleaseHand(m_LeftHand, "コンポーネント無効化");
            ReleaseHand(m_RightHand, "コンポーネント無効化");
            m_LeftHand.threeFingerDetector.Reset();
            m_RightHand.threeFingerDetector.Reset();
            m_LeftHand.prevFistPerformed = false;
            m_LeftHand.prevThreeFingerPerformed = false;
            m_RightHand.prevFistPerformed = false;
            m_RightHand.prevThreeFingerPerformed = false;
            m_HandSubsystem = null;
        }

        void Update()
        {
            var subsystem = ResolveHandSubsystem();
            var trackingSpace = ResolveTrackingSpace();

            UpdateHand(m_LeftHand, subsystem, trackingSpace);
            UpdateHand(m_RightHand, subsystem, trackingSpace);
        }

        void InitializeHandState(HandState state, FistGrabInput fistInput, XRBaseInteractor[] interactors)
        {
            if (fistInput == null)
                fistInput = FindFistInputByHandedness(state.handedness);

            if ((interactors == null || interactors.Length == 0) && fistInput != null)
            {
                var nearFar = fistInput.GetComponent<NearFarInteractor>();
                if (nearFar != null)
                    interactors = new XRBaseInteractor[] { nearFar };
            }

            state.fistInput = fistInput;
            state.interactors = interactors ?? System.Array.Empty<XRBaseInteractor>();
            state.interactorWasEnabled = new bool[state.interactors.Length];
            state.interactorsSuppressed = false;
        }

        void ApplyDetectorConfig()
        {
            m_LeftHand.threeFingerDetector.Configure(
                m_ThreeFingerEnterDistance,
                m_ThreeFingerExitDistance,
                m_ThreeFingerEnterConfirmFrames,
                m_TrackingLossGraceSeconds);
            m_RightHand.threeFingerDetector.Configure(
                m_ThreeFingerEnterDistance,
                m_ThreeFingerExitDistance,
                m_ThreeFingerEnterConfirmFrames,
                m_TrackingLossGraceSeconds);
        }

        struct HandJointSample
        {
            public bool hasPalmPose;
            public Vector3 palmPos;
            public Quaternion palmRot;
            public bool hasTripodTips;
            public Vector3 thumbPos;
            public Vector3 indexPos;
            public Vector3 middlePos;
        }

        void UpdateHand(HandState state, XRHandSubsystem subsystem, Transform trackingSpace)
        {
            // 持っていたペンがボード消滅などで破棄されていたら、すぐにインタラクターを復元する。
            if (state.heldPen != null && (!state.heldPen || !state.heldPen.isActiveAndEnabled))
            {
                state.heldPen = null;
                RestoreHandInteractors(state);
                Debug.Log($"[KomariAR] WhiteboardPen 解放（ボード消滅）: hand={state.handedness}");
            }

            var sample = SampleHandJoints(state.handedness, subsystem, trackingSpace);
            var isFist = state.fistInput != null && state.fistInput.ReadIsPerformed();
            var isThreeFinger = state.threeFingerDetector.Evaluate(
                sample.hasTripodTips,
                sample.thumbPos,
                sample.indexPos,
                sample.middlePos,
                Time.unscaledTime);
            var wantsHold = isFist || isThreeFinger;

            var justTriggered = (!state.prevFistPerformed && isFist) ||
                                (!state.prevThreeFingerPerformed && isThreeFinger);
            state.prevFistPerformed = isFist;
            state.prevThreeFingerPerformed = isThreeFinger;

            if (state.heldPen == null)
            {
                if (justTriggered && sample.hasPalmPose && !IsAnyInteractorSelecting(state))
                {
                    var tripodMidpoint = sample.hasTripodTips
                        ? (sample.thumbPos + sample.indexPos + sample.middlePos) / 3f
                        : sample.palmPos;
                    var candidate = FindClosestGrabbablePen(sample.palmPos, sample.hasTripodTips, tripodMidpoint);
                    if (candidate != null)
                        BeginHoldPen(state, candidate, sample.palmPos, sample.palmRot, isFist ? "Fist" : "ThreeFinger");
                }
                return;
            }

            // グーと 3 本指の両方を解いたら離し、その場に浮かべる。
            if (!wantsHold)
            {
                ReleaseHand(state, "ジェスチャー解除");
                return;
            }

            if (sample.hasPalmPose)
            {
                var targetPos = sample.palmPos + sample.palmRot * state.localPenPosition;
                var targetRot = sample.palmRot * state.localPenRotation;
                state.heldPen.transform.SetPositionAndRotation(targetPos, targetRot);
                state.heldPen.UpdateDrawingAndErasing();
            }
        }

        static HandJointSample SampleHandJoints(
            InteractorHandedness handedness,
            XRHandSubsystem subsystem,
            Transform trackingSpace)
        {
            var sample = new HandJointSample { palmRot = Quaternion.identity };
            if (subsystem == null || !subsystem.running)
                return sample;

            var hand = handedness == InteractorHandedness.Left ? subsystem.leftHand : subsystem.rightHand;
            if (!hand.isTracked)
                return sample;

            sample.hasPalmPose = TryGetHandAnchorPose(hand, trackingSpace, out sample.palmPos, out sample.palmRot);
            sample.hasTripodTips = TryGetTripodTipsWorld(
                hand,
                trackingSpace,
                out sample.thumbPos,
                out sample.indexPos,
                out sample.middlePos);
            return sample;
        }

        void BeginHoldPen(
            HandState state,
            WhiteboardPen pen,
            Vector3 palmPos,
            Quaternion palmRot,
            string grabMode)
        {
            state.heldPen = pen;
            var invPalmRot = Quaternion.Inverse(palmRot);
            state.localPenPosition = invPalmRot * (pen.transform.position - palmPos);
            state.localPenRotation = invPalmRot * pen.transform.rotation;

            SuppressHandInteractors(state);
            pen.BeginHold(state.handedness);

            Debug.Log(
                $"[KomariAR] WhiteboardPen 把持: hand={state.handedness} color={WhiteboardColorPalette.GetDisplayName(pen.color)} mode={grabMode}");
        }

        void ReleaseHand(HandState state, string reason)
        {
            if (state.heldPen != null)
            {
                var penColor = WhiteboardColorPalette.GetDisplayName(state.heldPen.color);
                state.heldPen.EndHold();
                state.heldPen = null;
                Debug.Log($"[KomariAR] WhiteboardPen 離し: hand={state.handedness} color={penColor} reason={reason}");
            }

            RestoreHandInteractors(state);
        }

        WhiteboardPen FindClosestGrabbablePen(Vector3 palmPos, bool hasTripodMidpoint, Vector3 tripodMidpoint)
        {
            var pens = WhiteboardPen.ActivePens;
            WhiteboardPen bestPen = null;
            var bestDistance = m_GrabDistanceMeters;

            for (var i = 0; i < pens.Count; i++)
            {
                var pen = pens[i];
                if (pen == null || !pen.isActiveAndEnabled || pen.isHeld)
                    continue;

                var dist = pen.DistanceToAxis(palmPos);
                if (hasTripodMidpoint)
                {
                    var tripodDist = pen.DistanceToAxis(tripodMidpoint);
                    if (tripodDist < dist)
                        dist = tripodDist;
                }

                if (dist <= bestDistance)
                {
                    bestDistance = dist;
                    bestPen = pen;
                }
            }

            return bestPen;
        }

        static bool IsAnyInteractorSelecting(HandState state)
        {
            var interactors = state.interactors;
            for (var i = 0; i < interactors.Length; i++)
            {
                var interactor = interactors[i];
                if (interactor != null && interactor.isActiveAndEnabled && interactor.hasSelection)
                    return true;
            }
            return false;
        }

        static void SuppressHandInteractors(HandState state)
        {
            if (state.interactorsSuppressed)
                return;

            var interactors = state.interactors;
            for (var i = 0; i < interactors.Length; i++)
            {
                var interactor = interactors[i];
                if (interactor == null)
                    continue;

                state.interactorWasEnabled[i] = interactor.enabled;
                if (interactor.enabled)
                    interactor.enabled = false;
            }

            state.interactorsSuppressed = true;
        }

        static void RestoreHandInteractors(HandState state)
        {
            if (!state.interactorsSuppressed)
                return;

            var interactors = state.interactors;
            for (var i = 0; i < interactors.Length; i++)
            {
                var interactor = interactors[i];
                if (interactor != null && state.interactorWasEnabled[i])
                    interactor.enabled = true;
            }

            state.interactorsSuppressed = false;
        }

        XRHandSubsystem ResolveHandSubsystem()
        {
            if (m_HandSubsystem != null && m_HandSubsystem.running)
                return m_HandSubsystem;

            if (Time.unscaledTime < m_NextSubsystemSearchTime)
                return null;
            m_NextSubsystemSearchTime = Time.unscaledTime + 0.5f;

            m_HandSubsystem = null;
            SubsystemManager.GetSubsystems(s_Subsystems);
            for (var i = 0; i < s_Subsystems.Count; i++)
            {
                var candidate = s_Subsystems[i];
                if (candidate != null && candidate.running)
                {
                    m_HandSubsystem = candidate;
                    return m_HandSubsystem;
                }
            }

            return null;
        }

        Transform ResolveTrackingSpace()
        {
            if (m_TrackingSpace != null)
                return m_TrackingSpace;

            var cam = Camera.main;
            if (cam != null && cam.transform.parent != null)
            {
                m_TrackingSpace = cam.transform.parent;
                return m_TrackingSpace;
            }

            if (Time.unscaledTime < m_NextTrackingSpaceSearchTime)
                return null;
            m_NextTrackingSpaceSearchTime = Time.unscaledTime + 1f;

            var origin = FindFirstObjectByType<XROrigin>();
            if (origin != null)
            {
                m_TrackingSpace = origin.CameraFloorOffsetObject != null
                    ? origin.CameraFloorOffsetObject.transform
                    : origin.transform;
            }

            return m_TrackingSpace;
        }

        static bool TryGetHandAnchorPose(XRHand hand, Transform trackingSpace, out Vector3 worldPos, out Quaternion worldRot)
        {
            if (!hand.GetJoint(XRHandJointID.Palm).TryGetPose(out var pose) &&
                !hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out pose))
            {
                worldPos = default;
                worldRot = Quaternion.identity;
                return false;
            }

            if (trackingSpace != null)
            {
                worldPos = trackingSpace.TransformPoint(pose.position);
                worldRot = trackingSpace.rotation * pose.rotation;
            }
            else
            {
                worldPos = pose.position;
                worldRot = pose.rotation;
            }

            return true;
        }

        static bool TryGetTripodTipsWorld(
            XRHand hand,
            Transform trackingSpace,
            out Vector3 thumbPos,
            out Vector3 indexPos,
            out Vector3 middlePos)
        {
            if (hand.GetJoint(XRHandJointID.ThumbTip).TryGetPose(out var thumbPose) &&
                hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var indexPose) &&
                hand.GetJoint(XRHandJointID.MiddleTip).TryGetPose(out var middlePose))
            {
                if (trackingSpace != null)
                {
                    thumbPos = trackingSpace.TransformPoint(thumbPose.position);
                    indexPos = trackingSpace.TransformPoint(indexPose.position);
                    middlePos = trackingSpace.TransformPoint(middlePose.position);
                }
                else
                {
                    thumbPos = thumbPose.position;
                    indexPos = indexPose.position;
                    middlePos = middlePose.position;
                }
                return true;
            }

            thumbPos = default;
            indexPos = default;
            middlePos = default;
            return false;
        }

        static FistGrabInput FindFistInputByHandedness(InteractorHandedness handedness)
        {
            var inputs = FindObjectsByType<FistGrabInput>(FindObjectsInactive.Include, FindObjectsSortMode.None);
            for (var i = 0; i < inputs.Length; i++)
            {
                if (inputs[i] != null && inputs[i].handedness == handedness)
                    return inputs[i];
            }
            return null;
        }
    }
}
