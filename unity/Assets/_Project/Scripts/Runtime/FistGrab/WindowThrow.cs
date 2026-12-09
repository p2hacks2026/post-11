using Unity.XR.CoreUtils;
using UnityEngine;
using UnityEngine.XR;
using UnityEngine.XR.Interaction.Toolkit;
using UnityEngine.XR.Interaction.Toolkit.Interactables;
using UnityEngine.XR.Interaction.Toolkit.Interactors;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// 窓を掴んで素早く離したときに慣性で飛ばし、空気抵抗と下向き投げ時の重力で減速・静止させるコンポーネント。
    /// 速度は窓の位置（XRI の smoothPosition で遅れる）ではなく、掴んでいるインタラクターのアタッチ姿勢から求める。
    /// 回転は付けず kinematic のまま transform.position のみを動かす。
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
        [Tooltip("離す直前の手のアタッチ姿勢履歴を保持する時間幅 [秒]（グー解除直前の減速を避けて最速平均区間を拾うため 0.2 秒）")]
        [SerializeField, Min(0.05f)] float m_VelocitySampleWindowSeconds = 0.2f;
        [Tooltip("平均速度を求めるときの最小区間長 [秒]（連続 3〜4 サンプル ≒ 約 40 ms で揺れを抑える）")]
        [SerializeField, Min(0.01f)] float m_MinVelocitySegmentSeconds = 0.04f;
        [Tooltip("平均速度を求めるときの最小サンプル数（既定 3 点以上）")]
        [SerializeField, Min(2)] int m_MinAverageSamples = 3;
        [Tooltip("手のアタッチ姿勢から求めた初速への倍率（窓の平滑化遅れがないため控えめな 1.2 倍）")]
        [SerializeField, Min(0.1f)] float m_ThrowSpeedMultiplier = 1.2f;
        [Tooltip("この生速度 [m/s] 未満なら投げず、その場に止める（普通の移動・配置で飛ばないよう 1.0 m/s）")]
        [SerializeField, Min(0f)] float m_MinThrowSpeed = 1.0f;
        [Tooltip("トラッキング飛びによる極端な速度を防ぐ上限 [m/s]")]
        [SerializeField, Min(1f)] float m_MaxThrowSpeed = 12f;
        [Tooltip("空気抵抗係数 [1/秒]（水平投げでは重力なしで自然に空中に減速停止する 0.5/s）")]
        [SerializeField, Min(0f)] float m_AirDragPerSecond = 0.5f;
        [Tooltip("下向き投げ時に掛ける重力加速度 [m/s²]（床に向けて投げたときに床まで確実に届く 6 m/s²）")]
        [SerializeField, Min(0f)] float m_Gravity = 6f;
        [Tooltip("重力を有効にする下向き角度の下限 [度]（水平より 20° 以上下向きに投げたときだけ重力有効、それ以外は空中で止まる）")]
        [SerializeField, Range(0f, 85f)] float m_MinDownwardAngleForGravityDegrees = 20f;
        [Tooltip("床衝突時に割るために必要な下向きの速さ [m/s]（1.5 m/s 未満の弱い接触は誤破棄を防ぐため床の上で止める）")]
        [SerializeField, Min(0f)] float m_MinShatterImpactSpeed = 1.5f;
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
        bool m_SearchedXrOrigin;
        BoxCollider m_BoxCollider;
        IXRSelectInteractor m_ActiveInteractor;
        Transform m_TrackedAttachTransform;
        FistGrabInput m_ActiveFistInput;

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
            ClearActiveInteractor();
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
                    HandleFloorImpact(result, floorY);
            }
        }

        void LateUpdate()
        {
            if (m_Grab == null || !m_Grab.isSelected)
                return;

            // 追跡喪失中・復帰直後の数フレームは位置飛びが混ざるため履歴をクリアして記録しない。
            if (IsTrackingUnstable())
            {
                m_Solver.ClearSamples();
                return;
            }

            m_Solver.RecordSample(GetTrackedHandPosition(), Time.unscaledTime);
        }

        void OnSelectEntered(SelectEnterEventArgs args)
        {
            BindInteractor(args.interactorObject);
            m_Solver.CancelAndBeginGrab();
            if (!IsTrackingUnstable())
                m_Solver.RecordSample(GetTrackedHandPosition(), Time.unscaledTime);
        }

        void OnSelectExited(SelectExitEventArgs args)
        {
            // 両手で掴んでいた場合は残りの手へ追跡対象を切り替え、最後の手が離れたときだけ投げる。
            if (m_Grab != null && m_Grab.isSelected)
            {
                var remaining = m_Grab.interactorsSelecting;
                if (remaining.Count > 0)
                    BindInteractor(remaining[remaining.Count - 1]);
                m_Solver.ClearSamples();
                if (!IsTrackingUnstable())
                    m_Solver.RecordSample(GetTrackedHandPosition(), Time.unscaledTime);
                return;
            }

            var headPos = ResolveHeadPosition();
            var floorY = ResolveFloorY(headPos, out var floorSource);
            ClearActiveInteractor();

            // インタラクター無効化などによる選択キャンセル時は投げずに止める。
            if (args.isCanceled)
            {
                m_Solver.CancelRelease();
                Debug.Log(
                    $"[KomariAR] WindowThrow 離し: window={gameObject.name} canceled=True handSpeed=0.00m/s launchSpeed=0.00m/s downAngle=0.0deg gravity=False launched=False floorY={floorY:F2} floorSource={floorSource}");
                return;
            }

            var launched = m_Solver.TryLaunch(Time.unscaledTime);
            var rawSpeed = m_Solver.lastEstimatedPeakVelocity.magnitude;
            var launchSpeed = m_Solver.lastLaunchVelocity.magnitude;
            var downAngle = m_Solver.lastLaunchDownwardAngleDegrees;
            var gravityActive = m_Solver.isGravityActive;

            Debug.Log(
                $"[KomariAR] WindowThrow 離し: window={gameObject.name} handSpeed={rawSpeed:F2}m/s launchSpeed={launchSpeed:F2}m/s downAngle={downAngle:F1}deg gravity={gravityActive} launched={launched} floorY={floorY:F2} floorSource={floorSource}");
        }

        void HandleFloorImpact(ThrowStepResult result, float floorY)
        {
            var impactSpeed = result.impactDownwardSpeed;
            if (!result.shouldShatter)
            {
                Debug.Log(
                    $"[KomariAR] WindowThrow 床衝突: window={gameObject.name} impactSpeed={impactSpeed:F2}m/s shattered=False reason=衝突速度不足(<{m_MinShatterImpactSpeed:F2}m/s)");
                return;
            }

            if (m_Shatter == null)
            {
                Debug.Log(
                    $"[KomariAR] WindowThrow 床衝突: window={gameObject.name} impactSpeed={impactSpeed:F2}m/s shattered=False reason=WindowShatter未設定");
                return;
            }

            if (!m_Shatter.canShatter)
            {
                Debug.Log(
                    $"[KomariAR] WindowThrow 床衝突: window={gameObject.name} impactSpeed={impactSpeed:F2}m/s shattered=False reason={m_Shatter.GetCannotShatterReason()}");
                return;
            }

            Debug.Log(
                $"[KomariAR] WindowThrow 床衝突: window={gameObject.name} impactSpeed={impactSpeed:F2}m/s shattered=True reason=なし");
            m_Shatter.Shatter(result.velocityAtStep, floorY);
        }

        void BindInteractor(IXRSelectInteractor interactor)
        {
            m_ActiveInteractor = interactor;
            m_TrackedAttachTransform = ResolveAttachTransform(interactor);
            m_ActiveFistInput = interactor is Component component ? component.GetComponent<FistGrabInput>() : null;
        }

        void ClearActiveInteractor()
        {
            m_ActiveInteractor = null;
            m_TrackedAttachTransform = null;
            m_ActiveFistInput = null;
        }

        Transform ResolveAttachTransform(IXRSelectInteractor interactor)
        {
            if (interactor == null)
                return null;

            var attach = interactor.GetAttachTransform(m_Grab);
            return attach != null ? attach : interactor.transform;
        }

        Vector3 GetTrackedHandPosition()
        {
            if (m_TrackedAttachTransform == null && m_ActiveInteractor != null)
                m_TrackedAttachTransform = ResolveAttachTransform(m_ActiveInteractor);
            return m_TrackedAttachTransform != null ? m_TrackedAttachTransform.position : transform.position;
        }

        bool IsTrackingUnstable()
        {
            return m_ActiveFistInput != null && m_ActiveFistInput.isTrackingUnstableForThrow;
        }

        void ApplySettings()
        {
            m_Solver.Configure(new ThrowSettings
            {
                velocitySampleWindowSeconds = m_VelocitySampleWindowSeconds,
                minVelocitySegmentSeconds = m_MinVelocitySegmentSeconds,
                minAverageSamples = m_MinAverageSamples,
                throwSpeedMultiplier = m_ThrowSpeedMultiplier,
                minThrowSpeed = m_MinThrowSpeed,
                maxThrowSpeed = m_MaxThrowSpeed,
                airDragPerSecond = m_AirDragPerSecond,
                gravity = m_Gravity,
                minDownwardAngleForGravityDegrees = m_MinDownwardAngleForGravityDegrees,
                minShatterImpactSpeed = m_MinShatterImpactSpeed,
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
            if (!m_SearchedXrOrigin)
            {
                m_XrOrigin = FindFirstObjectByType<XROrigin>();
                m_SearchedXrOrigin = true;
            }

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
