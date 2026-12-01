using System.Diagnostics;
using LiquidActivityMonitor.Core.Formatting;
using LiquidActivityMonitor.Core.Models;
using LiquidActivityMonitor.Core.Settings;
using LiquidActivityMonitor.E2E.Harness;
using Xunit;

namespace LiquidActivityMonitor.E2E.Tier1_FeatureCoverage;

public sealed class CoreTelemetryTier1Tests
{
    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F6")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F6_02_FormatTrayTitle_SampledAndUnsampled_MatchesContract()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));

        LiveMetrics unsampled = rig.Service.LatestMetrics;
        Assert.False(unsampled.HasSample);
        Assert.Equal(MetricFormatter.UnsampledTrayTitle, MetricFormatter.FormatTrayTitle(unsampled));
        Assert.Equal(" --% \u00B7 --.-G", MetricFormatter.FormatTrayTitle(LiveMetrics.CreateInitial()));

        rig.Start();
        rig.WithCpu(14.2, 10.0, 4.2, 85.8, 8)
            .WithMemory(8.34, 24.0, 34.75, 5.0, 2.0, 1.34, 0.0, 1);

        LiveMetrics sampled = await rig.StepTickAsync();
        Assert.True(sampled.HasSample);
        Assert.Equal(" 14% \u00B7  8.3G", MetricFormatter.FormatTrayTitle(sampled));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F8_01_TelemetryService_StartAndStepTicks_CapturesMonotonicSnapshots()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        var eventSnapshots = new List<LiveMetrics>();
        rig.Service.MetricsUpdated += m =>
        {
            lock (eventSnapshots)
            {
                eventSnapshots.Add(m);
            }
        };

        rig.Start();
        IReadOnlyList<LiveMetrics> stepped = await rig.StepTicksAsync(3);

        Assert.Equal(3, stepped.Count);
        Assert.All(stepped, m => Assert.True(m.HasSample));
        Assert.True(stepped[0].SampledAtUtc < stepped[1].SampledAtUtc);
        Assert.True(stepped[1].SampledAtUtc < stepped[2].SampledAtUtc);

        lock (eventSnapshots)
        {
            Assert.True(eventSnapshots.Count >= 3);
            Assert.Equal(stepped[^1].SampledAtUtc, eventSnapshots[^1].SampledAtUtc);
        }
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F8_02_TelemetryService_RealClockDefaultCadence_EmitsThreeSnapshots()
    {
        await using var rig = new OpaqueTelemetryRig(samplingInterval: null, useRealClock: true);
        rig.WithCpu(21.5, 14.0, 7.5, 78.5, 8);

        var stopwatch = Stopwatch.StartNew();
        rig.Start();
        IReadOnlyList<LiveMetrics> snapshots = await rig.CaptureSnapshotsAsync(3, TimeSpan.FromSeconds(5));
        stopwatch.Stop();

        Assert.Equal(3, snapshots.Count);
        Assert.InRange(stopwatch.Elapsed, TimeSpan.FromSeconds(1.8), TimeSpan.FromSeconds(4.5));
        Assert.All(snapshots, m =>
        {
            Assert.True(m.HasSample);
            Assert.Equal(21.5, m.CpuTotalPercent);
        });
        Assert.True(snapshots[0].SampledAtUtc <= snapshots[1].SampledAtUtc);
        Assert.True(snapshots[1].SampledAtUtc <= snapshots[2].SampledAtUtc);
        Assert.True(rig.Service.LatestMetrics.HasSample);
        Assert.True(rig.Service.LatestMetrics.SampledAtUtc >= snapshots[^1].SampledAtUtc);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F8_03_TelemetryService_SparklineInitialization_Fills32PointsInFifoOrder()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        LiveMetrics latest = rig.Service.LatestMetrics;
        for (int i = 0; i < 32; i++)
        {
            double cpu = 1.0 + i;
            double gpu = 10.0 + i;
            rig.WithCpu(cpu, cpu, 0.0, 100.0 - cpu)
                .WithGpu(gpu, gpu, 10.0, 1024.0, "NVIDIA RTX 4070", available: true);
            latest = await rig.StepTickAsync();
        }

        Assert.Equal(32, latest.CpuHistory.Count);
        Assert.Equal(32, latest.GpuHistory.Count);
        Assert.Equal(1.0, latest.CpuHistory[0]);
        Assert.Equal(32.0, latest.CpuHistory[31]);
        Assert.Equal(10.0, latest.GpuHistory[0]);
        Assert.Equal(41.0, latest.GpuHistory[31]);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F8_04_TelemetryService_NotifySystemWake_ResetsCpuAndNetworkBaselines()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();
        await rig.StepTicksAsync(2);

        rig.SimulateSleepAndWake(TimeSpan.FromMinutes(10));

        Assert.True(rig.CpuBaselineResetCount >= 1);
        Assert.True(rig.NetworkBaselineResetCount >= 1);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F8_05_TelemetryService_DisposeAsync_CompletesCleanlyAndRejectsPostDisposeStart()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        int callbackCount = 0;
        rig.Service.MetricsUpdated += _ => Interlocked.Increment(ref callbackCount);

        rig.Start();
        await rig.StepTicksAsync(2);
        Assert.True(Volatile.Read(ref callbackCount) >= 2);

        var sw = Stopwatch.StartNew();
        await rig.Service.DisposeAsync();
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"DisposeAsync took {sw.Elapsed.TotalMilliseconds:F0}ms.");
        Assert.Throws<ObjectDisposedException>(() => rig.Service.Start());
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F9")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F9_01_TelemetryService_CpuSampler_PassesThroughAllFields()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithCpu(35.0, 25.0, 10.0, 65.0, logicalCores: 12);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(35.0, snapshot.CpuTotalPercent);
        Assert.Equal(25.0, snapshot.CpuUserPercent);
        Assert.Equal(10.0, snapshot.CpuSystemPercent);
        Assert.Equal(65.0, snapshot.CpuIdlePercent);
        Assert.Equal(12, snapshot.LogicalCores);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F9")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F9_02_RingBuffer_Snapshot_PreservesFifoOrderAndEmptyConstructor()
    {
        var emptyBuffer = new RingBuffer<double>(32);
        Assert.Equal(0, emptyBuffer.Count);
        Assert.Empty(emptyBuffer.Snapshot());

        var buffer = new RingBuffer<double>(32, 0.0);
        buffer.Push(10.0);
        buffer.Push(20.0);
        buffer.Push(30.0);
        buffer.Push(40.0);
        buffer.Push(50.0);

        IReadOnlyList<double> snapshot = buffer.Snapshot();
        Assert.Equal(32, snapshot.Count);
        for (int i = 0; i < 27; i++)
        {
            Assert.Equal(0.0, snapshot[i]);
        }

        Assert.Equal(10.0, snapshot[27]);
        Assert.Equal(20.0, snapshot[28]);
        Assert.Equal(30.0, snapshot[29]);
        Assert.Equal(40.0, snapshot[30]);
        Assert.Equal(50.0, snapshot[31]);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F9")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F9_03_MetricFormatter_CpuDetails_FormatMediumAndLarge()
    {
        Assert.Equal("Usr 25% \u00B7 Sys 11%", MetricFormatter.FormatCpuDetailMedium(24.6, 11.4));
        Assert.Equal("Usr 25% \u00B7 Sys 11% \u00B7 Idle 64%", MetricFormatter.FormatCpuDetailLarge(24.6, 11.4, 64.0));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F10")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F10_01_TelemetryService_GpuSampler_PassesThroughAllFields()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithGpu(58.0, 45.0, 12.0, 2048.0, "NVIDIA RTX 4070", available: true);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(58.0, snapshot.GpuUtilizationPercent);
        Assert.Equal(45.0, snapshot.GpuSubMetricA);
        Assert.Equal(12.0, snapshot.GpuSubMetricB);
        Assert.Equal(2048.0, snapshot.GpuMemoryUsedMB);
        Assert.Equal("NVIDIA RTX 4070", snapshot.GpuName);
        Assert.True(snapshot.GpuAvailable);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F10")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F10_02_MetricFormatter_FormatGpuDetail_FormatsCustomAndDefaultLabels()
    {
        var metrics = new LiveMetrics
        {
            GpuAvailable = true,
            GpuUtilizationPercent = 58.0,
            GpuSubMetricA = 45.0,
            GpuSubMetricB = 12.0,
            GpuMemoryUsedMB = 2048.0,
            GpuName = "NVIDIA RTX 4070",
            SampledAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };

        Assert.Equal("Ren 45% \u00B7 Til 12% \u00B7 2048M", MetricFormatter.FormatGpuDetail(metrics, "Ren", "Til"));
        Assert.Equal("3D 45% \u00B7 Mem 12% \u00B7 2048M", MetricFormatter.FormatGpuDetail(metrics));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F10")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F10_03_TelemetryService_GpuSparkline_RecordsChronologicalTail()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        double[] values = [10.0, 20.0, 30.0, 40.0];
        LiveMetrics latest = rig.Service.LatestMetrics;
        foreach (double value in values)
        {
            rig.WithGpu(value, value, 10.0, 1024.0, "NVIDIA RTX 4070", available: true);
            latest = await rig.StepTickAsync();
        }

        Assert.Equal(32, latest.GpuHistory.Count);
        Assert.Equal(40.0, latest.GpuHistory[^1]);
        Assert.Equal(30.0, latest.GpuHistory[^2]);
        Assert.Equal(20.0, latest.GpuHistory[^3]);
        Assert.Equal(10.0, latest.GpuHistory[^4]);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F11")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F11_01_TelemetryService_MemorySampler_PassesThroughAllFields()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithMemory(12.0, 24.0, 50.0, 7.0, 3.0, 2.0, 256.0, pressureLevel: 1);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(12.0, snapshot.MemoryUsedGB);
        Assert.Equal(24.0, snapshot.MemoryTotalGB);
        Assert.Equal(50.0, snapshot.MemoryPercent);
        Assert.Equal(7.0, snapshot.MemoryAppGB);
        Assert.Equal(3.0, snapshot.MemoryWiredGB);
        Assert.Equal(2.0, snapshot.MemoryCompressedGB);
        Assert.Equal(256.0, snapshot.SwapUsedMB);
        Assert.Equal(1, snapshot.MemoryPressureLevel);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F11")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F11_02_TelemetryService_MemoryPressureLevel_NormalizesValues()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        (int Raw, int Expected)[] cases =
        [
            (1, 1),
            (2, 2),
            (4, 4),
            (3, 2),
            (99, 4)
        ];

        foreach ((int raw, int expected) in cases)
        {
            rig.WithMemory(12.0, 24.0, 50.0, 7.0, 3.0, 2.0, 0.0, pressureLevel: raw);
            LiveMetrics snapshot = await rig.StepTickAsync();
            Assert.Equal(expected, snapshot.MemoryPressureLevel);
        }
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F11")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F11_03_MetricFormatter_MemorySummaryAndBreakdown_MatchContract()
    {
        Assert.Equal("12.4 / 24 GB (52%)", MetricFormatter.FormatMemoryLargeSummary(12.4, 24.0, 51.67));
        Assert.Equal("App 7.0G  Wired 3.0G  Comp 2.0G  Swap 256M", MetricFormatter.FormatMemoryBreakdown(7.0, 3.0, 2.0, 256.0));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F12")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F12_01_MetricFormatter_FormatNetworkRate_FormatsKBps()
    {
        Assert.Equal("420 KB/s", MetricFormatter.FormatNetworkRate(420.4));
        Assert.Equal("85 KB/s", MetricFormatter.FormatNetworkRate(85.2));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F12")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F12_02_MetricFormatter_FormatNetworkRate_FormatsMBps()
    {
        Assert.Equal("2.5 MB/s", MetricFormatter.FormatNetworkRate(2560.0));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F12")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F12_03_TelemetryService_NetworkSamplerAndTotals_FormatsSessionAndTotal()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithNetwork(120.0, 45.0, 1.46, 0.32, sessionOnly: true);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(1.46, snapshot.NetworkInTotalGB);
        Assert.Equal(0.32, snapshot.NetworkOutTotalGB);
        Assert.True(snapshot.NetworkTotalsAreSessionOnly);

        Assert.Equal(
            "Session 1.5G in \u00B7 0.3G out",
            MetricFormatter.FormatNetworkTotals(snapshot.NetworkInTotalGB, snapshot.NetworkOutTotalGB, snapshot.NetworkTotalsAreSessionOnly));
        Assert.Equal(
            "Total 1.5G in \u00B7 0.3G out",
            MetricFormatter.FormatNetworkTotals(snapshot.NetworkInTotalGB, snapshot.NetworkOutTotalGB, sessionOnly: false));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F13")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F13_02_MetricFormatter_DiskLabels_FormatMediumAndLarge()
    {
        Assert.Equal("Disk: 250 GB free", MetricFormatter.FormatDiskMedium(250.0));
        Assert.Equal("250 GB Free", MetricFormatter.FormatDiskLargeFree(250.0));
        Assert.Equal("750 / 1000 GB used", MetricFormatter.FormatDiskLargeUsage(750.0, 1000.0));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F14")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F14_01_TelemetryService_PowerThermalSampler_PreservesAllThermalLevels()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        ThermalLevel[] levels =
        [
            ThermalLevel.Nominal,
            ThermalLevel.Fair,
            ThermalLevel.Serious,
            ThermalLevel.Critical
        ];

        foreach (ThermalLevel level in levels)
        {
            rig.WithPowerThermal(level);
            LiveMetrics snapshot = await rig.StepTickAsync();
            Assert.Equal(level, snapshot.ThermalState);
        }
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F14")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F14_02_TelemetryService_TemperaturesAndSource_PreservesValues()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithPowerThermal(ThermalLevel.Fair, cpuTempC: 62.5, gpuTempC: 58.0, thermalSource: "LibreHardwareMonitor");
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(62.5, snapshot.CpuTemperatureCelsius);
        Assert.Equal(58.0, snapshot.GpuTemperatureCelsius);
        Assert.Equal("LibreHardwareMonitor", snapshot.ThermalSource);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F14")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T1_F14_03_TelemetryService_BatteryMetrics_PreservesPercentAndCharging()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithPowerThermal(ThermalLevel.Nominal, batteryPct: 76, isCharging: true);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(76, snapshot.BatteryPercent);
        Assert.True(snapshot.IsBatteryCharging);
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F15")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F15_01_MetricFormatter_UptimeAndHeader_MatchAllRanges()
    {
        var daysHoursMinutes = new TimeSpan(2, 5, 14, 0);
        var hoursMinutes = new TimeSpan(0, 5, 14, 0);
        var minutesOnly = TimeSpan.FromMinutes(14);

        Assert.Equal("2d 5h 14m", MetricFormatter.FormatUptime(daysHoursMinutes));
        Assert.Equal("5h 14m", MetricFormatter.FormatUptime(hoursMinutes));
        Assert.Equal("14m", MetricFormatter.FormatUptime(minutesOnly));
        Assert.Equal("--", MetricFormatter.FormatUptime(daysHoursMinutes, hasSample: false));

        Assert.Equal("Up 2d 5h 14m", MetricFormatter.FormatUptimeHeader(daysHoursMinutes));
        Assert.Equal("Up --", MetricFormatter.FormatUptimeHeader(daysHoursMinutes, hasSample: false));
    }

    [Fact]
    [Trait("Tier", "Tier1")]
    [Trait("Feature", "F15")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T1_F15_03_JsonSettingsStore_RoundTripsPersistedSettings()
    {
        using var scope = new TempStateScope();

        var expected = new WidgetSettings
        {
            SizeMode = WidgetSizeMode.Medium,
            GlassTint = GlassTintMode.LightFrost,
            FloatOnTop = true
        };

        scope.SettingsStore.Save(expected);

        var reloadedStore = new JsonSettingsStore(scope.SettingsFilePath);
        WidgetSettings actual = reloadedStore.Load();

        Assert.Equal(WidgetSizeMode.Medium, actual.SizeMode);
        Assert.Equal(GlassTintMode.LightFrost, actual.GlassTint);
        Assert.True(actual.FloatOnTop);
    }
}
