namespace Inspire.Consult.Core
{
    public enum ConsultState
    {
        Idle = 0,
        WaitingConsent = 1,
        Greeting = 2,
        Listening = 3,
        Transcribing = 4,
        Generating = 5,
        ConnectionFailed = 6,
        MicrophoneUnavailable = 7
    }

    public readonly struct ConsultViewModel
    {
        public ConsultState State { get; }
        public bool IsPanelVisible { get; }
        public bool IsButtonVisible { get; }
        public bool IsConsentPromptVisible { get; }
        public string MainText { get; }
        public string StatusText { get; }

        public ConsultViewModel(
            ConsultState state,
            bool isPanelVisible,
            bool isButtonVisible,
            bool isConsentPromptVisible,
            string mainText,
            string statusText)
        {
            State = state;
            IsPanelVisible = isPanelVisible;
            IsButtonVisible = isButtonVisible;
            IsConsentPromptVisible = isConsentPromptVisible;
            MainText = mainText ?? string.Empty;
            StatusText = statusText ?? string.Empty;
        }
    }
}
