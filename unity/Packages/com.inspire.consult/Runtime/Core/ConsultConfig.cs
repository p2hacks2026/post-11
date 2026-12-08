namespace Inspire.Consult.Core
{
    public static class ConsultTexts
    {
        public const string Greeting = "どうしたの？";
        public const string StatusConnecting = "接続しています";
        public const string StatusListening = "聞いています";
        public const string StatusThinking = "考えています";
        public const string StatusConsentRequired = "マイクとPCへの送信を許可してください";
        public const string EmptyRetry = "ごめん、もう一度聞かせて？";
        public const string TimeoutOrErrorRetry = "ごめん、うまく返せなかった。もう一度話してみて？";
        public const string ConnectionFailed = "PCに接続できません";
        public const string MicrophoneUnavailable = "マイクを使えません";
    }

    public sealed class ConsultConfig
    {
        public const int MaxWorkContextChars = 200;
        public const int MaxHistoryEntries = 6;
        public const int SampleRate = 16000;
        public const int ProtocolVersion = 1;
        public const int ClientDeadlineGraceMs = 500;
        public const int DefaultTranscribeDeadlineMs = 3000;
        public const int DefaultGenerateDeadlineMs = 5000;
        public const int DefaultNoResponseTimeoutMs = 30000;
        public const int DefaultPingIntervalMs = 10000;
        public const int MaxPreReadyAudioBytes = SampleRate * 2 * 5; // 5 seconds of 16kHz 16-bit mono PCM

        public int TranscribeDeadlineMs { get; set; } = DefaultTranscribeDeadlineMs;
        public int GenerateDeadlineMs { get; set; } = DefaultGenerateDeadlineMs;
        public int NoResponseTimeoutMs { get; set; } = DefaultNoResponseTimeoutMs;
        public int PingIntervalMs { get; set; } = DefaultPingIntervalMs;
        public string WorkContext { get; set; } = string.Empty;

        public string GetSanitizedWorkContext()
        {
            if (string.IsNullOrWhiteSpace(WorkContext))
            {
                return string.Empty;
            }

            var trimmed = WorkContext.Trim();
            return trimmed.Length <= MaxWorkContextChars
                ? trimmed
                : trimmed.Substring(0, MaxWorkContextChars);
        }
    }
}
