using System;

namespace KomariAR
{
    /// <summary>
    /// 相談開始前の 2 項目同意（「マイクを使う」「相談中の音声をこの PC へ送る」）をメモリ上のみで管理する。
    /// 起動時の 1 回の同意（ConsultWindowBridge.AcceptConsent）で 2 項目をまとめて満たす。
    /// ディスクや PlayerPrefs には保存せず、起動のたびに初期値（未同意）から開始する。
    /// </summary>
    public sealed class ConsultConsentGate
    {
        public bool micConsent { get; private set; }
        public bool sendToPcConsent { get; private set; }
        public bool canProceed => micConsent && sendToPcConsent;

        public event Action<bool> canProceedChanged;

        public void SetMicConsent(bool granted)
        {
            if (micConsent == granted)
                return;

            var prev = canProceed;
            micConsent = granted;
            NotifyIfChanged(prev);
        }

        public void SetSendToPcConsent(bool granted)
        {
            if (sendToPcConsent == granted)
                return;

            var prev = canProceed;
            sendToPcConsent = granted;
            NotifyIfChanged(prev);
        }

        public void Reset()
        {
            var prev = canProceed;
            micConsent = false;
            sendToPcConsent = false;
            NotifyIfChanged(prev);
        }

        void NotifyIfChanged(bool previousCanProceed)
        {
            if (previousCanProceed != canProceed)
                canProceedChanged?.Invoke(canProceed);
        }
    }
}
