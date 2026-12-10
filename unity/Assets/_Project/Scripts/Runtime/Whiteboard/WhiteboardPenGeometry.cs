using UnityEngine;

namespace KomariAR.Whiteboard
{
    /// <summary>
    /// 親指・人差し指・中指の 3 本指をくっつけるジェスチャーをヒステリシス付きで判定する。
    /// 3 つの指先同士の最大距離が入りしきい値未満で連続フレーム数を満たすと掴み開始し、
    /// 出しきい値を超えるまで保持する（一瞬の指遮蔽は猶予秒数だけ耐える）。
    /// </summary>
    public sealed class ThreeFingerPinchDetector
    {
        public const float DefaultEnterDistanceMeters = 0.025f;
        public const float DefaultExitDistanceMeters = 0.035f;
        public const int DefaultEnterConfirmFrames = 2;
        public const float DefaultTrackingLossGraceSeconds = 0.15f;

        float m_EnterDistance = DefaultEnterDistanceMeters;
        float m_ExitDistance = DefaultExitDistanceMeters;
        int m_EnterConfirmFrames = DefaultEnterConfirmFrames;
        float m_TrackingLossGraceSeconds = DefaultTrackingLossGraceSeconds;

        bool m_IsPinched;
        int m_ConsecutiveEnterFrames;
        bool m_WasSampleMissing;
        float m_SampleMissingStartTime;
        float m_LastMaxPairDistance = float.PositiveInfinity;

        public bool isPinched => m_IsPinched;
        public float lastMaxPairDistance => m_LastMaxPairDistance;

        public void Configure(
            float enterDistance,
            float exitDistance,
            int enterConfirmFrames,
            float trackingLossGraceSeconds)
        {
            m_EnterDistance = Mathf.Max(0.005f, enterDistance);
            m_ExitDistance = Mathf.Max(m_EnterDistance, exitDistance);
            m_EnterConfirmFrames = Mathf.Max(1, enterConfirmFrames);
            m_TrackingLossGraceSeconds = Mathf.Max(0f, trackingLossGraceSeconds);
        }

        public void Reset()
        {
            m_IsPinched = false;
            m_ConsecutiveEnterFrames = 0;
            m_WasSampleMissing = false;
            m_SampleMissingStartTime = 0f;
            m_LastMaxPairDistance = float.PositiveInfinity;
        }

        /// <summary>
        /// 3 本の指先位置から現在の 3 本指掴み状態を更新する。
        /// </summary>
        public bool Evaluate(
            bool hasValidSample,
            Vector3 thumbTip,
            Vector3 indexTip,
            Vector3 middleTip,
            float currentTime)
        {
            if (!hasValidSample)
            {
                if (!m_WasSampleMissing)
                {
                    m_WasSampleMissing = true;
                    m_SampleMissingStartTime = currentTime;
                }

                if (m_IsPinched && currentTime - m_SampleMissingStartTime <= m_TrackingLossGraceSeconds)
                    return true;

                m_IsPinched = false;
                m_ConsecutiveEnterFrames = 0;
                m_LastMaxPairDistance = float.PositiveInfinity;
                return false;
            }

            m_WasSampleMissing = false;
            var d01 = Vector3.Distance(thumbTip, indexTip);
            var d02 = Vector3.Distance(thumbTip, middleTip);
            var d12 = Vector3.Distance(indexTip, middleTip);
            var maxDist = Mathf.Max(d01, Mathf.Max(d02, d12));
            m_LastMaxPairDistance = maxDist;

            if (m_IsPinched)
            {
                if (maxDist > m_ExitDistance)
                {
                    m_IsPinched = false;
                    m_ConsecutiveEnterFrames = 0;
                }
                return m_IsPinched;
            }

            if (maxDist < m_EnterDistance)
            {
                m_ConsecutiveEnterFrames++;
                if (m_ConsecutiveEnterFrames >= m_EnterConfirmFrames)
                    m_IsPinched = true;
            }
            else
            {
                m_ConsecutiveEnterFrames = 0;
            }

            return m_IsPinched;
        }
    }

    /// <summary>
    /// ペン把持・線消しで使う幾何計算ヘルパー（ヒープ確保なし）。
    /// </summary>
    public static class WhiteboardGeometry
    {
        /// <summary>
        /// 3D 空間で点と線分の最短距離を求める。
        /// </summary>
        public static float DistancePointToSegment(Vector3 point, Vector3 segA, Vector3 segB)
        {
            var ab = segB - segA;
            var abSqr = ab.sqrMagnitude;
            if (abSqr < 1e-10f)
                return Vector3.Distance(point, segA);

            var t = Mathf.Clamp01(Vector3.Dot(point - segA, ab) / abSqr);
            var closest = segA + ab * t;
            return Vector3.Distance(point, closest);
        }

        /// <summary>
        /// XY 平面上で点と線分の最短距離の二乗を求める（消しゴム判定用）。
        /// </summary>
        public static float SqrDistancePointToSegment2D(Vector2 point, Vector2 segA, Vector2 segB)
        {
            var ab = segB - segA;
            var abSqr = ab.sqrMagnitude;
            if (abSqr < 1e-10f)
                return (point - segA).sqrMagnitude;

            var t = Mathf.Clamp01(Vector2.Dot(point - segA, ab) / abSqr);
            var diff = point - (segA + ab * t);
            return diff.sqrMagnitude;
        }
    }
}
