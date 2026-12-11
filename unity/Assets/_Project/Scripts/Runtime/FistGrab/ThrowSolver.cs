using System.Collections.Generic;
using UnityEngine;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// 窓投げの物理パラメータ。
    /// </summary>
    public struct ThrowSettings
    {
        public float velocitySampleWindowSeconds;
        public float minVelocitySegmentSeconds;
        public int minAverageSamples;
        public float releaseTailWindowSeconds;
        public float minReleaseSpeedRatioOfPeak;
        public float minReleaseSpeedRatioOfMinThrow;
        public float releaseRatioPeakCap;
        public float throwSpeedMultiplier;
        public float minThrowSpeed;
        public float maxThrowSpeed;
        public float airDragPerSecond;
        public float gravity;
        public float minDownwardAngleForGravityDegrees;
        public float minShatterImpactSpeed;
        public float shatterHorizontalDistanceFromHead;
        public float shatterMinOutwardTravel;
        public float stopSpeed;
        public float maxFlightDuration;
        public float maxDistanceFromHead;

        public static ThrowSettings CreateDefault() => new ThrowSettings
        {
            // グー解除直前の減速を避けるため、直近 0.2 秒間の履歴から最速の移動平均区間を拾う。
            velocitySampleWindowSeconds = 0.2f,
            // 連続 3〜4 サンプル（約 40 ms）で回帰平均を取り、単発フレームのトラッキング揺れによる誤発射を防ぐ。
            minVelocitySegmentSeconds = 0.04f,
            minAverageSamples = 3,
            // 素早く動かしたあと止めてから離した場合に誤って飛ばないよう、
            // 離す直前（最後の約 80 ms）の速さが最速区間の 35% 以上かつ minThrowSpeed の 0.6 倍以上のときだけ投げる。
            // グーを開く判定は少し遅れるので、50 ms・半分では速く振っても離す前に減速して落ちていた（実機 12/11）。
            releaseTailWindowSeconds = 0.08f,
            minReleaseSpeedRatioOfPeak = 0.35f,
            minReleaseSpeedRatioOfMinThrow = 0.6f,
            // 比べる最速区間の速さはここまでにする。実機では 8〜17 m/s の値が出て、離す直前の条件を満たせず落ちていた。
            releaseRatioPeakCap = 3f,
            // 速度は XRI の smoothPosition を通さないインタラクター（手）の位置から直接取るため、補正倍率は控えめな 1.2 倍にする。
            throwSpeedMultiplier = 1.2f,
            // 普通の移動・配置（0.3〜0.9 m/s 程度）で飛ばないよう、1.0 m/s 以上だけを投げとみなす。
            minThrowSpeed = 1.0f,
            // トラッキング飛びによる異常な初速を防ぐ上限。
            maxThrowSpeed = 12f,
            // 空気抵抗（毎秒 速度 × 0.5 の減速）。水平投げでは重力なしで自然に空中に止まる。
            airDragPerSecond = 0.5f,
            // 下向き投げ時に掛ける重力（6 m/s²）。床へ向けて投げたときに確実に床まで届く強さ。
            gravity = 6f,
            // 初速が水平より 20° 以上下向きのときだけ重力を掛ける（水平〜緩やかな移動は空中に浮かせて止める）。
            minDownwardAngleForGravityDegrees = 20f,
            // 投げた窓は床に当たれば速さを問わず割る（ユーザー指示。投げとみなす 1.0 m/s 未満では飛ばないので、普通の配置では割れない）。
            minShatterImpactSpeed = 0f,
            // 投げた窓が頭から水平に 1.5 m より外に出たら割る（ユーザー指示の「周囲 1.5m くらい」）。
            shatterHorizontalDistanceFromHead = 1.5f,
            // 光線で遠くの窓（すでに 1.5 m の外）を投げたときに、離した直後に割れないよう、
            // 離した位置の水平距離より 0.2 m 以上外へ進んだときだけ距離で割る。
            shatterMinOutwardTravel = 0.2f,
            // 0.05 m/s 未満になったら静止する。
            stopSpeed = 0.05f,
            // 3 秒経過したら必ず静止する。
            maxFlightDuration = 3f,
            // 頭から 8 m を超えたら見失わないようそこで止める。
            maxDistanceFromHead = 8f,
        };
    }

    /// <summary>
    /// 飛行が停止した理由。
    /// </summary>
    public enum ThrowStopReason
    {
        None = 0,
        SlowedDown = 1,
        Timeout = 2,
        MaxDistance = 3,
        HitFloor = 4,
        LeftShatterRadius = 5,
    }

    /// <summary>
    /// ThrowSolver.Step の 1 ステップ分の結果。
    /// </summary>
    public readonly struct ThrowStepResult
    {
        public readonly Vector3 nextPosition;
        public readonly bool stillFlying;
        public readonly bool hitFloor;
        public readonly bool shouldShatter;
        public readonly float impactDownwardSpeed;
        public readonly Vector3 velocityAtStep;
        public readonly ThrowStopReason stopReason;

        public ThrowStepResult(
            Vector3 nextPosition,
            bool stillFlying,
            bool hitFloor,
            bool shouldShatter,
            float impactDownwardSpeed,
            Vector3 velocityAtStep,
            ThrowStopReason stopReason)
        {
            this.nextPosition = nextPosition;
            this.stillFlying = stillFlying;
            this.hitFloor = hitFloor;
            this.shouldShatter = shouldShatter;
            this.impactDownwardSpeed = impactDownwardSpeed;
            this.velocityAtStep = velocityAtStep;
            this.stopReason = stopReason;
        }
    }

    /// <summary>
    /// 窓の離し速度の推定と、離した後の慣性飛行・減速・床衝突・距離上限を計算する純粋 C# クラス。
    /// 回転は扱わず位置のみを kinematic に進める。
    /// </summary>
    public sealed class ThrowSolver
    {
        readonly struct PositionSample
        {
            public readonly Vector3 position;
            public readonly float time;

            public PositionSample(Vector3 position, float time)
            {
                this.position = position;
                this.time = time;
            }
        }

        const int k_MaxSamples = 64;

        readonly List<PositionSample> m_Samples = new List<PositionSample>(32);
        ThrowSettings m_Settings;
        bool m_HasStepped;
        float m_LaunchHorizontalDistance;

        public bool isFlying { get; private set; }
        public bool isGravityActive { get; private set; }
        public Vector3 velocity { get; private set; }
        public float flightElapsed { get; private set; }
        public Vector3 lastEstimatedPeakVelocity { get; private set; }
        public Vector3 lastEstimatedTailVelocity { get; private set; }
        public Vector3 lastLaunchVelocity { get; private set; }
        public float lastLaunchDownwardAngleDegrees { get; private set; }
        public ThrowSettings settings => m_Settings;

        public ThrowSolver()
            : this(ThrowSettings.CreateDefault())
        {
        }

        public ThrowSolver(ThrowSettings settings)
        {
            Configure(settings);
        }

        public void Configure(ThrowSettings settings)
        {
            settings.velocitySampleWindowSeconds = Mathf.Max(0.02f, settings.velocitySampleWindowSeconds);
            settings.minVelocitySegmentSeconds = Mathf.Clamp(settings.minVelocitySegmentSeconds, 1e-4f, settings.velocitySampleWindowSeconds);
            settings.minAverageSamples = Mathf.Max(2, settings.minAverageSamples);
            settings.releaseTailWindowSeconds = Mathf.Clamp(settings.releaseTailWindowSeconds, 0.01f, settings.velocitySampleWindowSeconds);
            settings.minReleaseSpeedRatioOfPeak = Mathf.Clamp01(settings.minReleaseSpeedRatioOfPeak);
            settings.minReleaseSpeedRatioOfMinThrow = Mathf.Clamp01(settings.minReleaseSpeedRatioOfMinThrow);
            settings.throwSpeedMultiplier = Mathf.Max(0.1f, settings.throwSpeedMultiplier);
            settings.minThrowSpeed = Mathf.Max(0f, settings.minThrowSpeed);
            settings.maxThrowSpeed = Mathf.Max(settings.minThrowSpeed, settings.maxThrowSpeed);
            settings.airDragPerSecond = Mathf.Max(0f, settings.airDragPerSecond);
            settings.gravity = Mathf.Max(0f, settings.gravity);
            settings.minDownwardAngleForGravityDegrees = Mathf.Clamp(settings.minDownwardAngleForGravityDegrees, 0f, 90f);
            settings.minShatterImpactSpeed = Mathf.Max(0f, settings.minShatterImpactSpeed);
            settings.shatterHorizontalDistanceFromHead = Mathf.Max(0.3f, settings.shatterHorizontalDistanceFromHead);
            settings.shatterMinOutwardTravel = Mathf.Max(0f, settings.shatterMinOutwardTravel);
            settings.stopSpeed = Mathf.Max(0f, settings.stopSpeed);
            settings.maxFlightDuration = Mathf.Max(0.05f, settings.maxFlightDuration);
            settings.maxDistanceFromHead = Mathf.Max(0.5f, settings.maxDistanceFromHead);
            m_Settings = settings;
        }

        /// <summary>再度掴まれたときに飛行を即座に止め、速度履歴を初期化する。</summary>
        public void CancelAndBeginGrab()
        {
            Stop();
            m_Samples.Clear();
        }

        /// <summary>選択キャンセル時に履歴を破棄して投げずに止める。</summary>
        public void CancelRelease()
        {
            Stop();
            m_Samples.Clear();
            lastEstimatedPeakVelocity = Vector3.zero;
            lastEstimatedTailVelocity = Vector3.zero;
            lastLaunchVelocity = Vector3.zero;
            lastLaunchDownwardAngleDegrees = 0f;
        }

        /// <summary>追跡復帰直後など、飛びのある履歴を投げ計算に使わないようクリアする。</summary>
        public void ClearSamples()
        {
            m_Samples.Clear();
        }

        /// <summary>飛行を止める。</summary>
        public void Stop()
        {
            isFlying = false;
            isGravityActive = false;
            m_HasStepped = false;
            velocity = Vector3.zero;
            flightElapsed = 0f;
        }

        /// <summary>直近 velocitySampleWindowSeconds 内に残っている記録の点数を返す。</summary>
        public int CountRecentSamples(float currentTime)
        {
            PruneOldSamples(currentTime);
            return m_Samples.Count;
        }

        /// <summary>直近の記録の最初から最後までの時間幅 [秒] を返す（2 点未満なら 0）。</summary>
        public float GetRecentSampleSpanSeconds(float currentTime)
        {
            PruneOldSamples(currentTime);
            var count = m_Samples.Count;
            return count < 2 ? 0f : m_Samples[count - 1].time - m_Samples[0].time;
        }

        /// <summary>別の ThrowSolver の記録で自分の記録を置き換える（手の記録が足りないときに窓の記録で投げるため）。</summary>
        public void CopySamplesFrom(ThrowSolver source)
        {
            m_Samples.Clear();
            if (source != null)
                m_Samples.AddRange(source.m_Samples);
        }

        /// <summary>掴んでいる間の位置と時刻を記録する。</summary>
        public void RecordSample(Vector3 position, float time)
        {
            if (m_Samples.Count > 0 && time < m_Samples[m_Samples.Count - 1].time)
                m_Samples.Clear();

            m_Samples.Add(new PositionSample(position, time));
            PruneOldSamples(time);

            while (m_Samples.Count > k_MaxSamples)
                m_Samples.RemoveAt(0);
        }

        /// <summary>
        /// 直近 velocitySampleWindowSeconds 間の履歴から、連続 minAverageSamples 点以上かつ
        /// minVelocitySegmentSeconds（約 40 ms）以上の窓で最小二乗平均速度を求め、最も速い区間の速度を返す。
        /// 単発フレームの揺れを抑えつつ、グー解除直前の減速に影響されず振りの速度を取り出す。
        /// </summary>
        public Vector3 EstimatePeakVelocity(float currentTime)
        {
            PruneOldSamples(currentTime);
            var count = m_Samples.Count;
            if (count < 2)
                return Vector3.zero;

            var minSegment = m_Settings.minVelocitySegmentSeconds;
            var minSamples = m_Settings.minAverageSamples;
            var bestVelocity = Vector3.zero;
            var bestSqrSpeed = -1f;

            for (var i = 0; i < count - 1; i++)
            {
                var startTime = m_Samples[i].time;
                for (var j = i + 1; j < count; j++)
                {
                    var sampleCount = j - i + 1;
                    var dt = m_Samples[j].time - startTime;
                    if (sampleCount < minSamples || dt < minSegment)
                        continue;

                    if (TryComputeLinearRegressionVelocity(i, j, out var candidate))
                    {
                        var sqrSpeed = candidate.sqrMagnitude;
                        if (sqrSpeed > bestSqrSpeed)
                        {
                            bestSqrSpeed = sqrSpeed;
                            bestVelocity = candidate;
                        }
                    }
                    break;
                }
            }

            // 履歴全体が最小サンプル数・最小時間幅に満たない場合は全体で推定する。
            if (bestSqrSpeed < 0f && TryComputeLinearRegressionVelocity(0, count - 1, out var fallback))
                bestVelocity = fallback;

            return bestVelocity;
        }

        /// <summary>
        /// 離す直前（最後の releaseTailWindowSeconds ≒ 80 ms）の平均速度を求める。
        /// 素早く動かしたあと止めてから離したケースを弾くために使用する。
        /// </summary>
        public Vector3 EstimateTailVelocity(float currentTime)
        {
            PruneOldSamples(currentTime);
            var count = m_Samples.Count;
            if (count < 2)
                return Vector3.zero;

            // 最後のサンプル自体が終端窓より古ければ、離す直前は動いていないとみなす。
            var tailCutoff = currentTime - m_Settings.releaseTailWindowSeconds;
            if (m_Samples[count - 1].time < tailCutoff)
                return Vector3.zero;

            var startIndex = count - 1;
            while (startIndex > 0 && m_Samples[startIndex - 1].time >= tailCutoff)
                startIndex--;

            // 終端窓内に 1 点しか入っていない場合は直前の 1 点を含めて 2 点で傾きを求める。
            if (startIndex == count - 1)
                startIndex = count - 2;

            return TryComputeLinearRegressionVelocity(startIndex, count - 1, out var tailVelocity)
                ? tailVelocity
                : Vector3.zero;
        }

        /// <summary>
        /// 最速平均区間の生速度にハンドトラッキング向け倍率（throwSpeedMultiplier）を掛けた初速を返す。
        /// </summary>
        public Vector3 EstimateReleaseVelocity(float currentTime)
        {
            return EstimatePeakVelocity(currentTime) * m_Settings.throwSpeedMultiplier;
        }

        /// <summary>
        /// 速度ベクトルが水平から下向きに何度傾いているかを返す（下向きが正、上向きが負）。
        /// </summary>
        public static float ComputeDownwardAngleDegrees(Vector3 velocity)
        {
            var speed = velocity.magnitude;
            if (speed < 1e-6f)
                return 0f;

            var sinDown = Mathf.Clamp(-velocity.y / speed, -1f, 1f);
            return Mathf.Asin(sinDown) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// 離した瞬間に呼び出す。最速区間の生速度が minThrowSpeed 以上、かつ離す直前（約 80 ms）の速さが
        /// 最速区間（3 m/s まで）の 35% 以上かつ minThrowSpeed の 0.6 倍以上のときだけ倍率を掛けて飛行開始（true）する。
        /// 水平より 20° 以上下向きのときだけ重力を有効化する。
        /// </summary>
        public bool TryLaunch(float releaseTime)
        {
            return TryLaunch(releaseTime, m_Settings.throwSpeedMultiplier);
        }

        /// <summary>
        /// 初速の倍率を指定して投げる。窓の位置の記録（XRI の平滑化で手より遅れる）から投げるときに大きめの倍率を使う。
        /// </summary>
        public bool TryLaunch(float releaseTime, float speedMultiplier)
        {
            var peakVelocity = EstimatePeakVelocity(releaseTime);
            var tailVelocity = EstimateTailVelocity(releaseTime);
            m_Samples.Clear();

            lastEstimatedPeakVelocity = peakVelocity;
            lastEstimatedTailVelocity = tailVelocity;
            lastLaunchDownwardAngleDegrees = ComputeDownwardAngleDegrees(peakVelocity);

            if (!PassesReleaseRule(peakVelocity.magnitude, tailVelocity.magnitude))
            {
                lastLaunchVelocity = Vector3.zero;
                Stop();
                return false;
            }

            Launch(peakVelocity, speedMultiplier);
            return true;
        }

        /// <summary>
        /// time に離していたら投げられたかを調べ、そのときの最速区間と直前の速度（倍率なし）を返す。
        /// 手を見失う直前の振りで投げるために、見失った時点で最後の記録の時刻を渡して呼ぶ
        /// （time より velocitySampleWindowSeconds 以上古い記録は整理されるが、記録の時刻なら RecordSample と同じ）。
        /// </summary>
        public bool CanLaunchAt(float time, out Vector3 peakVelocity, out Vector3 tailVelocity)
        {
            peakVelocity = EstimatePeakVelocity(time);
            tailVelocity = EstimateTailVelocity(time);
            return PassesReleaseRule(peakVelocity.magnitude, tailVelocity.magnitude);
        }

        /// <summary>CanLaunchAt で得た速度で投げる（記録は捨てる）。</summary>
        public void LaunchWithVelocity(Vector3 peakVelocity, Vector3 tailVelocity, float speedMultiplier)
        {
            m_Samples.Clear();
            lastEstimatedPeakVelocity = peakVelocity;
            lastEstimatedTailVelocity = tailVelocity;
            lastLaunchDownwardAngleDegrees = ComputeDownwardAngleDegrees(peakVelocity);
            Launch(peakVelocity, speedMultiplier);
        }

        /// <summary>
        /// 最速区間の速さが minThrowSpeed 以上で、離す直前の速さが「最速区間（releaseRatioPeakCap まで）の
        /// minReleaseSpeedRatioOfPeak 倍」と「minThrowSpeed の minReleaseSpeedRatioOfMinThrow 倍」の大きいほう以上か。
        /// </summary>
        bool PassesReleaseRule(float peakSpeed, float tailSpeed)
        {
            var referencePeak = m_Settings.releaseRatioPeakCap > 0f ? Mathf.Min(peakSpeed, m_Settings.releaseRatioPeakCap) : peakSpeed;
            var minTailSpeed = Mathf.Max(
                referencePeak * m_Settings.minReleaseSpeedRatioOfPeak,
                m_Settings.minThrowSpeed * m_Settings.minReleaseSpeedRatioOfMinThrow);
            return peakSpeed >= m_Settings.minThrowSpeed && tailSpeed >= minTailSpeed;
        }

        void Launch(Vector3 peakVelocity, float speedMultiplier)
        {
            var launchVelocity = peakVelocity * Mathf.Max(0.1f, speedMultiplier);
            var launchSpeed = launchVelocity.magnitude;
            if (launchSpeed > m_Settings.maxThrowSpeed)
                launchVelocity *= m_Settings.maxThrowSpeed / launchSpeed;

            lastLaunchVelocity = launchVelocity;
            velocity = launchVelocity;
            flightElapsed = 0f;
            m_HasStepped = false;
            isGravityActive = lastLaunchDownwardAngleDegrees >= m_Settings.minDownwardAngleForGravityDegrees;
            isFlying = true;
        }

        /// <summary>
        /// 飛行中の位置を deltaTime 分だけ進める。
        /// 窓の下端（nextPosition.y - bottomExtent）が floorY 以下になったら hitFloor = true で停止し、
        /// 下向き衝突速さが minShatterImpactSpeed 以上のときだけ shouldShatter = true にする。
        /// 頭から水平に shatterHorizontalDistanceFromHead（1.5 m）より外へ出たら stopReason = LeftShatterRadius で割る。
        /// 投げた最初のフレームですでに床より下や 8 m の外にいる場合は、瞬間移動や即座の割れを防ぐためその判定を飛ばす。
        /// </summary>
        public ThrowStepResult Step(
            Vector3 currentPosition,
            Vector3 headPosition,
            float floorY,
            float bottomExtent,
            float deltaTime)
        {
            if (!isFlying || deltaTime <= 0f)
                return new ThrowStepResult(currentPosition, isFlying, false, false, 0f, velocity, ThrowStopReason.None);

            var isFirstStep = !m_HasStepped;
            m_HasStepped = true;
            if (isFirstStep)
                m_LaunchHorizontalDistance = HorizontalDistance(currentPosition, headPosition);

            flightElapsed += deltaTime;

            // 指数減衰を使うことでフレーム落ち（大きな deltaTime）でも速度が反転しない。
            var dragFactor = Mathf.Exp(-m_Settings.airDragPerSecond * deltaTime);
            var stepVelocity = velocity * dragFactor;
            if (isGravityActive)
                stepVelocity.y -= m_Settings.gravity * deltaTime;
            velocity = stepVelocity;

            var nextPos = currentPosition + stepVelocity * deltaTime;
            var clampedExtent = Mathf.Max(0f, bottomExtent);
            var maxDistSqr = m_Settings.maxDistanceFromHead * m_Settings.maxDistanceFromHead;

            var skipFloorCheck = isFirstStep && (currentPosition.y - clampedExtent <= floorY);
            var skipMaxDistCheck = isFirstStep && ((currentPosition - headPosition).sqrMagnitude >= maxDistSqr);

            // 床到達判定: 下降・水平移動中に窓の下端が床の高さへ届いたら衝突扱いとし、床面で止める。
            // 床近くから上向きに投げ上げた直後の誤衝突と、最初から床より下にいた 1 フレーム目の即割れを避ける。
            if (!skipFloorCheck && stepVelocity.y <= 0f && nextPos.y - clampedExtent <= floorY)
            {
                nextPos.y = floorY + clampedExtent;
                var impactDownwardSpeed = Mathf.Max(0f, -stepVelocity.y);
                var shouldShatter = impactDownwardSpeed >= m_Settings.minShatterImpactSpeed;
                Stop();
                return new ThrowStepResult(
                    nextPos,
                    false,
                    true,
                    shouldShatter,
                    impactDownwardSpeed,
                    stepVelocity,
                    ThrowStopReason.HitFloor);
            }

            // 頭から水平に 1.5 m の外へ出たら割る。離した位置がすでに外なら、そこからさらに 0.2 m 外へ進んだときだけ割る。
            var horizontalDistance = HorizontalDistance(nextPos, headPosition);
            var shatterDistance = Mathf.Max(
                m_Settings.shatterHorizontalDistanceFromHead,
                m_LaunchHorizontalDistance + m_Settings.shatterMinOutwardTravel);
            if (horizontalDistance > shatterDistance)
            {
                Stop();
                return new ThrowStepResult(nextPos, false, false, true, 0f, stepVelocity, ThrowStopReason.LeftShatterRadius);
            }

            // 頭から 8m より遠くには行かせない（最初から 8m 外だった 1 フレーム目の瞬間移動は避ける）。
            var fromHead = nextPos - headPosition;
            if (!skipMaxDistCheck && fromHead.sqrMagnitude >= maxDistSqr)
            {
                var dir = fromHead.sqrMagnitude > 1e-8f ? fromHead.normalized : Vector3.forward;
                nextPos = headPosition + dir * m_Settings.maxDistanceFromHead;
                Stop();
                return new ThrowStepResult(nextPos, false, false, false, 0f, stepVelocity, ThrowStopReason.MaxDistance);
            }

            // 減速停止または最大飛行時間による停止。
            if (stepVelocity.magnitude < m_Settings.stopSpeed)
            {
                Stop();
                return new ThrowStepResult(nextPos, false, false, false, 0f, stepVelocity, ThrowStopReason.SlowedDown);
            }

            if (flightElapsed >= m_Settings.maxFlightDuration)
            {
                Stop();
                return new ThrowStepResult(nextPos, false, false, false, 0f, stepVelocity, ThrowStopReason.Timeout);
            }

            return new ThrowStepResult(nextPos, true, false, false, 0f, stepVelocity, ThrowStopReason.None);
        }

        static float HorizontalDistance(Vector3 a, Vector3 b)
        {
            var dx = a.x - b.x;
            var dz = a.z - b.z;
            return Mathf.Sqrt(dx * dx + dz * dz);
        }

        bool TryComputeLinearRegressionVelocity(int startIndex, int endIndex, out Vector3 result)
        {
            var n = endIndex - startIndex + 1;
            if (n < 2)
            {
                result = Vector3.zero;
                return false;
            }

            var timeSpan = m_Samples[endIndex].time - m_Samples[startIndex].time;
            if (timeSpan < 1e-4f)
            {
                result = Vector3.zero;
                return false;
            }

            var tMean = 0f;
            var pMean = Vector3.zero;
            for (var k = startIndex; k <= endIndex; k++)
            {
                tMean += m_Samples[k].time;
                pMean += m_Samples[k].position;
            }
            tMean /= n;
            pMean /= n;

            var denom = 0f;
            var numer = Vector3.zero;
            for (var k = startIndex; k <= endIndex; k++)
            {
                var dt = m_Samples[k].time - tMean;
                denom += dt * dt;
                numer += (m_Samples[k].position - pMean) * dt;
            }

            if (denom < 1e-8f)
            {
                result = Vector3.zero;
                return false;
            }

            result = numer / denom;
            return true;
        }

        void PruneOldSamples(float currentTime)
        {
            var cutoff = currentTime - m_Settings.velocitySampleWindowSeconds;
            var removeCount = 0;
            while (removeCount < m_Samples.Count && m_Samples[removeCount].time < cutoff)
                removeCount++;

            if (removeCount > 0)
                m_Samples.RemoveRange(0, removeCount);
        }
    }
}
