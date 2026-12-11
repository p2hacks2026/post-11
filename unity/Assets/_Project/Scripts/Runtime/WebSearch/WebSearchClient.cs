using System;
using System.Collections.Concurrent;
using System.IO;
using System.Net.WebSockets;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using UnityEngine;

namespace KomariAR.WebSearch
{
    /// <summary>
    /// PC のゲートウェイの ws://127.0.0.1:8765/v1/search につなぎ、裏で行った Web 検索の開始・結果・失敗を受け取る。
    /// 検索するかどうかは PC の LLM が相談の発言ごとに決める。PICO から送るものはない。
    /// 設定の「Web 検索」が切のときはつながない（つながっていなければ PC は検索しない）。既定は入。
    /// つながらないときは数秒おきにつなぎ直す。受け取った内容はメインスレッドで通知する。
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class WebSearchClient : MonoBehaviour
    {
        const string k_PrefsKey = "KomariAR.WebSearch.Enabled";
        const int k_MaxMessageBytes = 4 * 1024 * 1024;

        [Serializable]
        public sealed class SearchSource
        {
            public string title;
            public string url;
        }

        /// <summary>そのまま開く出典のページと、ページの中で印を付ける文。</summary>
        [Serializable]
        public sealed class SearchPage
        {
            public string title;
            public string url;
            public string[] fragments;
        }

        [Serializable]
        public sealed class SearchMessage
        {
            public string type;
            public string search_id;
            public string query;
            public string answer;
            /// <summary>画像と図のページ。画像が役立たない検索では空。</summary>
            public string html;
            public string reason;
            public bool available;
            public SearchPage[] pages;
            public SearchSource[] sources;
        }

        [SerializeField] string m_Url = "ws://127.0.0.1:8765/v1/search";
        [Tooltip("つながらないとき、つなぎ直すまでの間隔 [秒]")]
        [SerializeField, Min(1f)] float m_RetrySeconds = 5f;

        readonly ConcurrentQueue<string> m_Inbox = new ConcurrentQueue<string>();
        CancellationTokenSource m_Cts;
        volatile bool m_Connected;
        bool m_Enabled = true;

        public static WebSearchClient instance { get; private set; }

        /// <summary>設定の「Web 検索」。切り替えると保存し、つなぐ・切るを行う。</summary>
        public bool searchEnabled
        {
            get => m_Enabled;
            set
            {
                if (m_Enabled == value)
                    return;
                m_Enabled = value;
                PlayerPrefs.SetInt(k_PrefsKey, value ? 1 : 0);
                PlayerPrefs.Save();
                Restart();
                stateChanged?.Invoke();
            }
        }

        public bool isConnected => m_Connected;

        /// <summary>PC に Exa の API キーがあるか（つないだときに PC が知らせる）。</summary>
        public bool isAvailableOnPc { get; private set; }

        public event Action stateChanged;
        public event Action<SearchMessage> started;
        public event Action<SearchMessage> resultReceived;
        public event Action<SearchMessage> failed;

        void Awake()
        {
            instance = this;
            m_Enabled = PlayerPrefs.GetInt(k_PrefsKey, 1) == 1;
        }

        void OnEnable() => Restart();

        void OnDisable() => Stop();

        void OnDestroy()
        {
            if (instance == this)
                instance = null;
        }

        void Update()
        {
            while (m_Inbox.TryDequeue(out var json))
                Dispatch(json);
        }

        void Restart()
        {
            Stop();
            if (!m_Enabled || !isActiveAndEnabled)
                return;
            m_Cts = new CancellationTokenSource();
            _ = RunAsync(m_Url, TimeSpan.FromSeconds(m_RetrySeconds), m_Cts.Token);
        }

        void Stop()
        {
            if (m_Cts == null)
                return;
            m_Cts.Cancel();
            m_Cts.Dispose();
            m_Cts = null;
            SetConnected(false);
        }

        async Task RunAsync(string url, TimeSpan retry, CancellationToken token)
        {
            var uri = new Uri(url);
            while (!token.IsCancellationRequested)
            {
                using (var socket = new ClientWebSocket())
                {
                    try
                    {
                        await socket.ConnectAsync(uri, token).ConfigureAwait(false);
                        SetConnected(true);
                        await ReceiveLoopAsync(socket, token).ConfigureAwait(false);
                    }
                    catch (Exception)
                    {
                        // ゲートウェイを起動していない間はつながらないのが普通なので、ログには出さない。
                    }
                }
                SetConnected(false);
                try
                {
                    await Task.Delay(retry, token).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return;
                }
            }
        }

        async Task ReceiveLoopAsync(ClientWebSocket socket, CancellationToken token)
        {
            var buffer = new byte[16 * 1024];
            using var message = new MemoryStream();
            while (!token.IsCancellationRequested && socket.State == WebSocketState.Open)
            {
                var result = await socket.ReceiveAsync(new ArraySegment<byte>(buffer), token).ConfigureAwait(false);
                if (result.MessageType == WebSocketMessageType.Close)
                    return;
                message.Write(buffer, 0, result.Count);
                if (message.Length > k_MaxMessageBytes)
                    return;
                if (!result.EndOfMessage)
                    continue;
                if (result.MessageType == WebSocketMessageType.Text)
                    m_Inbox.Enqueue(Encoding.UTF8.GetString(message.GetBuffer(), 0, (int)message.Length));
                message.SetLength(0);
            }
        }

        void SetConnected(bool connected)
        {
            if (m_Connected == connected)
                return;
            m_Connected = connected;
            m_Inbox.Enqueue("{\"type\":\"_connection\"}");
        }

        void Dispatch(string json)
        {
            SearchMessage message;
            try
            {
                message = JsonUtility.FromJson<SearchMessage>(json);
            }
            catch (Exception)
            {
                return;
            }
            if (message == null)
                return;

            switch (message.type)
            {
                case "_connection":
                    if (!m_Connected)
                        isAvailableOnPc = false;
                    stateChanged?.Invoke();
                    break;
                case "search_status":
                    isAvailableOnPc = message.available;
                    stateChanged?.Invoke();
                    break;
                case "search_started":
                    started?.Invoke(message);
                    break;
                case "search_result":
                    resultReceived?.Invoke(message);
                    break;
                case "search_failed":
                    failed?.Invoke(message);
                    break;
            }
        }
    }
}
