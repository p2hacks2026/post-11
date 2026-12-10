using System;

namespace Inspire.Consult.Protocol
{
    public static class ConsultMessageTypes
    {
        // Unity -> PC
        public const string Hello = "hello";
        public const string Transcribe = "transcribe";
        public const string Generate = "generate";
        public const string Cancel = "cancel";
        public const string Displayed = "displayed";
        public const string Ping = "ping";
        public const string Bye = "bye";

        // PC -> Unity
        public const string Ready = "ready";
        public const string SpeechStart = "speech_start";
        public const string UtteranceFinal = "utterance_final";
        public const string Transcript = "transcript";
        public const string Reply = "reply";
        public const string Debug = "debug";
        public const string Heard = "heard";
        public const string Error = "error";
        public const string Pong = "pong";
    }

    public static class ConsultIntents
    {
        public const string End = "end";
        public const string Continue = "continue";
        public const string Empty = "empty";
    }

    public static class ConsultByeReasons
    {
        public const string UserClosed = "user_closed";
        public const string UserEnded = "user_ended";
        public const string NoResponse = "no_response";
        public const string Error = "error";
    }

    public static class ConsultErrorCodes
    {
        public const string ConsentRequired = "consent_required";
        public const string BadRequest = "bad_request";
        public const string UnknownUtterance = "unknown_utterance";
        public const string DeadlineExceeded = "deadline_exceeded";
        public const string ModelUnavailable = "model_unavailable";
        public const string Internal = "internal";
    }

    public static class ConsultRoles
    {
        public const string Assistant = "assistant";
        public const string User = "user";
    }

    public static class ConsultDebugVerdicts
    {
        public const string Accepted = "accepted";
        public const string Fallback = "fallback";
    }

    [Serializable]
    public abstract class ConsultMessage
    {
        public string type;
    }

    [Serializable]
    public sealed class ConsentPayload
    {
        public bool mic;
        public bool send_to_pc;
    }

    [Serializable]
    public sealed class HelloMessage : ConsultMessage
    {
        public int v = 1;
        public string session_id;
        public ConsentPayload consent;
        public int sample_rate = 16000;
        public string work_context;
        public bool debug;

        public HelloMessage()
        {
            type = ConsultMessageTypes.Hello;
        }
    }

    [Serializable]
    public sealed class TranscribeMessage : ConsultMessage
    {
        public string job_id;
        public int turn_id;
        public string[] utterance_ids;
        public int deadline_ms;

        public TranscribeMessage()
        {
            type = ConsultMessageTypes.Transcribe;
        }
    }

    [Serializable]
    public sealed class ConsultHistoryEntry
    {
        public string role;
        public string text;
    }

    [Serializable]
    public sealed class GenerateContext
    {
        public string work_context;
        public ConsultHistoryEntry[] history;
        public string utterance;
    }

    [Serializable]
    public sealed class GenerateMessage : ConsultMessage
    {
        public string job_id;
        public int turn_id;
        public int deadline_ms;
        public GenerateContext context;

        public GenerateMessage()
        {
            type = ConsultMessageTypes.Generate;
        }
    }

    [Serializable]
    public sealed class CancelMessage : ConsultMessage
    {
        public string job_id;

        public CancelMessage()
        {
            type = ConsultMessageTypes.Cancel;
        }
    }

    [Serializable]
    public sealed class DisplayedMessage : ConsultMessage
    {
        public string job_id;
        public int turn_id;
        public long received_to_displayed_ms;
        public long rtt_ms;

        public DisplayedMessage()
        {
            type = ConsultMessageTypes.Displayed;
        }
    }

    [Serializable]
    public sealed class PingMessage : ConsultMessage
    {
        public long client_ms;

        public PingMessage()
        {
            type = ConsultMessageTypes.Ping;
        }
    }

    [Serializable]
    public sealed class ByeMessage : ConsultMessage
    {
        public string reason;

        public ByeMessage()
        {
            type = ConsultMessageTypes.Bye;
        }
    }

    [Serializable]
    public sealed class ReadyMessage : ConsultMessage
    {
        public string session_id;
        public double server_ms;

        public ReadyMessage()
        {
            type = ConsultMessageTypes.Ready;
        }
    }

    [Serializable]
    public sealed class SpeechStartMessage : ConsultMessage
    {
        public string utterance_id;
        public double audio_ms;

        public SpeechStartMessage()
        {
            type = ConsultMessageTypes.SpeechStart;
        }
    }

    [Serializable]
    public sealed class UtteranceFinalMessage : ConsultMessage
    {
        public string utterance_id;
        public double start_audio_ms;
        public double end_audio_ms;

        public UtteranceFinalMessage()
        {
            type = ConsultMessageTypes.UtteranceFinal;
        }
    }

    [Serializable]
    public sealed class TranscriptTimings
    {
        public double speech_end;
        public double vad_end;
        public double final;
        public double asr_start;
        public double asr_end;
        public double sent;
    }

    [Serializable]
    public sealed class TranscriptMessage : ConsultMessage
    {
        public string job_id;
        public int turn_id;
        public string text;
        public string intent;
        public TranscriptTimings timings;

        public TranscriptMessage()
        {
            type = ConsultMessageTypes.Transcript;
        }
    }

    [Serializable]
    public sealed class ReplyTimings
    {
        public double llm_start;
        public double llm_end;
        public double sent;
        public int prompt_chars;
        public int reply_chars;
    }

    [Serializable]
    public sealed class ReplyMessage : ConsultMessage
    {
        public string job_id;
        public int turn_id;
        public string text;
        public bool fallback;
        public ReplyTimings timings;

        public ReplyMessage()
        {
            type = ConsultMessageTypes.Reply;
        }
    }

    [Serializable]
    public sealed class DebugInputEntry
    {
        public string role;
        public string content;
    }

    [Serializable]
    public sealed class DebugMessage : ConsultMessage
    {
        public string job_id;
        public int turn_id;
        public DebugInputEntry[] input;
        public string raw_output;
        public string finish_reason;
        public string verdict;
        public string reason;
        public double llm_ms;
        public int cached_tokens;

        [NonSerialized]
        public bool has_cached_tokens;

        public int? CachedTokens => has_cached_tokens ? cached_tokens : (int?)null;

        public DebugMessage()
        {
            type = ConsultMessageTypes.Debug;
        }
    }

    [Serializable]
    public sealed class HeardMessage : ConsultMessage
    {
        public int chars;
        public int pending;

        public HeardMessage()
        {
            type = ConsultMessageTypes.Heard;
        }
    }

    [Serializable]
    public sealed class ErrorMessage : ConsultMessage
    {
        public string job_id;
        public string code;
        public string message;

        public ErrorMessage()
        {
            type = ConsultMessageTypes.Error;
        }
    }

    [Serializable]
    public sealed class PongMessage : ConsultMessage
    {
        public double client_ms;
        public double server_ms;

        public PongMessage()
        {
            type = ConsultMessageTypes.Pong;
        }
    }
}
