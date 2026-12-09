using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// 窓を掴んで素早く離したときに慣性で飛ばし、空気抵抗と重力で減速・静止させるコンポーネント。
    /// 回転は付けず kinematic のまま transform.position のみを動かす。
    /// 飛行中に床へ届いた場合、割れる窓なら WindowShatter を呼び、割れない窓は床の上で止める。
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(XRGrabInteractable))]
    public sealed class WindowThrow : MonoBehaviour
    {
        [Header("参照（ビルダーで設定済み）")]
        [SerializeField] XRGrabInteractable m_Grab = null;
        [SerializeField] RectTransform m_CanvasRect = null;
        [SerializeField] WindowShatter m_Shatter = null;
        [Tooltip("距離制限と床フォールバックの基準になる頭（カメラ）。空なら Camera.main を使う")]
        [SerializeField] Transform m_Head = null;

        [Header("投げる・慣性の調整値")]
        [Tooltip("離す直前の速度履歴を保持する時間幅 [秒]（グー解除時の減速より前の最速区間を拾うため 0.2 秒）")]
        [SerializeField, Min(0.05f)] float m_VelocitySampleWindowSeconds = 0.2f;
        [Tooltip("最速区間を求めるときの最小区間長 [秒]（1 フレーム揺れを避けるため約 2 フレーム分の 0.03 秒）")]
        [SerializeField, Min(0.005f)] float m_MinVelocitySegmentSeconds = 0.03f;
        [Tooltip("ハンドトラッキング向けの初速倍率（平滑化・リリース遅延の減衰を補うため既定 1.5 倍）")]
        [SerializeField, Min(0.1f)] float m_ThrowSpeedMultiplier = 1.5f;
        [Tooltip("この生速度 [m/s] 未満なら投げず、その場に止める（普通に置く操作と区別するため 0.5 m/s）")]
        [SerializeField, Min(0f)] float m_MinThrowSpeed = 0.5f;
        [Tooltip("トラッキング飛びによる極端な速度を防ぐ上限 [m/s]")]
        [SerializeField, Min(1f)] float m_MaxThrowSpeed = 12f;
        [Tooltip("空気抵抗係数 [1/秒]（1.5/s だとすぐ失速するため、自然に飛ぶ 0.5/s に抑える）")]
        [SerializeField, Min(0f)] float m_AirDragPerSecond = 0.5f;
        [Tooltip("重力加速度 [m/s²]（2 m/s² だと床に届きにくいため、床へ投げたときに確実に届く 6 m/s²）")]
        [SerializeField, Min(0f)] float m_Gravity = 6f;
        [Tooltip("この速さ [m/s] 未満になったら止める")]
        [SerializeField, Min(0f)] float m_StopSpeed = 0.05f;
        [Tooltip("最大飛行時間 [秒]（これを超えたら必ず止める）")]
        [SerializeField, Min(0.1f)] float m_MaxFlightDuration = 3f;
        [Tooltip("頭からの最大距離 [m]（見失わないようここで止める）")]
        [SerializeField, Min(1f)] float m_MaxDistanceFromHead = 8f;

        [Header("床の高さ")]
        [Tooltip("Floor トラッキングが使えない／頭との差が不自然なときのフォールバック（頭からの下方向オフセット [m]）")]
        [SerializeField, Min(0.5f)] float m_FallbackFloorOffset = 1.3f;
        [Tooltip("Floor モードの床を採用するための「頭から床までの最小高さ」[m]（これ未満なら頭基準へフォールバック）")]
        [SerializeField, Min(0.2f)] float m_MinHeadToFloorHeight = 0.5f;
        [Tooltip("Floor モードの床を採用するための「頭から床までの最大高さ」[m]（異常な床基準を避ける）")]
        [SerializeField, Min(1f)] float m_MaxHeadToFloorHeight = 2.5f;

        readonly ThrowSolver m_Solver = new ThrowSolver();
        XROrigin m_XrOrigin;
        BoxCollider m_BoxCollider;

        public bool isFlying => m_Solver.isFlying;
        public Vector3 currentVelocity => m_Solver.velocity;

        void Awake()
        {
            if (m_Grab == null)
                m_Grab = GetComponent<XRGrabInteractable>();
            if (m_Shatter == null)
                m_Shatter = GetComponent<WindowShatter>();
            if (m_CanvasRect == null)
            {
                var canvas = GetComponentInChildren<Canvas>(true);
                if (canvas != null)
                    m_CanvasRect = canvas.transform as RectTransform;
            }
            m_BoxCollider = GetComponent<BoxCollider>();
            ApplySettings();
        }

        void OnValidate()
        {
            if (m_MaxHeadToFloorHeight < m_MinHeadToFloorHeight)
                m_MaxHeadToFloorHeight = m_MinHeadToFloorHeight;
            ApplySettings();
        }

        void OnEnable()
        {
            if (m_Grab != null)
            {
                m_Grab.selectEntered.AddListener(OnSelectEntered);
                m_Grab.selectExited.AddListener(OnSelectExited);
            }
        }

        void OnDisable()
        {
            if (m_Grab != null)
            {
                m_Grab.selectEntered.RemoveListener(OnSelectEntered);
                m_Grab.selectExited.RemoveListener(OnSelectExited);
            }
            m_Solver.CancelAndBeginGrab();
        }

        void Update()
        {
            if (!m_Solver.isFlying)
                return;

            // 再度掴まれたら即座に止める（イベント順の差異にも備える）。
            if (m_Grab != null && m_Grab.isSelected)
            {
                m_Solver.CancelAndBeginGrab();
                return;
            }

            var headPos = ResolveHeadPosition();
            var floorY = ResolveFloorY(headPos, out _);
            var bottomExtent = ComputeBottomExtent();

            var result = m_Solver.Step(transform.position, headPos, floorY, bottomExtent, Time.deltaTime);
            transform.position = result.nextPosition;

            if (!result.stillFlying)
            {
                var bottomY = result.nextPosition.y - bottomExtent;
                Debug.Log(
                    $"[KomariAR] WindowThrow 停止: window={gameObject.name} reason={FormatStopReason(result.stopReason)} bottomY={bottomY:F2} floorY={floorY:F2}");

                if (result.hitFloor)
                    HandleFloorImpact(result.velocityAtStep, floorY);
            }
        }

        void LateUpdate()
        {
            // XRGrabInteractable の位置追従後にサンプルを記録する。
            if (m_Grab != null && m_Grab.isSelected)
                m_Solver.RecordSample(transform.position, Time.unscaledTime);
        }

        void OnSelectEntered(SelectEnterEventArgs args)
        {
            m_Solver.CancelAndBeginGrab();
            m_Solver.RecordSample(transform.position, Time.unscaledTime);
        }

        void OnSelectExited(SelectExitEventArgs args)
        {
            // 両手で掴んでいた場合は、最後の手が離れたときだけ投げる。
            if (m_Grab != null && m_Grab.isSelected)
                return;

            // selectExited 時点ではこのフレームの手の移動がまだ反映されていないため、
            // 直前フレームまでの記録履歴から最速区間の初速を推定して飛ばす。
            var launched = m_Solver.TryLaunch(Time.unscaledTime);
            var headPos = ResolveHeadPosition();
            var floorY = ResolveFloorY(headPos, out var floorSource);
            var rawSpeed = m_Solver.lastEstimatedPeakVelocity.magnitude;
            var launchSpeed = m_Solver.lastLaunchVelocity.magnitude;

            Debug.Log(
                $"[KomariAR] WindowThrow 離し: window={gameObject.name} rawSpeed={rawSpeed:F2}m/s launchSpeed={launchSpeed:F2}m/s launched={launched} floorY={floorY:F2} floorSource={floorSource}");
        }

        void HandleFloorImpact(Vector3 impactVelocity, float floorY)
        {
            if (m_Shatter == null)
            {
                Debug.Log($"[KomariAR] WindowThrow 床衝突: window={gameObject.name} shattered=False reason=WindowShatter未設定");
                return;
            }

            if (!m_Shatter.canShatter)
            {
                Debug.Log(
                    $"[KomariAR] WindowThrow 床衝突: window={gameObject.name} shattered=False reason={m_Shatter.GetCannotShatterReason()}");
                return;
            }

            Debug.Log($"[KomariAR] WindowThrow 床衝突: window={gameObject.name} shattered=True reason=なし");
            m_Shatter.Shatter(impactVelocity, floorY);
        }

        void ApplySettings()
        {
            m_Solver.Configure(new ThrowSettings
            {
                velocitySampleWindowSeconds = m_VelocitySampleWindowSeconds,
                minVelocitySegmentSeconds = m_MinVelocitySegmentSeconds,
                throwSpeedMultiplier = m_ThrowSpeedMultiplier,
                minThrowSpeed = m_MinThrowSpeed,
                maxThrowSpeed = m_MaxThrowSpeed,
                airDragPerSecond = m_AirDragPerSecond,
                gravity = m_Gravity,
                stopSpeed = m_StopSpeed,
                maxFlightDuration = m_MaxFlightDuration,
                maxDistanceFromHead = m_MaxDistanceFromHead,
            });
        }

        Vector3 ResolveHeadPosition()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head != null ? m_Head.position : transform.position;
        }

        float ResolveFloorY(Vector3 headPosition, out string floorSource)
        {
            if (m_XrOrigin == null)
                m_XrOrigin = FindFirstObjectByType<XROrigin>();

            // XR Origin が Floor トラッキングで動いており、かつ頭より 0.5 m 以上下（〜2.5 m 以内）にあるときだけ床 Y を使う。
            if (m_XrOrigin != null && m_XrOrigin.CurrentTrackingOriginMode == TrackingOriginModeFlags.Floor)
            {
                var originTransform = m_XrOrigin.Origin != null ? m_XrOrigin.Origin.transform : m_XrOrigin.transform;
                var originFloorY = originTransform.position.y;
                var headHeightAboveFloor = headPosition.y - originFloorY;
                if (headHeightAboveFloor >= m_MinHeadToFloorHeight && headHeightAboveFloor <= m_MaxHeadToFloorHeight)
                {
                    floorSource = "Floor";
                    return originFloorY;
                }

                floorSource = $"頭からの推定(Floor差={headHeightAboveFloor:F2}m)";
                return headPosition.y - m_FallbackFloorOffset;
            }

            // 床トラッキングが取れないときは頭の高さ − 1.3 m を床とみなす。
            floorSource = "頭からの推定";
            return headPosition.y - m_FallbackFloorOffset;
        }

        /// <summary>
        /// 窓の中心から最下端までのワールド空間での下方向距離を求める（傾き・拡大縮小を考慮）。
        /// </summary>
        float ComputeBottomExtent()
        {
            if (m_CanvasRect != null)
            {
                var scale = m_CanvasRect.lossyScale;
                var halfWidth = m_CanvasRect.rect.width * 0.5f * Mathf.Abs(scale.x);
                var halfHeight = m_CanvasRect.rect.height * 0.5f * Mathf.Abs(scale.y);
                return Mathf.Abs(m_CanvasRect.right.y) * halfWidth + Mathf.Abs(m_CanvasRect.up.y) * halfHeight;
            }

            if (m_BoxCollider != null)
                return m_BoxCollider.bounds.extents.y;

            return 0.15f;
        }

        static string FormatStopReason(ThrowStopReason reason)
        {
            switch (reason)
            {
                case ThrowStopReason.SlowedDown: return "遅くなった";
                case ThrowStopReason.Timeout: return "3秒";
                case ThrowStopReason.MaxDistance: return "8m";
                case ThrowStopReason.HitFloor: return "床に当たった";
                default: return reason.ToString();
            }
        }
    }
}
