using System;
using UnityEngine;

namespace Inspire.Consult.Protocol
{
    public static class ConsultMessageSerializer
    {
        [Serializable]
        private struct MessageTypeEnvelope
        {
            public string type;
        }

        [Serializable]
        private struct HelloMessageWithoutContext
        {
            public string type;
            public int v;
            public string session_id;
            public ConsentPayload consent;
            public int sample_rate;
        }

        [Serializable]
        private struct ErrorMessageWithoutJobId
        {
            public string type;
            public string code;
            public string message;
        }

        public static string Serialize(ConsultMessage message)
        {
            if (message == null)
            {
                throw new ArgumentNullException(nameof(message));
            }

            if (message is HelloMessage hello && string.IsNullOrEmpty(hello.work_context))
            {
                var compact = new HelloMessageWithoutContext
                {
                    type = string.IsNullOrEmpty(hello.type) ? ConsultMessageTypes.Hello : hello.type,
                    v = hello.v,
                    session_id = hello.session_id,
                    consent = hello.consent,
                    sample_rate = hello.sample_rate
                };
                return JsonUtility.ToJson(compact);
            }

            if (message is ErrorMessage error && string.IsNullOrEmpty(error.job_id))
            {
                var compact = new ErrorMessageWithoutJobId
                {
                    type = string.IsNullOrEmpty(error.type) ? ConsultMessageTypes.Error : error.type,
                    code = error.code,
                    message = error.message
                };
                return JsonUtility.ToJson(compact);
            }

            return JsonUtility.ToJson(message);
        }

        public static bool TryDeserialize(string json, out ConsultMessage message, out string error)
        {
            message = null;
            error = null;

            if (string.IsNullOrWhiteSpace(json))
            {
                error = "Empty JSON payload.";
                return false;
            }

            MessageTypeEnvelope envelope;
            try
            {
                envelope = JsonUtility.FromJson<MessageTypeEnvelope>(json);
            }
            catch (Exception ex)
            {
                error = $"Invalid JSON envelope: {ex.Message}";
                return false;
            }

            if (string.IsNullOrEmpty(envelope.type))
            {
                error = "Missing 'type' field.";
                return false;
            }

            try
            {
                switch (envelope.type)
                {
                    case ConsultMessageTypes.Hello:
                        message = JsonUtility.FromJson<HelloMessage>(json);
                        return true;
                    case ConsultMessageTypes.Transcribe:
                        message = JsonUtility.FromJson<TranscribeMessage>(json);
                        return true;
                    case ConsultMessageTypes.Generate:
                        message = JsonUtility.FromJson<GenerateMessage>(json);
                        return true;
                    case ConsultMessageTypes.Cancel:
                        message = JsonUtility.FromJson<CancelMessage>(json);
                        return true;
                    case ConsultMessageTypes.Displayed:
                        message = JsonUtility.FromJson<DisplayedMessage>(json);
                        return true;
                    case ConsultMessageTypes.Ping:
                        message = JsonUtility.FromJson<PingMessage>(json);
                        return true;
                    case ConsultMessageTypes.Bye:
                        message = JsonUtility.FromJson<ByeMessage>(json);
                        return true;
                    case ConsultMessageTypes.Ready:
                        message = JsonUtility.FromJson<ReadyMessage>(json);
                        return true;
                    case ConsultMessageTypes.SpeechStart:
                        message = JsonUtility.FromJson<SpeechStartMessage>(json);
                        return true;
                    case ConsultMessageTypes.UtteranceFinal:
                        message = JsonUtility.FromJson<UtteranceFinalMessage>(json);
                        return true;
                    case ConsultMessageTypes.Transcript:
                        message = JsonUtility.FromJson<TranscriptMessage>(json);
                        return true;
                    case ConsultMessageTypes.Reply:
                        message = JsonUtility.FromJson<ReplyMessage>(json);
                        return true;
                    case ConsultMessageTypes.Error:
                        message = JsonUtility.FromJson<ErrorMessage>(json);
                        return true;
                    case ConsultMessageTypes.Pong:
                        message = JsonUtility.FromJson<PongMessage>(json);
                        return true;
                    default:
                        error = $"Unknown message type '{envelope.type}'.";
                        return false;
                }
            }
            catch (Exception ex)
            {
                error = $"Failed to deserialize '{envelope.type}': {ex.Message}";
                return false;
            }
        }

        public static ConsultMessage Deserialize(string json)
        {
            if (TryDeserialize(json, out var message, out var error))
            {
                return message;
            }

            throw new FormatException(error);
        }
    }
}
