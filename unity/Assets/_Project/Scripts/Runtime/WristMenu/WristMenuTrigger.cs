using System;
using System.Collections.Generic;
using KomariAR.Settings;
using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.XR.Hands;

namespace KomariAR.WristMenu
{
    /// <summary>
    /// XR Hands の関節データと頭の向きから手首の鍵マーク（輪）と視線の印を制御し、
    /// 印を輪の中へ 0.6 秒入れ続けると設定開閉の合図（<see cref="Triggered"/> / <see cref="m_Triggered"/>）を出す。
    /// 左右どちらの手でも反応し、つまむ操作を使わないため PICO のシステムメニューと競合しない。
    /// ハンドトラッキングが一定時間使えない環境では、設定画面の仮ボタンへフォールバックする。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WristMenuTrigger : MonoBehaviour
    {
        const float k_MaxDeltaTimeSeconds = 0.1f;
        // 輪の出現アニメーション（0.15 秒）がほぼ完了するまで滞留を始めないための下限。
        const float k_RingReadyVisibility = 0.95f;
        static readonly List<XRHandSubsystem> s_Subsystems = new List<XRHandSubsystem>();

        [Header("シーン参照（WristMenuBuilder が設定）")]
        [Tooltip("視線の基準になる頭（カメラ）。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head = null;

        [Tooltip("XR Hands の関節座標をワールド空間へ変換する基準。空なら XR Origin の Camera Offset を使う")]
        [SerializeField] Transform m_TrackingSpace = null;

        [Tooltip("手首の内側に出す鍵の輪コンポーネント")]
        [SerializeField] WristKeyRing m_KeyRing = null;

        [Tooltip("輪の面上に表示する視線の印コンポーネント")]
        [SerializeField] GazeReticle m_GazeReticle = null;

        [Tooltip("ハンドトラッキング非稼働時のフォールバック先となる設定画面")]
        [SerializeField] SettingsMenu m_SettingsMenu = null;

        [Header("ジェスチャー判定のしきい値")]
        [SerializeField] WristGestureSettings m_GestureSettings = new WristGestureSettings();

        [Header("視線滞留トリガーのしきい値")]
        [SerializeField] GazeDwellSettings m_DwellSettings = new GazeDwellSettings();

        [Header("ハンドトラッキング不在時のフォールバック")]
        // 起動直後のサブシステム初期化待ちで仮ボタンが一瞬出ないよう、3 秒以上無いときだけ仮ボタンを表示する。
        [Tooltip("稼働中の XRHandSubsystem がこの秒数以上無いとき SettingsMenu の仮ボタンを出す [秒]")]
        [SerializeField, Min(0f)] float m_HandSubsystemFallbackSeconds = 3f;

        [Header("イベントと確認用ログ")]
        [Tooltip("開閉の合図が出たときに確認用ログを出力する")]
        [SerializeField] bool m_LogOnTrigger = true;

        [Tooltip("視線の印を輪へ入れ続けて開閉の合図が出たときに呼ばれる UnityEvent")]
        [SerializeField] UnityEvent m_Triggered = new UnityEvent();

        /// <summary>設定画面の開閉を知らせる C# イベント（統合時に SettingsMenu と接続する）。</summary>
        public event Action Triggered;

        /// <summary>インスペクターからも接続できる UnityEvent。</summary>
        public UnityEvent triggered => m_Triggered;

        /// <summary>現在、鍵の輪を出す条件を満たしているか。</summary>
        public bool IsRingVisible => m_Detector != null && m_Detector.IsVisible;

        /// <summary>現在、鍵の輪を出している側の手。</summary>
        public WristHandSide ActiveHand => m_Detector != null ? m_Detector.ActiveHand : WristHandSide.None;

        /// <summary>現在の視線滞留の進み具合（0〜1）。</summary>
        public float DwellProgress => m_DwellTrigger != null ? m_DwellTrigger.Progress : 0f;

        WristGestureDetector m_Detector;
        GazeDwellTrigger m_DwellTrigger;
        XRHandSubsystem m_HandSubsystem;
        float m_NextSubsystemLookupTime;
        float m_NextTrackingSpaceLookupTime;
        float m_NoHandSubsystemElapsed;

        void Awake()
        {
            m_Detector = new WristGestureDetector(m_GestureSettings);
            m_DwellTrigger = new GazeDwellTrigger(m_DwellSettings);
        }

        void OnDisable()
        {
            m_NoHandSubsystemElapsed = 0f;
            HideAndResetImmediate();
        }

        void Update()
        {
            // アプリ復帰や GC 等による 1 フレームの時間飛びで即発火しないよう dt に上限を設ける。
            var dt = Mathf.Min(Time.unscaledDeltaTime, k_MaxDeltaTimeSeconds);
            var subsystem = ResolveHandSubsystem();
            UpdateHandSubsystemFallback(subsystem != null, dt);

            if (m_KeyRing == null || m_GazeReticle == null)
                return;

            var head = ResolveHead();
            if (head == null)
            {
                HideAndResetImmediate();
                return;
            }

            // トラッキング空間が未解決の間は、ローカル座標を世界座標と取り違えないよう処理を見送る。
            var trackingSpace = ResolveTrackingSpace();
            if (trackingSpace == null)
            {
                HideAndResetImmediate();
                return;
            }

            var leftSample = subsystem != null
                ? ReadHandSample(subsystem.leftHand, trackingSpace)
                : default;
            var rightSample = subsystem != null
                ? ReadHandSample(subsystem.rightHand, trackingSpace)
                : default;

            var headSample = new HeadPoseSample(head.position, head.forward, head.up);
            var ringVisible = m_Detector.Update(leftSample, rightSample, headSample, dt);
            m_KeyRing.SetTargetVisible(ringVisible);

            var activeTracked = false;
            if (ringVisible)
            {
                var activeSample = m_Detector.ActiveHand == WristHandSide.Left ? leftSample : rightSample;
                activeTracked = activeSample.IsTracked;
                if (activeTracked)
                {
                    m_KeyRing.UpdatePose(
                        activeSample.WristPosition,
                        activeSample.WristToElbowDirection,
                        activeSample.PalmNormal,
                        activeSample.Index.Proximal,
                        activeSample.Little.Proximal,
                        m_Detector.ActiveHand,
                        headSample.Position,
                        headSample.Up);
                }
            }

            // 使っている手の追跡が切れたら、輪の非表示猶予（0.2 秒）の間でも視線の印と滞留は止める。
            var canShowReticle = ringVisible && activeTracked;
            var reticleOnPlane = m_GazeReticle.UpdateReticle(
                canShowReticle,
                m_KeyRing.Visibility,
                headSample.Position,
                headSample.Forward,
                headSample.Up,
                m_KeyRing.RingCenter,
                m_KeyRing.PlaneNormal,
                out var distanceFromRingCenter);

            // 輪が出終わる（Visibility が 1 に近い）までは滞留を始めない。
            var canDwell = canShowReticle && m_KeyRing.Visibility >= k_RingReadyVisibility;
            var fired = m_DwellTrigger.Update(
                canDwell,
                reticleOnPlane,
                distanceFromRingCenter,
                m_KeyRing.Radius,
                dt);

            m_KeyRing.SetInteractionState(m_DwellTrigger.IsInside, m_DwellTrigger.Progress);
            m_GazeReticle.SetHighlighted(m_DwellTrigger.IsInside);

            if (fired)
            {
                m_KeyRing.PlayTriggerFlash();
                if (m_LogOnTrigger)
                    Debug.Log("[KomariAR] WristMenuTrigger");

                Triggered?.Invoke();
                m_Triggered?.Invoke();
            }
        }

        void HideAndResetImmediate()
        {
            m_Detector?.Reset();
            m_DwellTrigger?.Reset();
            if (m_KeyRing != null)
                m_KeyRing.ResetImmediate();
            if (m_GazeReticle != null)
                m_GazeReticle.Hide();
        }

        void UpdateHandSubsystemFallback(bool hasRunningSubsystem, float dt)
        {
            if (hasRunningSubsystem)
            {
                m_NoHandSubsystemElapsed = 0f;
                if (m_SettingsMenu != null && m_SettingsMenu.ShowTemporaryButton)
                    m_SettingsMenu.ShowTemporaryButton = false;
                return;
            }

            m_NoHandSubsystemElapsed += dt;
            if (m_NoHandSubsystemElapsed >= m_HandSubsystemFallbackSeconds &&
                m_SettingsMenu != null &&
                !m_SettingsMenu.ShowTemporaryButton)
            {
                m_SettingsMenu.ShowTemporaryButton = true;
            }
        }

        Transform ResolveHead()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head;
        }

        Transform ResolveTrackingSpace()
        {
            if (m_TrackingSpace != null)
                return m_TrackingSpace;

            if (Time.unscaledTime < m_NextTrackingSpaceLookupTime)
                return null;

            m_NextTrackingSpaceLookupTime = Time.unscaledTime + 1f;
            var origin = FindAnyObjectByType<XROrigin>();
            if (origin != null)
            {
                m_TrackingSpace = origin.CameraFloorOffsetObject != null
                    ? origin.CameraFloorOffsetObject.transform
                    : origin.transform;
            }

            return m_TrackingSpace;
        }

        XRHandSubsystem ResolveHandSubsystem()
        {
            if (m_HandSubsystem != null && m_HandSubsystem.running)
                return m_HandSubsystem;

            if (Time.unscaledTime < m_NextSubsystemLookupTime)
                return null;

            m_NextSubsystemLookupTime = Time.unscaledTime + 0.5f;
            m_HandSubsystem = null;
            SubsystemManager.GetSubsystems(s_Subsystems);
            for (var i = 0; i < s_Subsystems.Count; i++)
            {
                var candidate = s_Subsystems[i];
                if (candidate != null && candidate.running)
                {
                    m_HandSubsystem = candidate;
                    break;
                }
            }

            return m_HandSubsystem;
        }

        static WristHandSample ReadHandSample(XRHand hand, Transform trackingSpace)
        {
            if (!hand.isTracked || trackingSpace == null)
                return default;

            if (!TryGetWorldPose(hand, XRHandJointID.Wrist, trackingSpace, out var wristPose) ||
                !TryGetWorldPose(hand, XRHandJointID.Palm, trackingSpace, out var palmPose))
            {
                return default;
            }

            if (!TryReadFinger(hand, trackingSpace,
                    XRHandJointID.IndexProximal, XRHandJointID.IndexIntermediate,
                    XRHandJointID.IndexDistal, XRHandJointID.IndexTip, out var index) ||
                !TryReadFinger(hand, trackingSpace,
                    XRHandJointID.MiddleProximal, XRHandJointID.MiddleIntermediate,
                    XRHandJointID.MiddleDistal, XRHandJointID.MiddleTip, out var middle) ||
                !TryReadFinger(hand, trackingSpace,
                    XRHandJointID.RingProximal, XRHandJointID.RingIntermediate,
                    XRHandJointID.RingDistal, XRHandJointID.RingTip, out var ring) ||
                !TryReadFinger(hand, trackingSpace,
                    XRHandJointID.LittleProximal, XRHandJointID.LittleIntermediate,
                    XRHandJointID.LittleDistal, XRHandJointID.LittleTip, out var little))
            {
                return default;
            }

            // OpenXR / Unity XR Hands では関節の +Y が手の甲側、-Y が手のひら側、+Z が指先方向。
            var palmNormal = -(palmPose.rotation * Vector3.up);
            var palmToWrist = wristPose.position - palmPose.position;
            var wristToElbow = palmToWrist.sqrMagnitude > 1e-6f
                ? palmToWrist.normalized
                : -(wristPose.rotation * Vector3.forward);

            var hasThumbTip = TryGetWorldPose(hand, XRHandJointID.ThumbTip, trackingSpace, out var thumbTipPose);

            return new WristHandSample
            {
                IsTracked = true,
                WristPosition = wristPose.position,
                PalmPosition = palmPose.position,
                PalmNormal = palmNormal,
                WristToElbowDirection = wristToElbow,
                Index = index,
                Middle = middle,
                Ring = ring,
                Little = little,
                HasThumbTip = hasThumbTip,
                ThumbTipPosition = hasThumbTip ? thumbTipPose.position : Vector3.zero,
            };
        }

        static bool TryReadFinger(
            XRHand hand,
            Transform trackingSpace,
            XRHandJointID proximalId,
            XRHandJointID intermediateId,
            XRHandJointID distalId,
            XRHandJointID tipId,
            out FingerJointPositions positions)
        {
            if (!TryGetWorldPose(hand, proximalId, trackingSpace, out var proximal) ||
                !TryGetWorldPose(hand, intermediateId, trackingSpace, out var intermediate) ||
                !TryGetWorldPose(hand, distalId, trackingSpace, out var distal) ||
                !TryGetWorldPose(hand, tipId, trackingSpace, out var tip))
            {
                positions = default;
                return false;
            }

            positions = new FingerJointPositions(proximal.position, intermediate.position, distal.position, tip.position);
            return true;
        }

        static bool TryGetWorldPose(XRHand hand, XRHandJointID jointId, Transform trackingSpace, out Pose worldPose)
        {
            if (trackingSpace == null || !hand.GetJoint(jointId).TryGetPose(out var localPose))
            {
                worldPose = default;
                return false;
            }

            worldPose = new Pose(
                trackingSpace.TransformPoint(localPose.position),
                trackingSpace.rotation * localPose.rotation);
            return true;
        }
    }
}
