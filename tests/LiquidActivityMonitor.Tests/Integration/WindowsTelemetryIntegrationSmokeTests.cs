using LiquidActivityMonitor.App.Telemetry;
using LiquidActivityMonitor.Core.Models;
using LiquidActivityMonitor.Core.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Integration;

public sealed class WindowsTelemetryIntegrationSmokeTests
{
    [Fact]
    public async Task TelemetryService_WithLiveWindowsSamplers_EmitsTicksAndSurvivesWakeReset()
    {
        var cpu = new WindowsCpuSampler();
        using var gpu = new WindowsGpuSampler();
        var memory = new WindowsMemorySampler();
        var network = new WindowsNetworkSampler();
        var disk = new WindowsDiskSampler();
        using var thermalBattery = new WindowsThermalBatterySampler();
        var uptime = new WindowsUptimeSampler();

        await using var service = new TelemetryService(
            cpu,
            gpu,
            memory,
            network,
            disk,
            thermalBattery,
            uptime,
            samplingInterval: TimeSpan.FromMilliseconds(100));

        var ticks = new List<LiveMetrics>();
        var twoTicksTcs = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var postWakeTickTcs = new TaskCompletionSource<LiveMetrics>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool waitingForWakeTick = false;

        service.MetricsUpdated += metrics =>
        {
            lock (ticks)
            {
                ticks.Add(metrics);
                if (ticks.Count >= 2)
                {
                    twoTicksTcs.TrySetResult(true);
                }

                if (waitingForWakeTick)
                {
                    postWakeTickTcs.TrySetResult(metrics);
                }
            }
        };

        service.Start();
        await twoTicksTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        lock (ticks)
        {
            waitingForWakeTick = true;
        }

        service.NotifySystemWake();
        LiveMetrics postWake = await postWakeTickTcs.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(postWake.HasSample);
        Assert.True(postWake.LogicalCores >= 1);
        Assert.Equal(LiveMetrics.HistoryCapacity, postWake.CpuHistory.Count);
        Assert.Equal(LiveMetrics.HistoryCapacity, postWake.GpuHistory.Count);
        Assert.InRange(postWake.CpuTotalPercent, 0.0, 100.0);
        Assert.InRange(postWake.GpuUtilizationPercent, 0.0, 100.0);
        Assert.True(postWake.MemoryTotalGB > 0.0);
        Assert.True(postWake.DiskTotalGB > 0.0);
        Assert.True(postWake.NetworkTotalsAreSessionOnly);
        Assert.DoesNotContain("MACINTOSH HD", postWake.DiskLabel, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("AGX Apple Silicon", postWake.GpuName ?? string.Empty, StringComparison.OrdinalIgnoreCase);
        Assert.True(postWake.Uptime > TimeSpan.Zero);
    }
}
