using LiquidActivityMonitor.App.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Integration;

public sealed class WindowsUptimeSamplerTests
{
    [Fact]
    public void Sample_ReturnsPositiveMonotonicUptime()
    {
        var sampler = new WindowsUptimeSampler();

        TimeSpan first = sampler.Sample();
        TimeSpan second = sampler.Sample();

        Assert.True(first > TimeSpan.Zero);
        Assert.True(second >= first);
    }
}
