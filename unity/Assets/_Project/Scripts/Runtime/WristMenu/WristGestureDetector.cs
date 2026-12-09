using System;
using UnityEngine;

namespace KomariAR.WristMenu
{
    /// <summary>輪を出している手の左右。</summary>
    public enum WristHandSide
    {
        None = 0,
        Left = 1,
        Right = 2,
    }

    /// <summary>1 本の指の関節位置（ワールド空間）。</summary>
    public struct FingerJointPositions
    {
        public Vector3 Proximal;
        public Vector3 Intermediate;
        public Vector3 Distal;
        public Vector3 Tip;

        public FingerJointPositions(Vector3 proximal, Vector3 intermediate, Vector3 distal, Vector3 tip)
        {
            Proximal = proximal;
            Intermediate = intermediate;
            Distal = distal;
            Tip = tip;
        }
    }

    /// <summary>1 フレーム分の片手の関節データ（ワールド空間）。</summary>
    public struct WristHandSample
    {
        public bool IsTracked;
        public Vector3 WristPosition;
        public Vector3 PalmPosition;

        /// <summary>手のひらの面から外向き（内側）を指す法線ベクトル。</summary>
        public Vector3 PalmNormal;

        /// <summary>手首から肘の方へ向かう方向ベクトル。</summary>
        public Vector3 WristToElbowDirection;

        public FingerJointPositions Index;
        public FingerJointPositions Middle;
        public FingerJointPositions Ring;
        public FingerJointPositions Little;

        public bool HasThumbTip;
        public Vector3 ThumbTipPosition;
    }

    /// <summary>1 フレーム分の頭（カメラ）の位置と向き（ワールド空間）。</summary>
    public struct HeadPoseSample
    {
        public Vector3 Position;
        public Vector3 Forward;
        public Vector3 Up;

        public HeadPoseSample(Vector3 position, Vector3 forward, Vector3 up)
        {
            Position = position;
            Forward = forward;
            Up = up;
        }
    }

    /// <summary>
    /// 手首メニューを出すジェスチャー判定のしきい値設定。
    /// すべての値をインスペクターから調整できる。
    /// </summary>
    [Serializable]
    public class WristGestureSettings
    {
        // 自然に開いた手では各指の伸び率（手のひら中心〜指先の直線距離 / 骨の折れ線長）が約 0.85〜0.98 になる。
        // 一方、グーでは約 0.30〜0.55、人差し指を丸めたピンチでは約 0.55〜0.72 に下がるため、
        // 表示開始は 0.78 とし、軽く力を抜いて開いた手でも反応しつつ握り・つまみを弾く。
        [Header("手の開き判定")]
        [Tooltip("輪を出すために必要な各指（人差し指〜小指）の伸び割合の下限（0〜1）")]
        [Range(0.4f, 0.98f)]
        public float ShowMinFingerExtension = 0.78f;

        // 表示中に指先が少し緩んでもちらつかないよう、非表示判定の伸び割合は 0.10 だけ余裕を持たせる。
        [Tooltip("輪を出し続けるために必要な各指の伸び割合の下限（ちらつき防止のヒステリシス）")]
        [Range(0.3f, 0.95f)]
        public float HideMinFingerExtension = 0.68f;

        // PICO OS のシステムメニュー操作（手のひらを見てつまむ）と競合しないよう、
        // 親指先と人差し指先の距離が 4 cm 未満のつまみ姿勢は明確に除外する（開いた手では通常 7〜12 cm）。
        [Tooltip("親指先と人差し指先がこの距離未満ならつまむ形とみなし輪を出さない [m]")]
        [Min(0f)]
        public float MinPinchSeparation = 0.04f;

        // 手のひらを自分へ向けたときの自然な傾きを許容しつつ、外向き・横向きでの誤反応を防ぐため 50° を基準にする。
        [Header("手のひらの向き判定 [度]")]
        [Tooltip("輪を出すときの、手のひら法線と手首→頭方向の最大角度 [度]")]
        [Range(5f, 90f)]
        public float ShowMaxPalmAngleDeg = 50f;

        // 表示後に少し手首を返しても輪が消えないよう、消すときは 65° まで余裕を持たせる。
        [Tooltip("輪を消すときの、手のひら法線と手首→頭方向の許容角度 [度]")]
        [Range(5f, 120f)]
        public float HideMaxPalmAngleDeg = 65f;

        // 頭を明確に手首へ向けたときだけ反応させ、作業中に視野の端へ手が入っただけでは出さないため 30° にする。
        [Header("頭の視線向き判定 [度]")]
        [Tooltip("輪を出すときの、頭の正面と頭→手首方向の最大角度 [度]")]
        [Range(5f, 90f)]
        public float ShowMaxGazeAngleDeg = 30f;

        // 輪が出てから手首の少し下にある鍵マークへ視線を移す際、視線角が数度広がるため 40° まで余裕を持たせる。
        [Tooltip("輪を消すときの、頭の正面と頭→手首方向の許容角度 [度]")]
        [Range(5f, 120f)]
        public float HideMaxGazeAngleDeg = 40f;

        // 手を横切っただけの一瞬の通過で出ないよう 0.3 秒の継続を要求する。
        [Header("持続時間 [秒]")]
        [Tooltip("表示条件をこの秒数連続で満たしたら輪を出す [秒]")]
        [Min(0f)]
        public float ShowHoldSeconds = 0.3f;

        // トラッキングの瞬断や境界角度での揺れで輪が点滅しないよう、0.2 秒連続で外れてから消す。
        [Tooltip("非表示条件がこの秒数連続で続いたら輪を消す [秒]")]
        [Min(0f)]
        public float HideGraceSeconds = 0.2f;
    }

    /// <summary>
    /// 手首の鍵マーク（輪）を出すかどうかを判定する純粋な C# クラス。
    /// 左右どちらの手でも反応し、両方同時に条件を満たした場合は先に条件を満たした方を使う。
    /// Unity の実行ループに依存しないため、EditMode テストから直接検証できる。
    /// </summary>
    public sealed class WristGestureDetector
    {
        const float k_MinVectorSqrMagnitude = 1e-8f;
        const float k_Epsilon = 1e-5f;

        struct HandTimerState
        {
            public float ShowElapsed;
            public float HideElapsed;
        }

        readonly WristGestureSettings m_Settings;
        HandTimerState m_LeftState;
        HandTimerState m_RightState;

        public WristGestureDetector(WristGestureSettings settings = null)
        {
            m_Settings = settings ?? new WristGestureSettings();
        }

        /// <summary>現在、設定開閉用の輪を出すべき状態か。</summary>
        public bool IsVisible => ActiveHand != WristHandSide.None;

        /// <summary>現在、輪を出している側の手。非表示のときは <see cref="WristHandSide.None"/>。</summary>
        public WristHandSide ActiveHand { get; private set; } = WristHandSide.None;

        /// <summary>現在の設定。</summary>
        public WristGestureSettings Settings => m_Settings;

        /// <summary>内部の経過時間と表示状態を初期化する。</summary>
        public void Reset()
        {
            ActiveHand = WristHandSide.None;
            m_LeftState = default;
            m_RightState = default;
        }

        /// <summary>片手のみを評価して状態を更新する（単体テストや片手限定の呼び出し用）。</summary>
        public bool Update(WristHandSample hand, HeadPoseSample head, float deltaTime)
        {
            return Update(hand, default, head, deltaTime);
        }

        /// <summary>
        /// 左右の手と頭の姿勢・経過時間を受け取り、輪を出すべき状態を更新して返す。
        /// 両手とも条件を満たした場合は、先に 0.3 秒の継続を満たした方を優先する。
        /// </summary>
        public bool Update(WristHandSample leftHand, WristHandSample rightHand, HeadPoseSample head, float deltaTime)
        {
            var dt = Mathf.Max(0f, deltaTime);

            if (ActiveHand == WristHandSide.Left)
            {
                UpdateActiveHand(leftHand, head, dt, ref m_LeftState);
                return IsVisible;
            }

            if (ActiveHand == WristHandSide.Right)
            {
                UpdateActiveHand(rightHand, head, dt, ref m_RightState);
                return IsVisible;
            }

            // 非表示時は左右それぞれの継続時間を進め、先に規定時間へ達した手を採用する。
            var leftReady = AdvanceShowTimer(leftHand, head, dt, ref m_LeftState);
            var rightReady = AdvanceShowTimer(rightHand, head, dt, ref m_RightState);

            if (leftReady && rightReady)
            {
                // 同フレームに両方到達した場合は、経過時間が長い方（同値なら左手）を選ぶ。
                ActivateHand(m_RightState.ShowElapsed > m_LeftState.ShowElapsed
                    ? WristHandSide.Right
                    : WristHandSide.Left);
            }
            else if (leftReady)
            {
                ActivateHand(WristHandSide.Left);
            }
            else if (rightReady)
            {
                ActivateHand(WristHandSide.Right);
            }

            return IsVisible;
        }

        /// <summary>
        /// 指の伸び割合（0〜1）を返す。
        /// 手のひら中心から指先までの直線距離を、手のひら中心→各関節→指先の折れ線長で割った値。
        /// 手の大きさの個人差に左右されず、開いた手は 1 に近く、グーやつまみでは小さく出る。
        /// </summary>
        public static float ComputeFingerExtensionRatio(Vector3 palmPosition, FingerJointPositions finger)
        {
            var boneChainLength =
                Vector3.Distance(palmPosition, finger.Proximal) +
                Vector3.Distance(finger.Proximal, finger.Intermediate) +
                Vector3.Distance(finger.Intermediate, finger.Distal) +
                Vector3.Distance(finger.Distal, finger.Tip);

            if (boneChainLength <= k_Epsilon)
                return 0f;

            var directDistance = Vector3.Distance(palmPosition, finger.Tip);
            return Mathf.Clamp01(directDistance / boneChainLength);
        }

        /// <summary>指定した手の姿勢が、表示開始または維持の条件を満たしているか判定する。</summary>
        public bool EvaluatePose(WristHandSample hand, HeadPoseSample head, bool useHideHysteresis)
        {
            if (!hand.IsTracked)
                return false;

            var minExtension = useHideHysteresis
                ? Mathf.Min(m_Settings.ShowMinFingerExtension, m_Settings.HideMinFingerExtension)
                : m_Settings.ShowMinFingerExtension;
            var maxPalmAngle = useHideHysteresis
                ? Mathf.Max(m_Settings.ShowMaxPalmAngleDeg, m_Settings.HideMaxPalmAngleDeg)
                : m_Settings.ShowMaxPalmAngleDeg;
            var maxGazeAngle = useHideHysteresis
                ? Mathf.Max(m_Settings.ShowMaxGazeAngleDeg, m_Settings.HideMaxGazeAngleDeg)
                : m_Settings.ShowMaxGazeAngleDeg;

            if (!IsHandOpen(hand, minExtension, m_Settings.MinPinchSeparation))
                return false;

            var wristToHead = head.Position - hand.WristPosition;
            if (wristToHead.sqrMagnitude <= k_MinVectorSqrMagnitude)
                return false;
            if (hand.PalmNormal.sqrMagnitude <= k_MinVectorSqrMagnitude)
                return false;
            if (head.Forward.sqrMagnitude <= k_MinVectorSqrMagnitude)
                return false;

            var palmAngle = Vector3.Angle(hand.PalmNormal, wristToHead);
            if (palmAngle > maxPalmAngle)
                return false;

            var headToWrist = -wristToHead;
            var gazeAngle = Vector3.Angle(head.Forward, headToWrist);
            if (gazeAngle > maxGazeAngle)
                return false;

            return true;
        }

        static bool IsHandOpen(WristHandSample hand, float minExtension, float minPinchSeparation)
        {
            // つまむ形（PICO OS のシステムメニュー操作と競合する姿勢）を確実に除外する。
            if (hand.HasThumbTip && minPinchSeparation > 0f)
            {
                var pinchDistance = Vector3.Distance(hand.ThumbTipPosition, hand.Index.Tip);
                if (pinchDistance < minPinchSeparation)
                    return false;
            }

            return ComputeFingerExtensionRatio(hand.PalmPosition, hand.Index) >= minExtension
                && ComputeFingerExtensionRatio(hand.PalmPosition, hand.Middle) >= minExtension
                && ComputeFingerExtensionRatio(hand.PalmPosition, hand.Ring) >= minExtension
                && ComputeFingerExtensionRatio(hand.PalmPosition, hand.Little) >= minExtension;
        }

        bool AdvanceShowTimer(WristHandSample hand, HeadPoseSample head, float dt, ref HandTimerState state)
        {
            if (EvaluatePose(hand, head, useHideHysteresis: false))
            {
                state.ShowElapsed += dt;
                return state.ShowElapsed + k_Epsilon >= m_Settings.ShowHoldSeconds;
            }

            state.ShowElapsed = 0f;
            return false;
        }

        void UpdateActiveHand(WristHandSample hand, HeadPoseSample head, float dt, ref HandTimerState state)
        {
            if (EvaluatePose(hand, head, useHideHysteresis: true))
            {
                state.HideElapsed = 0f;
                return;
            }

            state.HideElapsed += dt;
            if (state.HideElapsed + k_Epsilon >= m_Settings.HideGraceSeconds)
            {
                Reset();
            }
        }

        void ActivateHand(WristHandSide side)
        {
            ActiveHand = side;
            m_LeftState = default;
            m_RightState = default;
        }
    }
}
