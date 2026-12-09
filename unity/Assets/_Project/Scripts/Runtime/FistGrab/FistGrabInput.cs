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

        static readonly List<XRHandSubsystem> s_Subsystems = new List<XRHandSubsystem>();

        readonly FistGestureDetector m_Detector = new FistGestureDetector();
        XRHandSubsystem m_Subsystem;
        bool m_IsPerformed;
        bool m_WasPerformedThisFrame;
        bool m_WasCompletedThisFrame;

        public InteractorHandedness handedness => m_Handedness;
        public float lastMaxNormalizedDistance => m_Detector.lastMaxNormalizedDistance;

        void Awake()
        {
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
            m_Subsystem = null;
        }

        void Update()
        {
            var prevPerformed = m_IsPerformed;
            var nowPerformed = EvaluateCurrentHand();

            m_IsPerformed = nowPerformed;
            m_WasPerformedThisFrame = !prevPerformed && m_IsPerformed;
            m_WasCompletedThisFrame = prevPerformed && !m_IsPerformed;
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

            if (m_Subsystem == null || !m_Subsystem.running)
            {
                m_Detector.Reset();
                return false;
            }

            var hand = m_Handedness == InteractorHandedness.Left ? m_Subsystem.leftHand : m_Subsystem.rightHand;
            if (!hand.isTracked || !TryBuildSample(hand, out var sample))
            {
                m_Detector.Reset();
                return false;
            }

            return m_Detector.Evaluate(in sample);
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
