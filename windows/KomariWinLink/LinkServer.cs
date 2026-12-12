using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;

namespace KomariWinLink;

/// <summary>
/// PICO からの接続を待ち、1 台とだけやりとりする。新しくつながったら古いほうは切る(Mac 版と同じ)。
/// 待ち受けは 127.0.0.1 だけ。PICO とは USB の adb reverse でつながるので、外のネットワークには開かない。
/// </summary>
sealed class LinkServer : IDisposable
{
    // 送信が詰まったときの間引きの目安(Mac 版と同じ値)
    const long DropAboveBytes = 6_000_000;
    const long ResumeBelowBytes = 1_500_000;
    static readonly TimeSpan KeyframeRequestInterval = TimeSpan.FromMilliseconds(500);

    readonly TcpListener m_Listener = new(IPAddress.Loopback, Protocol.Port);
    readonly object m_Lock = new();
    Client? m_Client;
    bool m_Disposed;

    /// <summary>つながったとき。</summary>
    public event Action? Connected;
    /// <summary>切れたとき。</summary>
    public event Action? Disconnected;
    /// <summary>PICO から 1 通届いたとき(受信用のスレッド上)。</summary>
    public event Action<Protocol.Header, byte[]>? MessageReceived;

    public bool IsConnected
    {
        get { lock (m_Lock) return m_Client != null; }
    }

    public void Start()
    {
        m_Listener.Start();
        new Thread(AcceptLoop) { IsBackground = true, Name = "accept" }.Start();
    }

    public void Send(byte type, uint displayId, ushort flags, ReadOnlySpan<byte> payload)
    {
        Client? client;
        lock (m_Lock) client = m_Client;
        client?.Enqueue(Protocol.Encode(type, displayId, flags, payload));
    }

    /// <summary>
    /// 映像 1 フレームを送る。回線が詰まっているときは捨て、空いたらキーフレームからやり直す(ディスプレイごとに判断する)。
    /// やり直しのキーフレームが要るときは requestKeyframe を呼ぶ。同じディスプレイについては 1 つのスレッドから呼ぶ。
    /// </summary>
    public void SendVideo(uint displayId, byte[] packet, bool isKeyframe, Action requestKeyframe)
    {
        Client? client;
        lock (m_Lock) client = m_Client;
        if (client == null)
            return;

        var state = client.DropStates.GetOrAdd(displayId, _ => new DropState());
        if (client.PendingBytes > DropAboveBytes)
            state.Dropping = true;
        if (state.Dropping)
        {
            if (isKeyframe && client.PendingBytes < ResumeBelowBytes)
            {
                state.Dropping = false;
            }
            else
            {
                var now = DateTime.UtcNow;
                if (client.PendingBytes < ResumeBelowBytes && now - state.LastKeyframeRequest > KeyframeRequestInterval)
                {
                    state.LastKeyframeRequest = now;
                    requestKeyframe();
                }
                return;
            }
        }
        client.Enqueue(Protocol.Encode(Protocol.Video, displayId, isKeyframe ? (ushort)1 : (ushort)0, packet));
    }

    void AcceptLoop()
    {
        while (!m_Disposed)
        {
            Socket socket;
            try
            {
                socket = m_Listener.AcceptSocket();
            }
            catch (SocketException) when (m_Disposed)
            {
                return;
            }
            catch (ObjectDisposedException)
            {
                return;
            }
            catch (SocketException e)
            {
                // 受け付けを待つ間に相手が切ったときなど。待ち受けは続ける。
                Log.Write($"accept failed: {e.Message}");
                continue;
            }

            socket.NoDelay = true;
            var client = new Client(socket);
            Client? previous;
            lock (m_Lock)
            {
                previous = m_Client;
                m_Client = client;
            }
            if (previous != null)
                Drop(previous);

            Log.Write($"PICO connected: {socket.RemoteEndPoint}");
            Connected?.Invoke();
            new Thread(() => ReceiveLoop(client)) { IsBackground = true, Name = "receive" }.Start();
        }
    }

    void ReceiveLoop(Client client)
    {
        var header = new byte[Protocol.HeaderSize];
        try
        {
            while (true)
            {
                ReadExactly(client.Socket, header);
                var decoded = Protocol.DecodeHeader(header);
                if (decoded.Length < 0 || decoded.Length > Protocol.MaxIncomingLength)
                {
                    Log.Write($"bad message length {decoded.Length}");
                    break;
                }
                var payload = new byte[decoded.Length];
                ReadExactly(client.Socket, payload);
                MessageReceived?.Invoke(decoded, payload);
            }
        }
        catch (Exception e) when (e is SocketException or ObjectDisposedException or EndOfStreamException)
        {
            // 相手が切った。下で片付ける。
        }
        Drop(client);
    }

    static void ReadExactly(Socket socket, byte[] buffer)
    {
        var offset = 0;
        while (offset < buffer.Length)
        {
            var read = socket.Receive(buffer, offset, buffer.Length - offset, SocketFlags.None);
            if (read == 0)
                throw new EndOfStreamException();
            offset += read;
        }
    }

    void Drop(Client client)
    {
        bool wasCurrent;
        lock (m_Lock)
        {
            wasCurrent = m_Client == client;
            if (wasCurrent)
                m_Client = null;
        }
        if (!client.Close())
            return;
        if (wasCurrent)
        {
            Log.Write("PICO disconnected");
            Disconnected?.Invoke();
        }
    }

    public void Dispose()
    {
        m_Disposed = true;
        m_Listener.Stop();
        Client? client;
        lock (m_Lock) client = m_Client;
        if (client != null)
            Drop(client);
    }

    /// <summary>つながっている 1 台。送信は専用のスレッドで順に行う。</summary>
    sealed class Client
    {
        readonly BlockingCollection<byte[]> m_Queue = new();
        long m_PendingBytes;
        int m_Closed;

        public Socket Socket { get; }
        public ConcurrentDictionary<uint, DropState> DropStates { get; } = new();
        public long PendingBytes => Interlocked.Read(ref m_PendingBytes);

        public Client(Socket socket)
        {
            Socket = socket;
            new Thread(SendLoop) { IsBackground = true, Name = "send" }.Start();
        }

        public void Enqueue(byte[] message)
        {
            if (m_Closed != 0)
                return;
            Interlocked.Add(ref m_PendingBytes, message.Length);
            try
            {
                m_Queue.Add(message);
            }
            catch (InvalidOperationException)
            {
                // 閉じた直後に届いた分は捨てる。
            }
        }

        void SendLoop()
        {
            try
            {
                foreach (var message in m_Queue.GetConsumingEnumerable())
                {
                    Socket.Send(message);
                    Interlocked.Add(ref m_PendingBytes, -message.Length);
                }
            }
            catch (Exception e) when (e is SocketException or ObjectDisposedException)
            {
                // 受信側のスレッドが切断を見つけて片付ける。
                try { Socket.Shutdown(SocketShutdown.Both); } catch (Exception) { }
            }
        }

        /// <summary>閉じる。すでに閉じていたら false。</summary>
        public bool Close()
        {
            if (Interlocked.Exchange(ref m_Closed, 1) != 0)
                return false;
            m_Queue.CompleteAdding();
            Socket.Close();
            return true;
        }
    }

    /// <summary>1 枚のディスプレイの、詰まったときの間引きの状態。</summary>
    sealed class DropState
    {
        public bool Dropping;
        public DateTime LastKeyframeRequest = DateTime.MinValue;
    }
}
