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
        public void GestureDetector_HeadNotLookingAtHand_DoesNotShow()
        {
            var detector = new WristGestureDetector();
            var head = CreateHead();
            // 手のひらは頭を向いている（0°）が、頭の視線角だけが 35°（上限 30° 超）
            var hand = CreateOpenHand(palmAngleDeg: 0f, gazeAngleDeg: 35f);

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
            var outsideDistance = k_RingRadius * 1.15f;

            // 0.6 秒未満は発火せず進捗のみ上がる
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.3f), Is.False);
            Assert.That(trigger.Progress, Is.EqualTo(0.5f).Within(1e-3f));
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.29f), Is.False);

            // 0.6 秒到達で 1 回だけ発火する
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.01f), Is.True);
            Assert.That(trigger.IsArmed, Is.False);

            // クールダウン（1.0 秒）を超えて中に入れ続けても、外に出ない限り 2 回目は出ない
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.False);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.False);
            Assert.That(trigger.IsArmed, Is.False);

            // 外（1.0 倍超）へ 0.1 秒以上出て再武装したあと、再び 0.6 秒入れると 2 回目が出る
            Assert.That(trigger.Update(true, true, outsideDistance, k_RingRadius, 0.12f), Is.False);
            Assert.That(trigger.IsArmed, Is.True);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.True);
        }

        [Test]
        public void DwellTrigger_SpatialHysteresis_HoldsProgressBetweenEnterAndExitRadius()
        {
            var trigger = new GazeDwellTrigger();
            var enterDistance = k_RingRadius * 0.7f;
            var edgeDistance = k_RingRadius * 0.95f;

            // 最初から 0.95 倍（入る半径 0.8 倍の外）では進み始めない
            Assert.That(trigger.Update(true, true, edgeDistance, k_RingRadius, 0.4f), Is.False);
            Assert.That(trigger.Progress, Is.EqualTo(0f));

            // 一度 0.8 倍以内に入ったあとは、縁（0.95 倍、出る半径 1.0 倍以内）へ揺れても進み続けて発火する
            Assert.That(trigger.Update(true, true, enterDistance, k_RingRadius, 0.3f), Is.False);
            Assert.That(trigger.Update(true, true, edgeDistance, k_RingRadius, 0.3f), Is.True);
        }

        [Test]
        public void DwellTrigger_EdgeJitterDuringGrace_ResumesAtExitRadiusWithoutReset()
        {
            var trigger = new GazeDwellTrigger();

            // まず 0.8 倍以内へ入って進み始め、0.9 倍（維持帯）で進める
            Assert.That(trigger.Update(true, true, k_RingRadius * 0.7f, k_RingRadius, 0.15f), Is.False);
            Assert.That(trigger.Update(true, true, k_RingRadius * 0.9f, k_RingRadius, 0.15f), Is.False);
            Assert.That(trigger.Progress, Is.EqualTo(0.5f).Within(1e-3f));

            // 1.05 倍へ一瞬外れても（0.05 秒 < 0.1 秒猶予）進み具合を保持し、
            // 0.95 倍（出る半径 1.0 倍以内）へ戻れば外扱いのままリセットされず続きから進む
            Assert.That(trigger.Update(true, true, k_RingRadius * 1.05f, k_RingRadius, 0.05f), Is.False);
            Assert.That(trigger.IsInside, Is.False);
            Assert.That(trigger.Progress, Is.EqualTo(0.5f).Within(1e-3f));

            Assert.That(trigger.Update(true, true, k_RingRadius * 0.95f, k_RingRadius, 0.15f), Is.False);
            Assert.That(trigger.IsInside, Is.True);
            Assert.That(trigger.Progress, Is.EqualTo(0.75f).Within(1e-3f));

            // さらに 0.95 倍のまま 0.15 秒保てば合計 0.6 秒に達して発火する
            Assert.That(trigger.Update(true, true, k_RingRadius * 0.95f, k_RingRadius, 0.15f), Is.True);
        }

        [Test]
        public void DwellTrigger_ShortExitGrace_KeepsProgressWithin01SecondsAndResetsAfter()
        {
            var trigger = new GazeDwellTrigger();
            var insideDistance = k_RingRadius * 0.7f;
            var outsideDistance = k_RingRadius * 1.2f;

            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.4f), Is.False);
            Assert.That(trigger.Progress, Is.EqualTo(0.4f / 0.6f).Within(1e-3f));

            // 0.1 秒未満の短い外れ（0.05 秒）では進み具合を戻さない
            Assert.That(trigger.Update(true, true, outsideDistance, k_RingRadius, 0.05f), Is.False);
            Assert.That(trigger.Progress, Is.EqualTo(0.4f / 0.6f).Within(1e-3f));

            // 内側へ戻れば残り 0.2 秒で発火する
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.2f), Is.True);

            // 新しい試行で 0.1 秒以上外れ続けた場合は進み具合が 0 に戻る
            var freshTrigger = new GazeDwellTrigger();
            Assert.That(freshTrigger.Update(true, true, insideDistance, k_RingRadius, 0.4f), Is.False);
            Assert.That(freshTrigger.Update(true, true, outsideDistance, k_RingRadius, 0.12f), Is.False);
            Assert.That(freshTrigger.Progress, Is.EqualTo(0f));
            Assert.That(freshTrigger.Update(true, true, insideDistance, k_RingRadius, 0.4f), Is.False);
            Assert.That(freshTrigger.Update(true, true, insideDistance, k_RingRadius, 0.2f), Is.True);
        }

        [Test]
        public void DwellTrigger_PostTriggerCooldown_BlocksImmediateRefireEvenAfterExitOrHide()
        {
            var trigger = new GazeDwellTrigger();
            var insideDistance = k_RingRadius * 0.4f;
            var outsideDistance = k_RingRadius * 1.2f;

            // 1 回目の発火（クールダウン 1.0 秒開始）
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.True);
            Assert.That(trigger.CooldownRemaining, Is.EqualTo(1.0f).Within(1e-3f));

            // 発火直後に外へ出て再武装しても、1 秒経過するまでは再発火しない
            Assert.That(trigger.Update(true, true, outsideDistance, k_RingRadius, 0.2f), Is.False);
            Assert.That(trigger.IsArmed, Is.True);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.False);
            Assert.That(trigger.Progress, Is.EqualTo(0f));

            // 残り 0.2 秒のクールダウンが終わったあと、0.6 秒入れ続けると 2 回目が発火する
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.2f), Is.False);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.True);

            // 輪が消えてすぐ再出現しても、1 秒のクールダウン中は再発火しない
            Assert.That(trigger.Update(false, false, 0f, k_RingRadius, 0.2f), Is.False);
            Assert.That(trigger.IsArmed, Is.True);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.6f), Is.False);
            Assert.That(trigger.Update(true, true, insideDistance, k_RingRadius, 0.2f), Is.False);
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
        public void ComputeRingPosition_LeftAndRightHands_AlwaysUsesUlnarSideRegardlessOfMidline()
        {
            var elbowDir = Vector3.down;
            var palmNormal = Vector3.back;
            const float elbowOffset = 0.01f;
            const float sideOffset = 0.033f;
            const float palmOffset = 0.01f;

            // 左手：手のひらを自分に向けると、人差し指が左（-X）・小指が右（+X＝体の中心側）
            // 左側・正中面上・右側へ越えた位置のいずれでも、左右が飛ばず常に +X 側（小指側）へ配置される
            foreach (var wristX in new[] { -0.20f, 0f, 0.10f })
            {
                var leftWrist = new Vector3(wristX, 1.35f, 0.35f);
                var leftIndex = leftWrist + new Vector3(-0.025f, 0.08f, 0f);
                var leftLittle = leftWrist + new Vector3(0.024f, 0.075f, 0f);

                var leftRing = WristMenuMath.ComputeRingPosition(
                    leftWrist, elbowDir, palmNormal, leftIndex, leftLittle, WristHandSide.Left,
                    elbowOffset, sideOffset, palmOffset);

                Assert.That(leftRing.x, Is.EqualTo(leftWrist.x + sideOffset).Within(1e-4f));
                Assert.That(leftRing.y, Is.EqualTo(leftWrist.y - elbowOffset).Within(1e-4f));
                Assert.That(leftRing.z, Is.EqualTo(leftWrist.z - palmOffset).Within(1e-4f));
            }

            // 右手：手のひらを自分に向けると、人差し指が右（+X）・小指が左（-X＝体の中心側）
            // 右側・正中面上・左側へ越えた位置のいずれでも、左右が飛ばず常に -X 側（小指側）へ配置される
            foreach (var wristX in new[] { 0.20f, 0f, -0.10f })
            {
                var rightWrist = new Vector3(wristX, 1.35f, 0.35f);
                var rightIndex = rightWrist + new Vector3(0.025f, 0.08f, 0f);
                var rightLittle = rightWrist + new Vector3(-0.024f, 0.075f, 0f);

                var rightRing = WristMenuMath.ComputeRingPosition(
                    rightWrist, elbowDir, palmNormal, rightIndex, rightLittle, WristHandSide.Right,
                    elbowOffset, sideOffset, palmOffset);

                Assert.That(rightRing.x, Is.EqualTo(rightWrist.x - sideOffset).Within(1e-4f));
                Assert.That(rightRing.y, Is.EqualTo(rightWrist.y - elbowOffset).Within(1e-4f));
                Assert.That(rightRing.z, Is.EqualTo(rightWrist.z - palmOffset).Within(1e-4f));
            }
        }

        [Test]
        public void ComputeInwardSideDirection_TiltedForearm_StaysOrthogonalAndPointsToLittleFinger()
        {
            // 左手が前腕ごと 30° 傾き、さらに Y 軸に 45° 回った任意の姿勢
            var handRotation = Quaternion.Euler(0f, 45f, -30f);
            var elbowDir = handRotation * Vector3.down;
            var palmNormal = handRotation * Vector3.back;
            var wristPos = new Vector3(0.02f, 1.35f, 0.35f);
            var leftIndex = wristPos + handRotation * new Vector3(-0.025f, 0.08f, 0f);
            var leftLittle = wristPos + handRotation * new Vector3(0.024f, 0.075f, 0f);

            var inward = WristMenuMath.ComputeInwardSideDirection(
                elbowDir, palmNormal, leftIndex, leftLittle, WristHandSide.Left);

            // 手のひら法線・腕の向きの両方に直交し、小指側（index→little）と同じ向きを向く
            Assert.That(Mathf.Abs(Vector3.Dot(inward, palmNormal)), Is.LessThan(1e-4f));
            Assert.That(Mathf.Abs(Vector3.Dot(inward, elbowDir)), Is.LessThan(1e-4f));
            Assert.That(Vector3.Dot(inward, (leftLittle - leftIndex).normalized), Is.GreaterThan(0.95f));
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
