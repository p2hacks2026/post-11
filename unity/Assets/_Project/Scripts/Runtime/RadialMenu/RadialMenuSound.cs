using UnityEngine;

namespace KomariAR.RadialMenu
{
    /// <summary>
    /// 決定のときの「ポッ」という短い音をコードで作る（外部の音素材は使わない）。
    /// 高めの音程から少し下がる正弦波に、速い減衰をかけた 75 ms の音。
    /// </summary>
    public static class RadialMenuSound
    {
        const int k_SampleRate = 44100;
        const float k_DurationSeconds = 0.075f;
        const float k_StartFrequencyHz = 1150f;
        const float k_EndFrequencyHz = 620f;
        // 立ち上がり [秒]。0 から急に鳴らすとプチッと鳴るので、ごく短くなめらかに上げる。
        const float k_AttackSeconds = 0.003f;
        // 減衰の速さ [1/秒]。75 ms の終わりでほぼ聞こえなくなる値。
        const float k_DecayRate = 55f;
        const float k_Amplitude = 0.8f;

        public static AudioClip CreatePopClip()
        {
            var sampleCount = Mathf.CeilToInt(k_SampleRate * k_DurationSeconds);
            var samples = new float[sampleCount];
            var phase = 0.0;
            for (var i = 0; i < sampleCount; i++)
            {
                var t = (float)i / k_SampleRate;
                var progress = t / k_DurationSeconds;
                // 周波数は指数的に下げる（耳には一定の速さで下がって聞こえる）。
                var frequency = k_StartFrequencyHz * Mathf.Pow(k_EndFrequencyHz / k_StartFrequencyHz, progress);
                phase += 2.0 * Mathf.PI * frequency / k_SampleRate;

                var attack = Mathf.Clamp01(t / k_AttackSeconds);
                var envelope = attack * Mathf.Exp(-k_DecayRate * t);
                samples[i] = (float)System.Math.Sin(phase) * envelope * k_Amplitude;
            }

            var clip = AudioClip.Create("RadialMenuPop", sampleCount, 1, k_SampleRate, false);
            clip.SetData(samples, 0);
            return clip;
        }
    }
}
