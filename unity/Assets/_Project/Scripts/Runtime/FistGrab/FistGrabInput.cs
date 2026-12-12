using System.Collections.Generic;
using UnityEngine;
using UnityEngine.XR.Hands;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Inputs.Readers;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// XR Hands の関節からグーを検出し、XRI 3.7 の IXRInputButtonReader として提供するコンポーネント。
    /// 左右の Near-Far Interactor の selectInput に Object Reference として設定することで、
    /// 掴む操作だけをグーに切り替え、UI を押す操作（uiPressInput）はピンチのまま維持する。
    /// </summary>
    [DefaultExecutionOrder(XRInteractionUpdateOrder.k_XRInputDeviceButtonReader)]
    public sealed class FistGrabInput : MonoBehaviour, IXRInputButtonReader
    {
        [Tooltip("対象の手（左 / 右）")]
        [SerializeField] InteractorHandedness m_Handedness = InteractorHandedness.Right;

        [Header("グー判定しきい値（手のひら〜指先距離 ÷ 手の大きさ）")]
        [Tooltip("グーに入るしきい値。4 本すべてがこの値以下で連続フレーム数を満たすと掴み開始（開いた手: 約 1.15〜1.55、グー: 約 0.40〜0.75、PICO 遮蔽余裕込みで 0.85）")]
        [SerializeField, Range(0.3f, 1.5f)] float m_EnterThreshold = FistGestureDetector.DefaultEnterThreshold;

        [Tooltip("グーから抜けるしきい値。入り側より 0.20 大きくして握り中のチャタリングを防ぎつつ、開いた瞬間に素早く離れる（既定 1.05）")]
        [SerializeField, Range(0.3f, 1.8f)] float m_ExitThreshold = FistGestureDetector.DefaultExitThreshold;

        [Tooltip("グーへ入るのに必要な連続フレーム数（1 フレームの一瞬の誤検出を弾くため既定 2）")]
        [SerializeField, Min(1)] int m_EnterConfirmFrames = FistGestureDetector.DefaultEnterConfirmFrames;

        [Header("追跡喪失の猶予")]
        [Tooltip("掴んでいる間に手の追跡喪失や関節取得失敗が起きても、この秒数までは掴みを維持する（PICO の指遮蔽による一瞬の欠け対策）")]
        [SerializeField, Min(0f)] float m_TrackingLossGraceSeconds = 0.15f;

        [Tooltip("手の追跡（hand.isTracked）が復帰した直後に、位置飛びを投げ速度へ混ぜないよう記録しないフレーム数")]
        [SerializeField, Min(0)] int m_TrackingRecoverySkipFrames = 4;

        [Header("顔のそばのグー")]
        [Tooltip("手のひらが頭（カメラ）からこの距離 [m] 以内でグーを握り始めたときは、手を開くまで掴む操作にしない（頬杖など）。0 で無効")]
        [SerializeField, Min(0f)] float m_IgnoreFistNearHeadDistance = 0.2f;

        static readonly List<XRHandSubsystem> s_Subsystems = new List<XRHandSubsystem>();

        readonly FistGestureDetector m_Detector = new FistGestureDetector();
        XRHandSubsystem m_Subsystem;
        NearFarInteractor m_NearFarInteractor;
        bool m_IsPerformed;
        bool m_WasPerformedThisFrame;
        bool m_WasCompletedThisFrame;
        bool m_WasHandLost;
        bool m_WasSampleMissing;
        float m_SampleMissingStartTime;
        int m_RecoveryFramesRemaining;
        bool m_WasUiPressDuringFist;
        bool m_IgnoringFist;

        public InteractorHandedness handedness => m_Handedness;
        public float lastMaxNormalizedDistance => m_Detector.lastMaxNormalizedDistance;

        /// <summary>
        /// 手そのものの追跡（hand.isTracked）が途切れているか、または復帰直後の数フレーム内かどうか。
        /// グーで指先が隠れて関節が欠けるだけでは真にしない（欠けるたびに投げの記録を止めないため）。
        /// WindowThrow はこの間だけ記録を飛ばす（それまでの記録は捨てない）。
        /// </summary>
        public bool isTrackingUnstableForThrow => m_WasHandLost || m_RecoveryFramesRemaining > 0;

        /// <summary>
        /// 手のひら（取れなければ手首）の関節の位置をワールド座標で返す。投げの速度の元にする。
        /// XR Hands の関節はカメラと同じ追跡空間の値なので、カメラの親（Camera Offset）で変換する。
        /// Near-Far Interactor の Transform はリグによって手と一緒に動かないことがあるため使わない。
        /// </summary>
        public bool TryGetPalmWorldPosition(out Vector3 position)
        {
            position = default;
            if (m_Subsystem == null || !m_Subsystem.running || m_WasHandLost)
                return false;

            var hand = m_Handedness == InteractorHandedness.Left ? m_Subsystem.leftHand : m_Subsystem.rightHand;
            if (!hand.isTracked)
                return false;

            if (!hand.GetJoint(XRHandJointID.Palm).TryGetPose(out var pose) &&
                !hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out pose))
            {
                return false;
            }

            var cam = Camera.main;
            var trackingSpace = cam != null ? cam.transform.parent : null;
            position = trackingSpace != null ? trackingSpace.TransformPoint(pose.position) : pose.position;
            return true;
        }

        void Awake()
        {
            m_NearFarInteractor = GetComponent<NearFarInteractor>();
            ApplyDetectorConfig();
        }

        void OnValidate()
        {
            if (m_ExitThreshold < m_EnterThreshold)
                m_ExitThreshold = m_EnterThreshold;
            ApplyDetectorConfig();
        }

        void OnDisable()
        {
            m_Detector.Reset();
            m_IsPerformed = false;
            m_WasPerformedThisFrame = false;
            m_WasCompletedThisFrame = false;
            m_WasHandLost = false;
            m_WasSampleMissing = false;
            m_RecoveryFramesRemaining = 0;
            m_WasUiPressDuringFist = false;
            m_IgnoringFist = false;
            m_Subsystem = null;
        }

        void Update()
        {
            var prevPerformed = m_IsPerformed;
            var rawPerformed = EvaluateCurrentHand();

            // 顔のそばで握り始めたグー（頬杖など）は、手を開くまで掴む操作にしない。掴んだあとに手が顔へ近づいても離さない。
            // 手を一瞬見失った・グーの確認中というだけでは開いたとみなさない（関節が取れて、はっきり開いたときだけ戻す）。
            if (!rawPerformed)
            {
                if (!m_WasSampleMissing && m_Detector.lastMaxNormalizedDistance > m_Detector.exitThreshold)
                    m_IgnoringFist = false;
            }
            else if (!prevPerformed && !m_IgnoringFist && m_IgnoreFistNearHeadDistance > 0f)
            {
                if (!TryGetHeadDistance(out var headDistance))
                {
                    // 手のひらの位置が分かるまでは掴み始めない（次のフレームで確かめ直す）。
                    rawPerformed = false;
                }
                else if (headDistance <= m_IgnoreFistNearHeadDistance)
                {
                    m_IgnoringFist = true;
                    Debug.Log($"[KomariAR] FistGrab 顔のそばのグーは掴まない: hand={m_Handedness} headDistance={headDistance:F2}m");
                }
            }
            var nowPerformed = rawPerformed && !m_IgnoringFist;

            m_IsPerformed = nowPerformed;
            m_WasPerformedThisFrame = !prevPerformed && m_IsPerformed;
            m_WasCompletedThisFrame = prevPerformed && !m_IsPerformed;

            LogUiPressOverlapIfNeeded();
        }

        /// <summary>手のひらから頭（カメラ）までの距離。カメラがなければ遠いとみなす。手のひらの位置が取れなければ false。</summary>
        bool TryGetHeadDistance(out float distance)
        {
            distance = float.PositiveInfinity;
            var cam = Camera.main;
            if (cam == null)
                return true;
            if (!TryGetPalmWorldPosition(out var palm))
                return false;
            distance = Vector3.Distance(palm, cam.transform.position);
            return true;
        }

        public bool ReadIsPerformed() => m_IsPerformed;

        public bool ReadWasPerformedThisFrame() => m_WasPerformedThisFrame;

        public bool ReadWasCompletedThisFrame() => m_WasCompletedThisFrame;

        public float ReadValue() => m_IsPerformed ? 1f : 0f;

        public bool TryReadValue(out float value)
        {
            value = ReadValue();
            return m_Subsystem != null && m_Subsystem.running;
        }

        void ApplyDetectorConfig()
        {
            m_Detector.Configure(m_EnterThreshold, m_ExitThreshold, m_EnterConfirmFrames);
        }

        bool EvaluateCurrentHand()
        {
            if (m_Subsystem == null || !m_Subsystem.running)
                FindRunningSubsystem();

            var isHandTracked = false;
            var hasValidSample = false;
            FistHandSample sample = default;
            if (m_Subsystem != null && m_Subsystem.running)
            {
                var hand = m_Handedness == InteractorHandedness.Left ? m_Subsystem.leftHand : m_Subsystem.rightHand;
                isHandTracked = hand.isTracked;
                hasValidSample = isHandTracked && TryBuildSample(hand, out sample);
            }

            UpdateHandTrackingState(isHandTracked);

            if (!hasValidSample)
            {
                if (!m_WasSampleMissing)
                {
                    m_WasSampleMissing = true;
                    m_SampleMissingStartTime = Time.unscaledTime;
                }

                // 掴んでいる間は一定時間だけ前の判定を保ち、一瞬の指遮蔽で離れないようにする。
                if (m_IsPerformed && Time.unscaledTime - m_SampleMissingStartTime <= m_TrackingLossGraceSeconds)
                    return true;

                m_Detector.Reset();
                return false;
            }

            m_WasSampleMissing = false;
            return m_Detector.Evaluate(in sample);
        }

        /// <summary>
        /// 手そのものの追跡の喪失と復帰を記録する。指先の関節が欠けるだけでは喪失にしない。
        /// </summary>
        void UpdateHandTrackingState(bool isHandTracked)
        {
            if (!isHandTracked)
            {
                m_WasHandLost = true;
                return;
            }

            if (m_WasHandLost)
            {
                m_WasHandLost = false;
                m_RecoveryFramesRemaining = m_TrackingRecoverySkipFrames;
            }
            else if (m_RecoveryFramesRemaining > 0)
            {
                m_RecoveryFramesRemaining--;
            }
        }

        void LogUiPressOverlapIfNeeded()
        {
            if (m_IsPerformed && m_NearFarInteractor != null)
            {
                var uiPressed = m_NearFarInteractor.uiPressInput.ReadIsPerformed();
                if (uiPressed && !m_WasUiPressDuringFist)
                    Debug.Log($"[KomariAR] FistGrab グー中にuiPressInput検出: hand={m_Handedness}");
                m_WasUiPressDuringFist = uiPressed;
            }
            else
            {
                m_WasUiPressDuringFist = false;
            }
        }

        void FindRunningSubsystem()
        {
            m_Subsystem = null;
            SubsystemManager.GetSubsystems(s_Subsystems);
            for (var i = 0; i < s_Subsystems.Count; i++)
            {
                var candidate = s_Subsystems[i];
                if (candidate != null && candidate.running)
                {
                    m_Subsystem = candidate;
                    return;
                }
            }
        }

        static bool TryBuildSample(XRHand hand, out FistHandSample sample)
        {
            if (hand.GetJoint(XRHandJointID.Wrist).TryGetPose(out var wrist) &&
                hand.GetJoint(XRHandJointID.Palm).TryGetPose(out var palm) &&
                hand.GetJoint(XRHandJointID.MiddleProximal).TryGetPose(out var middleProximal) &&
                hand.GetJoint(XRHandJointID.IndexTip).TryGetPose(out var indexTip) &&
                hand.GetJoint(XRHandJointID.MiddleTip).TryGetPose(out var middleTip) &&
                hand.GetJoint(XRHandJointID.RingTip).TryGetPose(out var ringTip) &&
                hand.GetJoint(XRHandJointID.LittleTip).TryGetPose(out var littleTip))
            {
                sample = new FistHandSample(
                    wrist.position,
                    palm.position,
                    middleProximal.position,
                    indexTip.position,
                    middleTip.position,
                    ringTip.position,
                    littleTip.position);
                return true;
            }

            sample = default;
            return false;
        }
    }
}
