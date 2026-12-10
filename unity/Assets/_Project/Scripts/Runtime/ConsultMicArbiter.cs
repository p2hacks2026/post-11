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
    /// 独り言の継続聞き取りを外部マイク使用者（相談・VoiceInput）と調停するための最小インタフェース。
    /// </summary>
    public interface IMonologueListenControl
    {
        void SetPausedByConsult(bool paused);
        void SetPausedByVoiceInput(bool paused);
    }

    /// <summary>
    /// 相談・VoiceInput・独り言の聞き取りの間でマイクが競合しないように調停する。
    /// ・相談が開いている間は VoiceInput を停止・抑止し、独り言の送信も一時停止する。
    /// ・VoiceInput が聞き取り中の間も独り言の送信を一時停止し、終了後に再開する。
    /// </summary>
    public sealed class ConsultMicArbiter : IDisposable
    {
        readonly IVoiceInputControl m_VoiceInput;
        readonly IMonologueListenControl m_MonologueListen;
        bool m_IsVoiceInputListening;

        public bool isBlockingVoiceInput { get; private set; }
        public bool isVoiceInputListening => m_IsVoiceInputListening;
        public bool isPausingMonologue => isBlockingVoiceInput || m_IsVoiceInputListening;

        public ConsultMicArbiter(IVoiceInputControl voiceInput)
            : this(voiceInput, null)
        {
        }

        public ConsultMicArbiter(IVoiceInputControl voiceInput, IMonologueListenControl monologueListen)
        {
            m_VoiceInput = voiceInput;
            m_MonologueListen = monologueListen;
        }

        public void HandleConsultStateChanged(ConsultState state)
        {
            if (state == ConsultState.Idle)
            {
                ReleaseConsultBlock();
                return;
            }

            if (isBlockingVoiceInput)
                return;

            isBlockingVoiceInput = true;
            // 相談のマイク開始より先に独り言を止め、VoiceInput 解除通知で誤って再開されないよう先に相談フラグを立てる。
            m_MonologueListen?.SetPausedByConsult(true);
            m_VoiceInput?.SetBlocked(true);
            // ブロック開始時（相談開始の瞬間）にだけ聞き取り中を止める。
            m_VoiceInput?.CancelListening();
        }

        public void HandleVoiceInputListeningChanged(bool isListening)
        {
            if (m_IsVoiceInputListening == isListening)
                return;

            m_IsVoiceInputListening = isListening;
            m_MonologueListen?.SetPausedByVoiceInput(isListening);
        }

        /// <summary>
        /// 独り言の一時停止を外さずに、相談中・VoiceInput 聞き取り中の状態を新しい調停へ引き継ぐ。
        /// 旧 VoiceInput のブロックだけを解除し、独り言側の一時停止はそのまま維持する。
        /// </summary>
        public ConsultMicArbiter TransferTo(
            IVoiceInputControl nextVoiceInput,
            IMonologueListenControl nextMonologueListen)
        {
            var wasBlockingVoiceInput = isBlockingVoiceInput;
            var wasVoiceInputListening = m_IsVoiceInputListening;
            var isSameVoiceInput = Equals(m_VoiceInput, nextVoiceInput);
            var hadMonologueControl = m_MonologueListen != null;

            if (wasBlockingVoiceInput)
            {
                isBlockingVoiceInput = false;
                if (!isSameVoiceInput)
                    m_VoiceInput?.SetBlocked(false);
            }

            m_IsVoiceInputListening = false;

            var next = new ConsultMicArbiter(nextVoiceInput, nextMonologueListen);
            next.AdoptTransferredState(
                isConsultActive: wasBlockingVoiceInput,
                isVoiceInputListening: wasVoiceInputListening,
                isSameVoiceInput: isSameVoiceInput,
                isMonologueAlreadyPaused: hadMonologueControl);
            return next;
        }

        public void ReleaseBlock()
        {
            ReleaseConsultBlock();

            if (!m_IsVoiceInputListening)
                return;

            m_IsVoiceInputListening = false;
            m_MonologueListen?.SetPausedByVoiceInput(false);
        }

        public void Dispose()
        {
            ReleaseBlock();
        }

        void AdoptTransferredState(
            bool isConsultActive,
            bool isVoiceInputListening,
            bool isSameVoiceInput,
            bool isMonologueAlreadyPaused)
        {
            isBlockingVoiceInput = isConsultActive;
            m_IsVoiceInputListening = isVoiceInputListening;

            if (!isMonologueAlreadyPaused)
            {
                if (isConsultActive)
                    m_MonologueListen?.SetPausedByConsult(true);
                if (isVoiceInputListening)
                    m_MonologueListen?.SetPausedByVoiceInput(true);
            }

            if (isConsultActive && !isSameVoiceInput)
            {
                m_VoiceInput?.SetBlocked(true);
                m_VoiceInput?.CancelListening();
            }
        }

        void ReleaseConsultBlock()
        {
            if (!isBlockingVoiceInput)
                return;

            isBlockingVoiceInput = false;
            m_VoiceInput?.SetBlocked(false);
            m_MonologueListen?.SetPausedByConsult(false);
        }
    }
}
