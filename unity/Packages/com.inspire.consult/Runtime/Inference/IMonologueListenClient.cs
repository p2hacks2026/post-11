using System;
using Inspire.Consult.Protocol;

namespace Inspire.Consult.Inference
{
    public interface IMonologueListenClient : IDisposable
    {
        bool IsConnected { get; }

        event Action<ReadyMessage, double> OnReady;
        event Action<HeardMessage, double> OnHeard;
        event Action<ErrorMessage, double> OnError;
        event Action<PongMessage, double> OnPong;
        event Action<string> OnConnectionFailed;
        event Action<string> OnDisconnected;

        void Connect(HelloMessage hello);
        void SendAudio(byte[] pcm16LeMono16k);
        void SendPing(PingMessage message);
        void SendBye(ByeMessage message);
        void Disconnect();
        void PumpEvents();
    }
}
