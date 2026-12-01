using LiquidActivityMonitor.App.Telemetry;
using LiquidActivityMonitor.Core.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Integration;

public sealed class WindowsMemorySamplerTests
{
    private const ulong GiB = 1_073_741_824UL;
    private const ulong MiB = 1_048_576UL;

    [Theory]
    [InlineData(69.9, 1)]
    [InlineData(70.0, 2)]
    [InlineData(84.9, 2)]
    [InlineData(85.0, 4)]
    public void ComputeFromBytes_PressureLevelBoundaries_MatchThresholdBands(
        double percentTarget,
        int expectedPressureLevel)
    {
        const ulong totalBytes = 10_000UL * MiB;
        ulong usedBytes = (ulong)Math.Round(totalBytes * (percentTarget / 100.0));

        MemorySample sample = WindowsMemorySampler.ComputeFromBytes(
            totalPhysBytes: totalBytes,
            usedPhysBytes: usedBytes,
            appBytes: usedBytes / 2,
            wiredBytes: usedBytes / 2,
            compressedBytes: 0UL,
            swapUsedBytes: 256UL * MiB);

        Assert.Equal(expectedPressureLevel, sample.PressureLevel);
        Assert.Equal(256.0, sample.SwapUsedMB, precision: 6);
    }

    [Fact]
    public void ComputeFromBytes_UsesBinaryGiBAndMiBUnits()
    {
        MemorySample sample = WindowsMemorySampler.ComputeFromBytes(
            totalPhysBytes: 16UL * GiB,
            usedPhysBytes: 8UL * GiB,
            appBytes: 6UL * GiB,
            wiredBytes: 2UL * GiB,
            compressedBytes: 0UL,
            swapUsedBytes: 512UL * MiB);

        Assert.Equal(16.0, sample.TotalGB, precision: 6);
        Assert.Equal(8.0, sample.UsedGB, precision: 6);
        Assert.Equal(50.0, sample.Percent, precision: 6);
        Assert.Equal(6.0, sample.AppGB, precision: 6);
        Assert.Equal(2.0, sample.WiredGB, precision: 6);
        Assert.Equal(0.0, sample.CompressedGB, precision: 6);
        Assert.Equal(512.0, sample.SwapUsedMB, precision: 6);
        Assert.Equal(1, sample.PressureLevel);
    }

    [Fact]
    public void ComputeFromBytes_ZeroTotalOrOverflowUsed_IsClampedSafely()
    {
        MemorySample zeroTotal = WindowsMemorySampler.ComputeFromBytes(0UL, 1024UL, 512UL, 512UL, 0UL, 0UL);
        Assert.Equal(0.0, zeroTotal.TotalGB);
        Assert.Equal(0.0, zeroTotal.Percent);
        Assert.Equal(1, zeroTotal.PressureLevel);

        MemorySample overUsed = WindowsMemorySampler.ComputeFromBytes(8UL * GiB, 10UL * GiB, 8UL * GiB, 2UL * GiB, 0UL, 0UL);
        Assert.Equal(100.0, overUsed.Percent);
        Assert.Equal(4, overUsed.PressureLevel);
    }

    [Fact]
    public void LiveWindowsMemorySampler_SmokeTest_ReturnsPositivePhysicalRam()
    {
        var sampler = new WindowsMemorySampler();

        MemorySample sample = sampler.Sample();

        Assert.True(sample.TotalGB > 0.0);
        Assert.InRange(sample.UsedGB, 0.0, sample.TotalGB);
        Assert.InRange(sample.Percent, 0.0, 100.0);
        Assert.True(sample.AppGB >= 0.0);
        Assert.True(sample.WiredGB >= 0.0);
        Assert.True(sample.SwapUsedMB >= 0.0);
        Assert.Contains(sample.PressureLevel, new[] { 1, 2, 4 });
    }
}
