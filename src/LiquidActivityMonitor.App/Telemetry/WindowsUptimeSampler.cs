using LiquidActivityMonitor.Core.Telemetry;

namespace LiquidActivityMonitor.App.Telemetry;

/// <summary>
/// Samples Windows uptime from monotonic tick count.
/// </summary>
public sealed class WindowsUptimeSampler : IUptimeSampler
{
    public WindowsUptimeSampler()
    {
    }

    public TimeSpan Sample()
    {
        long elapsedMs = Environment.TickCount64;
        return elapsedMs <= 0 ? TimeSpan.Zero : TimeSpan.FromMilliseconds(elapsedMs);
    }
}
