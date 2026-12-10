using UnityEngine;

namespace KomariAR.FistGrab
{
    /// <summary>
    /// グー判定に必要な片手の関節位置（XR Hands の 1 フレーム分のスナップショット）。
    /// Unity のシーンや XRHandSubsystem に依存しない値型として切り出している。
    /// </summary>
    public readonly struct FistHandSample
    {
        public readonly Vector3 wrist;
        public readonly Vector3 palm;
        public readonly Vector3 middleProximal;
        public readonly Vector3 indexTip;
        public readonly Vector3 middleTip;
        public readonly Vector3 ringTip;
        public readonly Vector3 littleTip;

        public FistHandSample(
            Vector3 wrist,
            Vector3 palm,
            Vector3 middleProximal,
            Vector3 indexTip,
            Vector3 middleTip,
            Vector3 ringTip,
            Vector3 littleTip)
        {
            this.wrist = wrist;
            this.palm = palm;
            this.middleProximal = middleProximal;
            this.indexTip = indexTip;
            this.middleTip = middleTip;
            this.ringTip = ringTip;
            this.littleTip = littleTip;
        }
    }

    /// <summary>
    /// 人差し指〜小指の 4 本が曲がって手のひらの近くにある状態を「グー」と判定する純粋 C# クラス。
    /// 各指先と手のひら中心の距離を、手の大きさ（手首〜中指の付け根）で正規化して個人差を吸収する。
    /// つまむ形（親指と人差し指だけ閉じ、中指〜小指が開いている形）は 4 本すべてがしきい値内に収まらないためグーにならない。
    /// </summary>
    public sealed class FistGestureDetector
    {
        // 手の大きさ（手首〜中指付け根: 成人で約 8.5〜10cm）に対する「指先〜手のひら中心」の比率。
        // 開いた手では小指でも約 1.15〜1.30、人差し指〜薬指は約 1.30〜1.55 になる。
        // つまむ形では中指〜小指が開いたままなので最大比率は 1.15 以上になる。
        // 握ったグーでは約 0.40〜0.75 に収まるため、PICO のハンドトラッキングで指が隠れたときの
        // わずかな推定の甘さも許容できるよう、入り側のしきい値を 0.85 にしている。
        public const float DefaultEnterThreshold = 0.85f;

        // 離し側のしきい値。入り側より 0.20 大きくしてヒステリシスを持たせ、
        // 握り続けている最中のトラッキング揺れで掴みが途切れないようにしつつ、
        // 投げるために手を開き始めた瞬間に素早く離れる値（1.05）にしている。
        public const float DefaultExitThreshold = 1.05f;

        // 1 フレームだけのトラッキング誤検出で誤掴みしないよう、2 フレーム連続で満たしたときにグーへ遷移する。
        public const int DefaultEnterConfirmFrames = 2;

        // 異常な関節データによるゼロ除算を防ぐための最小の手の大きさ [m]。
        public const float DefaultMinHandSize = 0.02f;

        float m_EnterThreshold;
        float m_ExitThreshold;
        int m_EnterConfirmFrames;
        float m_MinHandSize;
        int m_ConsecutiveEnterFrames;

        public bool isFist { get; private set; }
        public float lastMaxNormalizedDistance { get; private set; } = float.PositiveInfinity;

        public float enterThreshold => m_EnterThreshold;
        public float exitThreshold => m_ExitThreshold;
        public int enterConfirmFrames => m_EnterConfirmFrames;

        public FistGestureDetector(
            float enterThreshold = DefaultEnterThreshold,
            float exitThreshold = DefaultExitThreshold,
            int enterConfirmFrames = DefaultEnterConfirmFrames,
            float minHandSize = DefaultMinHandSize)
        {
            Configure(enterThreshold, exitThreshold, enterConfirmFrames, minHandSize);
        }

        /// <summary>しきい値と連続フレーム数を更新する（ヒステリシスが逆転しないよう下限を補正する）。</summary>
        public void Configure(
            float enterThreshold,
            float exitThreshold,
            int enterConfirmFrames,
            float minHandSize = DefaultMinHandSize)
        {
            m_EnterThreshold = Mathf.Max(0.05f, enterThreshold);
            m_ExitThreshold = Mathf.Max(m_EnterThreshold, exitThreshold);
            m_EnterConfirmFrames = Mathf.Max(1, enterConfirmFrames);
            m_MinHandSize = Mathf.Max(1e-4f, minHandSize);
        }

        /// <summary>トラッキング喪失時などに内部状態をリセットして非グー状態へ戻す。</summary>
        public void Reset()
        {
            isFist = false;
            m_ConsecutiveEnterFrames = 0;
            lastMaxNormalizedDistance = float.PositiveInfinity;
        }

        /// <summary>
        /// 1 フレーム分の関節位置を評価し、現在グー状態かどうかを返す。
        /// </summary>
        public bool Evaluate(in FistHandSample sample)
        {
            var handSize = Vector3.Distance(sample.wrist, sample.middleProximal);
            if (handSize < m_MinHandSize)
            {
                Reset();
                return false;
            }

            var invHandSize = 1f / handSize;
            var indexRatio = Vector3.Distance(sample.indexTip, sample.palm) * invHandSize;
            var middleRatio = Vector3.Distance(sample.middleTip, sample.palm) * invHandSize;
            var ringRatio = Vector3.Distance(sample.ringTip, sample.palm) * invHandSize;
            var littleRatio = Vector3.Distance(sample.littleTip, sample.palm) * invHandSize;

            var maxRatio = Mathf.Max(Mathf.Max(indexRatio, middleRatio), Mathf.Max(ringRatio, littleRatio));
            lastMaxNormalizedDistance = maxRatio;

            if (!isFist)
            {
                if (maxRatio <= m_EnterThreshold)
                {
                    m_ConsecutiveEnterFrames++;
                    if (m_ConsecutiveEnterFrames >= m_EnterConfirmFrames)
                        isFist = true;
                }
                else
                {
                    m_ConsecutiveEnterFrames = 0;
                }
            }
            else if (maxRatio > m_ExitThreshold)
            {
                isFist = false;
                m_ConsecutiveEnterFrames = 0;
            }

            return isFist;
        }
    }
}
