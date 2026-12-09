using System;
using System.Reflection;
using Inspire.Consult.Inference;
using Inspire.Consult.Protocol;
using NUnit.Framework;

namespace Inspire.Consult.Tests.Editor
{
    public sealed class ConsultMessageTests
    {
        [Test]
        public void Hello_WithWorkContext_RoundTripsAndMatchesSchemaKeys()
        {
            var original = new HelloMessage
            {
                v = 1,
                session_id = "11111111-2222-3333-4444-555555555555",
                consent = new ConsentPayload { mic = true, send_to_pc = true },
                sample_rate = 16000,
                work_context = "3Dプロトタイプの配置を検討中"
            };

            var json = ConsultMessageSerializer.Serialize(original);
            Assert.That(json, Does.Contain("\"type\":\"hello\""));
            Assert.That(json, Does.Contain("\"v\":1"));
            Assert.That(json, Does.Contain("\"session_id\":\"11111111-2222-3333-4444-555555555555\""));
            Assert.That(json, Does.Contain("\"consent\":{\"mic\":true,\"send_to_pc\":true}"));
            Assert.That(json, Does.Contain("\"sample_rate\":16000"));
            Assert.That(json, Does.Contain("\"work_context\":\"3Dプロトタイプの配置を検討中\""));

            var parsed = ConsultMessageSerializer.Deserialize(json) as HelloMessage;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed.type, Is.EqualTo(ConsultMessageTypes.Hello));
            Assert.That(parsed.v, Is.EqualTo(1));
            Assert.That(parsed.session_id, Is.EqualTo(original.session_id));
            Assert.That(parsed.consent.mic, Is.True);
            Assert.That(parsed.consent.send_to_pc, Is.True);
            Assert.That(parsed.sample_rate, Is.EqualTo(16000));
            Assert.That(parsed.work_context, Is.EqualTo(original.work_context));
        }

        [Test]
        public void Hello_WithoutWorkContext_OmitsOptionalField()
        {
            var original = new HelloMessage
            {
                v = 1,
                session_id = "sess-no-context",
                consent = new ConsentPayload { mic = true, send_to_pc = true },
                sample_rate = 16000,
                work_context = null
            };

            var json = ConsultMessageSerializer.Serialize(original);
            Assert.That(json, Does.Not.Contain("work_context"));

            var parsed = ConsultMessageSerializer.Deserialize(json) as HelloMessage;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed.session_id, Is.EqualTo("sess-no-context"));
            Assert.That(string.IsNullOrEmpty(parsed.work_context), Is.True);
        }

        [Test]
        public void Transcribe_RoundTripsAndMatchesSchemaKeys()
        {
            var original = new TranscribeMessage
            {
                job_id = "j1",
                turn_id = 2,
                utterance_ids = new[] { "u1", "u2" },
                deadline_ms = 3000
            };

            var json = ConsultMessageSerializer.Serialize(original);
            Assert.That(json, Does.Contain("\"type\":\"transcribe\""));
            Assert.That(json, Does.Contain("\"job_id\":\"j1\""));
            Assert.That(json, Does.Contain("\"turn_id\":2"));
            Assert.That(json, Does.Contain("\"utterance_ids\":[\"u1\",\"u2\"]"));
            Assert.That(json, Does.Contain("\"deadline_ms\":3000"));

            var parsed = ConsultMessageSerializer.Deserialize(json) as TranscribeMessage;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed.job_id, Is.EqualTo("j1"));
            Assert.That(parsed.turn_id, Is.EqualTo(2));
            Assert.That(parsed.utterance_ids, Is.EqualTo(new[] { "u1", "u2" }));
            Assert.That(parsed.deadline_ms, Is.EqualTo(3000));
        }

        [Test]
        public void Generate_RoundTripsAndMatchesSchemaKeys()
        {
            var original = new GenerateMessage
            {
                job_id = "j2",
                turn_id = 3,
                deadline_ms = 5000,
                context = new GenerateContext
                {
                    work_context = "展示レイアウト",
                    history = new[]
                    {
                        new ConsultHistoryEntry { role = ConsultRoles.User, text = "迷っている" },
                        new ConsultHistoryEntry { role = ConsultRoles.Assistant, text = "どこが一番気になる？" }
                    },
                    utterance = "入口の導線がしっくりこない"
                }
            };

            var json = ConsultMessageSerializer.Serialize(original);
            Assert.That(json, Does.Contain("\"type\":\"generate\""));
            Assert.That(json, Does.Contain("\"job_id\":\"j2\""));
            Assert.That(json, Does.Contain("\"turn_id\":3"));
            Assert.That(json, Does.Contain("\"deadline_ms\":5000"));
            Assert.That(json, Does.Contain("\"context\":{"));
            Assert.That(json, Does.Contain("\"work_context\":\"展示レイアウト\""));
            Assert.That(json, Does.Contain("\"history\":["));
            Assert.That(json, Does.Contain("\"role\":\"user\""));
            Assert.That(json, Does.Contain("\"role\":\"assistant\""));
            Assert.That(json, Does.Contain("\"utterance\":\"入口の導線がしっくりこない\""));

            var parsed = ConsultMessageSerializer.Deserialize(json) as GenerateMessage;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed.context.history.Length, Is.EqualTo(2));
            Assert.That(parsed.context.history[0].role, Is.EqualTo("user"));
            Assert.That(parsed.context.history[1].text, Is.EqualTo("どこが一番気になる？"));
            Assert.That(parsed.context.utterance, Is.EqualTo("入口の導線がしっくりこない"));
        }

        [Test]
        public void CancelDisplayedPingBye_RoundTripAndMatchSchemaKeys()
        {
            var cancelJson = ConsultMessageSerializer.Serialize(new CancelMessage { job_id = "j9" });
            Assert.That(cancelJson, Does.Contain("\"type\":\"cancel\""));
            Assert.That(cancelJson, Does.Contain("\"job_id\":\"j9\""));
            Assert.That(((CancelMessage)ConsultMessageSerializer.Deserialize(cancelJson)).job_id, Is.EqualTo("j9"));

            var displayedJson = ConsultMessageSerializer.Serialize(new DisplayedMessage
            {
                job_id = "j5",
                turn_id = 4,
                received_to_displayed_ms = 17,
                rtt_ms = 24
            });
            Assert.That(displayedJson, Does.Contain("\"type\":\"displayed\""));
            Assert.That(displayedJson, Does.Contain("\"job_id\":\"j5\""));
            Assert.That(displayedJson, Does.Contain("\"turn_id\":4"));
            Assert.That(displayedJson, Does.Contain("\"received_to_displayed_ms\":17"));
            Assert.That(displayedJson, Does.Contain("\"rtt_ms\":24"));
            var parsedDisplayed = (DisplayedMessage)ConsultMessageSerializer.Deserialize(displayedJson);
            Assert.That(parsedDisplayed.job_id, Is.EqualTo("j5"));
            Assert.That(parsedDisplayed.turn_id, Is.EqualTo(4));
            Assert.That(parsedDisplayed.received_to_displayed_ms, Is.EqualTo(17));
            Assert.That(parsedDisplayed.rtt_ms, Is.EqualTo(24));

            var pingJson = ConsultMessageSerializer.Serialize(new PingMessage { client_ms = 987654 });
            Assert.That(pingJson, Does.Contain("\"type\":\"ping\""));
            Assert.That(pingJson, Does.Contain("\"client_ms\":987654"));
            Assert.That(((PingMessage)ConsultMessageSerializer.Deserialize(pingJson)).client_ms, Is.EqualTo(987654));

            var byeJson = ConsultMessageSerializer.Serialize(new ByeMessage { reason = ConsultByeReasons.NoResponse });
            Assert.That(byeJson, Does.Contain("\"type\":\"bye\""));
            Assert.That(byeJson, Does.Contain("\"reason\":\"no_response\""));
            Assert.That(((ByeMessage)ConsultMessageSerializer.Deserialize(byeJson)).reason, Is.EqualTo("no_response"));
        }

        [Test]
        public void ServerMessages_RoundTripAndAcceptFloatingPointTimings()
        {
            var ready = (ReadyMessage)ConsultMessageSerializer.Deserialize(
                "{\"type\":\"ready\",\"session_id\":\"s1\",\"server_ms\":12.5}");
            Assert.That(ready.session_id, Is.EqualTo("s1"));
            Assert.That(ready.server_ms, Is.EqualTo(12.5).Within(0.001));
            Assert.That(ConsultMessageSerializer.Serialize(ready), Does.Contain("\"server_ms\":12.5"));

            var speechStart = (SpeechStartMessage)ConsultMessageSerializer.Deserialize(
                "{\"type\":\"speech_start\",\"utterance_id\":\"u1\",\"audio_ms\":512.25}");
            Assert.That(speechStart.utterance_id, Is.EqualTo("u1"));
            Assert.That(speechStart.audio_ms, Is.EqualTo(512.25).Within(0.001));
            Assert.That(ConsultMessageSerializer.Serialize(speechStart), Does.Contain("\"utterance_id\":\"u1\""));

            var uttFinal = (UtteranceFinalMessage)ConsultMessageSerializer.Deserialize(
                "{\"type\":\"utterance_final\",\"utterance_id\":\"u1\",\"start_audio_ms\":512,\"end_audio_ms\":1792}");
            Assert.That(uttFinal.utterance_id, Is.EqualTo("u1"));
            Assert.That(uttFinal.start_audio_ms, Is.EqualTo(512));
            Assert.That(uttFinal.end_audio_ms, Is.EqualTo(1792));
            Assert.That(ConsultMessageSerializer.Serialize(uttFinal), Does.Contain("\"end_audio_ms\":1792"));

            var transcriptJson =
                "{\"type\":\"transcript\",\"job_id\":\"j1\",\"turn_id\":1,\"text\":\"テスト\",\"intent\":\"continue\"," +
                "\"timings\":{\"speech_end\":1792.5,\"vad_end\":1850,\"final\":2350,\"asr_start\":1860,\"asr_end\":2400,\"sent\":2405}}";
            var transcript = (TranscriptMessage)ConsultMessageSerializer.Deserialize(transcriptJson);
            Assert.That(transcript.job_id, Is.EqualTo("j1"));
            Assert.That(transcript.turn_id, Is.EqualTo(1));
            Assert.That(transcript.text, Is.EqualTo("テスト"));
            Assert.That(transcript.intent, Is.EqualTo("continue"));
            Assert.That(transcript.timings.speech_end, Is.EqualTo(1792.5).Within(0.001));
            Assert.That(transcript.timings.vad_end, Is.EqualTo(1850));
            Assert.That(transcript.timings.final, Is.EqualTo(2350));
            Assert.That(transcript.timings.asr_start, Is.EqualTo(1860));
            Assert.That(transcript.timings.asr_end, Is.EqualTo(2400));
            Assert.That(transcript.timings.sent, Is.EqualTo(2405));

            var replyJson =
                "{\"type\":\"reply\",\"job_id\":\"j2\",\"turn_id\":1,\"text\":\"どの部分が気になる？\",\"fallback\":false," +
                "\"timings\":{\"llm_start\":2410,\"llm_end\":2890,\"sent\":2895,\"prompt_chars\":190,\"reply_chars\":10}}";
            var reply = (ReplyMessage)ConsultMessageSerializer.Deserialize(replyJson);
            Assert.That(reply.job_id, Is.EqualTo("j2"));
            Assert.That(reply.turn_id, Is.EqualTo(1));
            Assert.That(reply.text, Is.EqualTo("どの部分が気になる？"));
            Assert.That(reply.fallback, Is.False);
            Assert.That(reply.timings.llm_start, Is.EqualTo(2410));
            Assert.That(reply.timings.llm_end, Is.EqualTo(2890));
            Assert.That(reply.timings.sent, Is.EqualTo(2895));
            Assert.That(reply.timings.prompt_chars, Is.EqualTo(190));
            Assert.That(reply.timings.reply_chars, Is.EqualTo(10));

            var errorWithJob = (ErrorMessage)ConsultMessageSerializer.Deserialize(
                "{\"type\":\"error\",\"job_id\":\"j2\",\"code\":\"deadline_exceeded\",\"message\":\"timed out\"}");
            Assert.That(errorWithJob.job_id, Is.EqualTo("j2"));
            Assert.That(errorWithJob.code, Is.EqualTo(ConsultErrorCodes.DeadlineExceeded));
            Assert.That(errorWithJob.message, Is.EqualTo("timed out"));

            var errorWithoutJob = new ErrorMessage
            {
                code = ConsultErrorCodes.ConsentRequired,
                message = "missing consent"
            };
            var errorNoJobJson = ConsultMessageSerializer.Serialize(errorWithoutJob);
            Assert.That(errorNoJobJson, Does.Not.Contain("job_id"));
            var parsedErrorNoJob = (ErrorMessage)ConsultMessageSerializer.Deserialize(errorNoJobJson);
            Assert.That(parsedErrorNoJob.code, Is.EqualTo(ConsultErrorCodes.ConsentRequired));
            Assert.That(string.IsNullOrEmpty(parsedErrorNoJob.job_id), Is.True);

            var pong = (PongMessage)ConsultMessageSerializer.Deserialize(
                "{\"type\":\"pong\",\"client_ms\":12345,\"server_ms\":500.5}");
            Assert.That(pong.client_ms, Is.EqualTo(12345));
            Assert.That(pong.server_ms, Is.EqualTo(500.5).Within(0.001));
        }

        [Test]
        public void TryDeserialize_InvalidOrUnknownType_ReturnsFalse()
        {
            Assert.That(ConsultMessageSerializer.TryDeserialize("", out _, out _), Is.False);
            Assert.That(ConsultMessageSerializer.TryDeserialize("{\"foo\":1}", out _, out _), Is.False);
            Assert.That(ConsultMessageSerializer.TryDeserialize("{\"type\":\"unknown_msg\"}", out _, out _), Is.False);
            Assert.Throws<FormatException>(() => ConsultMessageSerializer.Deserialize("{\"type\":\"unknown_msg\"}"));
        }

        [Test]
        public void Hello_DebugFalse_OmitsDebugFieldAndMatchesLegacyJsonBytes()
        {
            var withContext = new HelloMessage
            {
                v = 1,
                session_id = "sess-1",
                consent = new ConsentPayload { mic = true, send_to_pc = true },
                sample_rate = 16000,
                work_context = "作業中",
                debug = false
            };

            var withContextJson = ConsultMessageSerializer.Serialize(withContext);
            Assert.That(withContextJson, Does.Not.Contain("debug"));
            Assert.That(
                withContextJson,
                Is.EqualTo("{\"type\":\"hello\",\"v\":1,\"session_id\":\"sess-1\",\"consent\":{\"mic\":true,\"send_to_pc\":true},\"sample_rate\":16000,\"work_context\":\"作業中\"}"));

            var withoutContext = new HelloMessage
            {
                v = 1,
                session_id = "sess-2",
                consent = new ConsentPayload { mic = true, send_to_pc = true },
                sample_rate = 16000,
                work_context = null,
                debug = false
            };

            var withoutContextJson = ConsultMessageSerializer.Serialize(withoutContext);
            Assert.That(withoutContextJson, Does.Not.Contain("debug"));
            Assert.That(withoutContextJson, Does.Not.Contain("work_context"));
            Assert.That(
                withoutContextJson,
                Is.EqualTo("{\"type\":\"hello\",\"v\":1,\"session_id\":\"sess-2\",\"consent\":{\"mic\":true,\"send_to_pc\":true},\"sample_rate\":16000}"));

            var debugEnabled = new HelloMessage
            {
                v = 1,
                session_id = "sess-3",
                consent = new ConsentPayload { mic = true, send_to_pc = true },
                sample_rate = 16000,
                work_context = null,
                debug = true
            };

            var debugJson = ConsultMessageSerializer.Serialize(debugEnabled);
            Assert.That(debugJson, Does.Contain("\"debug\":true"));
            Assert.That(debugJson, Does.Not.Contain("work_context"));
        }

        [Test]
        public void DebugMessage_DeserializesFullPayloadAndNullOptionalFields()
        {
            var fullJson =
                "{\"type\":\"debug\",\"job_id\":\"j2\",\"turn_id\":3," +
                "\"input\":[{\"role\":\"user\",\"content\":\"迷っている\"},{\"role\":\"assistant\",\"content\":\"どこが気になる？\"}]," +
                "\"raw_output\":\"まずは小さく試してみるのはどう？\",\"finish_reason\":\"stop\"," +
                "\"verdict\":\"accepted\",\"reason\":null,\"llm_ms\":512.3,\"cached_tokens\":357}";

            var parsed = ConsultMessageSerializer.Deserialize(fullJson) as DebugMessage;
            Assert.That(parsed, Is.Not.Null);
            Assert.That(parsed.type, Is.EqualTo(ConsultMessageTypes.Debug));
            Assert.That(parsed.job_id, Is.EqualTo("j2"));
            Assert.That(parsed.turn_id, Is.EqualTo(3));
            Assert.That(parsed.input, Is.Not.Null);
            Assert.That(parsed.input.Length, Is.EqualTo(2));
            Assert.That(parsed.input[0].role, Is.EqualTo("user"));
            Assert.That(parsed.input[0].content, Is.EqualTo("迷っている"));
            Assert.That(parsed.input[1].role, Is.EqualTo("assistant"));
            Assert.That(parsed.input[1].content, Is.EqualTo("どこが気になる？"));
            Assert.That(parsed.raw_output, Is.EqualTo("まずは小さく試してみるのはどう？"));
            Assert.That(parsed.finish_reason, Is.EqualTo("stop"));
            Assert.That(parsed.verdict, Is.EqualTo(ConsultDebugVerdicts.Accepted));
            Assert.That(parsed.reason, Is.Null);
            Assert.That(parsed.llm_ms, Is.EqualTo(512.3).Within(0.01));
            Assert.That(parsed.has_cached_tokens, Is.True);
            Assert.That(parsed.CachedTokens, Is.EqualTo(357));

            var fallbackJson =
                "{\"type\":\"debug\",\"job_id\":\"j3\",\"turn_id\":4,\"input\":[]," +
                "\"raw_output\":\"あ\",\"finish_reason\":\"length\"," +
                "\"verdict\":\"fallback\",\"reason\":\"too_short\",\"llm_ms\":88.5,\"cached_tokens\":null}";

            var parsedFallback = ConsultMessageSerializer.Deserialize(fallbackJson) as DebugMessage;
            Assert.That(parsedFallback, Is.Not.Null);
            Assert.That(parsedFallback.verdict, Is.EqualTo(ConsultDebugVerdicts.Fallback));
            Assert.That(parsedFallback.reason, Is.EqualTo("too_short"));
            Assert.That(parsedFallback.has_cached_tokens, Is.False);
            Assert.That(parsedFallback.CachedTokens, Is.Null);
        }

        [Test]
        public void PcGatewayInference_DispatchesDebugEventAndIgnoresUnknownTypeWithoutError()
        {
            using var gateway = new PcGatewayInference();
            DebugMessage receivedDebug = null;
            double receivedAt = -1;
            var errorCount = 0;
            var disconnectedCount = 0;

            gateway.OnDebug += (msg, ts) =>
            {
                receivedDebug = msg;
                receivedAt = ts;
            };
            gateway.OnError += (_, __) => errorCount++;
            gateway.OnDisconnected += _ => disconnectedCount++;

            var dispatch = typeof(PcGatewayInference).GetMethod(
                "DispatchDecodedMessage",
                BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.That(dispatch, Is.Not.Null);

            var debugJson =
                "{\"type\":\"debug\",\"job_id\":\"j2\",\"turn_id\":1,\"input\":[{\"role\":\"user\",\"content\":\"test\"}]," +
                "\"raw_output\":\"raw\",\"finish_reason\":\"stop\",\"verdict\":\"accepted\",\"reason\":null,\"llm_ms\":120.5,\"cached_tokens\":null}";
            Assert.DoesNotThrow(() => dispatch.Invoke(gateway, new object[] { debugJson, 2345.0 }));
            Assert.That(receivedDebug, Is.Not.Null);
            Assert.That(receivedDebug.job_id, Is.EqualTo("j2"));
            Assert.That(receivedDebug.CachedTokens, Is.Null);
            Assert.That(receivedAt, Is.EqualTo(2345.0));

            Assert.DoesNotThrow(() => dispatch.Invoke(gateway, new object[] { "{\"type\":\"future_frame\",\"foo\":1}", 2350.0 }));
            Assert.That(errorCount, Is.EqualTo(0));
            Assert.That(disconnectedCount, Is.EqualTo(0));
        }
    }
}
