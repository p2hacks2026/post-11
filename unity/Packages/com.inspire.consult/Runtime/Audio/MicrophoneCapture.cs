using System;
using UnityEngine;
#if UNITY_ANDROID && !UNITY_EDITOR
using UnityEngine.Android;
#endif

namespace Inspire.Consult.Audio
{
    public interface IMicrophoneYieldable
    {
        void StopCapturePreservingExternalRecording(string externalDeviceName = null);
    }

    public sealed class MicrophoneCapture : IAudioCapture, IMicrophoneYieldable
    {
        private const int RequestedFrequency = PcmResampler.TargetSampleRate;
        private const int BufferLengthSeconds = 2;

        private readonly string _preferredDeviceName;
        private readonly PcmResampler _resampler = new PcmResampler();

        private AudioClip _clip;
        private string _activeDevice;
        private int _lastSamplePosition;
        private bool _captureRequested;
#if UNITY_ANDROID && !UNITY_EDITOR
        private bool _permissionPending;
#endif
        private float[] _readBuffer;

        public bool IsCapturing => _captureRequested && _clip != null;
        public event Action<byte[]> OnAudioChunk;
        public event Action<string> OnCaptureUnavailable;
        public event Action<string> OnPermissionDenied;

        public MicrophoneCapture(string preferredDeviceName = null)
        {
            _preferredDeviceName = string.IsNullOrWhiteSpace(preferredDeviceName)
                ? null
                : preferredDeviceName.Trim();
        }

        public void StartCapture()
        {
            if (_captureRequested)
            {
                return;
            }

            _captureRequested = true;

#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                RequestAndroidPermission();
                return;
            }
#endif
            BeginRecordingInternal();
        }

        public void StopCapture()
        {
            _captureRequested = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            _permissionPending = false;
#endif
            StopRecordingInternal(endMicrophoneDevice: true);
        }

        public void StopCapturePreservingExternalRecording(string externalDeviceName = null)
        {
            _captureRequested = false;
#if UNITY_ANDROID && !UNITY_EDITOR
            _permissionPending = false;
#endif
            // VoiceInput.Listen() は既定マイク（null）で録音を開始する。
            // 同一デバイスと確実に言えるとき（マイクが 1 台だけ、またはデバイス名一致）だけ End を省き、
            // 別デバイスが録音中のまま残るのを防ぐ。
            var shouldEndMicrophoneDevice = !ShouldPreserveExternalRecording(
                _activeDevice,
                externalDeviceName,
                Microphone.devices);
            StopRecordingInternal(endMicrophoneDevice: shouldEndMicrophoneDevice);
        }

        internal static bool ShouldPreserveExternalRecording(
            string activeDevice,
            string externalDeviceName,
            string[] availableDevices)
        {
            if (availableDevices != null && availableDevices.Length == 1)
            {
                return true;
            }

            var isActiveEmpty = string.IsNullOrEmpty(activeDevice);
            var isExternalEmpty = string.IsNullOrEmpty(externalDeviceName);
            if (isActiveEmpty || isExternalEmpty)
            {
                return isActiveEmpty && isExternalEmpty;
            }

            return string.Equals(activeDevice, externalDeviceName, StringComparison.Ordinal);
        }

        public void Tick()
        {
            if (!_captureRequested || _clip == null)
            {
                return;
            }

            var currentPos = Microphone.GetPosition(_activeDevice);
            if (currentPos < 0 || currentPos == _lastSamplePosition)
            {
                return;
            }

            var clipSamples = _clip.samples;
            var availableSamples = currentPos >= _lastSamplePosition
                ? currentPos - _lastSamplePosition
                : (clipSamples - _lastSamplePosition) + currentPos;

            if (availableSamples <= 0)
            {
                return;
            }

            var channels = _clip.channels;
            var clipFreq = _clip.frequency;

            if (currentPos > _lastSamplePosition)
            {
                ReadAndPushSegment(_lastSamplePosition, availableSamples, channels, clipFreq);
            }
            else
            {
                var firstPart = clipSamples - _lastSamplePosition;
                if (firstPart > 0)
                {
                    ReadAndPushSegment(_lastSamplePosition, firstPart, channels, clipFreq);
                }

                if (currentPos > 0)
                {
                    ReadAndPushSegment(0, currentPos, channels, clipFreq);
                }
            }

            _lastSamplePosition = currentPos;
        }

        public void Dispose()
        {
            StopCapture();
        }

        private void ReadAndPushSegment(int offsetSamples, int sampleCount, int channels, int sampleRate)
        {
            var requiredFloats = sampleCount * channels;
            if (_readBuffer == null || _readBuffer.Length < requiredFloats)
            {
                _readBuffer = new float[requiredFloats];
            }

            if (_clip.GetData(_readBuffer, offsetSamples))
            {
                _resampler.PushInterleavedFloat(
                    _readBuffer,
                    sampleCount,
                    channels,
                    sampleRate,
                    chunk => OnAudioChunk?.Invoke(chunk));
            }
        }

        private void BeginRecordingInternal()
        {
            StopRecordingInternal(endMicrophoneDevice: true);

            var devices = Microphone.devices;
            if (devices == null || devices.Length == 0)
            {
                Debug.LogWarning("[InspireConsult] No microphone device available.");
                _captureRequested = false;
                NotifyCaptureUnavailable("no_microphone_device");
                return;
            }

            _activeDevice = ResolveDeviceName(devices);
            var frequency = ResolveSampleRate(_activeDevice);

            _resampler.Reset();
            _lastSamplePosition = 0;
            _clip = Microphone.Start(_activeDevice, true, BufferLengthSeconds, frequency);

            if (_clip == null)
            {
                Debug.LogWarning("[InspireConsult] Failed to start microphone recording.");
                _captureRequested = false;
                NotifyCaptureUnavailable("microphone_start_failed");
            }
        }

        private void StopRecordingInternal(bool endMicrophoneDevice)
        {
            if (_clip != null)
            {
                if (endMicrophoneDevice && Microphone.IsRecording(_activeDevice))
                {
                    Microphone.End(_activeDevice);
                }

                UnityEngine.Object.Destroy(_clip);
                _clip = null;
            }

            _lastSamplePosition = 0;
            _resampler.Reset();
        }

        private string ResolveDeviceName(string[] devices)
        {
            if (string.IsNullOrEmpty(_preferredDeviceName))
            {
                return devices[0];
            }

            for (var i = 0; i < devices.Length; i++)
            {
                if (string.Equals(devices[i], _preferredDeviceName, StringComparison.Ordinal))
                {
                    return devices[i];
                }
            }

            return devices[0];
        }

        private static int ResolveSampleRate(string deviceName)
        {
            Microphone.GetDeviceCaps(deviceName, out var minFreq, out var maxFreq);
            if (minFreq == 0 && maxFreq == 0)
            {
                return RequestedFrequency;
            }

            if (RequestedFrequency >= minFreq && RequestedFrequency <= maxFreq)
            {
                return RequestedFrequency;
            }

            return Math.Clamp(RequestedFrequency, minFreq, maxFreq);
        }

        private void NotifyCaptureUnavailable(string reason)
        {
            OnCaptureUnavailable?.Invoke(reason);
        }

        private void NotifyPermissionDenied(string permission)
        {
            OnPermissionDenied?.Invoke(permission);
            NotifyCaptureUnavailable("permission_denied");
        }

#if UNITY_ANDROID && !UNITY_EDITOR
        private void RequestAndroidPermission()
        {
            if (_permissionPending)
            {
                return;
            }

            _permissionPending = true;
            var callbacks = new PermissionCallbacks();
            callbacks.PermissionGranted += _ =>
            {
                _permissionPending = false;
                if (_captureRequested)
                {
                    BeginRecordingInternal();
                }
            };
            callbacks.PermissionDenied += permission =>
            {
                _permissionPending = false;
                _captureRequested = false;
                NotifyPermissionDenied(permission);
            };

            Permission.RequestUserPermission(Permission.Microphone, callbacks);
        }
#endif
    }
}
