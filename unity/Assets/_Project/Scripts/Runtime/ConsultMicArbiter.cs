using System;
using Inspire.Consult.Core;

namespace KomariAR
{
    /// <summary>
    /// 相談機能と音声入力（VoiceInput）のマイク排他を抽象化する最小インタフェース。
    /// </summary>
    public interface IVoiceInputControl
    {
        bool IsListening { get; }
        bool IsBlocked { get; }
        void CancelListening();
        void SetBlocked(bool blocked);
    }

    /// <summary>
    /// 相談パネルが開いている間、チームの VoiceInput とマイクが競合しないように調停する。
    /// 相談を開いたときに VoiceInput が聞き取り中なら停止し、相談を閉じるまで新たな開始を抑止する。
    /// </summary>
    public sealed class ConsultMicArbiter : IDisposable
    {
        readonly IVoiceInputControl m_VoiceInput;

        public bool isBlockingVoiceInput { get; private set; }

        public ConsultMicArbiter(IVoiceInputControl voiceInput)
        {
            m_VoiceInput = voiceInput;
        }

        public void HandleConsultStateChanged(ConsultState state)
        {
            if (state == ConsultState.Idle)
            {
                ReleaseBlock();
                return;
            }

            if (isBlockingVoiceInput)
                return;

            isBlockingVoiceInput = true;
            m_VoiceInput?.SetBlocked(true);
            // ブロック開始時（相談開始の瞬間）にだけ聞き取り中を止める。
            m_VoiceInput?.CancelListening();
        }

        public void ReleaseBlock()
        {
            if (!isBlockingVoiceInput)
                return;

            isBlockingVoiceInput = false;
            m_VoiceInput?.SetBlocked(false);
        }

        public void Dispose()
        {
            ReleaseBlock();
        }
    }
}
