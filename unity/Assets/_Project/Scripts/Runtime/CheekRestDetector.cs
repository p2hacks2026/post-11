using System;
using System.Numerics;

namespace KomariAR
{
    /// <summary>
    /// 頭から見た箱の範囲。左右は中心からの距離（左右対称）で、下と前後は頭（両目のまんなか）が起点。単位はメートル。
    /// </summary>
    [Serializable]
    public struct CheekRestZone
    {
        public float sideMin;
        public float sideMax;
        public float downMin;
        public float downMax;
        public float forwardMin;
        public float forwardMax;

        public CheekRestZone(float sideMin, float sideMax, float downMin, float downMax, float forwardMin, float forwardMax)
        {
            this.sideMin = sideMin;
            this.sideMax = sideMax;
            this.downMin = downMin;
            this.downMax = downMax;
            this.forwardMin = forwardMin;
            this.forwardMax = forwardMax;
        }

        /// <param name="fromHead">頭から見た位置（右 +X・上 +Y・前 +Z）。</param>
        public bool Contains(Vector3 fromHead)
        {
            float side = Math.Abs(fromHead.X);
            float down = -fromHead.Y;
            return side >= sideMin && side <= sideMax
                && down >= downMin && down <= downMax
                && fromHead.Z >= forwardMin && fromHead.Z <= forwardMax;
        }
    }

    /// <summary>頬杖の判定に使う値。すべて Inspector から変えられる。距離はメートル、時間は秒。</summary>
    [Serializable]
    public sealed class CheekRestSettings
    {
        /// <summary>頬の横。</summary>
        public CheekRestZone cheekZone = new CheekRestZone(0.04f, 0.12f, 0.02f, 0.12f, -0.06f, 0.14f);
        /// <summary>顎の下。実機では、顎に当てた手のひらが横や下にずれて見えるので広めにとる。</summary>
        public CheekRestZone chinZone = new CheekRestZone(0f, 0.12f, 0.08f, 0.26f, -0.08f, 0.12f);
        /// <summary>手首が手のひらより、この高さ以上下にあること（鉛直方向）。</summary>
        public float wristBelowPalmMin = 0f;
        /// <summary>止まっているかを、この秒数ぶんの位置のばらつきで見る。</summary>
        public float stillWindowSeconds = 1f;
        /// <summary>頭から見た手のひらの位置のばらつきが、これ未満なら止まっている。</summary>
        public float handSpreadMax = 0.02f;
        /// <summary>頭の位置のばらつきが、これ未満なら止まっている。</summary>
        public float headSpreadMax = 0.02f;
        /// <summary>止まっている頬杖がこの秒数続いたら反応する。</summary>
        public float holdSeconds = 3f;
        /// <summary>
        /// 手が頬杖の形のまま見えなくなったら、この秒数までは最後に見えた所にあるとみなし、頭の静止だけで数え続ける。
        /// PICO は顔に当てた手を見失いやすいため。
        /// </summary>
        public float lostGraceSeconds = 10f;
        /// <summary>反応したあと、手が顔から離れたのがこの秒数見えたら、次の反応を許す。</summary>
        public float releaseSeconds = 0.5f;
        /// <summary>相談の窓が閉じてから、この秒数は反応しない。</summary>
        public float cooldownSeconds = 60f;
    }

    /// <summary>頭の位置と向き。</summary>
    public readonly struct HeadPose
    {
        public readonly Vector3 Position;
        public readonly Quaternion Rotation;

        public HeadPose(Vector3 position, Quaternion rotation)
        {
            Position = position;
            Rotation = rotation;
        }
    }

    /// <summary>片手の位置。手首と手のひらの両方が取れたときだけ IsTracked にする。</summary>
    public struct HandSample
    {
        public bool IsTracked;
        public Vector3 Wrist;
        public Vector3 Palm;
        /// <summary>前回の判定から今回までのあいだに、手首か手のひらが取れなかった時間（秒）。記録用で、判定には使わない。</summary>
        public float LostSeconds;
    }

    public enum CheekRestHand
    {
        None,
        Left,
        Right,
    }

    public enum CheekRestZoneKind
    {
        None,
        Cheek,
        Chin,
    }

    /// <summary>デバッグ表示とログ用の、片手の判定の途中経過。</summary>
    public struct CheekRestHandStatus
    {
        public bool IsTracked;
        /// <summary>頭から見た手のひらの位置（右・上・前、メートル）。追跡していないときは最後の値。</summary>
        public Vector3 PalmFromHead;
        /// <summary>手が見えないあいだも顔にあるとみなしているときは、最後に見えたときの箱。</summary>
        public CheekRestZoneKind Zone;
        public bool WristBelowPalm;
        /// <summary>頭から見た手のひらの位置のばらつき（メートル）。まだ測れないときと、手が見えないときは NaN。</summary>
        public float HandSpread;
        /// <summary>頭の位置のばらつき（メートル）。まだ測れないときは NaN。</summary>
        public float HeadSpread;
        public bool IsStill;
        /// <summary>止まっている頬杖が続いている秒数（顔にあるとみなして見えなかった時間も含む）。</summary>
        public float HoldSeconds;
        /// <summary>反応済みで、手が顔から離れるのを待っている。</summary>
        public bool Latched;
    }

    /// <summary>
    /// 頭と両手の位置から、考え込んだときの頬杖を判定する。Unity に依存しないので .NET のテストでもそのまま動く。
    /// 位置はすべて同じ空間（Y が上）で渡す。呼ぶ間隔は自由だが、実機とログの再生で同じ間隔にすると結果がそろう。
    /// </summary>
    public sealed class CheekRestDetector
    {
        readonly HandTracker _left = new HandTracker();
        readonly HandTracker _right = new HandTracker();

        public CheekRestSettings Settings { get; }
        public CheekRestHandStatus Left => _left.Status;
        public CheekRestHandStatus Right => _right.Status;

        public CheekRestDetector(CheekRestSettings settings = null)
        {
            Settings = settings ?? new CheekRestSettings();
        }

        /// <summary>この呼び出しで反応した手を返す。反応は手ごとに 1 回で、手が顔から離れるまで次はない。</summary>
        public CheekRestHand Update(double time, HeadPose head, HandSample left, HandSample right)
        {
            var rotation = head.Rotation.LengthSquared() < 1e-6f ? Quaternion.Identity : Quaternion.Normalize(head.Rotation);
            var toHead = Quaternion.Inverse(rotation);
            bool leftFired = _left.Update(time, head.Position, toHead, left, Settings);
            bool rightFired = _right.Update(time, head.Position, toHead, right, Settings);
            if (leftFired) return CheekRestHand.Left;
            if (rightFired) return CheekRestHand.Right;
            return CheekRestHand.None;
        }

        public void Reset()
        {
            _left.Reset();
            _right.Reset();
        }

        sealed class HandTracker
        {
            // 呼ぶ間隔が細かくても、直近のばらつきを測れるだけの数を持つ。
            const int Capacity = 256;
            const double TimeEpsilon = 1e-3;

            readonly double[] _times = new double[Capacity];
            readonly Vector3[] _palms = new Vector3[Capacity];
            readonly Vector3[] _heads = new Vector3[Capacity];
            int _newest = -1;
            int _count;

            double _poseStart = double.NaN;
            double _lastTrackedInPose = double.NaN;
            CheekRestZoneKind _poseZone;
            bool _wasStill;
            double _lastStillTime;
            float _hold;
            bool _latched;
            double _awaySince = double.NaN;

            public CheekRestHandStatus Status;

            public void Reset()
            {
                EndEpisode();
                _latched = false;
                _awaySince = double.NaN;
                Status = default;
            }

            public bool Update(double time, Vector3 headPosition, Quaternion toHead, HandSample hand, CheekRestSettings s)
            {
                var status = new CheekRestHandStatus
                {
                    IsTracked = hand.IsTracked,
                    PalmFromHead = Status.PalmFromHead,
                    HandSpread = float.NaN,
                    HeadSpread = float.NaN,
                };

                if (!hand.IsTracked)
                {
                    // 見失いは「離れた」とはみなさない。
                    _awaySince = double.NaN;
                    if (double.IsNaN(_poseStart) || time - _lastTrackedInPose > s.lostGraceSeconds)
                    {
                        EndEpisode();
                        return Finish(ref status, fired: false);
                    }

                    // 頬杖の形のまま消えた手は、最後に見えた所にあるとみなす。手は見えないので頭の静止だけを見る。
                    status.Zone = _poseZone;
                    Push(time, status.PalmFromHead, headPosition);
                    if (time - _poseStart >= s.stillWindowSeconds - TimeEpsilon)
                    {
                        status.HeadSpread = Spread(_heads, time, s.stillWindowSeconds);
                        status.IsStill = status.HeadSpread < s.headSpreadMax;
                    }
                    return Hold(time, ref status, s);
                }

                var palmFromHead = Vector3.Transform(hand.Palm - headPosition, toHead);
                status.PalmFromHead = palmFromHead;
                status.Zone = s.cheekZone.Contains(palmFromHead) ? CheekRestZoneKind.Cheek
                    : s.chinZone.Contains(palmFromHead) ? CheekRestZoneKind.Chin
                    : CheekRestZoneKind.None;
                status.WristBelowPalm = hand.Palm.Y - hand.Wrist.Y >= s.wristBelowPalmMin;

                UpdateRelease(time, status.Zone != CheekRestZoneKind.None, s);

                if (status.Zone == CheekRestZoneKind.None || !status.WristBelowPalm)
                {
                    EndEpisode();
                    return Finish(ref status, fired: false);
                }

                if (double.IsNaN(_poseStart) || time - _lastTrackedInPose > s.lostGraceSeconds)
                {
                    EndEpisode();
                    _poseStart = time;
                }
                _lastTrackedInPose = time;
                _poseZone = status.Zone;
                Push(time, palmFromHead, headPosition);

                if (time - _poseStart >= s.stillWindowSeconds - TimeEpsilon)
                {
                    status.HandSpread = Spread(_palms, time, s.stillWindowSeconds);
                    status.HeadSpread = Spread(_heads, time, s.stillWindowSeconds);
                    status.IsStill = status.HandSpread < s.handSpreadMax && status.HeadSpread < s.headSpreadMax;
                }
                return Hold(time, ref status, s);
            }

            /// <summary>止まっていれば続きの時間を足し、決めた秒数に届いたら反応する。</summary>
            bool Hold(double time, ref CheekRestHandStatus status, CheekRestSettings s)
            {
                if (!status.IsStill)
                {
                    _hold = 0f;
                    _wasStill = false;
                    return Finish(ref status, fired: false);
                }

                if (_wasStill && !_latched)
                    _hold += (float)(time - _lastStillTime);
                _wasStill = true;
                _lastStillTime = time;

                bool fired = !_latched && _hold >= s.holdSeconds - TimeEpsilon;
                if (fired)
                {
                    _latched = true;
                    _hold = 0f;
                }
                return Finish(ref status, fired);
            }

            bool Finish(ref CheekRestHandStatus status, bool fired)
            {
                status.HoldSeconds = _hold;
                status.Latched = _latched;
                Status = status;
                return fired;
            }

            void UpdateRelease(double time, bool nearFace, CheekRestSettings s)
            {
                if (nearFace)
                {
                    _awaySince = double.NaN;
                    return;
                }
                if (double.IsNaN(_awaySince))
                    _awaySince = time;
                if (_latched && time - _awaySince >= s.releaseSeconds - TimeEpsilon)
                    _latched = false;
            }

            void EndEpisode()
            {
                _poseStart = double.NaN;
                _lastTrackedInPose = double.NaN;
                _count = 0;
                _newest = -1;
                _wasStill = false;
                _hold = 0f;
            }

            void Push(double time, Vector3 palm, Vector3 head)
            {
                _newest = (_newest + 1) % Capacity;
                _times[_newest] = time;
                _palms[_newest] = palm;
                _heads[_newest] = head;
                if (_count < Capacity) _count++;
            }

            /// <summary>直近 window 秒の点の、平均点からの距離の平均。</summary>
            float Spread(Vector3[] points, double now, float window)
            {
                var sum = Vector3.Zero;
                int n = 0;
                for (int i = 0; i < _count; i++)
                {
                    int k = (_newest - i + Capacity) % Capacity;
                    if (now - _times[k] > window + TimeEpsilon) break;
                    sum += points[k];
                    n++;
                }
                var mean = sum / n;
                float total = 0f;
                for (int i = 0; i < n; i++)
                {
                    int k = (_newest - i + Capacity) % Capacity;
                    total += Vector3.Distance(points[k], mean);
                }
                return total / n;
            }
        }
    }
}
