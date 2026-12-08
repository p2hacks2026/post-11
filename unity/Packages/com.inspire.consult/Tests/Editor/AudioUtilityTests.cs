using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using Inspire.Consult.Audio;
using NUnit.Framework;

namespace Inspire.Consult.Tests.Editor
{
    public sealed class AudioUtilityTests
    {
        [Test]
        public void PcmResampler_16kMono_EmitsExact512SampleLittleEndianChunks()
        {
            var resampler = new PcmResampler(16000, 512);
            var samples = new float[1024];
            for (var i = 0; i < samples.Length; i++)
            {
                samples[i] = i % 2 == 0 ? 0.5f : -0.5f;
            }

            var chunks = new List<byte[]>();
            resampler.PushInterleavedFloat(samples, 1024, channels: 1, inputSampleRate: 16000, c => chunks.Add(c));

            Assert.That(chunks.Count, Is.EqualTo(2));
            Assert.That(chunks[0].Length, Is.EqualTo(1024));
            Assert.That(chunks[1].Length, Is.EqualTo(1024));

            var sample0 = (short)(chunks[0][0] | (chunks[0][1] << 8));
            var sample1 = (short)(chunks[0][2] | (chunks[0][3] << 8));
            Assert.That(sample0, Is.InRange(16380, 16386));
            Assert.That(sample1, Is.InRange(-16386, -16380));
        }

        [Test]
        public void PcmResampler_48kStereo_DownmixesAndResamplesTo16kMono()
        {
            var resampler = new PcmResampler(16000, 512);
            // 3072 stereo frames at 48 kHz ~= 1024 mono frames at 16 kHz (2 chunks, minus 1 boundary sample)
            var frameCount = 3075;
            var interleaved = new float[frameCount * 2];
            for (var i = 0; i < frameCount; i++)
            {
                interleaved[i * 2] = 0.8f;
                interleaved[i * 2 + 1] = 0.2f;
            }

            var chunks = new List<byte[]>();
            resampler.PushInterleavedFloat(interleaved, frameCount, channels: 2, inputSampleRate: 48000, c => chunks.Add(c));

            Assert.That(chunks.Count, Is.EqualTo(2));
            var sample0 = (short)(chunks[0][0] | (chunks[0][1] << 8));
            // Average of 0.8 and 0.2 is 0.5 -> ~16384
            Assert.That(sample0, Is.InRange(16300, 16450));
        }

        [Test]
        public void WavPcmDecoder_Decodes48kStereo16BitWavTo16kMonoPcm16Le()
        {
            var wavBytes = BuildSyntheticPcm16Wav(sampleRate: 48000, channels: 2, frames: 4800, leftValue: 16000, rightValue: 8000);
            var pcm = WavPcmDecoder.DecodeToPcm16LeMono16k(wavBytes);

            // 4800 frames at 48 kHz = 0.1s = 1600 samples at 16 kHz = 3200 bytes
            Assert.That(pcm.Length, Is.EqualTo(3200));
            var firstSample = (short)(pcm[0] | (pcm[1] << 8));
            Assert.That(firstSample, Is.InRange(11900, 12100));
        }

        [Test]
        public void WavFileCapture_StreamsChunksAtRealTimePaceUsingInjectedClock()
        {
            var tempPath = Path.Combine(Path.GetTempPath(), $"inspire_test_{Guid.NewGuid():N}.wav");
            try
            {
                // 0.1s at 16kHz = 1600 samples = 3200 bytes -> 3 chunks of 1024 bytes + 128 byte tail
                var wavBytes = BuildSyntheticPcm16Wav(sampleRate: 16000, channels: 1, frames: 1600, leftValue: 1000, rightValue: 1000);
                File.WriteAllBytes(tempPath, wavBytes);

                var clock = new FakeClock(0);
                var received = new List<byte[]>();

                using (var capture = new WavFileCapture(tempPath, loop: false, clock: clock))
                {
                    capture.OnAudioChunk += chunk => received.Add(chunk);
                    capture.StartCapture();
                    Assert.That(capture.IsCapturing, Is.True);

                    capture.Tick();
                    Assert.That(received.Count, Is.EqualTo(0));

                    // 32 ms = 512 samples = 1024 bytes -> 1 chunk
                    clock.Advance(32);
                    capture.Tick();
                    Assert.That(received.Count, Is.EqualTo(1));
                    Assert.That(received[0].Length, Is.EqualTo(1024));

                    // Advance past full duration -> remaining chunks emitted and capture finishes
                    clock.Advance(200);
                    capture.Tick();
                    Assert.That(received.Count, Is.EqualTo(4));
                    Assert.That(received[3].Length, Is.EqualTo(128));
                    Assert.That(capture.IsCapturing, Is.False);
                }
            }
            finally
            {
                if (File.Exists(tempPath))
                {
                    File.Delete(tempPath);
                }
            }
        }

        [Test]
        public void WavFileCapture_MissingFile_RaisesOnCaptureUnavailable()
        {
            var unavailableReason = string.Empty;
            using (var capture = new WavFileCapture(Path.Combine(Path.GetTempPath(), $"missing_{Guid.NewGuid():N}.wav")))
            {
                capture.OnCaptureUnavailable += reason => unavailableReason = reason;
                capture.StartCapture();

                Assert.That(capture.IsCapturing, Is.False);
                Assert.That(unavailableReason, Is.EqualTo("wav_file_not_found"));
            }
        }

        private static byte[] BuildSyntheticPcm16Wav(int sampleRate, ushort channels, int frames, short leftValue, short rightValue)
        {
            var dataSize = frames * channels * 2;
            using (var ms = new MemoryStream())
            using (var bw = new BinaryWriter(ms, Encoding.ASCII))
            {
                bw.Write(Encoding.ASCII.GetBytes("RIFF"));
                bw.Write(36 + dataSize);
                bw.Write(Encoding.ASCII.GetBytes("WAVE"));
                bw.Write(Encoding.ASCII.GetBytes("fmt "));
                bw.Write(16);
                bw.Write((ushort)1); // PCM
                bw.Write(channels);
                bw.Write(sampleRate);
                bw.Write(sampleRate * channels * 2);
                bw.Write((ushort)(channels * 2));
                bw.Write((ushort)16);
                bw.Write(Encoding.ASCII.GetBytes("data"));
                bw.Write(dataSize);
                for (var i = 0; i < frames; i++)
                {
                    bw.Write(leftValue);
                    if (channels == 2)
                    {
                        bw.Write(rightValue);
                    }
                }

                return ms.ToArray();
            }
        }
    }
}
