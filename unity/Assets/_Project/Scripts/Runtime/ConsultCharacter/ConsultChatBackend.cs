using System;
using System.Collections.Generic;
using Inspire.Consult.Core;
using Nspire.Chat;

namespace KomariAR.ConsultCharacter
{
    /// <summary>
    /// キャラクターのチャットの返事を、相談（PC のゲートウェイ）の返事で埋める。
    /// 相談は音声だけなので、発話が確定したときに <see cref="SendUtterance"/> から送る。
    /// 入力欄に打った文字はまだ扱えないので、そう返す。
    /// </summary>
    public sealed class ConsultChatBackend : NspireChatBackend
    {
        // NspireChatSession は「ごめん」で始まる失敗文だけをそのまま出す。
        const string k_TypedInputUnsupported = "ごめん、文字の入力にはまだ対応していないんだ。声で話しかけてね。";

        bool m_ExpectingUtterance;
        Action<string> m_OnDelta;
        Action<string> m_OnDone;

        /// <summary>相談の返事を待っているか。</summary>
        public bool IsWaiting => m_OnDone != null;

        /// <summary>相談で確定した発話をチャットに出し、返事を待つ。</summary>
        public void SendUtterance(NspireChatSession session, string utterance)
        {
            m_ExpectingUtterance = true;
            try
            {
                session.Send(utterance);
            }
            finally
            {
                m_ExpectingUtterance = false;
            }
        }

        public override void Send(IReadOnlyList<NspireChatMessage> history, Action<string> onDelta, Action<string> onDone)
        {
            if (!m_ExpectingUtterance)
            {
                onDone?.Invoke(k_TypedInputUnsupported);
                return;
            }

            m_OnDelta = onDelta;
            m_OnDone = onDone;
        }

        /// <summary>相談の返事が届いた。</summary>
        public void Deliver(string reply)
        {
            if (!IsWaiting)
                return;

            var onDelta = m_OnDelta;
            var onDone = m_OnDone;
            ClearCallbacks();
            if (string.IsNullOrWhiteSpace(reply))
            {
                // 空の返事は吹き出しにできない（チャットは文字のない返事を失敗として扱う）ので、やり直しを促す。
                onDone?.Invoke(ConsultTexts.TimeoutOrErrorRetry);
                return;
            }

            onDelta?.Invoke(reply);
            onDone?.Invoke(null);
        }

        /// <summary>返事が来ないまま相談が次へ進んだ（時間切れ・接続失敗など）。</summary>
        public void Fail(string message)
        {
            if (!IsWaiting)
                return;

            var onDone = m_OnDone;
            ClearCallbacks();
            onDone?.Invoke(message);
        }

        public override void Cancel() => ClearCallbacks();

        void ClearCallbacks()
        {
            m_OnDelta = null;
            m_OnDone = null;
        }
    }
}
