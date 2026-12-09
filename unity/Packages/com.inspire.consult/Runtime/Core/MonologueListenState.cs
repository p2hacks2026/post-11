namespace Inspire.Consult.Core
{
    public enum MonologueListenState
    {
        Stopped = 0,
        Connecting = 1,
        Recording = 2,
        ReconnectWait = 3
    }

    public readonly struct MonologueListenSnapshot
    {
        public MonologueListenState State { get; }
        public bool IsUserRecordingEnabled { get; }
        public bool IsPausedForExternalMic { get; }
        public bool IsConnectionError { get; }
        public bool IsMicrophoneUnavailable { get; }
        public int PendingCount { get; }
        public int LastHeardChars { get; }
        public double? LastHeardAtMs { get; }
        public string LastErrorCode { get; }
        public bool HasAudio { get; }

        public bool HasHeard => LastHeardAtMs.HasValue;

        public MonologueListenSnapshot(
            MonologueListenState state,
            bool isUserRecordingEnabled,
            bool isPausedForExternalMic,
            bool isConnectionError,
            bool isMicrophoneUnavailable,
            int pendingCount,
            int lastHeardChars,
            double? lastHeardAtMs,
            string lastErrorCode,
            bool hasAudio = false)
        {
            State = state;
            IsUserRecordingEnabled = isUserRecordingEnabled;
            IsPausedForExternalMic = isPausedForExternalMic;
            IsConnectionError = isConnectionError;
            IsMicrophoneUnavailable = isMicrophoneUnavailable;
            PendingCount = pendingCount;
            LastHeardChars = lastHeardChars;
            LastHeardAtMs = lastHeardAtMs;
            LastErrorCode = lastErrorCode ?? string.Empty;
            HasAudio = hasAudio;
        }
    }
}
