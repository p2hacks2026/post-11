using System;

namespace KomariAR
{
    /// <summary>
    /// 頬杖で相談を開いてよいかを決める。同意済み・待機中のときだけ開き、窓が閉じてから一定時間は開かない。
    /// 閉じた理由（自分で閉じた・無応答・エラー）は問わない。毎回 Observe で相談の状態を知らせる。
    /// </summary>
    public sealed class CheekRestGate
    {
        readonly CheekRestSettings _settings;
        bool _wasIdle = true;
        double _closedAt = double.NegativeInfinity;

        public CheekRestGate(CheekRestSettings settings)
        {
            _settings = settings ?? throw new ArgumentNullException(nameof(settings));
        }

        /// <summary>相談の状態を知らせる。待機中以外から待機中に戻った時刻を「閉じた時刻」として覚える。</summary>
        public void Observe(double time, bool isIdle)
        {
            if (isIdle && !_wasIdle)
                _closedAt = time;
            _wasIdle = isIdle;
        }

        /// <summary>閉じてから反応しない時間の残り（秒）。</summary>
        public double CooldownRemaining(double time)
        {
            return Math.Max(0.0, _closedAt + _settings.cooldownSeconds - time);
        }

        public bool CanOpen(double time, bool isIdle, bool hasConsent)
        {
            Observe(time, isIdle);
            return isIdle && hasConsent && CooldownRemaining(time) <= 0.0;
        }
    }
}
