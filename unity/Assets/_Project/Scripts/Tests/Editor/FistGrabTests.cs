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

        static void RecordConstantVelocity(ThrowSolver solver, Vector3 startPos, Vector3 velocity, float startTime, int sampleCount, float dt)
        {
            for (var i = 0; i < sampleCount; i++)
            {
                var elapsed = i * dt;
                solver.RecordSample(startPos + velocity * elapsed, startTime + elapsed);
            }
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
        public void ThrowSolver_EstimateReleaseVelocity_UsesSmoothedPeakWindowAndAppliesMultiplier()
        {
            var solver = new ThrowSolver();

            // 0.2 秒より前の古い移動は無視される。
            solver.RecordSample(new Vector3(10f, 0f, 0f), 0.00f);
            solver.RecordSample(new Vector3(5f, 0f, 0f), 0.05f);

            // 直近 0.2 秒（t = 0.30 .. 0.46）の前半 4 サンプル（45 ms）で (2, -1, 0) m/s で振り、後半は減速する。
            var peakExpected = new Vector3(2f, -1f, 0f);
            RecordConstantVelocity(solver, Vector3.zero, peakExpected, startTime: 0.30f, sampleCount: 4, dt: 0.015f);
            var endOfSwing = peakExpected * 0.045f;
            solver.RecordSample(endOfSwing + new Vector3(0.004f, 0f, 0f), 0.39f);
            solver.RecordSample(endOfSwing + new Vector3(0.006f, 0f, 0f), 0.43f);
            solver.RecordSample(endOfSwing + new Vector3(0.007f, 0f, 0f), 0.46f);

            var peak = solver.EstimatePeakVelocity(0.46f);
            Assert.That(Vector3.Distance(peak, peakExpected), Is.LessThan(0.02f));

            // 手のアタッチ姿勢向け倍率（既定 1.2 倍）が掛かる。
            var release = solver.EstimateReleaseVelocity(0.46f);
            Assert.That(Vector3.Distance(release, peakExpected * 1.2f), Is.LessThan(0.03f));
        }

        [Test]
        public void ThrowSolver_SingleFrameJitter_DoesNotLaunch()
        {
            var solver = new ThrowSolver();
            // 静止した手に 1 フレームだけ 10 mm の揺れが乗っても、約 40 ms の平均速度は 1.0 m/s 未満に収まる。
            solver.RecordSample(Vector3.zero, 0.000f);
            solver.RecordSample(Vector3.zero, 0.015f);
            solver.RecordSample(new Vector3(0.010f, 0f, 0f), 0.030f);
            solver.RecordSample(Vector3.zero, 0.045f);
            solver.RecordSample(Vector3.zero, 0.060f);

            Assert.That(solver.TryLaunch(0.060f), Is.False);
            Assert.That(solver.isFlying, Is.False);
        }

        [Test]
        public void ThrowSolver_BelowOneMeterPerSecond_DoesNotLaunch()
        {
            var solver = new ThrowSolver();
            // 既定の最小速さ 1.0 m/s 未満（0.85 m/s）で離した場合は投げない。
            RecordConstantVelocity(solver, new Vector3(0f, 1.2f, 0f), new Vector3(0.85f, 0f, 0f), startTime: 0.00f, sampleCount: 5, dt: 0.015f);

            var launched = solver.TryLaunch(0.06f);
            Assert.That(launched, Is.False);
            Assert.That(solver.isFlying, Is.False);
        }

        [Test]
        public void ThrowSolver_FastMoveThenStopFor120MsBeforeRelease_DoesNotLaunch()
        {
            var solver = new ThrowSolver();
            // 1.2 m/s で動かした後、120 ms 静止してから離した場合は投げない。
            var moveVelocity = new Vector3(0f, 0f, 1.2f);
            RecordConstantVelocity(solver, new Vector3(0f, 1.2f, 0f), moveVelocity, startTime: 0.00f, sampleCount: 5, dt: 0.015f);
            var stoppedPos = new Vector3(0f, 1.2f, 0f) + moveVelocity * 0.06f;
            for (var i = 1; i <= 8; i++)
                solver.RecordSample(stoppedPos, 0.06f + i * 0.015f); // 0.075 .. 0.180 (120 ms 停止)

            var launched = solver.TryLaunch(0.18f);
            Assert.That(launched, Is.False);
            Assert.That(solver.isFlying, Is.False);
        }

        [Test]
        public void ThrowSolver_FirstStepAlreadyBelowFloorOrOutsideMaxDistance_SkipsInitialStop()
        {
            // 1. 投げた最初のフレームで既に床より下にいるときは、そのフレームの床衝突判定を飛ばす。
            var belowFloorSolver = new ThrowSolver();
            var downDir = new Vector3(0f, -Mathf.Sin(45f * Mathf.Deg2Rad), Mathf.Cos(45f * Mathf.Deg2Rad));
            RecordConstantVelocity(belowFloorSolver, Vector3.zero, downDir * 2.0f, startTime: 0.00f, sampleCount: 5, dt: 0.015f);
            Assert.That(belowFloorSolver.TryLaunch(0.06f), Is.True);

            var firstBelow = belowFloorSolver.Step(
                currentPosition: new Vector3(0f, 0.1f, 0f),
                headPosition: new Vector3(0f, 1.5f, 0f),
                floorY: 0f,
                bottomExtent: 0.2f,
                deltaTime: 0.02f);
            Assert.That(firstBelow.hitFloor, Is.False);
            Assert.That(firstBelow.shouldShatter, Is.False);
            Assert.That(firstBelow.stillFlying, Is.True);

            // 2. 投げた最初のフレームで既に頭から 8 m の外にいるときは、そのフレームの距離制限を飛ばす。
            var farSolver = new ThrowSolver();
            RecordConstantVelocity(farSolver, Vector3.zero, new Vector3(0f, 0f, 1.5f), startTime: 0.00f, sampleCount: 5, dt: 0.015f);
            Assert.That(farSolver.TryLaunch(0.06f), Is.True);

            var firstFar = farSolver.Step(
                currentPosition: new Vector3(0f, 1.2f, 9.0f),
                headPosition: new Vector3(0f, 1.2f, 0f),
                floorY: 0f,
                bottomExtent: 0.2f,
                deltaTime: 0.02f);
            Assert.That(firstFar.stopReason, Is.EqualTo(ThrowStopReason.None));
            Assert.That(firstFar.stillFlying, Is.True);
            Assert.That(firstFar.nextPosition.z, Is.GreaterThan(9.0f));
        }

        [Test]
        public void ThrowSolver_HorizontalThrow_WithDefaultSettings_DoesNotFall()
        {
            // 重力の既定値（6 m/s²、下向き角度しきい値 20°）のまま水平に 1.5 m/s で投げる。
            // 落ちないことだけを確かめるため、1.5 m の外で割れる判定は遠くへ外す。
            var settings = ThrowSettings.CreateDefault();
            settings.shatterHorizontalDistanceFromHead = 100f;
            var solver = new ThrowSolver(settings);
            RecordConstantVelocity(solver, new Vector3(0f, 1.2f, 0f), new Vector3(0f, 0f, 1.5f), startTime: 0.00f, sampleCount: 5, dt: 0.015f);

            Assert.That(solver.TryLaunch(0.06f), Is.True);
            Assert.That(solver.isGravityActive, Is.False);

            var pos = new Vector3(0f, 1.2f, 0f);
            var head = new Vector3(0f, 1.5f, 0f);
            var elapsed = 0f;
            const float dt = 0.05f;
            while (solver.isFlying && elapsed < 5f)
            {
                var step = solver.Step(pos, head, floorY: 0f, bottomExtent: 0.2f, deltaTime: dt);
                pos = step.nextPosition;
                elapsed += dt;
                Assert.That(step.hitFloor, Is.False);
                Assert.That(pos.y, Is.EqualTo(1.2f).Within(1e-4f));
            }

            Assert.That(solver.isFlying, Is.False);
            Assert.That(pos.z, Is.GreaterThan(1.0f));
        }

        [Test]
        public void ThrowSolver_DownwardThrow_StrongAndWeakImpactBothShatter()
        {
            // 1. 強く下向き（60° 下、2.0 m/s）に投げた場合: 重力が掛かり、1.5 m/s 以上で床に当たって割れる。
            var strongSolver = new ThrowSolver();
            var strongDir = new Vector3(0f, -Mathf.Sin(60f * Mathf.Deg2Rad), Mathf.Cos(60f * Mathf.Deg2Rad));
            RecordConstantVelocity(strongSolver, new Vector3(0f, 1.2f, 0f), strongDir * 2.0f, startTime: 0.00f, sampleCount: 5, dt: 0.015f);

            Assert.That(strongSolver.TryLaunch(0.06f), Is.True);
            Assert.That(strongSolver.isGravityActive, Is.True);

            var pos = new Vector3(0f, 1.1f, 0f);
            var head = new Vector3(0f, 1.5f, 0f);
            const float floorY = 0f;
            const float bottomExtent = 0.2f;
            ThrowStepResult strongHit = default;

            for (var i = 0; i < 200 && strongSolver.isFlying; i++)
            {
                strongHit = strongSolver.Step(pos, head, floorY, bottomExtent, deltaTime: 0.02f);
                pos = strongHit.nextPosition;
                if (strongHit.hitFloor)
                    break;
            }

            Assert.That(strongHit.hitFloor, Is.True);
            Assert.That(strongHit.shouldShatter, Is.True);
            Assert.That(strongHit.impactDownwardSpeed, Is.GreaterThanOrEqualTo(1.5f));
            Assert.That(pos.y, Is.EqualTo(floorY + bottomExtent).Within(1e-4f));

            // 2. 弱く下向き（25° 下、1.05 m/s）に床のすぐ上から当てた場合: 投げた窓は床に当たれば速さを問わず割れる。
            var weakSolver = new ThrowSolver();
            var weakDir = new Vector3(0f, -Mathf.Sin(25f * Mathf.Deg2Rad), Mathf.Cos(25f * Mathf.Deg2Rad));
            RecordConstantVelocity(weakSolver, new Vector3(0f, 0.22f, 0f), weakDir * 1.05f, startTime: 0.00f, sampleCount: 5, dt: 0.015f);

            Assert.That(weakSolver.TryLaunch(0.06f), Is.True);
            Assert.That(weakSolver.isGravityActive, Is.True);

            var weakPos = new Vector3(0f, floorY + bottomExtent + 0.02f, 0f);
            ThrowStepResult weakHit = default;

            for (var i = 0; i < 200 && weakSolver.isFlying; i++)
            {
                weakHit = weakSolver.Step(weakPos, head, floorY, bottomExtent, deltaTime: 0.02f);
                weakPos = weakHit.nextPosition;
                if (weakHit.hitFloor)
                    break;
            }

            Assert.That(weakHit.hitFloor, Is.True);
            Assert.That(weakHit.shouldShatter, Is.True);
            Assert.That(weakHit.impactDownwardSpeed, Is.LessThan(1.5f));
            Assert.That(weakSolver.isFlying, Is.False);
            Assert.That(weakPos.y, Is.EqualTo(floorY + bottomExtent).Within(1e-4f));
        }

        [Test]
        public void ThrowSolver_CanceledRelease_DoesNotLaunch()
        {
            var solver = new ThrowSolver();
            // 速い振り（3.0 m/s）の履歴があっても、選択キャンセル時は投げずに履歴を破棄して止める。
            RecordConstantVelocity(solver, new Vector3(0f, 1.2f, 0f), new Vector3(0f, -2.5f, 1.7f), startTime: 0.00f, sampleCount: 5, dt: 0.015f);

            solver.CancelRelease();

            Assert.That(solver.isFlying, Is.False);
            Assert.That(solver.velocity, Is.EqualTo(Vector3.zero));
            Assert.That(solver.TryLaunch(0.06f), Is.False);
        }

        [Test]
        public void ThrowSolver_StopsAfterThreeSeconds()
        {
            var settings = ThrowSettings.CreateDefault();
            settings.maxDistanceFromHead = 100f;
            settings.shatterHorizontalDistanceFromHead = 100f;
            var solver = new ThrowSolver(settings);

            RecordConstantVelocity(solver, Vector3.zero, new Vector3(0f, 0f, 2.0f), startTime: 0.00f, sampleCount: 5, dt: 0.015f);
            Assert.That(solver.TryLaunch(0.06f), Is.True);

            var pos = new Vector3(0f, 20f, 0f);
            var head = new Vector3(0f, 20f, 0f);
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
    }
}
