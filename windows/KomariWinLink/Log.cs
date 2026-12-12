namespace KomariWinLink;

static class Log
{
    static readonly object s_Lock = new();

    public static void Write(string text)
    {
        lock (s_Lock)
            Console.WriteLine($"{DateTime.Now:HH:mm:ss} {text}");
    }
}
