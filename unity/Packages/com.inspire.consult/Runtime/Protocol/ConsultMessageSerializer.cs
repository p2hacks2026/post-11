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
        private struct HelloMessageWithContext
        {
            public string type;
            public int v;
            public string session_id;
            public ConsentPayload consent;
            public int sample_rate;
            public string work_context;
        }

        [Serializable]
        private struct HelloMessageWithDebugWithoutContext
        {
            public string type;
            public int v;
            public string session_id;
            public ConsentPayload consent;
            public int sample_rate;
            public bool debug;
        }

        [Serializable]
        private struct HelloMessageWithContextAndDebug
        {
            public string type;
            public int v;
            public string session_id;
            public ConsentPayload consent;
            public int sample_rate;
            public string work_context;
            public bool debug;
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

            if (message is HelloMessage hello)
            {
                return SerializeHello(hello);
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
                    case ConsultMessageTypes.Debug:
                        message = DeserializeDebug(json);
                        return true;
                    case ConsultMessageTypes.Heard:
                        message = JsonUtility.FromJson<HeardMessage>(json);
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

        private static string SerializeHello(HelloMessage hello)
        {
            var type = string.IsNullOrEmpty(hello.type) ? ConsultMessageTypes.Hello : hello.type;
            var hasContext = !string.IsNullOrEmpty(hello.work_context);

            if (!hello.debug)
            {
                if (!hasContext)
                {
                    return JsonUtility.ToJson(new HelloMessageWithoutContext
                    {
                        type = type,
                        v = hello.v,
                        session_id = hello.session_id,
                        consent = hello.consent,
                        sample_rate = hello.sample_rate
                    });
                }

                return JsonUtility.ToJson(new HelloMessageWithContext
                {
                    type = type,
                    v = hello.v,
                    session_id = hello.session_id,
                    consent = hello.consent,
                    sample_rate = hello.sample_rate,
                    work_context = hello.work_context
                });
            }

            if (!hasContext)
            {
                return JsonUtility.ToJson(new HelloMessageWithDebugWithoutContext
                {
                    type = type,
                    v = hello.v,
                    session_id = hello.session_id,
                    consent = hello.consent,
                    sample_rate = hello.sample_rate,
                    debug = true
                });
            }

            return JsonUtility.ToJson(new HelloMessageWithContextAndDebug
            {
                type = type,
                v = hello.v,
                session_id = hello.session_id,
                consent = hello.consent,
                sample_rate = hello.sample_rate,
                work_context = hello.work_context,
                debug = true
            });
        }

        private static DebugMessage DeserializeDebug(string json)
        {
            var hasCachedTokens = false;
            var sanitizedJson = json;

            if (TryFindTopLevelPropertyValueRange(json, "cached_tokens", out var valueStart, out var valueLength))
            {
                if (IsNullLiteral(json, valueStart, valueLength))
                {
                    sanitizedJson = string.Concat(
                        json.Substring(0, valueStart),
                        "0",
                        json.Substring(valueStart + valueLength));
                }
                else
                {
                    hasCachedTokens = true;
                }
            }

            var isReasonNull = TryFindTopLevelPropertyValueRange(sanitizedJson, "reason", out var reasonStart, out var reasonLength) &&
                               IsNullLiteral(sanitizedJson, reasonStart, reasonLength);

            var debugMessage = JsonUtility.FromJson<DebugMessage>(sanitizedJson);
            if (debugMessage != null)
            {
                debugMessage.has_cached_tokens = hasCachedTokens;
                if (!hasCachedTokens)
                {
                    debugMessage.cached_tokens = 0;
                }

                if (isReasonNull)
                {
                    debugMessage.reason = null;
                }
            }

            return debugMessage;
        }

        private static bool IsNullLiteral(string json, int start, int length)
        {
            return length == 4 && string.CompareOrdinal(json, start, "null", 0, 4) == 0;
        }

        private static bool TryFindTopLevelPropertyValueRange(
            string json,
            string propertyName,
            out int valueStart,
            out int valueLength)
        {
            valueStart = -1;
            valueLength = 0;

            var length = json.Length;
            var index = 0;
            SkipWhitespace(json, ref index);
            if (index >= length || json[index] != '{')
            {
                return false;
            }

            index++;
            while (index < length)
            {
                SkipWhitespace(json, ref index);
                if (index >= length || json[index] == '}')
                {
                    return false;
                }

                if (json[index] == ',')
                {
                    index++;
                    continue;
                }

                if (!TryReadJsonString(json, ref index, out var key))
                {
                    return false;
                }

                SkipWhitespace(json, ref index);
                if (index >= length || json[index] != ':')
                {
                    return false;
                }

                index++;
                SkipWhitespace(json, ref index);
                var start = index;
                if (!TrySkipJsonValue(json, ref index))
                {
                    return false;
                }

                if (string.Equals(key, propertyName, StringComparison.Ordinal))
                {
                    valueStart = start;
                    valueLength = index - start;
                    return true;
                }
            }

            return false;
        }

        private static void SkipWhitespace(string json, ref int index)
        {
            while (index < json.Length && char.IsWhiteSpace(json[index]))
            {
                index++;
            }
        }

        private static bool TryReadJsonString(string json, ref int index, out string value)
        {
            value = null;
            if (index >= json.Length || json[index] != '"')
            {
                return false;
            }

            var contentStart = index + 1;
            index++;
            while (index < json.Length)
            {
                var currentChar = json[index];
                if (currentChar == '\\')
                {
                    index += 2;
                    continue;
                }

                if (currentChar == '"')
                {
                    value = json.Substring(contentStart, index - contentStart);
                    index++;
                    return true;
                }

                index++;
            }

            return false;
        }

        private static bool TrySkipJsonValue(string json, ref int index)
        {
            if (index >= json.Length)
            {
                return false;
            }

            var leadChar = json[index];
            if (leadChar == '"')
            {
                return TryReadJsonString(json, ref index, out _);
            }

            if (leadChar == '{' || leadChar == '[')
            {
                return TrySkipCompositeJsonValue(json, ref index);
            }

            var valueStart = index;
            while (index < json.Length)
            {
                var currentChar = json[index];
                if (currentChar == ',' || currentChar == '}' || currentChar == ']' || char.IsWhiteSpace(currentChar))
                {
                    break;
                }

                index++;
            }

            return index > valueStart;
        }

        private static bool TrySkipCompositeJsonValue(string json, ref int index)
        {
            var depth = 0;
            while (index < json.Length)
            {
                var currentChar = json[index];
                if (currentChar == '"')
                {
                    if (!TryReadJsonString(json, ref index, out _))
                    {
                        return false;
                    }
                    continue;
                }

                if (currentChar == '{' || currentChar == '[')
                {
                    depth++;
                }
                else if (currentChar == '}' || currentChar == ']')
                {
                    depth--;
                    if (depth == 0)
                    {
                        index++;
                        return true;
                    }
                }

                index++;
            }

            return false;
        }
    }
}
