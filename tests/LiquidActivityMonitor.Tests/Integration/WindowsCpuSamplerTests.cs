using LiquidActivityMonitor.App.Telemetry;
using LiquidActivityMonitor.Core.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Integration;

public sealed class WindowsCpuSamplerTests
{
    [Fact]
    public void Sample_FirstTickEstablishesBaselineWithZeroLoad()
    {
        var sampler = new WindowsCpuSampler(
            () => (1_000UL, 2_000UL, 500UL),
            () => 16);

        CpuSample first = sampler.Sample();

        Assert.Equal(0.0, first.TotalPercent);
        Assert.Equal(0.0, first.UserPercent);
        Assert.Equal(0.0, first.SystemPercent);
        Assert.Equal(100.0, first.IdlePercent);
        Assert.Equal(16, first.LogicalCores);
    }

    [Fact]
    public void Sample_SubtractsIdleFromKernelTimeAndComputesTotal()
    {
        int call = 0;
        var sampler = new WindowsCpuSampler(
            () =>
            {
                call++;
                return call switch
                {
                    1 => (1000UL, 2000UL, 500UL),
                    // dIdle = 600, dKernelRaw = 800 (includes 600 idle => dSys = 200), dUser = 200; total = 1000
                    _ => (1600UL, 2800UL, 700UL)
                };
            },
            () => 8);

        _ = sampler.Sample();
        CpuSample second = sampler.Sample();

        Assert.Equal(20.0, second.UserPercent, precision: 6);
        Assert.Equal(20.0, second.SystemPercent, precision: 6);
        Assert.Equal(60.0, second.IdlePercent, precision: 6);
        Assert.Equal(40.0, second.TotalPercent, precision: 6);
        Assert.Equal(8, second.LogicalCores);
    }

    [Fact]
    public void Sample_CounterUnderflowOrZeroDelta_IsGuardedWithoutThrow()
    {
        int call = 0;
        var sampler = new WindowsCpuSampler(
            () =>
            {
                call++;
                return call switch
                {
                    1 => (5000UL, 8000UL, 3000UL),
                    2 => (1000UL, 2000UL, 1000UL), // all counters wrapped/decreased -> 0 deltas
                    _ => (1000UL, 2000UL, 1000UL)  // zero delta
                };
            },
            () => 0);

        _ = sampler.Sample();
        CpuSample wrapped = sampler.Sample();
        CpuSample zeroDelta = sampler.Sample();

        Assert.Equal(0.0, wrapped.TotalPercent);
        Assert.Equal(100.0, wrapped.IdlePercent);
        Assert.Equal(1, wrapped.LogicalCores);

        Assert.Equal(0.0, zeroDelta.TotalPercent);
        Assert.Equal(100.0, zeroDelta.IdlePercent);
    }

    [Fact]
    public void ResetBaseline_CausesNextSampleToReAnchorAtZeroLoad()
    {
        int call = 0;
        var sampler = new WindowsCpuSampler(
            () =>
            {
                call++;
                return call switch
                {
                    1 => (1000UL, 2000UL, 500UL),
                    2 => (1500UL, 2700UL, 800UL),  // dIdle=500, dSys=200, dUser=300 => 50% total
                    3 => (9000UL, 15000UL, 5000UL), // post-wake jump -> baseline reset should ignore jump
                    _ => (9700UL, 15800UL, 5200UL)  // dIdle=700, dSys=100, dUser=200 => 30% total
                };
            },
            () => 4);

        _ = sampler.Sample();
        CpuSample beforeWake = sampler.Sample();
        Assert.Equal(50.0, beforeWake.TotalPercent, precision: 6);

        sampler.ResetBaseline();
        CpuSample afterReset = sampler.Sample();
        Assert.Equal(0.0, afterReset.TotalPercent);
        Assert.Equal(100.0, afterReset.IdlePercent);

        CpuSample resumed = sampler.Sample();
        Assert.Equal(20.0, resumed.UserPercent, precision: 6);
        Assert.Equal(10.0, resumed.SystemPercent, precision: 6);
        Assert.Equal(30.0, resumed.TotalPercent, precision: 6);
    }

    [Fact]
    public void LiveWindowsCpuSampler_SmokeTest_ProducesBoundedMetrics()
    {
        var sampler = new WindowsCpuSampler();

        CpuSample first = sampler.Sample();
        CpuSample second = sampler.Sample();

        Assert.True(first.LogicalCores >= 1);
        Assert.InRange(second.TotalPercent, 0.0, 100.0);
        Assert.InRange(second.UserPercent, 0.0, 100.0);
        Assert.InRange(second.SystemPercent, 0.0, 100.0);
        Assert.InRange(second.IdlePercent, 0.0, 100.0);
    }
}
