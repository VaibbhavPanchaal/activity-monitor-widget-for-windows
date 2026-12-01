using LiquidActivityMonitor.App.Telemetry;
using LiquidActivityMonitor.Core.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Integration;

public sealed class WindowsNetworkSamplerTests
{
    private const ulong KiB = 1024UL;
    private const ulong GiB = 1_073_741_824UL;

    [Fact]
    public void Sample_ComputesRatesAndSessionTotalsInBinaryGiB()
    {
        int call = 0;
        var sampler = new WindowsNetworkSampler(() =>
        {
            call++;
            return call switch
            {
                1 => (1_000_000UL, 500_000UL),
                2 => (1_000_000UL + (512UL * KiB), 500_000UL + (128UL * KiB)),
                _ => (1_000_000UL + (512UL * KiB) + GiB, 500_000UL + (128UL * KiB))
            };
        });

        NetworkSample first = sampler.Sample(TimeSpan.FromSeconds(1));
        Assert.Equal(0.0, first.InKBps);
        Assert.Equal(0.0, first.OutKBps);
        Assert.Equal(0.0, first.InTotalGB);
        Assert.Equal(0.0, first.OutTotalGB);
        Assert.True(first.TotalsAreSessionOnly);

        NetworkSample second = sampler.Sample(TimeSpan.FromSeconds(1));
        Assert.Equal(512.0, second.InKBps, precision: 6);
        Assert.Equal(128.0, second.OutKBps, precision: 6);
        Assert.True(second.TotalsAreSessionOnly);

        NetworkSample third = sampler.Sample(TimeSpan.FromSeconds(1));
        Assert.Equal(((512UL * KiB) + GiB) / (double)GiB, third.InTotalGB, precision: 6);
    }

    [Fact]
    public void Sample_ZeroOrNegativeElapsedAndCounterWrap_AreGuardedSafely()
    {
        int call = 0;
        var sampler = new WindowsNetworkSampler(() =>
        {
            call++;
            return call switch
            {
                1 => (10_000UL, 20_000UL),
                2 => (10_000UL + (100UL * KiB), 20_000UL + (50UL * KiB)),
                _ => (100UL, 200UL) // Counter wrap / reset
            };
        });

        _ = sampler.Sample(TimeSpan.FromSeconds(1));

        // Zero elapsed should still accumulate session bytes without dividing by zero.
        NetworkSample zeroElapsed = sampler.Sample(TimeSpan.Zero);
        Assert.Equal(0.0, zeroElapsed.InKBps);
        Assert.Equal(0.0, zeroElapsed.OutKBps);
        double totalsBeforeWrapIn = zeroElapsed.InTotalGB;
        double totalsBeforeWrapOut = zeroElapsed.OutTotalGB;
        Assert.True(totalsBeforeWrapIn > 0.0);

        // Counter wrap should yield 0 rates and never decrease session totals.
        NetworkSample wrapped = sampler.Sample(TimeSpan.FromSeconds(1));
        Assert.Equal(0.0, wrapped.InKBps);
        Assert.Equal(0.0, wrapped.OutKBps);
        Assert.Equal(totalsBeforeWrapIn, wrapped.InTotalGB);
        Assert.Equal(totalsBeforeWrapOut, wrapped.OutTotalGB);

        // Negative elapsed must also produce 0 rates.
        NetworkSample negativeDt = sampler.Sample(TimeSpan.FromMilliseconds(-500));
        Assert.Equal(0.0, negativeDt.InKBps);
        Assert.Equal(0.0, negativeDt.OutKBps);
    }

    [Fact]
    public void ResetBaseline_SuppressesWakeSpikeWithoutResettingSessionTotalsBackward()
    {
        int call = 0;
        var sampler = new WindowsNetworkSampler(() =>
        {
            call++;
            return call switch
            {
                1 => (0UL, 0UL),
                2 => (1_024UL * KiB, 512UL * KiB),
                3 => (500_000_000UL, 200_000_000UL), // jump while asleep
                _ => (500_000_000UL + (256UL * KiB), 200_000_000UL + (64UL * KiB))
            };
        });

        _ = sampler.Sample(TimeSpan.FromSeconds(1));
        NetworkSample active = sampler.Sample(TimeSpan.FromSeconds(1));
        double totalInBeforeSleep = active.InTotalGB;
        double totalOutBeforeSleep = active.OutTotalGB;

        sampler.ResetBaseline();

        NetworkSample wakeTick = sampler.Sample(TimeSpan.FromSeconds(1));
        Assert.Equal(0.0, wakeTick.InKBps);
        Assert.Equal(0.0, wakeTick.OutKBps);
        Assert.Equal(totalInBeforeSleep, wakeTick.InTotalGB);
        Assert.Equal(totalOutBeforeSleep, wakeTick.OutTotalGB);

        NetworkSample postWake = sampler.Sample(TimeSpan.FromSeconds(1));
        Assert.Equal(256.0, postWake.InKBps, precision: 6);
        Assert.Equal(64.0, postWake.OutKBps, precision: 6);
        Assert.True(postWake.InTotalGB > totalInBeforeSleep);
    }

    [Fact]
    public void InterfaceFiltering_ExcludesLoopbackTunnelDownAndFilterInterfaces()
    {
        var upPhysical = new WindowsNetworkSampler.MibIfRow2
        {
            OperStatus = WindowsNetworkSampler.IfOperStatusUp,
            Type = 6u, // Ethernet
            InterfaceAndOperStatusFlags = 0x01, // HardwareInterface
            InOctets = 1_000UL,
            OutOctets = 2_000UL
        };

        var loopback = new WindowsNetworkSampler.MibIfRow2
        {
            OperStatus = WindowsNetworkSampler.IfOperStatusUp,
            Type = WindowsNetworkSampler.IfTypeSoftwareLoopback,
            InOctets = 99_999UL,
            OutOctets = 99_999UL
        };

        var tunnel = new WindowsNetworkSampler.MibIfRow2
        {
            OperStatus = WindowsNetworkSampler.IfOperStatusUp,
            Type = WindowsNetworkSampler.IfTypeTunnel,
            InOctets = 88_888UL,
            OutOctets = 88_888UL
        };

        var ndisFilter = new WindowsNetworkSampler.MibIfRow2
        {
            OperStatus = WindowsNetworkSampler.IfOperStatusUp,
            Type = 6u,
            InterfaceAndOperStatusFlags = WindowsNetworkSampler.FilterInterfaceFlag,
            InOctets = 77_777UL,
            OutOctets = 77_777UL
        };

        var downInterface = new WindowsNetworkSampler.MibIfRow2
        {
            OperStatus = 2u, // Down
            Type = 6u,
            InOctets = 66_666UL,
            OutOctets = 66_666UL
        };

        var rows = new[] { upPhysical, loopback, tunnel, ndisFilter, downInterface };
        (ulong inOctets, ulong outOctets) = WindowsNetworkSampler.SumInterfaceOctets(rows);

        Assert.Equal(1_000UL, inOctets);
        Assert.Equal(2_000UL, outOctets);
    }

    [Fact]
    public void LiveWindowsNetworkSampler_SmokeTest_ReadsIfTable2Safely()
    {
        var sampler = new WindowsNetworkSampler();

        NetworkSample first = sampler.Sample(TimeSpan.FromSeconds(1));
        NetworkSample second = sampler.Sample(TimeSpan.FromSeconds(1));

        Assert.True(first.TotalsAreSessionOnly);
        Assert.True(second.InKBps >= 0.0);
        Assert.True(second.OutKBps >= 0.0);
        Assert.True(second.InTotalGB >= 0.0);
        Assert.True(second.OutTotalGB >= 0.0);
    }
}
