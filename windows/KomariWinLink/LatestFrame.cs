namespace KomariWinLink;

/// <summary>
/// 取り込み側が書いた最新の 1 枚を、エンコーダー側へ渡す置き場。3 枚の配列を回して使い、毎フレームの確保をしない。
/// 書く側は 1 つのスレッド、読む側も 1 つのスレッドに限る。エンコードが遅れたときは古い 1 枚を捨てて最新を渡す。
/// </summary>
sealed class LatestFrame
{
    readonly object m_Lock = new();
    byte[] m_Write;
    byte[] m_Ready;
    byte[] m_Read;
    bool m_HasNew;
    bool m_Closed;

    public LatestFrame(int size)
    {
        m_Write = new byte[size];
        m_Ready = new byte[size];
        m_Read = new byte[size];
    }

    /// <summary>書く側が中身を書き込む配列。書き終えたら <see cref="Publish"/> を呼ぶ。</summary>
    public byte[] WriteBuffer => m_Write;

    public void Publish()
    {
        lock (m_Lock)
        {
            (m_Write, m_Ready) = (m_Ready, m_Write);
            m_HasNew = true;
            Monitor.Pulse(m_Lock);
        }
    }

    /// <summary>
    /// 新しい 1 枚を待って受け取る。timeout までに来なければ null。閉じられたら <see cref="IsClosed"/> が true になる。
    /// 受け取った配列は、次にこのメソッドを呼ぶまで中身が変わらない。
    /// </summary>
    public byte[]? Take(TimeSpan timeout)
    {
        lock (m_Lock)
        {
            if (!m_HasNew && !m_Closed)
                Monitor.Wait(m_Lock, timeout);
            if (!m_HasNew || m_Closed)
                return null;
            (m_Read, m_Ready) = (m_Ready, m_Read);
            m_HasNew = false;
            return m_Read;
        }
    }

    public bool IsClosed
    {
        get { lock (m_Lock) return m_Closed; }
    }

    /// <summary>待っている読み手を起こして、以後は何も渡さない。</summary>
    public void Close()
    {
        lock (m_Lock)
        {
            m_Closed = true;
            Monitor.PulseAll(m_Lock);
        }
    }
}
