using System;
using System.Collections;
using UnityEngine;
using Whisper;
#if UNITY_ANDROID
using UnityEngine.Android;
#endif

namespace KomariAR
{
    /// <summary>
    /// マイクで話した言葉を文字にする(音声入力)。シーンに 1 つ置き、使う側は Toggle() を呼ぶ。
    /// 認識は端末内で動く Whisper(whisper.unity)で行うので、ネット接続も API キーも要らない。
    /// 録音するのはマイクボタンを押してから話し終わるまでの間だけで、音声は認識後に捨てる。
    /// 話し終わり(無音が続いたとき)を自動で検出して録音を止める。
    /// </summary>
    [DisallowMultipleComponent]
    public class VoiceInput : MonoBehaviour
    {
        public enum State
        {
            Idle,
            Listening,
            Recognizing,
        }

        const int k_SampleRate = 16000;

        [SerializeField] WhisperManager m_Whisper;

        [Header("録音")]
        [Tooltip("1 回の録音の最大長 [秒]")]
        [SerializeField, Range(3, 30)] int m_MaxSeconds = 12;
        [Tooltip("話し始めるまで待つ最大時間 [秒]。この間に声が無ければ何もせず終わる")]
        [SerializeField, Min(1f)] float m_WaitForSpeechSeconds = 5f;
        [Tooltip("話し終わったとみなす無音の長さ [秒]")]
        [SerializeField, Min(0.2f)] float m_SilenceSeconds = 1.0f;
        [Tooltip("声とみなす音量(RMS)の下限。周囲の雑音がこれより大きいときは雑音の 3 倍を使う")]
        [SerializeField, Range(0.001f, 0.2f)] float m_VoiceThreshold = 0.015f;

        Coroutine m_Routine;
        AudioClip m_Clip;
        Action<string> m_OnResult;
        bool m_StopRequested;
        string m_Device;

        public State state { get; private set; }

        /// <summary>相談機能など外部からマイク開始が抑止されているか。</summary>
        public bool isBlocked { get; private set; }

        /// <summary>音声認識モデルの読み込みが終わっているか。</summary>
        public bool isReady => m_Whisper != null && m_Whisper.IsLoaded;

        /// <summary>state か isReady が変わったときに呼ばれる。</summary>
        public event Action stateChanged;

        IEnumerator Start()
        {
            if (m_Whisper == null)
                m_Whisper = FindFirstObjectByType<WhisperManager>();

            // モデルの読み込み完了をボタン表示に反映させる。
            while (!isReady)
                yield return null;
            Debug.Log("[KomariAR] 音声認識モデルの読み込みが終わりました。");
            stateChanged?.Invoke();

            yield return RunSelfTest();
        }

        /// <summary>
        /// 動作確認用: アプリのデータフォルダに voicetest.f32(16kHz・モノラル・32bit float の生データ)が
        /// 置いてあれば、起動時に 1 回だけ認識して結果と所要時間をログに出す。
        /// 人が話さなくても、実機で認識が動くことを確かめられる。ファイルが無ければ何もしない。
        /// </summary>
        IEnumerator RunSelfTest()
        {
            var path = System.IO.Path.Combine(Application.persistentDataPath, "voicetest.f32");
            if (!System.IO.File.Exists(path))
                yield break;

            var bytes = System.IO.File.ReadAllBytes(path);
            var samples = new float[bytes.Length / 4];
            Buffer.BlockCopy(bytes, 0, samples, 0, samples.Length * 4);
            Debug.Log("[KomariAR] 音声認識の自己テストを実行します: " + path);
            m_OnResult = null;
            yield return Recognize(samples);
        }

        /// <summary>
        /// 待機中なら聞き取りを始め、聞き取り中ならそこで打ち切って認識に進む。
        /// </summary>
        /// <param name="onResult">認識できた文章を受け取る。聞き取れなかったときは呼ばれない。</param>
        public void Toggle(Action<string> onResult)
        {
            switch (state)
            {
                case State.Idle:
                    if (!isReady || isBlocked)
                    {
                        if (isBlocked)
                            stateChanged?.Invoke();
                        return;
                    }
                    m_OnResult = onResult;
                    m_StopRequested = false;
                    m_Routine = StartCoroutine(Listen());
                    break;
                case State.Listening:
                    m_StopRequested = true;
                    break;
            }
        }

        /// <summary>外部機能（相談など）からマイクの開始を抑止・解除する。</summary>
        public void SetBlocked(bool blocked)
        {
            if (isBlocked == blocked)
                return;
            isBlocked = blocked;
            stateChanged?.Invoke();
        }

        /// <summary>聞き取り中（または権限確認中）であれば録音を中止し、認識せず待機へ戻る。</summary>
        public void CancelListening()
        {
            if (state == State.Recognizing)
                return;
            if (!HasActiveRecordingOrRoutine)
                return;

            StopRecordingImmediate();
            SetState(State.Idle);
        }

        void OnDisable()
        {
            if (HasActiveRecordingOrRoutine)
                StopRecordingImmediate();
            SetState(State.Idle);
        }

        bool HasActiveRecordingOrRoutine => m_Routine != null || m_Clip != null;

        void StopRecordingImmediate()
        {
            if (!HasActiveRecordingOrRoutine)
                return;

            if (m_Routine != null)
            {
                StopCoroutine(m_Routine);
                m_Routine = null;
            }

            m_StopRequested = false;
            m_OnResult = null;

            // 自分が始めた録音（m_Clip 保持中）だけ止め、他機能（相談など）の録音は止めない。
            if (m_Clip != null)
            {
                Microphone.End(m_Device);
                Destroy(m_Clip);
                m_Clip = null;
            }
        }

        IEnumerator Listen()
        {
#if UNITY_ANDROID && !UNITY_EDITOR
            if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
            {
                var answered = false;
                var callbacks = new PermissionCallbacks();
                callbacks.PermissionGranted += _ => answered = true;
                callbacks.PermissionDenied += _ => answered = true;
                Permission.RequestUserPermission(Permission.Microphone, callbacks);
                while (!answered)
                    yield return null;

                if (!Permission.HasUserAuthorizedPermission(Permission.Microphone))
                {
                    Debug.LogWarning("[KomariAR] マイクの使用が許可されませんでした。");
                    m_Routine = null;
                    yield break;
                }
            }
#endif
            if (Microphone.devices.Length == 0)
            {
                Debug.LogWarning("[KomariAR] マイクが見つかりません。");
                m_Routine = null;
                yield break;
            }

            m_Device = null; // 既定のマイク
            var clip = Microphone.Start(m_Device, false, m_MaxSeconds, k_SampleRate);
            m_Clip = clip;
            if (clip == null)
            {
                Debug.LogWarning("[KomariAR] マイクの録音を開始できませんでした。");
                m_Routine = null;
                yield break;
            }
            SetState(State.Listening);

            var window = new float[k_SampleRate / 10]; // 0.1 秒ぶん
            var noise = 0f;
            var noiseFrames = 0;
            var heardSpeech = false;
            var silence = 0f;
            var started = Time.unscaledTime;

            while (Microphone.IsRecording(m_Device) && !m_StopRequested)
            {
                yield return null;

                var now = Microphone.GetPosition(m_Device);
                if (now < window.Length)
                    continue;

                clip.GetData(window, now - window.Length);
                var sum = 0f;
                foreach (var sample in window)
                    sum += sample * sample;
                var level = Mathf.Sqrt(sum / window.Length);

                // 最初の 0.3 秒は周囲の雑音の大きさを測る。
                var elapsed = Time.unscaledTime - started;
                if (elapsed < 0.3f)
                {
                    noise += level;
                    noiseFrames++;
                    continue;
                }

                var threshold = Mathf.Max(m_VoiceThreshold, noiseFrames > 0 ? noise / noiseFrames * 3f : 0f);
                if (level >= threshold)
                {
                    heardSpeech = true;
                    silence = 0f;
                }
                else
                {
                    silence += Time.unscaledDeltaTime;
                }

                if (heardSpeech && silence >= m_SilenceSeconds)
                    break;
                if (!heardSpeech && elapsed >= m_WaitForSpeechSeconds)
                    break;
            }

            // 最後まで録り切ったときは録音が自動で止まっているので、その場合は全体を使う。
            var length = Microphone.IsRecording(m_Device) ? Microphone.GetPosition(m_Device) : clip.samples;
            Microphone.End(m_Device);

            if ((!heardSpeech && !m_StopRequested) || length < k_SampleRate / 4)
            {
                // 無音を認識にかけると、でたらめな文章が出ることがあるので捨てる。
                Destroy(clip);
                m_Clip = null;
                SetState(State.Idle);
                m_Routine = null;
                yield break;
            }

            var samples = new float[length];
            clip.GetData(samples, 0);
            Destroy(clip);
            m_Clip = null;

            yield return Recognize(samples);
            m_Routine = null;
        }

        IEnumerator Recognize(float[] samples)
        {
            SetState(State.Recognizing);

            var seconds = samples.Length / (float)k_SampleRate;
            // 短い音声では、モデルが見る長さ(本来は 30 秒ぶん = 1500)を縮めて速くする。
            m_Whisper.audioCtx = Mathf.Clamp(Mathf.CeilToInt(seconds * 50f) + 32, 128, 1500);

            var startTime = Time.realtimeSinceStartup;
            var task = m_Whisper.GetTextAsync(samples, k_SampleRate, 1);
            while (!task.IsCompleted)
                yield return null;

            var text = string.Empty;
            if (task.IsFaulted)
                Debug.LogException(task.Exception);
            else if (task.Result != null)
                text = Clean(task.Result.Result);

            Debug.Log($"[KomariAR] 音声認識: {seconds:F1} 秒の音声を {Time.realtimeSinceStartup - startTime:F1} 秒で認識（{text.Length} 文字）");

            SetState(State.Idle);
            if (text.Length > 0)
                m_OnResult?.Invoke(text);
        }

        static string Clean(string text)
        {
            if (string.IsNullOrEmpty(text))
                return string.Empty;

            text = text.Trim();
            // 音が無い・聞き取れないときに出る注記([音楽] (拍手) など)は捨てる。
            if (text.StartsWith("[") || text.StartsWith("(") || text.StartsWith("(") || text.StartsWith("【"))
                return string.Empty;
            // 検索語にするので、文末の句点は落とす。
            return text.TrimEnd('。', '.', '、', ' ', ' ');
        }

        void SetState(State next)
        {
            if (state == next)
                return;
            state = next;
            stateChanged?.Invoke();
        }
    }
}
