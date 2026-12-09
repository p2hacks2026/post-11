using KomariAR.WristMenu;
using NUnit.Framework;
using UnityEngine;

namespace KomariAR.Tests.Editor
{
    public sealed class WristMenuTests
    {
        const float k_RingRadius = 0.02f;

        // ------------------------------------------------------------------
        // WristGestureDetector
        // ------------------------------------------------------------------

        [Test]
        public void GestureDetector_OpenHandLookingAtPalm_ShowsAfterHoldSeconds()
        {
            var detector = new WristGestureDetector();
            var head = CreateHead();
            var hand = CreateOpenHand(palmAngleDeg: 0f, gazeAngleDeg: 0f);

            // 0.3 秒未満ではまだ出ない
            Assert.That(detector.Update(hand, head, 0.15f), Is.False);
            Assert.That(detector.Update(hand, head, 0.14f), Is.False);
            Assert.That(detector.IsVisible, Is.False);

            // 合計 0.30 秒に達したフレームで出る
            Assert.That(detector.Update(hand, head, 0.01f), Is.True);
            Assert.That(detector.IsVisible, Is.True);
            Assert.That(detector.ActiveHand, Is.EqualTo(WristHandSide.Left));
        }

        [Test]
        public void GestureDetector_PalmFacingAway_DoesNotShow()
        {
            var detector = new WristGestureDetector();
            var head = CreateHead();
            var hand = CreateOpenHand(palmAngleDeg: 180f, gazeAngleDeg: 0f);

            Assert.That(detector.Update(hand, head, 0.5f), Is.False);
            Assert.That(detector.IsVisible, Is.False);
        }

        [Test]
        public void GestureDetector_ClosedFist_DoesNotShow()
        {
            var detector = new WristGestureDetector();
            var head = CreateHead();
            var fist = CreateFistHand();

            Assert.That(detector.Update(fist, head, 0.5f), Is.False);
            Assert.That(detector.IsVisible, Is.False);
        }

        [Test]
        public void GestureDetector_PinchPose_DoesNotShow()
        {
            var detector = new WristGestureDetector();
            var head = CreateHead();
            var pinch = CreateOpenHand(palmAngleDeg: 0f, gazeAngleDeg: 0f);
            // 親指先を人差し指先の 1.5 cm まで近づけたつまみ姿勢
            pinch.HasThumbTip = true;
            pinch.ThumbTipPosition = pinch.Index.Tip + new Vector3(0.015f, 0f, 0f);

            Assert.That(detector.Update(pinch, head, 0.5f), Is.False);
            Assert.That(detector.IsVisible, Is.False);
        }

        [Test]
        public void GestureDetector_AngleHysteresis_PreventsFlickerAtBoundary()
        {
            var detector = new WristGestureDetector();
            var head = CreateHead();

            // 出す条件（50° / 30°）を超えている境界帯（58° / 35°）では最初から出ない
            var boundaryHand = CreateOpenHand(palmAngleDeg: 58f, gazeAngleDeg: 35f);
            Assert.That(detector.Update(boundaryHand, head, 0.5f), Is.False);

            // 条件を満たして 0.3 秒保持し、表示状態にする
            var validHand = CreateOpenHand(palmAngleDeg: 10f, gazeAngleDeg: 10f);
            Assert.That(detector.Update(validHand, head, 0.3f), Is.True);

            // 表示後は 58° / 35°（消す条件 65° / 40° の内側）へ動かしても消えない
            Assert.That(detector.Update(boundaryHand, head, 1.0f), Is.True);

            // 消す条件を超えた角度（70° / 45°）へ外れても 0.2 秒未満なら消えない
            var outsideHand = CreateOpenHand(palmAngleDeg: 70f, gazeAngleDeg: 45f);
            Assert.That(detector.Update(outsideHand, head, 0.15f), Is.True);

            // 一度戻れば消去タイマーがリセットされる
            Assert.That(detector.Update(boundaryHand, head, 0.05f), Is.True);
            Assert.That(detector.Update(outsideHand, head, 0.15f), Is.True);

            // 0.2 秒連続で外れると消える
            Assert.That(detector.Update(outsideHand, head, 0.05f), Is.False);
            Assert.That(detector.IsVisible, Is.False);
        }

        [Test]
        public void GestureDetector_BothHandsValid_PrefersFirstToCompleteHold()
        {
            var detector = new WristGestureDetector();
            var head = CreateHead();
            var openHand = CreateOpenHand(palmAngleDeg: 0f, gazeAngleDeg: 0f);
            var untracked = default(WristHandSample);

            // 右手を 0.15 秒先に構え、その後両手とも構えた状態にする
            Assert.That(detector.Update(untracked, openHand, head, 0.15f), Is.False);
            Assert.That(detector.Update(openHand, openHand, head, 0.15f), Is.True);
            Assert.That(detector.ActiveHand, Is.EqualTo(WristHandSide.Right));
        }

        // ------------------------------------------------------------------
        // GazeDwellTrigger & WristMenuMath
        // ------------------------------------------------------------------

        [Test]
        public void DwellTrigger_InsideFor06Seconds_FiresOnceAndLatchesUntilExit()
        {
            var trigger = new GazeDwellTrigger();
            var insideDistance = k_RingRadius * 0.5f;

            // 0.6 秒未満は発火せず進捗のみ上がる
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.3f), Is.False);
            Assert.That(trigger.Progress, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.29f), Is.False);

            // 0.6 秒到達で 1 回だけ発火する
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.01f), Is.True);
            Assert.That(trigger.IsArmed, Is.False);

            // 中に入れ続けても 2 回目は出ない
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.False);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.False);

            // 一度輪の外（半径の 0.8 倍超）に出てから再び 0.6 秒入れると 2 回目が出る
            Assert.That(trigger.Update(true, true, k_RingRadius * 0.9f, k_RingRadius, 0.05f), Is.False);
            Assert.That(trigger.IsArmed, Is.True);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.True);
        }

        [Test]
        public void DwellTrigger_LeavesBefore06Seconds_ResetsProgressAndDoesNotFire()
        {
            var trigger = new GazeDwellTrigger();
            var insideDistance = k_RingRadius * 0.7f;
            var outsideDistance = k_RingRadius * 0.85f;

            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.4f), Is.False);
            Assert.That(trigger.Progress, Is.GreaterThan(0.5f));

            // 0.6 秒前に外へ出たら進捗が 0 に戻る
            Assert.That(trigger.Update(true, true, outsideDistance, k_RingRadius, 0.05f), Is.False);
            Assert.That(trigger.Progress, Is.EqualTo(0f));

            // 再入場しても最初から 0.6 秒数え直すため、0.4 秒では発火しない
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.4f), Is.False);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.2f), Is.True);
        }

        [Test]
        public void DwellTrigger_RingHiddenAfterFire_RearmsForNextAppearance()
        {
            var trigger = new GazeDwellTrigger();
            var insideDistance = k_RingRadius * 0.4f;

            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.True);
            Assert.That(trigger.IsArmed, Is.False);

            // 輪が消えると再武装される
            Assert.That(trigger.Update(false, false, 0f, k_RingRadius, 0.05f), Is.False);
            Assert.That(trigger.IsArmed, Is.True);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.True);
        }

        [Test]
        public void TryIntersectRingPlane_FrontRayHitsAndParallelOrBackRayMisses()
        {
            var planeOrigin = new Vector3(0f, 0f, 0.4f);
            var planeNormal = Vector3.back;

            var hit = WristMenuMath.TryIntersectRingPlane(
                Vector3.zero,
                Vector3.forward,
                planeOrigin,
                planeNormal,
                out var hitPoint);

            Assert.That(hit, Is.True);
            Assert.That(Vector3.Distance(hitPoint, planeOrigin), Is.LessThan(1e-4f));

            // 後ろ向き光線・平行光線は交差しない
            Assert.That(WristMenuMath.TryIntersectRingPlane(Vector3.zero, Vector3.back, planeOrigin, planeNormal, out _), Is.False);
            Assert.That(WristMenuMath.TryIntersectRingPlane(Vector3.zero, Vector3.right, planeOrigin, planeNormal, out _), Is.False);
        }

        [Test]
        public void ComputeRingPosition_LeftAndRightHands_OffsetTowardBodyCenter()
        {
            var headPos = new Vector3(0f, 1.5f, 0f);
            var headRight = Vector3.right;
            var elbowDir = Vector3.down;
            var palmNormal = Vector3.back;
            const float elbowOffset = 0.01f;
            const float sideOffset = 0.033f;
            const float palmOffset = 0.01f;

            // 左手（頭の左側）→ 横オフセットは右側（+X＝体の中心側）へ寄る
            var leftWrist = new Vector3(-0.20f, 1.35f, 0.35f);
            var leftRing = WristMenuMath.ComputeRingPosition(
                leftWrist, elbowDir, palmNormal, headPos, headRight, WristHandSide.Left,
                elbowOffset, sideOffset, palmOffset);
            Assert.That(leftRing.x, Is.EqualTo(leftWrist.x + sideOffset).Within(1e-4f));
            Assert.That(leftRing.y, Is.EqualTo(leftWrist.y - elbowOffset).Within(1e-4f));
            Assert.That(leftRing.z, Is.EqualTo(leftWrist.z - palmOffset).Within(1e-4f));

            // 右手（頭の右側）→ 横オフセットは左側（-X＝体の中心側）へ寄る
            var rightWrist = new Vector3(0.20f, 1.35f, 0.35f);
            var rightRing = WristMenuMath.ComputeRingPosition(
                rightWrist, elbowDir, palmNormal, headPos, headRight, WristHandSide.Right,
                elbowOffset, sideOffset, palmOffset);
            Assert.That(rightRing.x, Is.EqualTo(rightWrist.x - sideOffset).Within(1e-4f));
            Assert.That(rightRing.y, Is.EqualTo(rightWrist.y - elbowOffset).Within(1e-4f));
            Assert.That(rightRing.z, Is.EqualTo(rightWrist.z - palmOffset).Within(1e-4f));
        }

        [Test]
        public void ComputeInwardSideDirection_TiltedForearmAndRotatedHead_StaysOrthogonalAndInward()
        {
            // 頭が +X 方向（右 90°）を向いている状態：頭の右方向は -Z
            var headPos = new Vector3(0f, 1.5f, 0f);
            var headRight = Vector3.back;
            // 左手が頭の左側（+Z 側）にあり、前腕が少し斜めに傾いている
            var leftWrist = new Vector3(0.35f, 1.35f, 0.18f);
            var elbowDir = new Vector3(0f, -0.866f, 0.5f).normalized;
            var palmNormal = Vector3.left;

            var inward = WristMenuMath.ComputeInwardSideDirection(
                leftWrist, elbowDir, palmNormal, headPos, headRight, WristHandSide.Left);

            // 手のひら法線・腕の向きの両方に直交し、体の中心面（Z=0 側＝-Z＝+headRight）を向く
            Assert.That(Mathf.Abs(Vector3.Dot(inward, palmNormal)), Is.LessThan(1e-4f));
            Assert.That(Mathf.Abs(Vector3.Dot(inward, elbowDir)), Is.LessThan(1e-4f));
            Assert.That(Vector3.Dot(inward, headRight), Is.GreaterThan(0f));
        }

        // ------------------------------------------------------------------
        // テスト用サンプル生成ヘルパー
        // ------------------------------------------------------------------

        static HeadPoseSample CreateHead()
        {
            return new HeadPoseSample(Vector3.zero, Vector3.forward, Vector3.up);
        }

        static WristHandSample CreateOpenHand(float palmAngleDeg, float gazeAngleDeg)
        {
            const float distance = 0.4f;
            var gazeRad = gazeAngleDeg * Mathf.Deg2Rad;
            var wristPos = new Vector3(Mathf.Sin(gazeRad) * distance, 0f, Mathf.Cos(gazeRad) * distance);
            var palmPos = wristPos + new Vector3(0f, 0.05f, 0f);
            var wristToHead = (Vector3.zero - wristPos).normalized;
            var palmNormal = Quaternion.AngleAxis(palmAngleDeg, Vector3.up) * wristToHead;

            return new WristHandSample
            {
                IsTracked = true,
                WristPosition = wristPos,
                PalmPosition = palmPos,
                PalmNormal = palmNormal,
                WristToElbowDirection = Vector3.down,
                Index = CreateStraightFinger(palmPos, new Vector3(-0.025f, 0.04f, 0f), Vector3.up),
                Middle = CreateStraightFinger(palmPos, new Vector3(-0.008f, 0.045f, 0f), Vector3.up),
                Ring = CreateStraightFinger(palmPos, new Vector3(0.009f, 0.042f, 0f), Vector3.up),
                Little = CreateStraightFinger(palmPos, new Vector3(0.024f, 0.036f, 0f), Vector3.up),
                HasThumbTip = true,
                ThumbTipPosition = palmPos + new Vector3(-0.07f, 0.02f, 0f),
            };
        }

        static WristHandSample CreateFistHand()
        {
            var hand = CreateOpenHand(palmAngleDeg: 0f, gazeAngleDeg: 0f);
            var palmPos = hand.PalmPosition;
            hand.Index = CreateCurledFinger(palmPos, new Vector3(-0.025f, 0.04f, 0f));
            hand.Middle = CreateCurledFinger(palmPos, new Vector3(-0.008f, 0.045f, 0f));
            hand.Ring = CreateCurledFinger(palmPos, new Vector3(0.009f, 0.042f, 0f));
            hand.Little = CreateCurledFinger(palmPos, new Vector3(0.024f, 0.036f, 0f));
            return hand;
        }

        static FingerJointPositions CreateStraightFinger(Vector3 palmPos, Vector3 proximalOffset, Vector3 dir)
        {
            var unit = dir.normalized;
            var proximal = palmPos + proximalOffset;
            var intermediate = proximal + unit * 0.035f;
            var distal = intermediate + unit * 0.025f;
            var tip = distal + unit * 0.020f;
            return new FingerJointPositions(proximal, intermediate, distal, tip);
        }

        static FingerJointPositions CreateCurledFinger(Vector3 palmPos, Vector3 proximalOffset)
        {
            var proximal = palmPos + proximalOffset;
            var intermediate = proximal + new Vector3(0f, 0.015f, -0.025f);
            var distal = palmPos + new Vector3(proximalOffset.x, 0.020f, -0.020f);
            var tip = palmPos + new Vector3(proximalOffset.x, 0.005f, -0.010f);
            return new FingerJointPositions(proximal, intermediate, distal, tip);
        }
    }
}
