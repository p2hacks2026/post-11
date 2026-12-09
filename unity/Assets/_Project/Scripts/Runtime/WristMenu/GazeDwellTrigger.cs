using System;
using UnityEngine;

namespace KomariAR.WristMenu
{
    /// <summary>
    /// 視線の印を輪の中へ入れて設定を開閉するためのしきい値設定。
    /// </summary>
    [Serializable]
    public class GazeDwellSettings
    {
        // 輪の外周ぎりぎりでの誤反応を防ぎ、明確に輪の中へ印を入れたときだけ進むよう半径の 0.8 倍を判定領域とする。
        [Tooltip("輪の半径に対する判定領域の割合（既定 0.8 倍以内に入ったら進み始める）")]
        [Range(0.2f, 1.5f)]
        public float EnterRadiusRatio = 0.8f;

        // 視線が横切っただけでは誤爆せず、意図して合わせたときに心地よく反応する長さとして 0.6 秒を既定にする。
        [Tooltip("印を輪の内側へ入れ続けて合図を出すまでの秒数 [秒]")]
        [Min(0.05f)]
        public float DwellSeconds = 0.6f;
    }

    /// <summary>
    /// 視線の印が輪の内側に入ってから規定時間（既定 0.6 秒）経過したときに
    /// 1 回だけ開閉の合図を出す純粋な C# クラス。
    /// 合図を出した後は、印が輪の外に出るか輪が消えるまで次を出さない。
    /// </summary>
    public sealed class GazeDwellTrigger
    {
        const float k_Epsilon = 1e-5f;

        readonly GazeDwellSettings m_Settings;

        public GazeDwellTrigger(GazeDwellSettings settings = null)
        {
            m_Settings = settings ?? new GazeDwellSettings();
        }

        /// <summary>現在の設定。</summary>
        public GazeDwellSettings Settings => m_Settings;

        /// <summary>現在、視線の印が輪の判定領域（半径 × 0.8 以内）に入っているか。</summary>
        public bool IsInside { get; private set; }

        /// <summary>次回の滞留で合図を出せる状態か（発火後は外に出るか輪が消えるまで false）。</summary>
        public bool IsArmed { get; private set; } = true;

        /// <summary>現在の滞留経過時間 [秒]。</summary>
        public float ElapsedSeconds { get; private set; }

        /// <summary>円弧表示用の進捗（0〜1）。</summary>
        public float Progress { get; private set; }

        /// <summary>内部状態をリセットする。</summary>
        public void Reset()
        {
            IsInside = false;
            IsArmed = true;
            ElapsedSeconds = 0f;
            Progress = 0f;
        }

        /// <summary>
        /// 1 フレーム分の判定を進め、このフレームで合図を出すべきなら true を返す。
        /// </summary>
        public bool Update(
            bool ringVisible,
            bool reticleOnPlane,
            float distanceFromRingCenter,
            float ringRadius,
            float deltaTime)
        {
            if (!ringVisible)
            {
                Reset();
                return false;
            }

            var enterRadius = Mathf.Max(0f, ringRadius) * Mathf.Max(0f, m_Settings.EnterRadiusRatio);
            var inside = reticleOnPlane && enterRadius > 0f && distanceFromRingCenter <= enterRadius + k_Epsilon;
            IsInside = inside;

            if (!inside)
            {
                // 0.6 秒の前に外れたら進み具合を戻す。発火後に外へ出た場合もここで再武装する。
                ElapsedSeconds = 0f;
                Progress = 0f;
                IsArmed = true;
                return false;
            }

            if (!IsArmed)
            {
                // 連続で開閉しないよう、一度出した後は外に出るか輪が消えるまで待機する。
                ElapsedSeconds = 0f;
                Progress = 0f;
                return false;
            }

            var dt = Mathf.Max(0f, deltaTime);
            ElapsedSeconds += dt;

            if (m_Settings.DwellSeconds <= k_Epsilon || ElapsedSeconds + k_Epsilon >= m_Settings.DwellSeconds)
            {
                Progress = 1f;
                IsArmed = false;
                return true;
            }

            Progress = Mathf.Clamp01(ElapsedSeconds / m_Settings.DwellSeconds);
            return false;
        }
    }

    /// <summary>
    /// 視線光線と輪の面の交差計算など、Unity シーンに依存しない幾何計算ユーティリティ。
    /// </summary>
    public static class WristMenuMath
    {
        const float k_MinDot = 1e-4f;

        /// <summary>0〜1 の値を滑らかな S 字曲線（SmoothStep）へ変換する。</summary>
        public static float SmoothStep01(float value)
        {
            var clamped = Mathf.Clamp01(value);
            return clamped * clamped * (3f - 2f * clamped);
        }

        /// <summary>
        /// 頭の正面光線（rayOrigin + t * rayDirection, t &gt; 0）と、
        /// 輪の面（planeOrigin, planeNormal）の交点を求める。
        /// 光線が面に対して平行または背面側（頭の後方・面の裏側）を向いている場合は false を返す。
        /// </summary>
        public static bool TryIntersectRingPlane(
            Vector3 rayOrigin,
            Vector3 rayDirection,
            Vector3 planeOrigin,
            Vector3 planeNormal,
            out Vector3 hitPoint)
        {
            hitPoint = Vector3.zero;
            if (rayDirection.sqrMagnitude <= 1e-8f || planeNormal.sqrMagnitude <= 1e-8f)
                return false;

            var dir = rayDirection.normalized;
            var normal = planeNormal.normalized;

            // 面は頭の方（normal 側）を向いているため、頭から面へ向かう光線との内積は負になる。
            var denom = Vector3.Dot(dir, normal);
            if (denom >= -k_MinDot)
                return false;

            var t = Vector3.Dot(planeOrigin - rayOrigin, normal) / denom;
            if (t <= 0f)
                return false;

            hitPoint = rayOrigin + dir * t;
            return true;
        }

        /// <summary>
        /// 手首の位置・腕の向き・手のひら法線・頭の位置と右方向から、鍵の輪を置くワールド座標を求める。
        /// 横の向きは、手のひら法線と腕の向きに直交する軸のうち、体の中心（頭の真下の面）へ近づく側を毎フレーム選ぶ。
        /// </summary>
        public static Vector3 ComputeRingPosition(
            Vector3 wristPosition,
            Vector3 wristToElbowDirection,
            Vector3 palmNormal,
            Vector3 headPosition,
            Vector3 headRight,
            WristHandSide handSide,
            float elbowOffset,
            float inwardSideOffset,
            float palmNormalOffset)
        {
            var elbowDir = wristToElbowDirection.sqrMagnitude > 1e-8f
                ? wristToElbowDirection.normalized
                : Vector3.down;
            var normalDir = palmNormal.sqrMagnitude > 1e-8f
                ? palmNormal.normalized
                : Vector3.up;

            var inwardDir = ComputeInwardSideDirection(
                wristPosition,
                elbowDir,
                normalDir,
                headPosition,
                headRight,
                handSide);

            return wristPosition
                + elbowDir * elbowOffset
                + inwardDir * inwardSideOffset
                + normalDir * palmNormalOffset;
        }

        /// <summary>
        /// 手のひら法線と腕の向きに直交する横軸を求め、
        /// 頭の右方向と手首→頭の向きから「体の中心（頭の真下の面）に近づく側」の単位ベクトルを返す。
        /// </summary>
        public static Vector3 ComputeInwardSideDirection(
            Vector3 wristPosition,
            Vector3 wristToElbowDirection,
            Vector3 palmNormal,
            Vector3 headPosition,
            Vector3 headRight,
            WristHandSide handSide)
        {
            var rightDir = headRight.sqrMagnitude > 1e-8f
                ? headRight.normalized
                : Vector3.right;

            // 手首→頭を頭の右方向へ射影し、体の中心面へ向かう横方向の符号を決める。
            // 左手（頭の左にある）なら +headRight、右手（頭の右にある）なら -headRight になる。
            var lateralToCenter = Vector3.Dot(headPosition - wristPosition, rightDir);
            Vector3 towardBodyCenter;
            if (Mathf.Abs(lateralToCenter) > 1e-4f)
            {
                towardBodyCenter = lateralToCenter > 0f ? rightDir : -rightDir;
            }
            else
            {
                // 手首が頭の真正面（中心線上）にあるときは左右の手の既定向きを使う。
                towardBodyCenter = handSide == WristHandSide.Right ? -rightDir : rightDir;
            }

            var sideAxis = Vector3.Cross(palmNormal, wristToElbowDirection);
            if (sideAxis.sqrMagnitude <= 1e-8f)
                return towardBodyCenter;

            sideAxis.Normalize();
            return Vector3.Dot(sideAxis, towardBodyCenter) >= 0f ? sideAxis : -sideAxis;
        }
    }
}
