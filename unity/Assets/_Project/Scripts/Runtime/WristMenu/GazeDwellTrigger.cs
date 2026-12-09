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
        // 輪の外周ぎりぎりでの誤反応を防ぎ、明確に輪の中へ印を入れたときだけ進むよう半径の 0.8 倍を進入領域とする。
        [Tooltip("輪の半径に対する進入判定の割合（既定 0.8 倍以内に入ったら進み始める）")]
        [Range(0.2f, 1.5f)]
        public float EnterRadiusRatio = 0.8f;

        // 一度入ったあと輪の縁で頭や手がわずかに揺れても進み具合が戻らないよう、離脱判定は 1.0 倍（輪の外縁）まで広げる。
        [Tooltip("一度入ったあと外に出たとみなす半径の割合（既定 1.0 倍。EnterRadiusRatio 以上）")]
        [Range(0.2f, 2.0f)]
        public float ExitRadiusRatio = 1.0f;

        // 視線が横切っただけでは誤爆せず、意図して合わせたときに心地よく反応する長さとして 0.6 秒を既定にする。
        [Tooltip("印を輪の内側へ入れ続けて合図を出すまでの秒数 [秒]")]
        [Min(0.05f)]
        public float DwellSeconds = 0.6f;

        // 頭の微小な揺れやトラッキングゆらぎによる瞬間的な外れで進み具合が 0 に戻らないよう、0.1 秒の猶予を持たせる。
        [Tooltip("出る半径の外へ出ても進み具合を戻さない猶予時間 [秒]（既定 0.1 秒）")]
        [Min(0f)]
        public float ExitGraceSeconds = 0.1f;

        // 設定画面を開いた直後に視線が輪の縁で揺れてそのまま閉じてしまうのを防ぐため、発火後 1 秒間は次を出さない。
        [Tooltip("合図を出したあと次の合図を出さないクールダウン時間 [秒]（既定 1.0 秒）")]
        [Min(0f)]
        public float PostTriggerCooldownSeconds = 1.0f;
    }

    /// <summary>
    /// 視線の印が輪の内側に入ってから規定時間（既定 0.6 秒）経過したときに
    /// 1 回だけ開閉の合図を出す純粋な C# クラス。
    /// 進入半径（0.8 倍）より離脱半径（1.0 倍）を広げ、0.1 秒未満の短い外れでは進み具合を戻さない。
    /// 合図を出した後は、印が輪の外に出るか輪が消えるまで、かつクールダウン（既定 1.0 秒）経過まで次を出さない。
    /// </summary>
    public sealed class GazeDwellTrigger
    {
        const float k_Epsilon = 1e-5f;

        readonly GazeDwellSettings m_Settings;
        float m_OutElapsedSeconds;
        float m_CooldownRemaining;

        public GazeDwellTrigger(GazeDwellSettings settings = null)
        {
            m_Settings = settings ?? new GazeDwellSettings();
        }

        /// <summary>現在の設定。</summary>
        public GazeDwellSettings Settings => m_Settings;

        /// <summary>現在、視線の印が輪の判定領域（進入 0.8 倍／維持 1.0 倍）に入っているか。</summary>
        public bool IsInside { get; private set; }

        /// <summary>次回の滞留で合図を出せるラッチ状態か（発火後は外に出るか輪が消えるまで false）。</summary>
        public bool IsArmed { get; private set; } = true;

        /// <summary>現在の滞留経過時間 [秒]。</summary>
        public float ElapsedSeconds { get; private set; }

        /// <summary>円弧表示用の進捗（0〜1）。</summary>
        public float Progress { get; private set; }

        /// <summary>発火後クールダウンの残り時間 [秒]。</summary>
        public float CooldownRemaining => m_CooldownRemaining;

        /// <summary>内部状態を完全に初期化する。</summary>
        public void Reset()
        {
            IsInside = false;
            IsArmed = true;
            ElapsedSeconds = 0f;
            Progress = 0f;
            m_OutElapsedSeconds = 0f;
            m_CooldownRemaining = 0f;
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
            var dt = Mathf.Max(0f, deltaTime);
            var cooldownBefore = m_CooldownRemaining;
            if (m_CooldownRemaining > 0f)
                m_CooldownRemaining = Mathf.Max(0f, m_CooldownRemaining - dt);

            if (!ringVisible)
            {
                // 輪が消えたら滞留とラッチを戻す（クールダウンは継続し、直後の再出現での誤開閉を防ぐ）。
                IsInside = false;
                IsArmed = true;
                ElapsedSeconds = 0f;
                Progress = 0f;
                m_OutElapsedSeconds = 0f;
                return false;
            }

            var safeRadius = Mathf.Max(0f, ringRadius);
            var enterRadius = safeRadius * Mathf.Max(0f, m_Settings.EnterRadiusRatio);
            var exitRadius = safeRadius * Mathf.Max(m_Settings.EnterRadiusRatio, m_Settings.ExitRadiusRatio);

            // 空間ヒステリシス：内側判定中または外れ猶予中（進み具合が残っている間）は ExitRadius（1.0 倍）で判定し、
            // 縁での揺れ（0.9 → 1.05 → 0.95 など）で進み具合が途切れないようにする。
            var useExitRadius = IsInside || ElapsedSeconds > k_Epsilon;
            var activeThreshold = useExitRadius ? exitRadius : enterRadius;
            var insideNow = reticleOnPlane && activeThreshold > 0f && distanceFromRingCenter <= activeThreshold + k_Epsilon;
            IsInside = insideNow;

            if (!insideNow)
            {
                HandleOutside(dt);
                return false;
            }

            m_OutElapsedSeconds = 0f;

            // ラッチ未解除または発火直後のクールダウン中は滞留を進めない。
            var dwellDt = Mathf.Max(0f, dt - cooldownBefore);
            if (!IsArmed || dwellDt <= k_Epsilon)
            {
                if (!IsArmed || m_CooldownRemaining > k_Epsilon)
                {
                    ElapsedSeconds = 0f;
                    Progress = 0f;
                }
                return false;
            }

            ElapsedSeconds += dwellDt;
            if (m_Settings.DwellSeconds <= k_Epsilon || ElapsedSeconds + k_Epsilon >= m_Settings.DwellSeconds)
            {
                ElapsedSeconds = 0f;
                Progress = 1f;
                IsArmed = false;
                m_CooldownRemaining = Mathf.Max(0f, m_Settings.PostTriggerCooldownSeconds);
                return true;
            }

            Progress = Mathf.Clamp01(ElapsedSeconds / m_Settings.DwellSeconds);
            return false;
        }

        void HandleOutside(float dt)
        {
            m_OutElapsedSeconds += dt;
            var graceExceeded = m_OutElapsedSeconds + k_Epsilon >= m_Settings.ExitGraceSeconds;

            if (!IsArmed)
            {
                // 発火直後の 1 フレーム揺れで即再武装しないよう、外れ猶予を超えてから再武装する。
                ElapsedSeconds = 0f;
                Progress = 0f;
                if (graceExceeded)
                    IsArmed = true;
                return;
            }

            // 短い外れ（ExitGraceSeconds 未満）では進み具合を保持し、戻ったときに続きから進められるようにする。
            if (graceExceeded)
            {
                ElapsedSeconds = 0f;
                Progress = 0f;
            }
        }
    }

    /// <summary>
    /// 視線光線と輪の面の交差計算・骨格基準の輪の配置計算など、Unity シーンに依存しない幾何計算ユーティリティ。
    /// </summary>
    public static class WristMenuMath
    {
        const float k_MinDot = 1e-4f;
        const float k_MinVectorSqrMagnitude = 1e-8f;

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
            if (rayDirection.sqrMagnitude <= k_MinVectorSqrMagnitude || planeNormal.sqrMagnitude <= k_MinVectorSqrMagnitude)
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
        /// 手首の位置・腕の向き・手のひら法線・人差し指付け根と小指付け根の位置から、鍵の輪を置くワールド座標を求める。
        /// 横の向きは頭の位置や傾きに依存せず、手の骨格の小指側（手のひらを自分に向けたときの体の中心側）で決める。
        /// </summary>
        public static Vector3 ComputeRingPosition(
            Vector3 wristPosition,
            Vector3 wristToElbowDirection,
            Vector3 palmNormal,
            Vector3 indexProximalPosition,
            Vector3 littleProximalPosition,
            WristHandSide handSide,
            float elbowOffset,
            float inwardSideOffset,
            float palmNormalOffset)
        {
            var elbowDir = wristToElbowDirection.sqrMagnitude > k_MinVectorSqrMagnitude
                ? wristToElbowDirection.normalized
                : Vector3.down;
            var normalDir = palmNormal.sqrMagnitude > k_MinVectorSqrMagnitude
                ? palmNormal.normalized
                : Vector3.up;

            var inwardDir = ComputeInwardSideDirection(
                elbowDir,
                normalDir,
                indexProximalPosition,
                littleProximalPosition,
                handSide);

            return wristPosition
                + elbowDir * elbowOffset
                + inwardDir * inwardSideOffset
                + normalDir * palmNormalOffset;
        }

        /// <summary>
        /// 手のひら法線と腕の向きに直交する横軸を求め、
        /// 手の骨格（人差し指の付け根→小指の付け根）から小指側（手のひらを自分に向けたときの体の中心側）の単位ベクトルを返す。
        /// 頭の位置や傾きに頼らないため、手首が正中面の近くにあっても左右が入れ替わらない。
        /// </summary>
        public static Vector3 ComputeInwardSideDirection(
            Vector3 wristToElbowDirection,
            Vector3 palmNormal,
            Vector3 indexProximalPosition,
            Vector3 littleProximalPosition,
            WristHandSide handSide)
        {
            var elbowDir = wristToElbowDirection.sqrMagnitude > k_MinVectorSqrMagnitude
                ? wristToElbowDirection.normalized
                : Vector3.down;
            var normalDir = palmNormal.sqrMagnitude > k_MinVectorSqrMagnitude
                ? palmNormal.normalized
                : Vector3.up;

            var indexToLittle = littleProximalPosition - indexProximalPosition;
            var sideAxis = Vector3.Cross(normalDir, elbowDir);

            if (sideAxis.sqrMagnitude <= k_MinVectorSqrMagnitude)
            {
                // 掌法線と腕向きが平行に近い退化ケースでは、小指側ベクトルから腕方向成分を除いて使う。
                var projected = Vector3.ProjectOnPlane(indexToLittle, elbowDir);
                if (projected.sqrMagnitude > k_MinVectorSqrMagnitude)
                    return projected.normalized;

                return handSide == WristHandSide.Right ? Vector3.left : Vector3.right;
            }

            sideAxis.Normalize();

            // 左右どちらの手でも、手のひらを自分に向けたときは小指側（index→little）が体の中心側になる。
            if (indexToLittle.sqrMagnitude > k_MinVectorSqrMagnitude)
            {
                var alignment = Vector3.Dot(sideAxis, indexToLittle);
                if (Mathf.Abs(alignment) > k_MinDot)
                    return alignment >= 0f ? sideAxis : -sideAxis;
            }

            // 骨格ベクトルが退化した場合のフォールバック：左手系外積 Cross(palmNormal, elbowDir) は右手で小指側・左手で親指側を向く。
            return handSide == WristHandSide.Left ? -sideAxis : sideAxis;
        }
    }
}
