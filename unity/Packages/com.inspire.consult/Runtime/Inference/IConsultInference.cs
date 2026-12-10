using System;
using Inspire.Consult.Protocol;

namespace Inspire.Consult.Inference
{
    public interface IConsultInference : IDisposable
    {
        bool IsConnected { get; }

        event Action<ReadyMessage, double> OnReady;
        event Action<SpeechStartMessage, double> OnSpeechStart;
        event Action<UtteranceFinalMessage, double> OnUtteranceFinal;
        event Action<TranscriptMessage, double> OnTranscript;
        event Action<ReplyMessage, double> OnReply;
        event Action<DebugMessage, double> OnDebug;
        event Action<ErrorMessage, double> OnError;
        event Action<PongMessage, double> OnPong;
        event Action<string> OnConnectionFailed;
        event Action<string> OnDisconnected;

        void Connect(HelloMessage hello);
        void SendAudio(byte[] pcm16LeMono16k);
        void SendTranscribe(TranscribeMessage message);
        void SendGenerate(GenerateMessage message);
        void SendCancel(CancelMessage message);
        void SendDisplayed(DisplayedMessage message);
        void SendPing(PingMessage message);
        void BeginClosing();
        void SendBye(ByeMessage message);
        void Disconnect();
        void PumpEvents();
    }
}
