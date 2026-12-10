using UnityEngine;

namespace KomariAR.RadialMenu
{
    /// <summary>
    /// 丸いメニューの判定に使う左手の関節位置（追跡空間の 1 フレーム分）。
    /// </summary>
    public readonly struct RadialMenuHandSample
    {
        public readonly Vector3 wrist;
        public readonly Vector3 palm;
        public readonly Vector3 middleProximal;
        public readonly Vector3 thumbTip;
        public readonly Vector3 indexTip;
        public readonly Vector3 ringTip;

        public RadialMenuHandSample(
            Vector3 wrist,
            Vector3 palm,
            Vector3 middleProximal,
            Vector3 thumbTip,
            Vector3 indexTip,
            Vector3 ringTip)
        {
            this.wrist = wrist;
            this.palm = palm;
            this.middleProximal = middleProximal;
            this.thumbTip = thumbTip;
            this.indexTip = indexTip;
            this.ringTip = ringTip;
        }

        /// <summary>メニューを置く・選ぶ基準の点（親指と薬指の先の中点）。</summary>
        public Vector3 pinchPoint => (thumbTip + ringTip) * 0.5f;
    }

    /// <summary>
    /// 親指の先と薬指の先を合わせた形（メニューを出す合図）を判定する純粋 C# クラス。
    /// 出すときだけ「人差し指が伸びている」「親指と人差し指の先が離れている」も条件にして、
    /// グー（人差し指が曲がる）と、親指と人差し指のつまみ（光線のクリック）を区別する。
    /// 出したあとは親指と薬指の距離だけを見る（手を動かして選ぶ間に途切れないように）。
    /// </summary>
    public sealed class RadialMenuGesture
    {
        // 親指と薬指の先がこれより近いと合わせたとみなす [m]。
        const float k_EnterDistanceMeters = 0.02f;
        // これより離れると解除（決定）。入り側より 1 cm 広くして揺れで途切れないようにする [m]。
        const float k_ExitDistanceMeters = 0.03f;
        // 合わせた形がこの秒数続いたら出す（指が通り過ぎただけで出さない）。
        const float k_HoldSeconds = 0.1f;
        // 親指と人差し指の先がこれより近いと、光線のつまみとみなして出さない [m]。
        const float k_MinThumbIndexMeters = 0.035f;
        // 人差し指の先〜手のひらの距離 ÷ 手の大きさ。グーは 0.4〜0.75、伸ばすと 1.3 以上なので間の 1.0 にする。
        const float k_MinIndexExtensionRatio = 1.0f;
        // 手の大きさ（手首〜中指の付け根）がこれ未満の異常なデータは無視する [m]。
        const float k_MinHandSizeMeters = 0.02f;

        float m_CandidateStartTime = -1f;

        public bool isHeld { get; private set; }

        public void Reset()
        {
            isHeld = false;
            m_CandidateStartTime = -1f;
        }

        /// <summary>1 フレーム分を評価し、合わせた形が続いているかを返す。</summary>
        public bool Evaluate(in RadialMenuHandSample sample, float now)
        {
            var thumbRing = Vector3.Distance(sample.thumbTip, sample.ringTip);
            if (isHeld)
            {
                if (thumbRing > k_ExitDistanceMeters)
                    Reset();
                return isHeld;
            }

            if (!IsEnterShape(sample, thumbRing))
            {
                m_CandidateStartTime = -1f;
                return false;
            }

            if (m_CandidateStartTime < 0f)
                m_CandidateStartTime = now;
            if (now - m_CandidateStartTime >= k_HoldSeconds)
                isHeld = true;
            return isHeld;
        }

        static bool IsEnterShape(in RadialMenuHandSample sample, float thumbRing)
        {
            if (thumbRing >= k_EnterDistanceMeters)
                return false;

            var handSize = Vector3.Distance(sample.wrist, sample.middleProximal);
            if (handSize < k_MinHandSizeMeters)
                return false;

            var isIndexExtended = Vector3.Distance(sample.indexTip, sample.palm) / handSize >= k_MinIndexExtensionRatio;
            var isThumbAwayFromIndex = Vector3.Distance(sample.thumbTip, sample.indexTip) >= k_MinThumbIndexMeters;
            return isIndexExtended && isThumbAwayFromIndex;
        }
    }
}
