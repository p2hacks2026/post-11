using System.ComponentModel;
using System.Diagnostics;

namespace KomariWinLink;

/// <summary>
/// USB でつないだ PICO の 127.0.0.1:47800 を、この PC の 47800 番へつなぐ(adb reverse)。
/// PICO を挿し直すと設定が消えるので、つながっていない間は定期的にかけ直す(Mac 版と同じ)。
/// </summary>
static class AdbReverse
{
    static readonly TimeSpan Timeout = TimeSpan.FromSeconds(5);

    /// <summary>adb の場所。見つからなければ null。</summary>
    public static string? FindAdb()
    {
        var sdk = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "Android", "Sdk", "platform-tools", "adb.exe");
        if (File.Exists(sdk))
            return sdk;

        var path = Environment.GetEnvironmentVariable("PATH") ?? "";
        foreach (var dir in path.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            var candidate = Path.Combine(dir.Trim(), "adb.exe");
            if (File.Exists(candidate))
                return candidate;
        }
        return null;
    }

    public static void Run(string adbPath)
    {
        var start = new ProcessStartInfo(adbPath, $"reverse tcp:{Protocol.Port} tcp:{Protocol.Port}")
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        try
        {
            using var process = Process.Start(start);
            if (process == null)
                return;
            // 出力は読まない(PICO がつながっていないときのエラーは毎回出るので、表示しない)。
            process.StandardOutput.ReadToEndAsync();
            process.StandardError.ReadToEndAsync();
            if (!process.WaitForExit(Timeout))
                process.Kill();
        }
        catch (Win32Exception e)
        {
            Log.Write($"could not run adb: {e.Message}");
        }
    }
}
