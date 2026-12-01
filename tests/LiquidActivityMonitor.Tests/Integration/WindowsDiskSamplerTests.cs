using LiquidActivityMonitor.App.Telemetry;
using LiquidActivityMonitor.Core.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Integration;

public sealed class WindowsDiskSamplerTests
{
    private const ulong DecimalGB = 1_000_000_000UL;

    [Fact]
    public void ComputeFromBytes_UsesDecimalGigabytesAndExactUsedFormula()
    {
        DiskSample sample = WindowsDiskSampler.ComputeFromBytes(
            freeBytes: 120UL * DecimalGB,
            totalBytes: 500UL * DecimalGB,
            volumeLabel: "Windows (C:)");

        Assert.Equal(500.0, sample.TotalGB, precision: 6);
        Assert.Equal(120.0, sample.FreeGB, precision: 6);
        Assert.Equal(380.0, sample.UsedGB, precision: 6);
        Assert.Equal(76.0, sample.UsedPercent, precision: 6);
        Assert.Equal("Windows (C:)", sample.Label);
        Assert.DoesNotContain("MACINTOSH HD", sample.Label, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void ComputeFromBytes_HandlesBoundariesAndBlankLabel()
    {
        DiskSample zeroTotal = WindowsDiskSampler.ComputeFromBytes(0UL, 0UL, "  ");
        Assert.Equal(0.0, zeroTotal.TotalGB);
        Assert.Equal(0.0, zeroTotal.UsedGB);
        Assert.Equal(0.0, zeroTotal.UsedPercent);
        Assert.Equal("System", zeroTotal.Label);

        DiskSample freeExceedsTotal = WindowsDiskSampler.ComputeFromBytes(600UL * DecimalGB, 500UL * DecimalGB, null);
        Assert.Equal(0.0, freeExceedsTotal.UsedGB);
        Assert.Equal(0.0, freeExceedsTotal.UsedPercent);
        Assert.Equal("System", freeExceedsTotal.Label);

        DiskSample fullDisk = WindowsDiskSampler.ComputeFromBytes(0UL, 250UL * DecimalGB, "Local Disk (C:)");
        Assert.Equal(250.0, fullDisk.UsedGB, precision: 6);
        Assert.Equal(100.0, fullDisk.UsedPercent, precision: 6);
    }

    [Fact]
    public void LiveWindowsDiskSampler_SmokeTest_ReturnsSystemDriveMetrics()
    {
        var sampler = new WindowsDiskSampler();

        DiskSample sample = sampler.Sample();

        Assert.True(sample.TotalGB > 0.0);
        Assert.InRange(sample.FreeGB, 0.0, sample.TotalGB);
        Assert.InRange(sample.UsedGB, 0.0, sample.TotalGB);
        Assert.InRange(sample.UsedPercent, 0.0, 100.0);
        Assert.False(string.IsNullOrWhiteSpace(sample.Label));
        Assert.DoesNotContain("MACINTOSH HD", sample.Label, StringComparison.OrdinalIgnoreCase);
    }
}
