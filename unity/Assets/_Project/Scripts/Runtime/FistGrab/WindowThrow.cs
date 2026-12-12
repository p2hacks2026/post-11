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
    /// 速度は遠近にかかわらず手のひらの関節の位置（FistGrabInput）から求める（光線の先にあるアタッチ姿勢は使わない）。
    /// 手を見失ってすぐに離したときは、見失う直前の手の振りで投げる。
    /// 手の記録が 2 点未満のときは、掴んでいる間の窓の位置の記録から求める。
    /// 投げた窓が床に当たるか、頭から水平に 1.5 m の外へ出たら WindowShatter で割る。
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
        [Tooltip("離す直前の手の位置履歴を保持する時間幅 [秒]（グー解除直前の減速を避けて最速平均区間を拾うため 0.2 秒）")]
        [SerializeField, Min(0.05f)] float m_VelocitySampleWindowSeconds = 0.2f;
        [Tooltip("平均速度を求めるときの最小区間長 [秒]（連続 3〜4 サンプル ≒ 約 40 ms で揺れを抑える）")]
        [SerializeField, Min(0.01f)] float m_MinVelocitySegmentSeconds = 0.04f;
        [Tooltip("平均速度を求めるときの最小サンプル数（既定 3 点以上）")]
        [SerializeField, Min(2)] int m_MinAverageSamples = 3;
        [Tooltip("離す直前の終端速度を測る時間幅 [秒]（素早く動かして止めてから離した誤投げを防ぐ。グーを開く判定の遅れを見込んで約 80 ms）")]
        [SerializeField, Min(0.01f)] float m_ReleaseTailWindowSeconds = 0.08f;
        [Tooltip("離す直前の速さが最速区間のこの倍率以上あるときだけ投げる（既定 0.35）")]
        [SerializeField, Range(0f, 1f)] float m_MinReleaseSpeedRatioOfPeak = 0.35f;
        [Tooltip("上の倍率を掛ける最速区間の速さの上限 [m/s]（速く振るほど離す直前の条件が厳しくなりすぎないように 3 m/s）")]
        [SerializeField, Min(0f)] float m_ReleaseRatioPeakCap = 3f;
        [Tooltip("手を見失ってからこの時間 [秒] 内に離したら、見失う直前の振りで投げる（速く振ると手を見失いやすいため）")]
        [SerializeField, Min(0f)] float m_ThrowBeforeLossSeconds = 0.35f;
        [Tooltip("離す直前の速さが最小投げ速さのこの倍率以上あるときだけ投げる（既定 0.6）")]
        [SerializeField, Range(0f, 1f)] float m_MinReleaseSpeedRatioOfMinThrow = 0.6f;
        [Tooltip("手の位置から求めた初速への倍率（窓の平滑化遅れがないため控えめな 1.2 倍）")]
        [SerializeField, Min(0.1f)] float m_ThrowSpeedMultiplier = 1.2f;
        [Tooltip("手の記録が足りず窓の位置から求めた初速への倍率（XRI の smoothPosition で窓が手より遅れるため 98e0bf3 より前と同じ 1.5 倍）")]
        [SerializeField, Min(0.1f)] float m_WindowSpeedMultiplier = 1.5f;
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
        [Tooltip("床衝突時に割るために必要な下向きの速さ [m/s]（既定 0: 投げた窓は床に当たれば速さを問わず割る）")]
        [SerializeField, Min(0f)] float m_MinShatterImpactSpeed = 0f;
        [Tooltip("投げた窓が頭からこの水平距離 [m] より外へ出たら割る（ユーザー指示の「周囲 1.5m くらい」）")]
        [SerializeField, Min(0.3f)] float m_ShatterHorizontalDistanceFromHead = 1.5f;
        [Tooltip("離した位置がすでに上の距離より外のとき、そこからこの距離 [m] だけ外へ進んだら割る（離した直後に割れないように）")]
        [SerializeField, Min(0f)] float m_ShatterMinOutwardTravel = 0.2f;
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

        const float k_XrOriginSearchIntervalSeconds = 1f;

        // 「手の位置が全く動いていない」とみなす速さ [m/s]。実際の手は揺れで必ずこれより速い。
        const float k_StaticHandSpeed = 0.001f;

        readonly ThrowSolver m_Solver = new ThrowSolver();
        // 掴んでいる間の窓の位置の記録（手の記録が足りないときの予備）。飛行には使わない。
        readonly ThrowSolver m_WindowSampler = new ThrowSolver();
        XROrigin m_XrOrigin;
        float m_NextXrOriginSearchTime = float.NegativeInfinity;
        BoxCollider m_BoxCollider;
        IXRSelectInteractor m_ActiveInteractor;
        Transform m_TrackedInteractorTransform;
        FistGrabInput m_ActiveFistInput;
        int m_SkippedHandFrames;
        int m_ClearedHandSampleCount;
        // 手を見失う直前の振り。見失った最初のフレームで、その直前に離していたら投げられたかを記録する。
        // 手が戻ってから k_StopAfterRecoverySeconds 以上ほぼ止まっていたら、止めてから離したとみなして使わない。
        const float k_StopAfterRecoverySeconds = 0.12f;
        bool m_HandMissing;
        bool m_HandWasLost;
        float m_LastHandSampleTime;
        float m_HandRecoveredTime;
        bool m_HasThrowBeforeLoss;
        float m_HandLostTime;
        Vector3 m_PeakBeforeLoss;
        Vector3 m_TailBeforeLoss;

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
            m_WindowSampler.CancelAndBeginGrab();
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

                if (result.hitFloor || result.shouldShatter)
                    HandleShatterCandidate(result, floorY);
            }
        }

        void LateUpdate()
        {
            if (m_Grab == null || !m_Grab.isSelected)
                return;

            var now = Time.unscaledTime;
            m_WindowSampler.RecordSample(transform.position, now);
            TryRecordHandSample(now);
        }

        void OnSelectEntered(SelectEnterEventArgs args)
        {
            BindInteractor(args.interactorObject);
            m_Solver.CancelAndBeginGrab();
            m_WindowSampler.CancelAndBeginGrab();
            m_SkippedHandFrames = 0;
            m_ClearedHandSampleCount = 0;
            m_HandMissing = false;
            m_HandWasLost = false;
            m_HasThrowBeforeLoss = false;

            var now = Time.unscaledTime;
            m_WindowSampler.RecordSample(transform.position, now);
            TryRecordHandSample(now);
        }

        /// <summary>
        /// 手の位置を 1 点記録する。手そのものの追跡が切れている間と復帰直後の数フレームは記録しない
        /// （位置飛びを混ぜないため）。それまでの記録は捨てない。
        /// </summary>
        void TryRecordHandSample(float now)
        {
            if (IsTrackingUnstable() || !TryGetTrackedHandPosition(out var handPosition))
            {
                m_SkippedHandFrames++;
                if (!m_HandMissing)
                {
                    m_HandMissing = true;
                    m_HandWasLost = true;
                    m_HandLostTime = now;
                    m_HasThrowBeforeLoss = m_Solver.CanLaunchAt(m_LastHandSampleTime, out m_PeakBeforeLoss, out m_TailBeforeLoss);
                }
                return;
            }

            if (m_HandMissing)
            {
                m_HandMissing = false;
                m_HandRecoveredTime = now;
            }
            m_LastHandSampleTime = now;
            m_Solver.RecordSample(handPosition, now);

            // 手が戻ってからしばらく止まっていたなら、見失う前の振りでは投げない（止めてから離す置き方を守る）。
            if (m_HasThrowBeforeLoss && now - m_HandRecoveredTime >= k_StopAfterRecoverySeconds &&
                m_Solver.EstimateTailVelocity(now).magnitude < m_MinThrowSpeed * m_MinReleaseSpeedRatioOfMinThrow)
            {
                m_HasThrowBeforeLoss = false;
            }
        }

        void OnSelectExited(SelectExitEventArgs args)
        {
            // 両手で掴んでいた場合は残りの手へ追跡対象を切り替え、最後の手が離れたときだけ投げる。
            if (m_Grab != null && m_Grab.isSelected)
            {
                var remaining = m_Grab.interactorsSelecting;
                if (remaining.Count > 0)
                    BindInteractor(remaining[remaining.Count - 1]);
                // 別の手の位置と混ざると速度が跳ねるため、手の記録だけはここで捨てる。
                m_Solver.ClearSamples();
                m_ClearedHandSampleCount++;
                m_HandMissing = false;
                m_HandWasLost = false;
                m_HasThrowBeforeLoss = false;
                TryRecordHandSample(Time.unscaledTime);
                return;
            }

            var headPos = ResolveHeadPosition();
            var floorY = ResolveFloorY(headPos, out var floorSource);
            ClearActiveInteractor();

            // インタラクター無効化などによる選択キャンセル時は投げずに止める。
            if (args.isCanceled)
            {
                m_Solver.CancelRelease();
                m_WindowSampler.CancelRelease();
                Debug.Log(
                    $"[KomariAR] WindowThrow 離し: window={gameObject.name} canceled=True peakSpeed=0.00m/s launchSpeed=0.00m/s downAngle=0.0deg gravity=False launched=False floorY={floorY:F2} floorSource={floorSource}");
                return;
            }

            var now = Time.unscaledTime;
            var handSampleCount = m_Solver.CountRecentSamples(now);
            var handSpanSeconds = m_Solver.GetRecentSampleSpanSeconds(now);
            var windowSampleCount = m_WindowSampler.CountRecentSamples(now);
            var windowSpanSeconds = m_WindowSampler.GetRecentSampleSpanSeconds(now);

            // 次の順で投げられるものを使う。
            // 1. 離す直前の手の記録
            // 2. 手を見失ってすぐに離したときは、見失う直前の手の振り（速く振ると手を見失いやすい）
            // 3. 手の記録が 2 点未満、または手の位置が全く動いていない（元の Transform が手に付いて動いていない）ときは、
            //    掴んでいる間の窓の位置の記録
            var useWindowSamples = windowSampleCount >= 2 &&
                (handSampleCount < 2 || m_Solver.EstimatePeakVelocity(now).magnitude < k_StaticHandSpeed);
            var lostAgoSeconds = m_HandWasLost ? now - m_HandLostTime : -1f;
            var launched = false;
            var source = "hand";
            if (!useWindowSamples)
                launched = m_Solver.TryLaunch(now, m_ThrowSpeedMultiplier);
            if (!launched && m_HasThrowBeforeLoss && lostAgoSeconds <= m_ThrowBeforeLossSeconds)
            {
                m_Solver.LaunchWithVelocity(m_PeakBeforeLoss, m_TailBeforeLoss, m_ThrowSpeedMultiplier);
                launched = true;
                source = "handBeforeLoss";
            }
            if (!launched && useWindowSamples)
            {
                m_Solver.CopySamplesFrom(m_WindowSampler);
                launched = m_Solver.TryLaunch(now, m_WindowSpeedMultiplier);
                source = "window";
            }
            m_Solver.ClearSamples();
            m_WindowSampler.ClearSamples();
            var hadThrowBeforeLoss = m_HasThrowBeforeLoss;
            m_HasThrowBeforeLoss = false;
            m_HandWasLost = false;

            var peakSpeed = m_Solver.lastEstimatedPeakVelocity.magnitude;
            var tailSpeed = m_Solver.lastEstimatedTailVelocity.magnitude;
            var launchSpeed = m_Solver.lastLaunchVelocity.magnitude;
            var downAngle = m_Solver.lastLaunchDownwardAngleDegrees;
            var gravityActive = m_Solver.isGravityActive;

            Debug.Log(
                $"[KomariAR] WindowThrow 離し: window={gameObject.name} source={source} peakSpeed={peakSpeed:F2}m/s tailSpeed={tailSpeed:F2}m/s launchSpeed={launchSpeed:F2}m/s downAngle={downAngle:F1}deg gravity={gravityActive} launched={launched} " +
                $"handLostAgo={(lostAgoSeconds < 0f ? "-" : $"{lostAgoSeconds * 1000f:F0}ms")} throwBeforeLoss={hadThrowBeforeLoss} " +
                $"handSamples={handSampleCount} handSpan={handSpanSeconds * 1000f:F0}ms windowSamples={windowSampleCount} windowSpan={windowSpanSeconds * 1000f:F0}ms " +
                $"skippedHandFrames={m_SkippedHandFrames} clearedHandSamples={m_ClearedHandSampleCount} floorY={floorY:F2} floorSource={floorSource}");
        }

        /// <summary>床に当たった、または 1.5 m の外へ出たときに、割れるなら割る。</summary>
        void HandleShatterCandidate(ThrowStepResult result, float floorY)
        {
            var trigger = result.stopReason == ThrowStopReason.LeftShatterRadius
                ? $"{m_ShatterHorizontalDistanceFromHead:F1}m外"
                : "床";
            var impactSpeed = result.impactDownwardSpeed;
            string reason = null;
            if (!result.shouldShatter)
                reason = $"衝突速度不足(<{m_MinShatterImpactSpeed:F2}m/s)";
            else if (m_Shatter == null)
                reason = "WindowShatter未設定";
            else if (!m_Shatter.canShatter)
                reason = m_Shatter.GetCannotShatterReason();

            var shattered = reason == null;
            Debug.Log(
                $"[KomariAR] WindowThrow 割れ判定: window={gameObject.name} trigger={trigger} impactSpeed={impactSpeed:F2}m/s shattered={shattered} reason={reason ?? "なし"}");
            if (shattered)
                m_Shatter.Shatter(result.velocityAtStep, floorY);
        }

        void BindInteractor(IXRSelectInteractor interactor)
        {
            m_ActiveInteractor = interactor;
            // 遠くの窓を光線で掴んだときのアタッチ姿勢は光線の先にあるため、手首の回転で速度が跳ねないよう
            // 遠近にかかわらず手の位置を使う。FistGrabInput があれば手のひらの関節、無ければ（シミュレータ等）
            // インタラクター自身の Transform を使う。
            m_TrackedInteractorTransform = interactor?.transform;
            m_ActiveFistInput = interactor is Component component ? component.GetComponent<FistGrabInput>() : null;
        }

        void ClearActiveInteractor()
        {
            m_ActiveInteractor = null;
            m_TrackedInteractorTransform = null;
            m_ActiveFistInput = null;
        }

        bool TryGetTrackedHandPosition(out Vector3 position)
        {
            if (m_ActiveFistInput != null)
                return m_ActiveFistInput.TryGetPalmWorldPosition(out position);

            if (m_TrackedInteractorTransform == null && m_ActiveInteractor != null)
                m_TrackedInteractorTransform = m_ActiveInteractor.transform;
            position = m_TrackedInteractorTransform != null ? m_TrackedInteractorTransform.position : default;
            return m_TrackedInteractorTransform != null;
        }

        bool IsTrackingUnstable()
        {
            return m_ActiveFistInput != null && m_ActiveFistInput.isTrackingUnstableForThrow;
        }

        void ApplySettings()
        {
            var settings = new ThrowSettings
            {
                velocitySampleWindowSeconds = m_VelocitySampleWindowSeconds,
                minVelocitySegmentSeconds = m_MinVelocitySegmentSeconds,
                minAverageSamples = m_MinAverageSamples,
                releaseTailWindowSeconds = m_ReleaseTailWindowSeconds,
                minReleaseSpeedRatioOfPeak = m_MinReleaseSpeedRatioOfPeak,
                minReleaseSpeedRatioOfMinThrow = m_MinReleaseSpeedRatioOfMinThrow,
                releaseRatioPeakCap = m_ReleaseRatioPeakCap,
                throwSpeedMultiplier = m_ThrowSpeedMultiplier,
                minThrowSpeed = m_MinThrowSpeed,
                maxThrowSpeed = m_MaxThrowSpeed,
                airDragPerSecond = m_AirDragPerSecond,
                gravity = m_Gravity,
                minDownwardAngleForGravityDegrees = m_MinDownwardAngleForGravityDegrees,
                minShatterImpactSpeed = m_MinShatterImpactSpeed,
                shatterHorizontalDistanceFromHead = m_ShatterHorizontalDistanceFromHead,
                shatterMinOutwardTravel = m_ShatterMinOutwardTravel,
                stopSpeed = m_StopSpeed,
                maxFlightDuration = m_MaxFlightDuration,
                maxDistanceFromHead = m_MaxDistanceFromHead,
            };
            m_Solver.Configure(settings);
            m_WindowSampler.Configure(settings);
        }

        Vector3 ResolveHeadPosition()
        {
            if (m_Head == null && Camera.main != null)
                m_Head = Camera.main.transform;
            return m_Head != null ? m_Head.position : transform.position;
        }

        float ResolveFloorY(Vector3 headPosition, out string floorSource)
        {
            // XR Origin が未取得なら 1 秒おきに探し直す（後から生成された場合にも対応）。
            if (m_XrOrigin == null && Time.unscaledTime >= m_NextXrOriginSearchTime)
            {
                m_XrOrigin = FindFirstObjectByType<XROrigin>();
                m_NextXrOriginSearchTime = Time.unscaledTime + k_XrOriginSearchIntervalSeconds;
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
                case ThrowStopReason.LeftShatterRadius: return "1.5m外に出た";
                default: return reason.ToString();
            }
        }
    }
}
