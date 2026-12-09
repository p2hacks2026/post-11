using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Inspire.Consult.Protocol;

namespace Inspire.Consult.Core
{
    public sealed class ConsultDebugSnapshot
    {
        public const int MaxDisplayedInputs = 4;

        public static readonly ConsultDebugSnapshot Empty = new ConsultDebugSnapshot();

        public bool HasTurn { get; }
        public int TurnId { get; }
        public string TranscriptText { get; }
        public string TranscriptIntent { get; }
        public IReadOnlyList<DebugInputEntry> InputEntries { get; }
        public bool HasRawOutput { get; }
        public string RawOutput { get; }
        public string FinishReason { get; }
        public string Verdict { get; }
        public string Reason { get; }
        public double? AsrMs { get; }
        public double? LlmMs { get; }
        public double? TotalMs { get; }
        public int? CachedTokens { get; }

        private ConsultDebugSnapshot()
        {
            HasTurn = false;
            TranscriptText = string.Empty;
            TranscriptIntent = string.Empty;
            InputEntries = Array.Empty<DebugInputEntry>();
            RawOutput = string.Empty;
            FinishReason = string.Empty;
            Verdict = string.Empty;
            Reason = string.Empty;
        }

        private ConsultDebugSnapshot(
            bool hasTurn,
            int turnId,
            string transcriptText,
            string transcriptIntent,
            IReadOnlyList<DebugInputEntry> inputEntries,
            bool hasRawOutput,
            string rawOutput,
            string finishReason,
            string verdict,
            string reason,
            double? asrMs,
            double? llmMs,
            double? totalMs,
            int? cachedTokens)
        {
            HasTurn = hasTurn;
            TurnId = turnId;
            TranscriptText = transcriptText ?? string.Empty;
            TranscriptIntent = transcriptIntent ?? string.Empty;
            InputEntries = inputEntries ?? Array.Empty<DebugInputEntry>();
            HasRawOutput = hasRawOutput;
            RawOutput = rawOutput ?? string.Empty;
            FinishReason = finishReason ?? string.Empty;
            Verdict = verdict ?? string.Empty;
            Reason = reason ?? string.Empty;
            AsrMs = asrMs;
            LlmMs = llmMs;
            TotalMs = totalMs;
            CachedTokens = cachedTokens;
        }

        public static ConsultDebugSnapshot FromTranscript(TranscriptMessage transcript)
        {
            if (transcript == null)
            {
                return Empty;
            }

            double? asrMs = null;
            if (transcript.timings != null)
            {
                asrMs = Math.Max(0.0, transcript.timings.asr_end - transcript.timings.asr_start);
            }

            return new ConsultDebugSnapshot(
                hasTurn: true,
                turnId: transcript.turn_id,
                transcriptText: transcript.text ?? string.Empty,
                transcriptIntent: transcript.intent ?? string.Empty,
                inputEntries: Array.Empty<DebugInputEntry>(),
                hasRawOutput: false,
                rawOutput: string.Empty,
                finishReason: string.Empty,
                verdict: string.Empty,
                reason: string.Empty,
                asrMs: asrMs,
                llmMs: null,
                totalMs: null,
                cachedTokens: null);
        }

        public ConsultDebugSnapshot WithFallbackLlmMs(double llmMs)
        {
            if (!HasTurn || LlmMs.HasValue)
            {
                return this;
            }

            return new ConsultDebugSnapshot(
                HasTurn,
                TurnId,
                TranscriptText,
                TranscriptIntent,
                InputEntries,
                HasRawOutput,
                RawOutput,
                FinishReason,
                Verdict,
                Reason,
                AsrMs,
                Math.Max(0.0, llmMs),
                TotalMs,
                CachedTokens);
        }

        public ConsultDebugSnapshot WithTotalMs(double totalMs)
        {
            if (!HasTurn)
            {
                return this;
            }

            return new ConsultDebugSnapshot(
                HasTurn,
                TurnId,
                TranscriptText,
                TranscriptIntent,
                InputEntries,
                HasRawOutput,
                RawOutput,
                FinishReason,
                Verdict,
                Reason,
                AsrMs,
                LlmMs,
                Math.Max(0.0, totalMs),
                CachedTokens);
        }

        public ConsultDebugSnapshot WithDebugMessage(DebugMessage debug)
        {
            if (debug == null)
            {
                return this;
            }

            var copiedInputs = CopyInputs(debug.input);
            return new ConsultDebugSnapshot(
                hasTurn: true,
                turnId: HasTurn ? TurnId : debug.turn_id,
                transcriptText: TranscriptText,
                transcriptIntent: TranscriptIntent,
                inputEntries: copiedInputs,
                hasRawOutput: true,
                rawOutput: debug.raw_output ?? string.Empty,
                finishReason: debug.finish_reason ?? string.Empty,
                verdict: debug.verdict ?? string.Empty,
                reason: debug.reason ?? string.Empty,
                asrMs: AsrMs,
                llmMs: Math.Max(0.0, debug.llm_ms),
                totalMs: TotalMs,
                cachedTokens: debug.CachedTokens);
        }

        public string FormatDisplayText()
        {
            if (!HasTurn)
            {
                return "デバッグ待機中（話しかけると直近ターンの詳細を表示します）";
            }

            var builder = new StringBuilder(256);
            AppendTranscriptLine(builder);
            builder.Append('\n');
            AppendInputLines(builder);
            builder.Append('\n');
            AppendOutputLine(builder);
            builder.Append('\n');
            AppendVerdictLine(builder);
            builder.Append('\n');
            AppendTimingLine(builder);
            return builder.ToString();
        }

        private void AppendTranscriptLine(StringBuilder builder)
        {
            builder.Append("認識：");
            if (string.Equals(TranscriptIntent, ConsultIntents.Empty, StringComparison.Ordinal))
            {
                builder.Append("（空）（empty）");
                return;
            }

            builder.Append('「');
            builder.Append(NormalizeInline(TranscriptText));
            builder.Append('」');
            if (!string.IsNullOrEmpty(TranscriptIntent))
            {
                builder.Append('（');
                builder.Append(TranscriptIntent);
                builder.Append('）');
            }
        }

        private void AppendInputLines(StringBuilder builder)
        {
            if (InputEntries == null || InputEntries.Count == 0)
            {
                builder.Append("入力：-");
                return;
            }

            var firstIndex = Math.Max(0, InputEntries.Count - MaxDisplayedInputs);
            builder.Append("入力：");
            for (var i = firstIndex; i < InputEntries.Count; i++)
            {
                var entry = InputEntries[i];
                builder.Append("\n  ");
                builder.Append(FormatRoleLabel(entry?.role));
                builder.Append('：');
                builder.Append(NormalizeInline(entry?.content));
            }
        }

        private void AppendOutputLine(StringBuilder builder)
        {
            if (!HasRawOutput)
            {
                builder.Append("出力：-");
                return;
            }

            builder.Append("出力：「");
            builder.Append(NormalizeInline(RawOutput));
            builder.Append('」');
        }

        private void AppendVerdictLine(StringBuilder builder)
        {
            builder.Append("判定：");
            if (string.IsNullOrEmpty(Verdict))
            {
                builder.Append('-');
                return;
            }

            if (string.Equals(Verdict, ConsultDebugVerdicts.Accepted, StringComparison.Ordinal))
            {
                builder.Append("採用");
                return;
            }

            if (string.Equals(Verdict, ConsultDebugVerdicts.Fallback, StringComparison.Ordinal))
            {
                builder.Append("定型文");
                if (!string.IsNullOrEmpty(Reason))
                {
                    builder.Append('（');
                    builder.Append(Reason);
                    builder.Append('）');
                }
                return;
            }

            builder.Append(Verdict);
            if (!string.IsNullOrEmpty(Reason))
            {
                builder.Append('（');
                builder.Append(Reason);
                builder.Append('）');
            }
        }

        private void AppendTimingLine(StringBuilder builder)
        {
            builder.Append("時間：認識 ");
            builder.Append(FormatMilliseconds(AsrMs));
            builder.Append(" ms／生成 ");
            builder.Append(FormatMilliseconds(LlmMs));
            builder.Append(" ms／合計 ");
            builder.Append(FormatMilliseconds(TotalMs));
            builder.Append(" ms");
        }

        private static string FormatRoleLabel(string role)
        {
            if (string.Equals(role, ConsultRoles.User, StringComparison.Ordinal))
            {
                return "あなた";
            }

            if (string.Equals(role, ConsultRoles.Assistant, StringComparison.Ordinal))
            {
                return "AI";
            }

            return string.IsNullOrEmpty(role) ? "?" : role;
        }

        private static string FormatMilliseconds(double? durationMs)
        {
            return durationMs.HasValue
                ? Math.Round(durationMs.Value).ToString("0", CultureInfo.InvariantCulture)
                : "-";
        }

        private static string NormalizeInline(string value)
        {
            if (string.IsNullOrEmpty(value))
            {
                return string.Empty;
            }

            return value.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Trim();
        }

        private static DebugInputEntry[] CopyInputs(DebugInputEntry[] source)
        {
            if (source == null || source.Length == 0)
            {
                return Array.Empty<DebugInputEntry>();
            }

            var copy = new DebugInputEntry[source.Length];
            for (var i = 0; i < source.Length; i++)
            {
                var item = source[i];
                copy[i] = item == null
                    ? new DebugInputEntry { role = string.Empty, content = string.Empty }
                    : new DebugInputEntry { role = item.role ?? string.Empty, content = item.content ?? string.Empty };
            }

            return copy;
        }
    }
}
