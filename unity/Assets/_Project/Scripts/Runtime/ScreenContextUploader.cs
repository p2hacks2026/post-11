using System;
using System.Collections;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Text;
using System.Threading.Tasks;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace KomariAR
{
    /// <summary>
    /// 映している PC(Windows / Mac)の画面を約1分ごとに PC のゲートウェイへ送り、作業メモに足してもらう。
    /// リアルタイムではない。起動時の同意があり、独り言の記録を止めていないときだけ、前回送ったときから変わった窓を
    /// 1 回に最大 3 枚送る。PC の「消去」や読み取りの失敗で抜けないよう、変わらない窓も 10 分たてば送り直す。
    /// 縮小・JPEG 化・送信は裏のスレッドで行い、描画を止めない。仕様は docs/consult-protocol.md §15。
    /// </summary>
    public class ScreenContextUploader : MonoBehaviour
    {
        // Player Settings で HTTP が不許可のため、UnityWebRequest ではなく HttpClient を使う。
        const string k_ScreenUrl = "http://127.0.0.1:8765/v1/screen";
        const float k_IntervalSeconds = 60f;
        const int k_MaxScreensPerRound = 3;
        const int k_MaxDisplayNameChars = 40;
        const float k_DisabledRetrySeconds = 600f;
        const float k_ResendSeconds = 600f;

        static HttpClient s_Http;

        readonly Dictionary<int, (byte[] signature, float time)> m_Sent = new Dictionary<int, (byte[], float)>();
        ConsultWindowBridge m_Bridge;
        float m_DisabledUntil;

        enum UploadResult { Sent, Unchanged, Disabled, Failed }

        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
        static void CreateOnStartup()
        {
            if (FindAnyObjectByType<ScreenContextUploader>() != null)
                return;

            var go = new GameObject(nameof(ScreenContextUploader));
            DontDestroyOnLoad(go);
            go.AddComponent<ScreenContextUploader>();
        }

        void OnEnable() => StartCoroutine(UploadPeriodically());

        IEnumerator UploadPeriodically()
        {
            var wait = new WaitForSecondsRealtime(k_IntervalSeconds);
            while (true)
            {
                yield return wait;
                if (!CanUpload())
                    continue;

                var sent = 0;
                // 送信を待つ間にウィンドウが増減してもよいよう、一覧を写してから回す。
                foreach (var surface in new List<MacDisplaySurface>(MacLink.instance.windows))
                {
                    if (sent >= k_MaxScreensPerRound)
                        break;
                    if (surface == null || !surface.TryCopyFrame(out var nv12, out var width, out var height))
                        continue;

                    var displayId = surface.displayId;
                    var displayName = DisplayLabel(surface);
                    var signature = ScreenFrameEncoder.Signature(nv12, width, height);
                    if (m_Sent.TryGetValue(displayId, out var previous) &&
                        Time.realtimeSinceStartup - previous.time < k_ResendSeconds &&
                        !ScreenFrameEncoder.Differs(previous.signature, signature))
                        continue;

                    var upload = Task.Run(() => Upload(displayId, displayName, nv12, width, height));
                    yield return new WaitUntil(() => upload.IsCompleted);

                    var result = upload.Status == TaskStatus.RanToCompletion ? upload.Result : UploadResult.Failed;
                    if (result == UploadResult.Disabled)
                    {
                        m_DisabledUntil = Time.realtimeSinceStartup + k_DisabledRetrySeconds;
                        break;
                    }
                    if (result == UploadResult.Failed)
                        continue;

                    m_Sent[displayId] = (signature, Time.realtimeSinceStartup);
                    sent++;
                }
            }
        }

        bool CanUpload()
        {
            if (Time.realtimeSinceStartup < m_DisabledUntil || MacLink.instance == null)
                return false;
            if (m_Bridge == null)
                m_Bridge = FindAnyObjectByType<ConsultWindowBridge>();
            // 「記録を止める」を押したら、声と同じく画面も送らない。
            return m_Bridge != null && m_Bridge.hasConsent &&
                   m_Bridge.monologueListener != null && m_Bridge.monologueListener.IsUserRecordingEnabled;
        }

        static string DisplayLabel(MacDisplaySurface surface)
        {
            var name = string.IsNullOrWhiteSpace(surface.displayName) ? $"画面{surface.displayId}" : surface.displayName.Trim();
            return name.Length > k_MaxDisplayNameChars ? name.Substring(0, k_MaxDisplayNameChars) : name;
        }

        static async Task<UploadResult> Upload(int displayId, string displayName, byte[] nv12, int width, int height)
        {
            var jpeg = ScreenFrameEncoder.EncodeJpeg(nv12, width, height);
            // 名前は同じものがあり得るので、PC は display_id で窓を見分ける。
            var json = "{\"display_id\":" + displayId + ",\"display\":\"" + EscapeJson(displayName) +
                       "\",\"jpeg\":\"" + Convert.ToBase64String(jpeg) + "\"}";
            try
            {
                s_Http ??= new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var response = await s_Http.PostAsync(k_ScreenUrl, content).ConfigureAwait(false);
                if (response.StatusCode == HttpStatusCode.ServiceUnavailable)
                    return UploadResult.Disabled;
                if (!response.IsSuccessStatusCode)
                    return UploadResult.Failed;
                return response.StatusCode == HttpStatusCode.Accepted ? UploadResult.Sent : UploadResult.Unchanged;
            }
            catch (Exception exception) when (exception is HttpRequestException || exception is TaskCanceledException)
            {
                // PC のゲートウェイが動いていない。1分後にまた試す。
                return UploadResult.Failed;
            }
        }

        static string EscapeJson(string text)
        {
            var builder = new StringBuilder(text.Length);
            foreach (var c in text)
            {
                if (c == '"' || c == '\\')
                    builder.Append('\\').Append(c);
                else if (c < ' ')
                    builder.Append("\\u").Append(((int)c).ToString("x4"));
                else
                    builder.Append(c);
            }
            return builder.ToString();
        }
    }

    /// <summary>NV12 のフレームを、送るかどうかの比較用の値と、縮めた JPEG にする。どのスレッドからでも呼べる。</summary>
    static class ScreenFrameEncoder
    {
        const int k_MaxSide = 1024;
        const int k_JpegQuality = 80;
        const int k_GridColumns = 16;
        const int k_GridRows = 9;
        const int k_GridSampleStep = 4;
        // 時計の数字やカーソルの小さな動きでは送り直さないよう、区画の平均の明るさがこれより変わったときだけ送る。
        const int k_ChangedLevel = 6;

        /// <summary>画面を 16×9 の区画に分けた、区画ごとの平均の明るさ。</summary>
        public static byte[] Signature(byte[] nv12, int width, int height)
        {
            var sums = new int[k_GridColumns * k_GridRows];
            var counts = new int[sums.Length];
            for (var y = 0; y < height; y += k_GridSampleStep)
            {
                var row = y * k_GridRows / height * k_GridColumns;
                var offset = y * width;
                for (var x = 0; x < width; x += k_GridSampleStep)
                {
                    var cell = row + x * k_GridColumns / width;
                    sums[cell] += nv12[offset + x];
                    counts[cell]++;
                }
            }

            var signature = new byte[sums.Length];
            for (var i = 0; i < sums.Length; i++)
                signature[i] = (byte)(counts[i] > 0 ? sums[i] / counts[i] : 0);
            return signature;
        }

        public static bool Differs(byte[] previous, byte[] current)
        {
            if (previous.Length != current.Length)
                return true;
            for (var i = 0; i < current.Length; i++)
            {
                if (Math.Abs(previous[i] - current[i]) >= k_ChangedLevel)
                    return true;
            }
            return false;
        }

        /// <summary>長辺が 1024px 以下になるよう整数分の 1 に縮め(明るさは区画の平均)、BT.709 で RGB にして JPEG にする。</summary>
        public static byte[] EncodeJpeg(byte[] nv12, int width, int height)
        {
            var step = Math.Max(1, (Math.Max(width, height) + k_MaxSide - 1) / k_MaxSide);
            var outWidth = width / step;
            var outHeight = height / step;
            var chromaOffset = width * height;
            var chromaWidth = width / 2;
            var chromaHeight = height / 2;
            var rgb = new byte[outWidth * outHeight * 3];
            var area = step * step;

            for (var oy = 0; oy < outHeight; oy++)
            {
                // 映像は上の行から届くが、テクスチャの並びは下の行からなので上下を入れ替える。
                var outRow = (outHeight - 1 - oy) * outWidth * 3;
                var top = oy * step;
                for (var ox = 0; ox < outWidth; ox++)
                {
                    var left = ox * step;
                    var luma = 0;
                    for (var dy = 0; dy < step; dy++)
                    {
                        var offset = (top + dy) * width + left;
                        for (var dx = 0; dx < step; dx++)
                            luma += nv12[offset + dx];
                    }

                    // 幅や高さが奇数でも UV 面の外を読まないよう、端で止める。
                    var chromaX = Math.Min((left + step / 2) / 2, chromaWidth - 1);
                    var chromaY = Math.Min((top + step / 2) / 2, chromaHeight - 1);
                    var chroma = chromaOffset + (chromaY * chromaWidth + chromaX) * 2;
                    var u = nv12[chroma] - 128;
                    var v = nv12[chroma + 1] - 128;
                    var c = (luma / area - 16) * 1.164f;

                    var index = outRow + ox * 3;
                    rgb[index] = ToByte(c + 1.793f * v);
                    rgb[index + 1] = ToByte(c - 0.213f * u - 0.533f * v);
                    rgb[index + 2] = ToByte(c + 2.112f * u);
                }
            }

            return ImageConversion.EncodeArrayToJPG(
                rgb, GraphicsFormat.R8G8B8_SRGB, (uint)outWidth, (uint)outHeight, 0, k_JpegQuality);
        }

        static byte ToByte(float value) => (byte)Math.Clamp((int)(value + 0.5f), 0, 255);
    }
}
