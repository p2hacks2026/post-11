using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Numerics;
using NUnit.Framework;

namespace KomariAR.Tests.Editor
{
    /// <summary>
    /// 実機で記録した頭の向き（Fixtures/head-gestures.csv）を、初期設定の判定に流し直す記録再生テスト。
    /// 印ごとに別の場面を切り出してある。
    ///   1: 右に約 50 度かしげて止める　2: 50〜79 度上を向いて止める
    ///   3: 普段の操作で 33〜42 度見上げる　4: 普段の操作 60 秒（真下を見て傾きの値が暴れる場面を含む）
    /// </summary>
    public sealed class HeadGestureReplayTests
    {
        static readonly string s_FixturePath = Path.Combine(
            UnityEngine.Application.dataPath, "_Project/Scripts/Tests/Editor/Fixtures/head-gestures.csv");

        [TestCase(1, HeadGesture.Tilt)]
        [TestCase(2, HeadGesture.LookUp)]
        public void FiresOnceWhenGestureIsHeld(int marker, HeadGesture expected)
        {
            Assert.That(Replay(marker), Is.EqualTo(new[] { expected }));
        }

        [TestCase(3)]
        [TestCase(4)]
        public void StaysQuietInEverydayMotion(int marker)
        {
            Assert.That(Replay(marker), Is.Empty);
        }

        static List<HeadGesture> Replay(int marker)
        {
            var detector = new HeadGestureDetector();
            var fires = new List<HeadGesture>();
            foreach (var line in File.ReadLines(s_FixturePath).Skip(1))
            {
                // time,marker,head_x,head_y,head_z,head_qx,head_qy,head_qz,head_qw
                var c = line.Split(',');
                if (int.Parse(c[1], CultureInfo.InvariantCulture) != marker)
                    continue;
                float F(int i) => float.Parse(c[i], CultureInfo.InvariantCulture);
                var head = new HeadPose(new Vector3(F(2), F(3), F(4)), new Quaternion(F(5), F(6), F(7), F(8)));
                var fired = detector.Update(double.Parse(c[0], CultureInfo.InvariantCulture), head);
                if (fired != HeadGesture.None)
                    fires.Add(fired);
            }
            return fires;
        }
    }
}
