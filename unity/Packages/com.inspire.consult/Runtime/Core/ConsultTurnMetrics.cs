using System;
using System.Globalization;
using Inspire.Consult.Protocol;

namespace Inspire.Consult.Core
{
    public sealed class ConsultTurnMetrics
    {
        public string SessionId { get; set; }
        public int TurnId { get; set; }
        public string Intent { get; set; }
        public bool Fallback { get; set; }
        public double SpeechEnd { get; set; }
        public double VadEnd { get; set; }
        public double Final { get; set; }
        public double AsrStart { get; set; }
        public double AsrEnd { get; set; }
        public double LlmStart { get; set; }
        public double LlmEnd { get; set; }
        public double Sent { get; set; }
        public double RttMs { get; set; }
        public long ReceivedToDisplayedMs { get; set; }
        public double DisplayedEst { get; set; }
        public double TotalMs { get; set; }
        public int PromptChars { get; set; }
        public int ReplyChars { get; set; }

        public static ConsultTurnMetrics Create(
            string sessionId,
            int turnId,
            string intent,
            bool fallback,
            TranscriptTimings transcriptTimings,
            ReplyTimings replyTimings,
            double rttMs,
            long receivedToDisplayedMs)
        {
            var speechEnd = transcriptTimings != null ? transcriptTimings.speech_end : 0;
            var vadEnd = transcriptTimings != null ? transcriptTimings.vad_end : 0;
            var finalMs = transcriptTimings != null ? transcriptTimings.final : 0;
            var asrStart = transcriptTimings != null ? transcriptTimings.asr_start : 0;
            var asrEnd = transcriptTimings != null ? transcriptTimings.asr_end : 0;
            var llmStart = replyTimings != null ? replyTimings.llm_start : 0;
            var llmEnd = replyTimings != null ? replyTimings.llm_end : 0;
            var sent = replyTimings != null
                ? replyTimings.sent
                : (transcriptTimings != null ? transcriptTimings.sent : 0);
            var promptChars = replyTimings != null ? replyTimings.prompt_chars : 0;
            var replyChars = replyTimings != null ? replyTimings.reply_chars : 0;

            var displayedEst = sent + (rttMs / 2.0) + receivedToDisplayedMs;
            var totalMs = displayedEst - speechEnd;

            return new ConsultTurnMetrics
            {
                SessionId = sessionId ?? string.Empty,
                TurnId = turnId,
                Intent = intent ?? string.Empty,
                Fallback = fallback,
                SpeechEnd = speechEnd,
                VadEnd = vadEnd,
                Final = finalMs,
                AsrStart = asrStart,
                AsrEnd = asrEnd,
                LlmStart = llmStart,
                LlmEnd = llmEnd,
                Sent = sent,
                RttMs = rttMs,
                ReceivedToDisplayedMs = receivedToDisplayedMs,
                DisplayedEst = displayedEst,
                TotalMs = totalMs,
                PromptChars = promptChars,
                ReplyChars = replyChars
            };
        }

        public string ToSingleLineLog()
        {
            var inv = CultureInfo.InvariantCulture;
            return string.Concat(
                "[InspireConsult] metrics",
                " session_id=", SessionId,
                " turn_id=", TurnId.ToString(inv),
                " intent=", Intent,
                " fallback=", Fallback ? "true" : "false",
                " speech_end=", FormatMs(SpeechEnd, inv),
                " vad_end=", FormatMs(VadEnd, inv),
                " final=", FormatMs(Final, inv),
                " asr_start=", FormatMs(AsrStart, inv),
                " asr_end=", FormatMs(AsrEnd, inv),
                " llm_start=", FormatMs(LlmStart, inv),
                " llm_end=", FormatMs(LlmEnd, inv),
                " sent=", FormatMs(Sent, inv),
                " rtt_ms=", FormatMs(RttMs, inv),
                " received_to_displayed_ms=", ReceivedToDisplayedMs.ToString(inv),
                " displayed_est=", FormatMs(DisplayedEst, inv),
                " total_ms=", FormatMs(TotalMs, inv),
                " prompt_chars=", PromptChars.ToString(inv),
                " reply_chars=", ReplyChars.ToString(inv));
        }

        private static string FormatMs(double value, CultureInfo culture)
        {
            return Math.Round(value, 1).ToString("0.#", culture);
        }
    }
}
