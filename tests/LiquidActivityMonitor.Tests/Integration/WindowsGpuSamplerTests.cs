using LiquidActivityMonitor.App.Telemetry;
using LiquidActivityMonitor.Core.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Integration;

public sealed class WindowsGpuSamplerTests
{
    [Fact]
    public void AggregatePdhEngineItems_FiltersByAdapterLuidAndSumsPerEngineType()
    {
        var items = new (string Name, double Value)[]
        {
            ("pid_100_luid_0x00000000_0x00012A4C_phys_0_eng_0_engtype_3D", 18.5),
            ("pid_200_luid_0x00000000_0x00012A4C_phys_0_eng_0_engtype_3D", 12.0),
            ("pid_300_luid_0x00000000_0x00012A4C_phys_0_eng_3_engtype_VideoDecode", 42.0),
            // Different GPU LUID should be excluded:
            ("pid_400_luid_0x00000000_0x00099999_phys_0_eng_0_engtype_3D", 95.0)
        };

        (double? overall, double? threeD, double? secondary) =
            WindowsGpuSampler.AggregatePdhEngineItems(items, luidLow: 0x00012A4Cu, luidHigh: 0);

        Assert.NotNull(overall);
        Assert.NotNull(threeD);
        Assert.NotNull(secondary);
        Assert.Equal(42.0, overall!.Value, precision: 6);
        Assert.Equal(30.5, threeD!.Value, precision: 6);
        Assert.Equal(42.0, secondary!.Value, precision: 6);
    }

    [Fact]
    public void AggregatePdhMemoryBytes_SelectsMatchingLuidPeak()
    {
        var items = new (string Name, long Value)[]
        {
            ("luid_0x00000000_0x00012A4C_phys_0", 2_147_483_648L),
            ("luid_0x00000000_0x00099999_phys_0", 8_589_934_592L)
        };

        ulong? bytes = WindowsGpuSampler.AggregatePdhMemoryBytes(items, luidLow: 0x00012A4Cu, luidHigh: 0);

        Assert.Equal(2_147_483_648UL, bytes);
    }

    [Fact]
    public void LiveWindowsGpuSampler_SmokeTest_DoesNotThrowOnHeadlessOrGpuLessHost()
    {
        using var sampler = new WindowsGpuSampler();

        GpuSample sample1 = sampler.Sample();
        GpuSample sample2 = sampler.Sample();

        Assert.InRange(sample1.UtilizationPercent, 0.0, 100.0);
        Assert.InRange(sample2.UtilizationPercent, 0.0, 100.0);
        Assert.False(string.IsNullOrWhiteSpace(sample1.Name));
        Assert.DoesNotContain("AGX Apple Silicon", sample1.Name!, StringComparison.OrdinalIgnoreCase);

        if (!sample1.GpuAvailable)
        {
            Assert.Equal(0.0, sample1.UtilizationPercent);
            Assert.Equal("GPU Unavailable", sample1.Name);
        }
    }

    [Fact]
    public void NvmlAndSensorHost_DisposeIsIdempotentAndSafeWhenHardwareAbsent()
    {
        using var nvml = new NvmlNative();
        _ = nvml.TryQueryPrimaryGpu(out _);
        nvml.Dispose();
        nvml.Dispose();

        using var host = new EnhancedSensorHost();
        _ = host.Sample();
        host.Dispose();
        host.Dispose();
    }
}
