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
        public float throwSpeedMultiplier;
        public float minThrowSpeed;
        public float maxThrowSpeed;
        public float airDragPerSecond;
        public float gravity;
        public float stopSpeed;
        public float maxFlightDuration;
        public float maxDistanceFromHead;

        public static ThrowSettings CreateDefault() => new ThrowSettings
        {
            // グーが開いたと判定されるまでに手が減速するため、直近 0.2 秒の中から最速区間を拾う。
            velocitySampleWindowSeconds = 0.2f,
            // 1 フレーム分のトラッキング揺れで極端な速度が出ないよう、約 2 フレーム分（0.03 秒）以上の区間で速度を求める。
            minVelocitySegmentSeconds = 0.03f,
            // ハンドトラッキングの平滑化とリリース遅延による速度目減りを補う倍率。
            throwSpeedMultiplier = 1.5f,
            // 0.5 m/s 未満は「ゆっくり置く」操作とみなしてその場に止め、軽い振りでも投げられるようにする。
            minThrowSpeed = 0.5f,
            // トラッキング飛びによる異常な初速を防ぐ上限。
            maxThrowSpeed = 12f,
            // 空気抵抗（毎秒 速度 × 0.5 程度の減速）。1.5/s だとすぐ失速するため、自然に飛ぶ 0.5/s に抑える。
            airDragPerSecond = 0.5f,
            // 重力（6 m/s²）。2 m/s² だと床へ落ち切る前に止まりやすいため、床に向けて投げたときに確実に届く強さにする。
            gravity = 6f,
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
    }

    /// <summary>
    /// ThrowSolver.Step の 1 ステップ分の結果。
    /// </summary>
    public readonly struct ThrowStepResult
    {
        public readonly Vector3 nextPosition;
        public readonly bool stillFlying;
        public readonly bool hitFloor;
        public readonly Vector3 velocityAtStep;
        public readonly ThrowStopReason stopReason;

        public ThrowStepResult(
            Vector3 nextPosition,
            bool stillFlying,
            bool hitFloor,
            Vector3 velocityAtStep,
            ThrowStopReason stopReason)
        {
            this.nextPosition = nextPosition;
            this.stillFlying = stillFlying;
            this.hitFloor = hitFloor;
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

        public bool isFlying { get; private set; }
        public Vector3 velocity { get; private set; }
        public float flightElapsed { get; private set; }
        public Vector3 lastEstimatedPeakVelocity { get; private set; }
        public Vector3 lastLaunchVelocity { get; private set; }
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
            settings.throwSpeedMultiplier = Mathf.Max(0.1f, settings.throwSpeedMultiplier);
            settings.minThrowSpeed = Mathf.Max(0f, settings.minThrowSpeed);
            settings.maxThrowSpeed = Mathf.Max(settings.minThrowSpeed, settings.maxThrowSpeed);
            settings.airDragPerSecond = Mathf.Max(0f, settings.airDragPerSecond);
            settings.gravity = Mathf.Max(0f, settings.gravity);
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

        /// <summary>飛行を止める。</summary>
        public void Stop()
        {
            isFlying = false;
            velocity = Vector3.zero;
            flightElapsed = 0f;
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
        /// 直近 velocitySampleWindowSeconds 間の履歴から、もっとも速かった区間の生速度ベクトルを求める。
        /// グーを解く直前の減速に影響されず、振りのピーク速度と向きを取り出す。
        /// </summary>
        public Vector3 EstimatePeakVelocity(float currentTime)
        {
            PruneOldSamples(currentTime);
            var count = m_Samples.Count;
            if (count < 2)
                return Vector3.zero;

            var minSegment = m_Settings.minVelocitySegmentSeconds;
            var bestVelocity = Vector3.zero;
            var bestSqrSpeed = -1f;

            // 各サンプルから minSegment 以上離れた最初のサンプルとの区間速度を比較し、最速区間を選ぶ。
            for (var i = 0; i < count - 1; i++)
            {
                var start = m_Samples[i];
                for (var j = i + 1; j < count; j++)
                {
                    var dt = m_Samples[j].time - start.time;
                    if (dt < minSegment)
                        continue;

                    var candidate = (m_Samples[j].position - start.position) / dt;
                    var sqrSpeed = candidate.sqrMagnitude;
                    if (sqrSpeed > bestSqrSpeed)
                    {
                        bestSqrSpeed = sqrSpeed;
                        bestVelocity = candidate;
                    }
                    break;
                }
            }

            // 履歴全体が minSegment より短い場合は、先頭〜末尾の区間速度を使う。
            if (bestSqrSpeed < 0f)
            {
                var totalDt = m_Samples[count - 1].time - m_Samples[0].time;
                if (totalDt < 1e-4f)
                    return Vector3.zero;
                bestVelocity = (m_Samples[count - 1].position - m_Samples[0].position) / totalDt;
            }

            return bestVelocity;
        }

        /// <summary>
        /// 最速区間の生速度にハンドトラッキング向け倍率（throwSpeedMultiplier）を掛けた初速を返す。
        /// </summary>
        public Vector3 EstimateReleaseVelocity(float currentTime)
        {
            return EstimatePeakVelocity(currentTime) * m_Settings.throwSpeedMultiplier;
        }

        /// <summary>
        /// 離した瞬間に呼び出す。最速区間の生速度がしきい値以上なら倍率を掛けて飛行開始（true）、
        /// 未満なら止めて false を返す。
        /// </summary>
        public bool TryLaunch(float releaseTime)
        {
            var peakVelocity = EstimatePeakVelocity(releaseTime);
            m_Samples.Clear();

            lastEstimatedPeakVelocity = peakVelocity;
            var rawSpeed = peakVelocity.magnitude;
            if (rawSpeed < m_Settings.minThrowSpeed)
            {
                lastLaunchVelocity = Vector3.zero;
                Stop();
                return false;
            }

            var launchVelocity = peakVelocity * m_Settings.throwSpeedMultiplier;
            var launchSpeed = launchVelocity.magnitude;
            if (launchSpeed > m_Settings.maxThrowSpeed)
                launchVelocity *= m_Settings.maxThrowSpeed / launchSpeed;

            lastLaunchVelocity = launchVelocity;
            velocity = launchVelocity;
            flightElapsed = 0f;
            isFlying = true;
            return true;
        }

        /// <summary>
        /// 飛行中の位置を deltaTime 分だけ進める。
        /// 窓の下端（nextPosition.y - bottomExtent）が floorY 以下になったら hitFloor = true で停止する。
        /// </summary>
        public ThrowStepResult Step(
            Vector3 currentPosition,
            Vector3 headPosition,
            float floorY,
            float bottomExtent,
            float deltaTime)
        {
            if (!isFlying || deltaTime <= 0f)
                return new ThrowStepResult(currentPosition, isFlying, false, velocity, ThrowStopReason.None);

            flightElapsed += deltaTime;

            // 指数減衰を使うことでフレーム落ち（大きな deltaTime）でも速度が反転しない。
            var dragFactor = Mathf.Exp(-m_Settings.airDragPerSecond * deltaTime);
            var stepVelocity = velocity * dragFactor;
            stepVelocity.y -= m_Settings.gravity * deltaTime;
            velocity = stepVelocity;

            var nextPos = currentPosition + stepVelocity * deltaTime;
            var clampedExtent = Mathf.Max(0f, bottomExtent);

            // 床到達判定: 下降・水平移動中に窓の下端が床の高さへ届いたら衝突扱いとし、床面で止める。
            // 床近くから上向きに投げ上げた直後の誤衝突は避ける。
            if (stepVelocity.y <= 0f && nextPos.y - clampedExtent <= floorY)
            {
                nextPos.y = floorY + clampedExtent;
                Stop();
                return new ThrowStepResult(nextPos, false, true, stepVelocity, ThrowStopReason.HitFloor);
            }

            // 頭から 8m より遠くには行かせない。
            var fromHead = nextPos - headPosition;
            var maxDistSqr = m_Settings.maxDistanceFromHead * m_Settings.maxDistanceFromHead;
            if (fromHead.sqrMagnitude >= maxDistSqr)
            {
                var dir = fromHead.sqrMagnitude > 1e-8f ? fromHead.normalized : Vector3.forward;
                nextPos = headPosition + dir * m_Settings.maxDistanceFromHead;
                Stop();
                return new ThrowStepResult(nextPos, false, false, stepVelocity, ThrowStopReason.MaxDistance);
            }

            // 減速停止または最大飛行時間による停止。
            if (stepVelocity.magnitude < m_Settings.stopSpeed)
            {
                Stop();
                return new ThrowStepResult(nextPos, false, false, stepVelocity, ThrowStopReason.SlowedDown);
            }

            if (flightElapsed >= m_Settings.maxFlightDuration)
            {
                Stop();
                return new ThrowStepResult(nextPos, false, false, stepVelocity, ThrowStopReason.Timeout);
            }

            return new ThrowStepResult(nextPos, true, false, stepVelocity, ThrowStopReason.None);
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
