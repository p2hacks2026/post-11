using System;
using System.Collections.Generic;
using System.Numerics;
using NUnit.Framework;

namespace KomariAR.Tests.Editor
{
    public sealed class CheekRestDetectorTests
    {
        // 実機と同じく 1 秒に 10 回判定する。
        private const double Dt = 0.1;
        private const double Tolerance = 0.01;

        // 頭から見た手のひらの位置（右・上・前、メートル）。
        private static readonly Vector3 LeftCheek = new Vector3(-0.08f, -0.07f, 0.01f);
        private static readonly Vector3 RightCheek = new Vector3(0.08f, -0.07f, 0.01f);
        private static readonly Vector3 UnderChin = new Vector3(0f, -0.14f, 0.05f);
        private static readonly Vector3 OnDesk = new Vector3(-0.15f, -0.50f, 0.30f);

        private CheekRestDetector _detector;
        private HeadPose _head;
        private int _frame;
        private List<(double Time, CheekRestHand Hand)> _fires;

        private double Now => _frame * Dt;
        private double NextTime => (_frame + 1) * Dt;

        [SetUp]
        public void SetUp()
        {
            _detector = new CheekRestDetector();
            _head = new HeadPose(new Vector3(0f, 1.2f, 0f), Quaternion.Identity);
            _frame = 0;
            _fires = new List<(double Time, CheekRestHand Hand)>();
        }

        [Test]
        public void CheekRestFiresAboutFourSecondsAfterPoseStarts()
        {
            double start = NextTime;
            Run(3.9, Hand(LeftCheek));
            Assert.That(_fires, Is.Empty);
            Assert.That(_detector.Left.Zone, Is.EqualTo(CheekRestZoneKind.Cheek));
            Assert.That(_detector.Left.IsStill, Is.True);
            Assert.That(_detector.Left.HoldSeconds, Is.EqualTo(2.8f).Within(Tolerance));

            Run(0.5, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
            Assert.That(_fires[0].Hand, Is.EqualTo(CheekRestHand.Left));
            Assert.That(_fires[0].Time - start, Is.EqualTo(4.0).Within(Tolerance));
            Assert.That(_detector.Left.Latched, Is.True);
        }

        [Test]
        public void RightCheekFiresAsRight()
        {
            Run(4.5, default, Hand(RightCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
            Assert.That(_fires[0].Hand, Is.EqualTo(CheekRestHand.Right));
        }

        [Test]
        public void ChinSupportFires()
        {
            Run(4.5, Hand(UnderChin));
            Assert.That(_fires.Count, Is.EqualTo(1));
            Assert.That(_detector.Left.Zone, Is.EqualTo(CheekRestZoneKind.Chin));
        }

        [Test]
        public void BothHandsUnderChinFireOnce()
        {
            Run(10, Hand(new Vector3(-0.03f, -0.14f, 0.05f)), Hand(new Vector3(0.03f, -0.14f, 0.05f)));
            Assert.That(_fires.Count, Is.EqualTo(1));
            Assert.That(_detector.Left.Latched, Is.True);
            Assert.That(_detector.Right.Latched, Is.True);
        }

        [TestCase(0f, -0.06f, 0.08f, TestName = "MouthFront")]
        [TestCase(-0.08f, 0.01f, 0.02f, TestName = "AboveEyes")]
        [TestCase(-0.14f, -0.07f, 0.01f, TestName = "TooFarToTheSide")]
        [TestCase(-0.08f, -0.07f, -0.08f, TestName = "BehindCheek")]
        [TestCase(-0.08f, -0.15f, 0.01f, TestName = "BelowCheek")]
        [TestCase(0f, -0.23f, 0.05f, TestName = "BelowChin")]
        [TestCase(0f, -0.14f, 0.15f, TestName = "FarInFrontOfChin")]
        public void DoesNotFireOutsideZones(float x, float y, float z)
        {
            Run(10, Hand(new Vector3(x, y, z)));
            Assert.That(_fires, Is.Empty);
            Assert.That(_detector.Left.Zone, Is.EqualTo(CheekRestZoneKind.None));
        }

        [Test]
        public void DoesNotFireWhenWristIsAbovePalm()
        {
            Run(10, Hand(LeftCheek, wristDrop: -0.03f));
            Assert.That(_fires, Is.Empty);
            Assert.That(_detector.Left.Zone, Is.EqualTo(CheekRestZoneKind.Cheek));
            Assert.That(_detector.Left.WristBelowPalm, Is.False);
        }

        [Test]
        public void SmallJitterStillFires()
        {
            double start = NextTime;
            for (int i = 0; i < 45; i++)
            {
                var offset = new Vector3(0.005f, 0.005f, 0.005f) * (i % 2 == 0 ? 1f : -1f);
                Step(Hand(LeftCheek + offset), default);
            }
            Assert.That(_fires.Count, Is.EqualTo(1));
            Assert.That(_fires[0].Time - start, Is.EqualTo(4.0).Within(Tolerance));
        }

        [Test]
        public void MovingHandDoesNotFire()
        {
            // 頬の範囲の中で、半径 3cm の円を 1 秒で回る。
            for (int i = 0; i < 100; i++)
            {
                double angle = 2 * Math.PI * i * Dt;
                var offset = new Vector3((float)Math.Cos(angle), (float)Math.Sin(angle), 0f) * 0.03f;
                Step(Hand(LeftCheek + offset), default);
            }
            Assert.That(_fires, Is.Empty);
            Assert.That(_detector.Left.Zone, Is.EqualTo(CheekRestZoneKind.Cheek));
            Assert.That(_detector.Left.IsStill, Is.False);
        }

        [Test]
        public void MovingHeadDoesNotFire()
        {
            // 頭が半径 3cm の円を描き、手は頭についていく（頭から見た手は止まっている）。
            var center = _head.Position;
            for (int i = 0; i < 100; i++)
            {
                double angle = 2 * Math.PI * i * Dt;
                _head = new HeadPose(center + new Vector3((float)Math.Cos(angle), 0f, (float)Math.Sin(angle)) * 0.03f, Quaternion.Identity);
                Step(Hand(LeftCheek), default);
            }
            Assert.That(_fires, Is.Empty);
            Assert.That(_detector.Left.HandSpread, Is.LessThan(0.005f));
            Assert.That(_detector.Left.HeadSpread, Is.GreaterThan(0.02f));
        }

        [Test]
        public void MovingTheHandRestartsHold()
        {
            Run(3, Hand(LeftCheek));
            double movedAt = NextTime;
            Run(6, Hand(LeftCheek + new Vector3(0f, 0f, 0.05f)));

            Assert.That(_fires.Count, Is.EqualTo(1));
            Assert.That(_fires[0].Time - movedAt, Is.InRange(3.0, 4.0 + Tolerance));
        }

        [Test]
        public void ShortLossPausesHoldWithoutCountingIt()
        {
            double start = NextTime;
            Run(2, Hand(LeftCheek));
            Run(0.3, default);
            Assert.That(_detector.Left.HoldSeconds, Is.EqualTo(0.9f).Within(Tolerance));

            Run(3, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
            // 2.0 秒から 2.4 秒まで数えないので、4.0 秒より 0.4 秒遅れる。
            Assert.That(_fires[0].Time - start, Is.EqualTo(4.4).Within(Tolerance));
        }

        [Test]
        public void LostTimeBetweenSamplesIsNotCounted()
        {
            Run(2, Hand(LeftCheek));
            Assert.That(_detector.Left.HoldSeconds, Is.EqualTo(0.9f).Within(Tolerance));

            // 判定のあいだに 0.03 秒だけ消えていたら、その 0.03 秒だけ引く。やり直しにはならない。
            Step(Lost(Hand(LeftCheek), 0.03f), default);
            Assert.That(_detector.Left.HoldSeconds, Is.EqualTo(0.97f).Within(0.001));
        }

        [Test]
        public void ShortLossOnEveryTickStillFires()
        {
            double start = NextTime;
            // 毎回 1 フレーム（約 0.014 秒）ずつ消えても、その分遅れるだけで反応する。
            for (int i = 0; i < 60; i++)
                Step(Lost(Hand(LeftCheek), 0.014f), default);
            Assert.That(_fires.Count, Is.EqualTo(1));
            // 止まってから（1.0 秒後）、1 回に 0.086 秒ずつ足すので 35 回（3.5 秒）かかる。
            Assert.That(_fires[0].Time - start, Is.EqualTo(4.5).Within(Tolerance));
        }

        [Test]
        public void LostTimeLongerThanIntervalDoesNotReduceHold()
        {
            Run(2, Hand(LeftCheek));
            Step(Lost(Hand(LeftCheek), 0.5f), default);
            Assert.That(_detector.Left.HoldSeconds, Is.EqualTo(0.9f).Within(0.001));
        }

        [Test]
        public void WholeIntervalsLostSlowDownHold()
        {
            double start = NextTime;
            for (int i = 0; i < 100; i++)
            {
                var hand = Hand(LeftCheek);
                Step(i % 2 == 1 ? Lost(hand, (float)Dt) : hand, default);
            }
            Assert.That(_fires.Count, Is.EqualTo(1));
            // 止まってから（1.0 秒後）、半分の間隔しか数えないので、3 秒ではなく 6 秒かかる。
            Assert.That(_fires[0].Time - start, Is.EqualTo(7.0).Within(Tolerance));
        }

        [Test]
        public void LongLossRestarts()
        {
            Run(2, Hand(LeftCheek));
            Run(0.8, default);
            Assert.That(_detector.Left.HoldSeconds, Is.EqualTo(0f));

            double back = NextTime;
            Run(5, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
            Assert.That(_fires[0].Time - back, Is.EqualTo(4.0).Within(Tolerance));
        }

        [Test]
        public void LeavingTheZoneRestarts()
        {
            Run(3, Hand(LeftCheek));
            Run(0.1, Hand(OnDesk));
            Assert.That(_detector.Left.HoldSeconds, Is.EqualTo(0f));

            double back = NextTime;
            Run(5, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
            Assert.That(_fires[0].Time - back, Is.EqualTo(4.0).Within(Tolerance));
        }

        [Test]
        public void DoesNotFireAgainWhileHandStaysOnFace()
        {
            Run(20, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
        }

        [Test]
        public void FiresAgainAfterHandIsSeenAwayFromFace()
        {
            Run(4.5, Hand(LeftCheek));
            Run(0.6, Hand(OnDesk));
            Assert.That(_detector.Left.Latched, Is.False);

            double back = NextTime;
            Run(5, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(2));
            Assert.That(_fires[1].Time - back, Is.EqualTo(4.0).Within(Tolerance));
        }

        [Test]
        public void BriefDepartureKeepsLatch()
        {
            Run(4.5, Hand(LeftCheek));
            Run(0.3, Hand(OnDesk));
            Assert.That(_detector.Left.Latched, Is.True);

            Run(10, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
        }

        [Test]
        public void TrackingLossDoesNotReleaseLatch()
        {
            Run(4.5, Hand(LeftCheek));
            Run(5, default);
            Run(10, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
        }

        [Test]
        public void UsesHeadYaw()
        {
            // 頭は 90 度右（ワールドの +X）を向いている。
            _head = new HeadPose(_head.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2f));
            Run(4.5, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));

            // 頭の向きを無視すると左の頬に当たる位置は、頭が右を向いているので実際には顔の後ろ側で、範囲の外。
            _detector.Reset();
            _fires.Clear();
            Run(10, WorldHand(LeftCheek));
            Assert.That(_fires, Is.Empty);
            var p = _detector.Left.PalmFromHead;
            Assert.That(p.X, Is.EqualTo(-0.01f).Within(1e-4f));
            Assert.That(p.Z, Is.EqualTo(-0.08f).Within(1e-4f));
        }

        [Test]
        public void WorksWhileLookingDown()
        {
            _head = new HeadPose(_head.Position, Quaternion.CreateFromAxisAngle(Vector3.UnitX, MathF.PI / 6f));
            Run(4.5, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
        }

        [Test]
        public void SpreadIsUnknownUntilWindowIsFilled()
        {
            Run(0.5, Hand(LeftCheek));
            Assert.That(float.IsNaN(_detector.Left.HandSpread), Is.True);
            Assert.That(_detector.Left.IsStill, Is.False);

            Run(0.6, Hand(LeftCheek));
            Assert.That(_detector.Left.HandSpread, Is.EqualTo(0f).Within(1e-4f));
        }

        [Test]
        public void SettingsChangesApplyImmediately()
        {
            _detector.Settings.holdSeconds = 1f;
            double start = NextTime;
            Run(3, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
            Assert.That(_fires[0].Time - start, Is.EqualTo(2.0).Within(Tolerance));
        }

        [Test]
        public void ResetAllowsFiringAgain()
        {
            Run(4.5, Hand(LeftCheek));
            _detector.Reset();
            Assert.That(_detector.Left.Latched, Is.False);

            Run(4.5, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(2));
        }

        [Test]
        public void DefaultHeadRotationIsTreatedAsIdentity()
        {
            _head = new HeadPose(_head.Position, default);
            Run(4.5, Hand(LeftCheek));
            Assert.That(_fires.Count, Is.EqualTo(1));
        }

        /// <summary>頭から見た位置に手のひらを置き、手首はワールドで真下に置く。</summary>
        private HandSample Hand(Vector3 palmFromHead, float wristDrop = 0.05f)
        {
            var rotation = _head.Rotation.LengthSquared() < 1e-6f ? Quaternion.Identity : _head.Rotation;
            return WorldHand(Vector3.Transform(palmFromHead, rotation), wristDrop);
        }

        /// <summary>頭の位置からワールドの向きのまま、ずらした所に手のひらを置く。</summary>
        private HandSample WorldHand(Vector3 palmOffset, float wristDrop = 0.05f)
        {
            var palm = _head.Position + palmOffset;
            return new HandSample
            {
                IsTracked = true,
                Palm = palm,
                Wrist = palm - new Vector3(0f, wristDrop, 0f),
            };
        }

        private static HandSample Lost(HandSample hand, float seconds)
        {
            hand.LostSeconds = seconds;
            return hand;
        }

        private void Run(double seconds, HandSample left, HandSample right = default)
        {
            int frames = (int)Math.Round(seconds / Dt);
            for (int i = 0; i < frames; i++)
                Step(left, right);
        }

        private void Step(HandSample left, HandSample right)
        {
            _frame++;
            var hit = _detector.Update(Now, _head, left, right);
            if (hit != CheekRestHand.None)
                _fires.Add((Now, hit));
        }
    }
}
