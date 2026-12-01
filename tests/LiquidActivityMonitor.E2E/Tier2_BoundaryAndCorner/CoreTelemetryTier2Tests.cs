using System.Diagnostics;
using System.Runtime.InteropServices;
using LiquidActivityMonitor.Core.Formatting;
using LiquidActivityMonitor.Core.Models;
using LiquidActivityMonitor.Core.Settings;
using LiquidActivityMonitor.E2E.Harness;
using Xunit;

namespace LiquidActivityMonitor.E2E.Tier2_BoundaryAndCorner;

public sealed class CoreTelemetryTier2Tests
{
    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F6")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F6_05_MetricFormatter_TrayTitle_BoundaryAndUnsampledFormatting()
    {
        LiveMetrics unsampled = LiveMetrics.CreateInitial();
        Assert.Equal(" --% \u00B7 --.-G", MetricFormatter.UnsampledTrayTitle);
        Assert.Equal(MetricFormatter.UnsampledTrayTitle, MetricFormatter.FormatTrayTitle(unsampled));

        var zeroMetrics = new LiveMetrics
        {
            CpuTotalPercent = 0.0,
            MemoryUsedGB = 0.0,
            SampledAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };
        Assert.Equal("  0% \u00B7  0.0G", MetricFormatter.FormatTrayTitle(zeroMetrics));

        var maxMetrics = new LiveMetrics
        {
            CpuTotalPercent = 100.0,
            MemoryUsedGB = 128.0,
            SampledAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };
        Assert.Equal(" 100% \u00B7 128.0G", MetricFormatter.FormatTrayTitle(maxMetrics));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F8_01_TelemetryService_LargeSleepWakeJump_SuppressesSpikeAndResetsBaselines()
    {
        var interval = TimeSpan.FromMilliseconds(100);
        await using var rig = new OpaqueTelemetryRig(interval);
        rig.WithCpu(25.0, 15.0, 10.0, 75.0, 8)
            .WithNetwork(120.0, 30.0, 1.0, 0.2, sessionOnly: true);

        rig.Start();
        LiveMetrics beforeSleep = await rig.StepTickAsync();

        rig.WithCpu(180.0, 150.0, 30.0, 0.0, 8)
            .WithNetwork(0.0, 0.0, 1.0, 0.2, sessionOnly: true);
        rig.SimulateSleepAndWake(TimeSpan.FromHours(1));

        LiveMetrics afterWake = await rig.StepTickAsync();

        Assert.Equal(1, rig.CpuBaselineResetCount);
        Assert.Equal(1, rig.NetworkBaselineResetCount);
        Assert.InRange(afterWake.CpuTotalPercent, 0.0, 100.0);
        Assert.Equal(0.0, afterWake.NetworkInKBps);
        Assert.Equal(0.0, afterWake.NetworkOutKBps);
        Assert.Equal(interval, rig.ObservedNetworkElapsed[^1]);
        Assert.True(afterWake.SampledAtUtc - beforeSleep.SampledAtUtc >= TimeSpan.FromHours(1));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F8_02_TelemetryService_ZeroElapsedDelta_ProducesFiniteNonNegativeMetrics()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.WithNetwork(50.0, 10.0, 0.5, 0.1, sessionOnly: true);

        rig.Start();
        rig.AdvanceClock(TimeSpan.Zero);

        IReadOnlyList<TimeSpan> observedElapsed = rig.ObservedNetworkElapsed;
        Assert.NotEmpty(observedElapsed);
        Assert.Equal(TimeSpan.Zero, observedElapsed[0]);

        LiveMetrics latest = rig.Service.LatestMetrics;
        Assert.True(latest.HasSample);
        Assert.False(double.IsNaN(latest.NetworkInKBps));
        Assert.False(double.IsInfinity(latest.NetworkInKBps));
        Assert.False(double.IsNaN(latest.NetworkOutKBps));
        Assert.False(double.IsInfinity(latest.NetworkOutKBps));
        Assert.True(latest.NetworkInKBps >= 0.0);
        Assert.True(latest.NetworkOutKBps >= 0.0);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F8_03_TelemetryService_SingleSamplerFault_IsolatedFromHealthySamplers()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.WithCpu(33.0, 22.0, 11.0, 67.0, 8)
            .WithMemory(8.0, 16.0, 50.0, 4.0, 2.0, 2.0, 0.0, 1)
            .WithGpuFault(new COMException("DXGI failed"));

        rig.Start();
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.True(snapshot.HasSample);
        Assert.Equal(33.0, snapshot.CpuTotalPercent);
        Assert.Equal(8.0, snapshot.MemoryUsedGB);
        Assert.Equal(16.0, snapshot.MemoryTotalGB);
        Assert.Equal(50.0, snapshot.MemoryPercent);
        Assert.False(snapshot.GpuAvailable);
        Assert.Equal(0.0, snapshot.GpuUtilizationPercent);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F8_04_TelemetryService_MultiSamplerSimultaneousFaults_RemainsAliveWithFallbacks()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.WithCpuFault(new InvalidOperationException("CPU fault"))
            .WithGpuFault(new COMException("GPU fault"))
            .WithNetworkFault(new TimeoutException("Net fault"))
            .WithThermalFault(new UnauthorizedAccessException("Thermal fault"));

        rig.Start();
        LiveMetrics faulted = await rig.StepTickAsync();

        Assert.True(faulted.HasSample);
        Assert.Equal(0.0, faulted.CpuTotalPercent);
        Assert.False(faulted.GpuAvailable);
        Assert.Equal(0.0, faulted.GpuUtilizationPercent);
        Assert.Equal(0.0, faulted.NetworkInKBps);
        Assert.Equal(0.0, faulted.NetworkOutKBps);
        Assert.Equal(ThermalLevel.Nominal, faulted.ThermalState);
        Assert.Null(faulted.BatteryPercent);

        rig.WithCpu(20.0, 12.0, 8.0, 80.0, 8)
            .WithGpu(30.0, 25.0, 10.0, 1024.0, "NVIDIA RTX 4070", available: true)
            .WithNetwork(100.0, 25.0, 0.5, 0.1, sessionOnly: true)
            .WithPowerThermal(ThermalLevel.Fair, cpuTempC: 63.0, gpuTempC: 55.0, thermalSource: "LHM", batteryPct: 80, isCharging: true);

        LiveMetrics recovered = await rig.StepTickAsync();
        Assert.Equal(20.0, recovered.CpuTotalPercent);
        Assert.True(recovered.GpuAvailable);
        Assert.Equal(30.0, recovered.GpuUtilizationPercent);
        Assert.Equal(100.0, recovered.NetworkInKBps);
        Assert.Equal(ThermalLevel.Fair, recovered.ThermalState);
        Assert.Equal(80, recovered.BatteryPercent);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F8")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F8_05_TelemetryService_DisposeAndDisposeAsyncMidLoop_IsIdempotent()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(50));
        int eventsCount = 0;
        rig.Service.MetricsUpdated += _ => Interlocked.Increment(ref eventsCount);

        rig.Start();
        await rig.StepTickAsync();

        var sw = Stopwatch.StartNew();
        rig.Service.Dispose();
        rig.Service.Dispose();
        await rig.Service.DisposeAsync();
        sw.Stop();

        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(1), $"Disposal took {sw.Elapsed.TotalMilliseconds:F0}ms.");

        int countAtDispose = Volatile.Read(ref eventsCount);
        rig.AdvanceClock(TimeSpan.FromSeconds(1));
        await Task.Delay(25);

        Assert.Equal(countAtDispose, Volatile.Read(ref eventsCount));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F9")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F9_01_TelemetryService_CpuZeroPercentBoundary_FormatsCorrectly()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithCpu(0.0, 0.0, 0.0, 100.0);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(0.0, snapshot.CpuTotalPercent);
        Assert.Equal(100.0, snapshot.CpuIdlePercent);
        Assert.Equal("0.0%", MetricFormatter.FormatCpuPercent(snapshot.CpuTotalPercent));
        Assert.Equal("0%", MetricFormatter.FormatCpuSmall(snapshot.CpuTotalPercent));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F9")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F9_02_TelemetryService_CpuFullSaturationBoundary_Preserves100Percent()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithCpu(100.0, 80.0, 20.0, 0.0);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(100.0, snapshot.CpuTotalPercent);
        Assert.Equal(0.0, snapshot.CpuIdlePercent);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F9")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F9_03_TelemetryService_CpuOutOfRangeAndNaN_ClampedToValidBounds()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithCpu(140.0, 140.0, -15.0, double.NaN, logicalCores: 0);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(100.0, snapshot.CpuTotalPercent);
        Assert.Equal(100.0, snapshot.CpuUserPercent);
        Assert.Equal(0.0, snapshot.CpuSystemPercent);
        Assert.Equal(0.0, snapshot.CpuIdlePercent);
        Assert.Equal(1, snapshot.LogicalCores);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F9")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F9_05_TelemetryService_CpuHistory_RollsOverFifoAfter40Ticks()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        LiveMetrics latest = rig.Service.LatestMetrics;
        for (int i = 1; i <= 40; i++)
        {
            rig.WithCpu(i, i, 0.0, Math.Max(0.0, 100.0 - i));
            latest = await rig.StepTickAsync();
        }

        Assert.Equal(32, latest.CpuHistory.Count);
        Assert.Equal(9.0, latest.CpuHistory[0]);
        Assert.Equal(40.0, latest.CpuHistory[31]);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F10")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F10_01_TelemetryService_GpuUnavailable_ClearsUtilAndUsesWindowsName()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithGpuUnavailable("GPU Unavailable");
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.False(snapshot.GpuAvailable);
        Assert.Equal(0.0, snapshot.GpuUtilizationPercent);
        Assert.Equal("GPU Unavailable", snapshot.GpuName);
        Assert.NotEqual("AGX Apple Silicon", snapshot.GpuName);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F10")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F10_02_TelemetryService_GpuClamping_HandlesBoundsAndNaN()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        (double Raw, double Expected)[] cases =
        [
            (0.0, 0.0),
            (100.0, 100.0),
            (150.0, 100.0),
            (-5.0, 0.0),
            (double.NaN, 0.0)
        ];

        foreach ((double raw, double expected) in cases)
        {
            rig.WithGpu(raw, 10.0, 10.0, 512.0, "NVIDIA RTX 4070", available: true);
            LiveMetrics snapshot = await rig.StepTickAsync();
            Assert.Equal(expected, snapshot.GpuUtilizationPercent);
        }
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F10")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F10_03_TelemetryService_GpuDllNotFoundFault_DegradesGracefullyOnFreshRig()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.WithGpuFault(new DllNotFoundException("nvml.dll"));

        rig.Start();
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.False(snapshot.GpuAvailable);
        Assert.Equal(0.0, snapshot.GpuUtilizationPercent);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F10")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F10_04_MetricFormatter_GpuEmptyNameAndZeroVram_FormatsSafely()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithGpu(20.0, 10.0, 5.0, 0.0, name: "");
        LiveMetrics withZeroVram = await rig.StepTickAsync();
        Assert.Equal(0.0, withZeroVram.GpuMemoryUsedMB);
        Assert.Equal("3D 10% \u00B7 Mem 5% \u00B7 0M", MetricFormatter.FormatGpuDetail(withZeroVram));

        rig.WithGpu(20.0, null, null, null, name: "");
        LiveMetrics withNullSubmetrics = await rig.StepTickAsync();
        string fallbackDetail = MetricFormatter.FormatGpuDetail(withNullSubmetrics);
        Assert.Equal("Integrated GPU", fallbackDetail);
        Assert.NotEqual("AGX Apple Silicon", fallbackDetail);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F10")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F10_05_TelemetryService_GpuHistory_RollsOverFifoAfter40Ticks()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        LiveMetrics latest = rig.Service.LatestMetrics;
        for (int i = 10; i <= 49; i++)
        {
            rig.WithGpu(i, i, 5.0, 1024.0, "NVIDIA RTX 4070", available: true);
            latest = await rig.StepTickAsync();
        }

        Assert.Equal(32, latest.GpuHistory.Count);
        Assert.Equal(18.0, latest.GpuHistory[0]);
        Assert.Equal(49.0, latest.GpuHistory[31]);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F11")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F11_05_MetricFormatter_FormatMemoryBreakdown_HandlesZeroSwapAndZeroValues()
    {
        Assert.Equal(
            "App 0.0G  Wired 0.0G  Comp 0.0G  Swap 0M",
            MetricFormatter.FormatMemoryBreakdown(0.0, 0.0, 0.0, 0.0));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F12")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F12_01_MetricFormatter_AndTelemetry_ZeroNetworkRatesAndPrefix()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithNetwork(0.0, 0.0, 0.0, 0.0, sessionOnly: false);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(0.0, snapshot.NetworkInKBps);
        Assert.Equal(0.0, snapshot.NetworkOutKBps);
        Assert.False(snapshot.NetworkTotalsAreSessionOnly);

        Assert.Equal("0 KB/s", MetricFormatter.FormatNetworkRate(snapshot.NetworkInKBps));
        Assert.Equal(
            "Total 0.0G in \u00B7 0.0G out",
            MetricFormatter.FormatNetworkTotals(snapshot.NetworkInTotalGB, snapshot.NetworkOutTotalGB, sessionOnly: false));
        Assert.Equal(
            "Session 0.0G in \u00B7 0.0G out",
            MetricFormatter.FormatNetworkTotals(snapshot.NetworkInTotalGB, snapshot.NetworkOutTotalGB, sessionOnly: true));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F12")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F12_02_MetricFormatter_FormatNetworkRate_SwitchesUnitsAt1024KBps()
    {
        Assert.Equal("1023 KB/s", MetricFormatter.FormatNetworkRate(1023.4));
        Assert.Equal("1.0 MB/s", MetricFormatter.FormatNetworkRate(1024.0));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F14")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F14_02_MetricFormatter_ClassifyThermalLevel_MapsAllTemperatureThresholds()
    {
        Assert.Equal(ThermalLevel.Nominal, MetricFormatter.ClassifyThermalLevel(null, null));
        Assert.Equal(ThermalLevel.Nominal, MetricFormatter.ClassifyThermalLevel(59.9, null));
        Assert.Equal(ThermalLevel.Fair, MetricFormatter.ClassifyThermalLevel(60.0, null));
        Assert.Equal(ThermalLevel.Fair, MetricFormatter.ClassifyThermalLevel(74.9, 50.0));
        Assert.Equal(ThermalLevel.Serious, MetricFormatter.ClassifyThermalLevel(55.0, 75.0));
        Assert.Equal(ThermalLevel.Serious, MetricFormatter.ClassifyThermalLevel(89.9, 70.0));
        Assert.Equal(ThermalLevel.Critical, MetricFormatter.ClassifyThermalLevel(90.0, null));
        Assert.Equal(ThermalLevel.Nominal, MetricFormatter.ClassifyThermalLevel(double.NaN, double.PositiveInfinity));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F14")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F14_03_TelemetryService_AndFormatter_UnknownThermalEnum_FallsBackToNominal()
    {
        var unknown = (ThermalLevel)99;
        Assert.Equal("Nominal", MetricFormatter.FormatThermalLabel(unknown));

        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.Start();

        rig.WithPowerThermal(unknown);
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.Equal(ThermalLevel.Nominal, snapshot.ThermalState);
        Assert.Equal("Nominal", MetricFormatter.FormatThermalLabel(snapshot.ThermalState));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F14")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public async Task T2_F14_06_TelemetryService_SimultaneousGpuAndThermalFaults_PublishesSafeDefaultsOnFreshRig()
    {
        await using var rig = new OpaqueTelemetryRig(TimeSpan.FromMilliseconds(100));
        rig.WithGpuFault(new COMException("GPU sensor unavailable"))
            .WithThermalFault(new UnauthorizedAccessException("Thermal sensor requires elevation"));

        rig.Start();
        LiveMetrics snapshot = await rig.StepTickAsync();

        Assert.False(snapshot.GpuAvailable);
        Assert.Equal(ThermalLevel.Nominal, snapshot.ThermalState);
        Assert.Null(snapshot.BatteryPercent);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F15")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F15_01_MetricFormatter_FormatUptime_SubMinuteAndUnsampled()
    {
        Assert.Equal("0m", MetricFormatter.FormatUptime(TimeSpan.FromSeconds(42)));
        Assert.Equal("Up 0m", MetricFormatter.FormatUptimeHeader(TimeSpan.FromSeconds(42)));
        Assert.Equal("--", MetricFormatter.FormatUptime(TimeSpan.Zero, hasSample: false));
        Assert.Equal("Up --", MetricFormatter.FormatUptimeHeader(TimeSpan.Zero, hasSample: false));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F15")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F15_02_MetricFormatter_FormatUptime_MinuteHourDayRollovers()
    {
        Assert.Equal("59m", MetricFormatter.FormatUptime(new TimeSpan(0, 0, 59, 59)));
        Assert.Equal("1h 0m", MetricFormatter.FormatUptime(TimeSpan.FromMinutes(60)));
        Assert.Equal("23h 59m", MetricFormatter.FormatUptime(new TimeSpan(0, 23, 59, 0)));
        Assert.Equal("1d 0h 0m", MetricFormatter.FormatUptime(TimeSpan.FromHours(24)));
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F15")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F15_03_JsonSettingsStore_CorruptJson_FallsBackToDefaults()
    {
        using var scope = new TempStateScope();
        scope.WriteRawSettingsFile("{ not valid json !!!");

        WidgetSettings loaded = scope.SettingsStore.Load();

        Assert.Equal(WidgetSizeMode.Large, loaded.SizeMode);
        Assert.Equal(GlassTintMode.Auto, loaded.GlassTint);
        Assert.False(loaded.FloatOnTop);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F15")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F15_04_JsonSettingsStore_EmptyAndUnknownEnumValues_FallBackToDefaults()
    {
        using var scope = new TempStateScope();

        scope.WriteRawSettingsFile("");
        WidgetSettings emptyLoaded = scope.SettingsStore.Load();
        Assert.Equal(WidgetSizeMode.Large, emptyLoaded.SizeMode);
        Assert.Equal(GlassTintMode.Auto, emptyLoaded.GlassTint);
        Assert.False(emptyLoaded.FloatOnTop);

        scope.WriteRawSettingsFile("{\"SizeMode\":\"Mega\",\"GlassTint\":999}");
        WidgetSettings unknownLoaded = scope.SettingsStore.Load();
        Assert.Equal(WidgetSizeMode.Large, unknownLoaded.SizeMode);
        Assert.Equal(GlassTintMode.Auto, unknownLoaded.GlassTint);
        Assert.False(unknownLoaded.FloatOnTop);
    }

    [Fact]
    [Trait("Tier", "Tier2")]
    [Trait("Feature", "F15")]
    [Trait("Category", "Core")]
    [Trait("HostEnv", "AnyWindows")]
    public void T2_F15_05_JsonSettingsStore_Save_CreatesMissingParentDirectories()
    {
        using var scope = new TempStateScope();
        string nestedPath = Path.Combine(scope.RootDirectory, "nested", "dir", "settings.json");

        var nestedStore = new JsonSettingsStore(nestedPath);
        var toSave = new WidgetSettings
        {
            SizeMode = WidgetSizeMode.Small,
            GlassTint = GlassTintMode.DarkFrost,
            FloatOnTop = true
        };

        nestedStore.Save(toSave);

        Assert.True(File.Exists(nestedPath));
        WidgetSettings reloaded = new JsonSettingsStore(nestedPath).Load();
        Assert.Equal(WidgetSizeMode.Small, reloaded.SizeMode);
        Assert.Equal(GlassTintMode.DarkFrost, reloaded.GlassTint);
        Assert.True(reloaded.FloatOnTop);
    }
}
