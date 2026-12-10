using System.Diagnostics;

namespace Inspire.Consult.Core
{
    public interface IConsultClock
    {
        double NowMs { get; }
    }

    public sealed class SystemConsultClock : IConsultClock
    {
        private readonly Stopwatch _stopwatch = Stopwatch.StartNew();

        public double NowMs => _stopwatch.Elapsed.TotalMilliseconds;
    }
}
