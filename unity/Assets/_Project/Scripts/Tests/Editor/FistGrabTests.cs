using KomariAR.FistGrab;
using NUnit.Framework;
using UnityEngine;

namespace KomariAR.Tests.Editor
{
    public sealed class FistGrabTests
    {
        // 手の大きさ = 0.09 m（手首 (0,0,0) 〜 中指付け根 (0,0,0.09)）、手のひら中心 = (0,0,0.045)。
        static FistHandSample CreateHandSample(
            float indexRatio,
            float middleRatio,
            float ringRatio,
            float littleRatio)
        {
            const float handSize = 0.09f;
            var wrist = Vector3.zero;
            var middleProximal = new Vector3(0f, 0f, handSize);
            var palm = new Vector3(0f, 0f, handSize * 0.5f);

            return new FistHandSample(
                wrist,
                palm,
                middleProximal,
                palm + Vector3.forward * (indexRatio * handSize),
                palm + Vector3.forward * (middleRatio * handSize),
                palm + Vector3.forward * (ringRatio * handSize),
                palm + Vector3.forward * (littleRatio * handSize));
        }

        [Test]
        public void FistGestureDetector_FistPose_RequiresTwoConsecutiveFramesToEnter()
        {
            var detector = new FistGestureDetector();
            var fist = CreateHandSample(0.55f, 0.50f, 0.52f, 0.58f);

            // 1 フレーム目ではまだ入らない（2 フレーム連続が必要）。
            Assert.That(detector.Evaluate(in fist), Is.False);
            Assert.That(detector.isFist, Is.False);

            // 2 フレーム連続でグーになる。
            Assert.That(detector.Evaluate(in fist), Is.True);
            Assert.That(detector.isFist, Is.True);
        }

        [Test]
        public void FistGestureDetector_OpenHand_IsNeverFist()
        {
            var detector = new FistGestureDetector();
            var open = CreateHandSample(1.35f, 1.48f, 1.40f, 1.22f);

            for (var i = 0; i < 5; i++)
                Assert.That(detector.Evaluate(in open), Is.False);
        }

        [Test]
        public void FistGestureDetector_PinchPose_IsNotFist()
        {
            var detector = new FistGestureDetector();
            // 人差し指は親指と付いて手のひらに近づくが、中指〜小指は開いている。
            var pinch = CreateHandSample(0.70f, 1.42f, 1.38f, 1.20f);

            for (var i = 0; i < 5; i++)
                Assert.That(detector.Evaluate(in pinch), Is.False);
        }

        [Test]
        public void FistGestureDetector_Hysteresis_HoldsUntilExitThreshold()
        {
            var detector = new FistGestureDetector(enterThreshold: 0.85f, exitThreshold: 1.05f, enterConfirmFrames: 2);
            var fist = CreateHandSample(0.60f, 0.60f, 0.60f, 0.60f);
            var mid = CreateHandSample(0.95f, 0.95f, 0.95f, 0.95f);
            var open = CreateHandSample(1.12f, 1.12f, 1.12f, 1.12f);

            // 2 フレームでグーへ入る。
            Assert.That(detector.Evaluate(in fist), Is.False);
            Assert.That(detector.Evaluate(in fist), Is.True);

            // 入り側(0.85)と出側(1.05)の中間(0.95)ではグーを維持する。
            Assert.That(detector.Evaluate(in mid), Is.True);

            // 出側(1.05)を超えるとグー解除。
            Assert.That(detector.Evaluate(in open), Is.False);

            // 再び中間(0.95)に戻しても、入り側(0.85)を下回らない限りグーには戻らない。
            Assert.That(detector.Evaluate(in mid), Is.False);
            Assert.That(detector.Evaluate(in mid), Is.False);
        }

        [Test]
        public void ThrowSolver_EstimateReleaseVelocity_PicksFastestSegmentAndAppliesMultiplier()
        {
            var solver = new ThrowSolver();

            // 0.2 秒より前の古い移動は無視される。
            solver.RecordSample(new Vector3(10f, 0f, 0f), 0.00f);
            solver.RecordSample(new Vector3(5f, 0f, 0f), 0.05f);

            // 直近 0.2 秒（t = 0.30 .. 0.50）の前半で (2, -1, 0) m/s で振り、後半はグー解除前に減速する。
            var peakExpected = new Vector3(2f, -1f, 0f);
            solver.RecordSample(new Vector3(0.00f, 0.00f, 0f), 0.30f);
            solver.RecordSample(peakExpected * 0.04f, 0.34f); // 最速区間: (2, -1, 0) m/s
            solver.RecordSample(peakExpected * 0.08f, 0.38f);
            // 離す直前の減速（0.1 m/s 相当）
            solver.RecordSample(peakExpected * 0.08f + new Vector3(0.006f, 0f, 0f), 0.44f);
            solver.RecordSample(peakExpected * 0.08f + new Vector3(0.010f, 0f, 0f), 0.50f);

            var peak = solver.EstimatePeakVelocity(0.50f);
            Assert.That(Vector3.Distance(peak, peakExpected), Is.LessThan(0.01f));

            // ハンド向け倍率（既定 1.5 倍）が掛かる。
            var release = solver.EstimateReleaseVelocity(0.50f);
            Assert.That(Vector3.Distance(release, peakExpected * 1.5f), Is.LessThan(0.02f));
        }

        [Test]
        public void ThrowSolver_BelowMinSpeed_DoesNotLaunch()
        {
            var solver = new ThrowSolver();
            // 生速度 0.3 m/s (< 0.5 m/s) でゆっくり動かして離す。
            solver.RecordSample(new Vector3(0f, 1.2f, 0f), 0.00f);
            solver.RecordSample(new Vector3(0.03f, 1.2f, 0f), 0.10f);

            var launched = solver.TryLaunch(0.10f);
            Assert.That(launched, Is.False);
            Assert.That(solver.isFlying, Is.False);
        }

        [Test]
        public void ThrowSolver_DeceleratesUnderDragAndStops()
        {
            var settings = ThrowSettings.CreateDefault();
            // 重力 0 で純粋な空気抵抗（0.5/s）による 0.05 m/s 未満の減速停止を検証する。
            settings.gravity = 0f;
            settings.maxFlightDuration = 10f;
            settings.maxDistanceFromHead = 100f;
            var solver = new ThrowSolver(settings);

            solver.RecordSample(Vector3.zero, 0.00f);
            solver.RecordSample(new Vector3(0f, 0f, 0.08f), 0.10f); // 生 0.8 m/s × 1.5 = 1.2 m/s
            Assert.That(solver.TryLaunch(0.10f), Is.True);

            var pos = new Vector3(0f, 1.5f, 0f);
            var elapsed = 0f;
            var lastReason = ThrowStopReason.None;
            const float dt = 0.05f;
            while (solver.isFlying && elapsed < 10f)
            {
                var step = solver.Step(pos, Vector3.zero, floorY: -10f, bottomExtent: 0.2f, deltaTime: dt);
                pos = step.nextPosition;
                elapsed += dt;
                lastReason = step.stopReason;
                Assert.That(step.hitFloor, Is.False);
            }

            Assert.That(solver.isFlying, Is.False);
            Assert.That(lastReason, Is.EqualTo(ThrowStopReason.SlowedDown));
            Assert.That(pos.z, Is.GreaterThan(1.5f));
        }

        [Test]
        public void ThrowSolver_StopsAfterThreeSeconds()
        {
            var settings = ThrowSettings.CreateDefault();
            // 距離上限で先に止まらないよう広く取り、3 秒経過での停止を検証する。
            settings.maxDistanceFromHead = 100f;
            var solver = new ThrowSolver(settings);

            solver.RecordSample(Vector3.zero, 0.00f);
            solver.RecordSample(new Vector3(0f, 0f, 0.10f), 0.10f); // 生 1.0 m/s × 1.5 = 1.5 m/s
            Assert.That(solver.TryLaunch(0.10f), Is.True);

            var pos = new Vector3(0f, 50f, 0f);
            var head = new Vector3(0f, 50f, 0f);
            var elapsed = 0f;
            var lastReason = ThrowStopReason.None;
            const float dt = 0.05f;
            while (solver.isFlying && elapsed < 5f)
            {
                var step = solver.Step(pos, head, floorY: -100f, bottomExtent: 0.2f, deltaTime: dt);
                pos = step.nextPosition;
                elapsed += dt;
                lastReason = step.stopReason;
            }

            Assert.That(solver.isFlying, Is.False);
            Assert.That(lastReason, Is.EqualTo(ThrowStopReason.Timeout));
            Assert.That(elapsed, Is.InRange(2.95f, 3.06f));
        }

        [Test]
        public void ThrowSolver_ReachesFloor_ReportsHitAndClampsOnFloor()
        {
            var solver = new ThrowSolver();
            // 床方向（下向き 1.0 m/s → 1.5 倍で 1.5 m/s）へ投げる。
            solver.RecordSample(new Vector3(0f, 1.0f, 0f), 0.00f);
            solver.RecordSample(new Vector3(0f, 0.9f, 0f), 0.10f);
            Assert.That(solver.TryLaunch(0.10f), Is.True);

            var pos = new Vector3(0f, 0.9f, 0f);
            var head = new Vector3(0f, 1.3f, 0f);
            const float floorY = 0f;
            const float bottomExtent = 0.2f;
            var hitFloor = false;
            var lastReason = ThrowStopReason.None;

            for (var i = 0; i < 200 && solver.isFlying; i++)
            {
                var step = solver.Step(pos, head, floorY, bottomExtent, deltaTime: 0.02f);
                pos = step.nextPosition;
                lastReason = step.stopReason;
                if (step.hitFloor)
                {
                    hitFloor = true;
                    break;
                }
            }

            Assert.That(hitFloor, Is.True);
            Assert.That(lastReason, Is.EqualTo(ThrowStopReason.HitFloor));
            Assert.That(solver.isFlying, Is.False);
            Assert.That(pos.y, Is.EqualTo(floorY + bottomExtent).Within(1e-4f));
        }
    }
}
