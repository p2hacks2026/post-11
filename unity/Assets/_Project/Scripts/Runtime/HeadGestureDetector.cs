using System;
using System.Numerics;

namespace KomariAR
{
    public enum HeadGesture
    {
        None,
        /// <summary>首をかしげる。</summary>
        Tilt,
        /// <summary>天を仰ぐ。</summary>
        LookUp,
    }

    /// <summary>頭の動作の判定に使う値。角度は度、距離はメートル、時間は秒。角度は重力が基準。</summary>
    [Serializable]
    public sealed class HeadGestureSettings
    {
        /// <summary>左右の傾きがこの角度以上なら、首をかしげている。</summary>
        public float tiltMinDegrees = 30f;
        /// <summary>顔の向きが水平からこの角度以上上なら、天を仰いでいる。</summary>
        public float lookUpMinDegrees = 45f;
        /// <summary>顔の上下がこの角度を超えたら、左右の傾きは見ない。真上や真下を向くと傾きの値が暴れるため。</summary>
        public float tiltMaxPitchDegrees = 45f;
        /// <summary>止まっているかを、この秒数ぶんの位置のばらつきで見る。</summary>
        public float stillWindowSeconds = 1f;
        /// <summary>頭の位置のばらつきが、これ未満なら止まっている。</summary>
        public float headSpreadMax = 0.02f;
        /// <summary>止まったままの動作がこの秒数続いたら反応する。</summary>
        public float holdSeconds = 3f;
        /// <summary>反応したあと、角度が外れたのがこの秒数続いたら、次の反応を許す。</summary>
        public float releaseSeconds = 0.5f;
    }

    /// <summary>デバッグ表示とログ用の、1 つの動作の判定の途中経過。</summary>
    public struct HeadGestureStatus
    {
        /// <summary>角度の条件を満たしている。</summary>
        public bool InPose;
        public bool IsStill;
        /// <summary>止まったままの動作が続いている秒数。</summary>
        public float HoldSeconds;
        /// <summary>反応済みで、角度が外れるのを待っている。</summary>
        public bool Latched;
    }

    /// <summary>
    /// 頭の向きから、考え込んだときの「首をかしげる」「天を仰ぐ」を判定する。Unity に依存しないので .NET のテストでもそのまま動く。
    /// 位置と向きは Y が上の空間で渡す。呼ぶ間隔は自由だが、実機とログの再生で同じ間隔にすると結果がそろう。
    /// </summary>
    public sealed class HeadGestureDetector
    {
        // 呼ぶ間隔が細かくても、直近のばらつきを測れるだけの数を持つ。
        const int Capacity = 256;
        const double TimeEpsilon = 1e-3;

        readonly double[] _times = new double[Capacity];
        readonly Vector3[] _heads = new Vector3[Capacity];
        int _newest = -1;
        int _count;

        readonly GestureTracker _tilt = new GestureTracker();
        readonly GestureTracker _lookUp = new GestureTracker();

        public HeadGestureSettings Settings { get; }
        /// <summary>左右の傾き（度）。右に傾けると正。</summary>
        public float TiltDegrees { get; private set; }
        /// <summary>顔の向きの上下（度）。上を向くと正。</summary>
        public float LookUpDegrees { get; private set; }
        /// <summary>頭の位置のばらつき（メートル）。まだ測れないときは NaN。</summary>
        public float HeadSpread { get; private set; } = float.NaN;
        public HeadGestureStatus Tilt => _tilt.Status;
        public HeadGestureStatus LookUp => _lookUp.Status;

        public HeadGestureDetector(HeadGestureSettings settings = null)
        {
            Settings = settings ?? new HeadGestureSettings();
        }

        /// <summary>この呼び出しで反応した動作を返す。両方が同時に届いたときは首かしげを返す。</summary>
        public HeadGesture Update(double time, HeadPose head)
        {
            var s = Settings;
            var rotation = head.Rotation.LengthSquared() < 1e-6f ? Quaternion.Identity : Quaternion.Normalize(head.Rotation);
            TiltDegrees = TiltOf(rotation);
            LookUpDegrees = LookUpOf(rotation);

            Push(time, head.Position);
            HeadSpread = time - _times[Oldest()] >= s.stillWindowSeconds - TimeEpsilon
                ? Spread(time, s.stillWindowSeconds)
                : float.NaN;

            bool tilted = Math.Abs(TiltDegrees) >= s.tiltMinDegrees && Math.Abs(LookUpDegrees) <= s.tiltMaxPitchDegrees;
            bool tiltFired = _tilt.Update(time, tilted, HeadSpread, s);
            bool lookUpFired = _lookUp.Update(time, LookUpDegrees >= s.lookUpMinDegrees, HeadSpread, s);
            if (tiltFired) return HeadGesture.Tilt;
            if (lookUpFired) return HeadGesture.LookUp;
            return HeadGesture.None;
        }

        public void Reset()
        {
            _count = 0;
            _newest = -1;
            HeadSpread = float.NaN;
            _tilt.Reset();
            _lookUp.Reset();
        }

        /// <summary>右に傾けると正。上下を向いても値は変わらない。</summary>
        public static float TiltOf(Quaternion rotation)
        {
            var right = Vector3.Transform(Vector3.UnitX, rotation);
            var up = Vector3.Transform(Vector3.UnitY, rotation);
            return -Degrees(Math.Atan2(right.Y, up.Y));
        }

        /// <summary>上を向くと正。水平が 0。</summary>
        public static float LookUpOf(Quaternion rotation)
        {
            var forward = Vector3.Transform(Vector3.UnitZ, rotation);
            return Degrees(Math.Asin(Math.Clamp(forward.Y, -1f, 1f)));
        }

        static float Degrees(double radians) => (float)(radians * 180.0 / Math.PI);

        void Push(double time, Vector3 head)
        {
            _newest = (_newest + 1) % Capacity;
            _times[_newest] = time;
            _heads[_newest] = head;
            if (_count < Capacity) _count++;
        }

        int Oldest() => (_newest - _count + 1 + Capacity) % Capacity;

        /// <summary>直近 window 秒の点の、平均点からの距離の平均。</summary>
        float Spread(double now, float window)
        {
            var sum = Vector3.Zero;
            int n = 0;
            for (int i = 0; i < _count; i++)
            {
                int k = (_newest - i + Capacity) % Capacity;
                if (now - _times[k] > window + TimeEpsilon) break;
                sum += _heads[k];
                n++;
            }
            var mean = sum / n;
            float total = 0f;
            for (int i = 0; i < n; i++)
            {
                int k = (_newest - i + Capacity) % Capacity;
                total += Vector3.Distance(_heads[k], mean);
            }
            return total / n;
        }

        sealed class GestureTracker
        {
            double _poseStart = double.NaN;
            bool _wasStill;
            double _lastStillTime;
            float _hold;
            bool _latched;
            double _outSince = double.NaN;

            public HeadGestureStatus Status;

            public void Reset()
            {
                _poseStart = double.NaN;
                _wasStill = false;
                _hold = 0f;
                _latched = false;
                _outSince = double.NaN;
                Status = default;
            }

            public bool Update(double time, bool inPose, float headSpread, HeadGestureSettings s)
            {
                var status = new HeadGestureStatus { InPose = inPose };
                UpdateRelease(time, inPose, s);

                if (!inPose)
                {
                    _poseStart = double.NaN;
                    return Hold(time, ref status, s);
                }

                if (double.IsNaN(_poseStart))
                    _poseStart = time;
                // 動作に入る途中の揺れを数えないよう、動作に入ってから 1 窓ぶん待ってから見る。
                status.IsStill = time - _poseStart >= s.stillWindowSeconds - TimeEpsilon
                    && headSpread < s.headSpreadMax;
                return Hold(time, ref status, s);
            }

            /// <summary>止まっていれば続きの時間を足し、決めた秒数に届いたら反応する。</summary>
            bool Hold(double time, ref HeadGestureStatus status, HeadGestureSettings s)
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

            bool Finish(ref HeadGestureStatus status, bool fired)
            {
                status.HoldSeconds = _hold;
                status.Latched = _latched;
                Status = status;
                return fired;
            }

            void UpdateRelease(double time, bool inPose, HeadGestureSettings s)
            {
                if (inPose)
                {
                    _outSince = double.NaN;
                    return;
                }
                if (double.IsNaN(_outSince))
                    _outSince = time;
                if (_latched && time - _outSince >= s.releaseSeconds - TimeEpsilon)
                    _latched = false;
            }
        }
    }
}
