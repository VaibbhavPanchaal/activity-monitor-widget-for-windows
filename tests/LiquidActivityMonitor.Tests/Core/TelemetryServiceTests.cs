using LiquidActivityMonitor.Core.Formatting;
using LiquidActivityMonitor.Core.Models;
using LiquidActivityMonitor.Core.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Core;

public sealed class TelemetryServiceTests
{
    [Fact]
    public async Task Start_AndPeriodicAdvance_UpdatesMetricsAndShiftsHistories()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var cpuTick = 1;
        var gpuTick = 1;

        var cpu = new StubCpuSampler(() =>
        {
            double val = cpuTick++ * 10.0;
            return new CpuSample(val, val * 0.7, val * 0.3, 100.0 - val, 16);
        });
        var gpu = new StubGpuSampler(() => new GpuSample(gpuTick++ * 5.0, 20.0, 10.0, 512.0, "Test GPU", true));
        var mem = new StubMemorySampler(() => new MemorySample(12.0, 32.0, 37.5, 8.0, 2.5, 1.5, 128.0, 1));
        var net = new StubNetworkSampler(_ => new NetworkSample(150.0, 45.0, 2.5, 0.9, false));
        var disk = new StubDiskSampler(() => new DiskSample(200.0, 300.0, 500.0, 60.0, "C:"));
        var pwr = new StubPowerThermalSampler(() => new PowerThermalSample(ThermalLevel.Nominal, 52.0, 48.0, "NVML", 95, false));
        var uptime = new StubUptimeSampler(() => TimeSpan.FromHours(4));

        await using var service = new TelemetryService(
            cpu, gpu, mem, net, disk, pwr, uptime,
            TimeSpan.FromSeconds(1), fakeTime);

        LiveMetrics initial = service.LatestMetrics;
        Assert.False(initial.HasSample);
        Assert.Equal(32, initial.CpuHistory.Count);
        Assert.Equal(32, initial.GpuHistory.Count);
        Assert.All(initial.CpuHistory, v => Assert.Equal(0.0, v));
        Assert.All(initial.GpuHistory, v => Assert.Equal(0.0, v));

        LiveMetrics m1 = await WaitForNextUpdateAsync(service, () => service.Start());
        Assert.True(m1.HasSample);
        Assert.Equal(10.0, m1.CpuTotalPercent);
        Assert.Equal(5.0, m1.GpuUtilizationPercent);
        Assert.Equal(16, m1.LogicalCores);
        Assert.Equal(10.0, m1.CpuHistory[^1]);
        Assert.Equal(5.0, m1.GpuHistory[^1]);

        LiveMetrics m2 = await WaitForNextUpdateAsync(service, () => fakeTime.Advance(TimeSpan.FromSeconds(1)));
        Assert.Equal(20.0, m2.CpuTotalPercent);
        Assert.Equal(10.0, m2.GpuUtilizationPercent);
        Assert.Equal(10.0, m2.CpuHistory[^2]);
        Assert.Equal(20.0, m2.CpuHistory[^1]);
        Assert.Equal(5.0, m2.GpuHistory[^2]);
        Assert.Equal(10.0, m2.GpuHistory[^1]);
    }

    [Fact]
    public async Task Sample_OutOfRangeAndNonFiniteValues_AreClampedAndSanitized()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var cpu = new StubCpuSampler(() => new CpuSample(140.0, -5.0, double.NaN, double.PositiveInfinity, 0));
        var gpu = new StubGpuSampler(() => new GpuSample(200.0, -10.0, double.NaN, -50.0, "Test GPU", true));
        var mem = new StubMemorySampler(() => new MemorySample(-4.0, double.NaN, double.NaN, -1.0, -2.0, -3.0, -4.0, 99));
        var net = new StubNetworkSampler(_ => new NetworkSample(-10.0, double.PositiveInfinity, -1.0, double.NaN, true));
        var disk = new StubDiskSampler(() => new DiskSample(-1.0, -2.0, double.NaN, 125.0, " "));
        var pwr = new StubPowerThermalSampler(() => new PowerThermalSample((ThermalLevel)99, double.NaN, double.NegativeInfinity, null, 105, true));
        var uptime = new StubUptimeSampler(() => TimeSpan.FromSeconds(-5));

        await using var service = new TelemetryService(
            cpu, gpu, mem, net, disk, pwr, uptime,
            TimeSpan.FromSeconds(1), fakeTime);

        LiveMetrics m = await WaitForNextUpdateAsync(service, () => service.Start());

        Assert.Equal(100.0, m.CpuTotalPercent);
        Assert.Equal(0.0, m.CpuUserPercent);
        Assert.Equal(0.0, m.CpuSystemPercent);
        Assert.Equal(0.0, m.CpuIdlePercent);
        Assert.Equal(1, m.LogicalCores);

        Assert.Equal(100.0, m.GpuUtilizationPercent);
        Assert.Equal(0.0, m.GpuSubMetricA);
        Assert.Equal(0.0, m.GpuSubMetricB);
        Assert.Equal(0.0, m.GpuMemoryUsedMB);

        Assert.Equal(0.0, m.MemoryUsedGB);
        Assert.Equal(0.0, m.MemoryTotalGB);
        Assert.Equal(0.0, m.MemoryPercent);
        Assert.Equal(4, m.MemoryPressureLevel);

        Assert.Equal(0.0, m.NetworkInKBps);
        Assert.Equal(0.0, m.NetworkOutKBps);
        Assert.Equal(0.0, m.NetworkInTotalGB);
        Assert.Equal(0.0, m.NetworkOutTotalGB);
        Assert.True(m.NetworkTotalsAreSessionOnly);

        Assert.Equal(0.0, m.DiskFreeGB);
        Assert.Equal(0.0, m.DiskUsedGB);
        Assert.Equal(0.0, m.DiskTotalGB);
        Assert.Equal(100.0, m.DiskUsedPercent);
        Assert.Equal("System", m.DiskLabel);

        Assert.Equal(ThermalLevel.Nominal, m.ThermalState);
        Assert.Null(m.CpuTemperatureCelsius);
        Assert.Null(m.GpuTemperatureCelsius);
        Assert.Equal(100, m.BatteryPercent);
        Assert.True(m.IsBatteryCharging);
        Assert.Equal(TimeSpan.Zero, m.Uptime);
    }

    [Fact]
    public async Task NotifySystemWake_ResetsCpuAndNetworkBaselinesAndMonotonicAnchor()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var observedElapsed = new List<TimeSpan>();

        var cpu = new StubCpuSampler(() => new CpuSample(12.0, 8.0, 4.0, 88.0, 8));
        var gpu = new StubGpuSampler(() => new GpuSample(0.0, null, null, null, null, false));
        var mem = new StubMemorySampler(() => new MemorySample(8.0, 16.0, 50.0, 5.0, 2.0, 1.0, 0.0, 1));
        var net = new StubNetworkSampler(elapsed =>
        {
            lock (observedElapsed)
            {
                observedElapsed.Add(elapsed);
            }

            return new NetworkSample(10.0, 5.0, 0.1, 0.05, false);
        });
        var disk = new StubDiskSampler(() => new DiskSample(100.0, 100.0, 200.0, 50.0, "C:"));
        var pwr = new StubPowerThermalSampler(() => new PowerThermalSample(ThermalLevel.Nominal, null, null, null, null, false));
        var uptime = new StubUptimeSampler(() => TimeSpan.FromHours(1));

        await using var service = new TelemetryService(
            cpu, gpu, mem, net, disk, pwr, uptime,
            TimeSpan.FromSeconds(1), fakeTime);

        await WaitForNextUpdateAsync(service, () => service.Start());

        // Simulate 5000 seconds of OS sleep (clock advances without periodic timer ticks).
        fakeTime.SimulateSleep(TimeSpan.FromSeconds(5000));
        service.NotifySystemWake();

        Assert.Equal(1, cpu.ResetCount);
        Assert.Equal(1, net.ResetCount);

        await WaitForNextUpdateAsync(service, () => fakeTime.Advance(TimeSpan.FromSeconds(1)));

        TimeSpan postWakeElapsed;
        lock (observedElapsed)
        {
            Assert.Equal(2, observedElapsed.Count);
            postWakeElapsed = observedElapsed[1];
        }

        Assert.InRange(postWakeElapsed, TimeSpan.FromMilliseconds(900), TimeSpan.FromMilliseconds(1100));
    }

    [Theory]
    [InlineData("cpu")]
    [InlineData("gpu")]
    [InlineData("memory")]
    [InlineData("network")]
    [InlineData("disk")]
    [InlineData("power")]
    [InlineData("uptime")]
    public async Task SingleSamplerException_IsIsolatedAndRetainsPriorGoodValues(string failingSampler)
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        bool shouldThrow = false;

        var cpu = new StubCpuSampler(() =>
            shouldThrow && failingSampler == "cpu"
                ? throw new InvalidOperationException("CPU fail")
                : new CpuSample(25.0, 15.0, 10.0, 75.0, 8));
        var gpu = new StubGpuSampler(() =>
            shouldThrow && failingSampler == "gpu"
                ? throw new InvalidOperationException("GPU fail")
                : new GpuSample(40.0, 30.0, 10.0, 1024.0, "RTX", true));
        var mem = new StubMemorySampler(() =>
            shouldThrow && failingSampler == "memory"
                ? throw new InvalidOperationException("Memory fail")
                : new MemorySample(10.0, 32.0, 31.25, 6.0, 3.0, 1.0, 50.0, 1));
        var net = new StubNetworkSampler(_ =>
            shouldThrow && failingSampler == "network"
                ? throw new InvalidOperationException("Net fail")
                : new NetworkSample(200.0, 50.0, 1.0, 0.2, false));
        var disk = new StubDiskSampler(() =>
            shouldThrow && failingSampler == "disk"
                ? throw new InvalidOperationException("Disk fail")
                : new DiskSample(250.0, 250.0, 500.0, 50.0, "C:"));
        var pwr = new StubPowerThermalSampler(() =>
            shouldThrow && failingSampler == "power"
                ? throw new InvalidOperationException("Power fail")
                : new PowerThermalSample(ThermalLevel.Fair, 65.0, 62.0, "LHM", 80, true));
        var uptime = new StubUptimeSampler(() =>
            shouldThrow && failingSampler == "uptime"
                ? throw new InvalidOperationException("Uptime fail")
                : TimeSpan.FromMinutes(90));

        await using var service = new TelemetryService(
            cpu, gpu, mem, net, disk, pwr, uptime,
            TimeSpan.FromSeconds(1), fakeTime);

        // Tick 1 succeeds completely.
        LiveMetrics good = await WaitForNextUpdateAsync(service, () => service.Start());
        Assert.Equal(25.0, good.CpuTotalPercent);
        Assert.Equal(40.0, good.GpuUtilizationPercent);
        Assert.Equal(10.0, good.MemoryUsedGB);
        Assert.Equal(200.0, good.NetworkInKBps);
        Assert.Equal(250.0, good.DiskFreeGB);
        Assert.Equal(ThermalLevel.Fair, good.ThermalState);
        Assert.Equal(TimeSpan.FromMinutes(90), good.Uptime);

        // Tick 2 fails in one sampler only; prior values retained and healthy samplers still publish.
        shouldThrow = true;
        LiveMetrics afterFailure = await WaitForNextUpdateAsync(service, () => fakeTime.Advance(TimeSpan.FromSeconds(1)));

        Assert.True(afterFailure.HasSample);
        Assert.Equal(25.0, afterFailure.CpuTotalPercent);
        Assert.Equal(40.0, afterFailure.GpuUtilizationPercent);
        Assert.Equal(10.0, afterFailure.MemoryUsedGB);
        Assert.Equal(200.0, afterFailure.NetworkInKBps);
        Assert.Equal(250.0, afterFailure.DiskFreeGB);
        Assert.Equal(ThermalLevel.Fair, afterFailure.ThermalState);
        Assert.Equal(TimeSpan.FromMinutes(90), afterFailure.Uptime);
    }

    [Fact]
    public async Task Dispose_IsIdempotentAndSuppressesPostDisposeEvents()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int eventCount = 0;

        var service = new TelemetryService(
            new StubCpuSampler(() => new CpuSample(10.0, 5.0, 5.0, 90.0, 4)),
            new StubGpuSampler(() => new GpuSample(0.0, null, null, null, null, false)),
            new StubMemorySampler(() => new MemorySample(4.0, 16.0, 25.0, 2.0, 1.0, 1.0, 0.0, 1)),
            new StubNetworkSampler(_ => new NetworkSample(0.0, 0.0, 0.0, 0.0, false)),
            new StubDiskSampler(() => new DiskSample(100.0, 100.0, 200.0, 50.0, "C:")),
            new StubPowerThermalSampler(() => new PowerThermalSample(ThermalLevel.Nominal, null, null, null, null, false)),
            new StubUptimeSampler(() => TimeSpan.FromMinutes(5)),
            TimeSpan.FromSeconds(1),
            fakeTime);

        service.MetricsUpdated += _ => Interlocked.Increment(ref eventCount);

        await WaitForNextUpdateAsync(service, () => service.Start());
        Assert.Equal(1, Volatile.Read(ref eventCount));

        service.Dispose();
        service.Dispose();
        await service.DisposeAsync();

        fakeTime.Advance(TimeSpan.FromSeconds(5));
        await Task.Delay(50);

        Assert.Equal(1, Volatile.Read(ref eventCount));
        Assert.Throws<ObjectDisposedException>(() => service.Start());
    }

    [Fact]
    public async Task Sample_NegativeZeroValues_AreNormalizedToPositiveZero()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        await using var service = new TelemetryService(
            new StubCpuSampler(() => new CpuSample(-0.0, -0.0, -0.0, -0.0, 4)),
            new StubGpuSampler(() => new GpuSample(-0.0, -0.0, -0.0, -0.0, "GPU", true)),
            new StubMemorySampler(() => new MemorySample(-0.0, -0.0, -0.0, -0.0, -0.0, -0.0, -0.0, 1)),
            new StubNetworkSampler(_ => new NetworkSample(-0.0, -0.0, -0.0, -0.0, false)),
            new StubDiskSampler(() => new DiskSample(-0.0, -0.0, -0.0, -0.0, "C:")),
            new StubPowerThermalSampler(() => new PowerThermalSample(ThermalLevel.Nominal, -0.0, -5.0, "Sensor", 100, false)),
            new StubUptimeSampler(() => TimeSpan.Zero),
            TimeSpan.FromSeconds(1),
            fakeTime);

        LiveMetrics m = await WaitForNextUpdateAsync(service, () => service.Start());

        Assert.False(double.IsNegative(m.CpuTotalPercent));
        Assert.False(double.IsNegative(m.GpuUtilizationPercent));
        Assert.False(double.IsNegative(m.MemoryUsedGB));
        Assert.False(double.IsNegative(m.NetworkInKBps));
        Assert.False(double.IsNegative(m.DiskFreeGB));
        Assert.NotNull(m.CpuTemperatureCelsius);
        Assert.False(double.IsNegative(m.CpuTemperatureCelsius!.Value));
        Assert.Equal(-5.0, m.GpuTemperatureCelsius);

        Assert.Equal("  0% \u00B7  0.0G", MetricFormatter.FormatTrayTitle(m));
        Assert.Equal("0 KB/s", MetricFormatter.FormatNetworkRate(m.NetworkInKBps));
        Assert.Equal("0\u00B0C", MetricFormatter.FormatTemperature(m.CpuTemperatureCelsius));
        Assert.Equal("-5\u00B0C", MetricFormatter.FormatTemperature(m.GpuTemperatureCelsius));
    }

    [Fact]
    public async Task NetworkSamplerException_PreservesLastTimestampAndAccumulatesElapsedOnNextTick()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        bool failNextNetworkSample = false;
        var observedElapsed = new List<TimeSpan>();

        var net = new StubNetworkSampler(elapsed =>
        {
            if (failNextNetworkSample)
            {
                throw new InvalidOperationException("Transient network read failure");
            }

            lock (observedElapsed)
            {
                observedElapsed.Add(elapsed);
            }

            return new NetworkSample(100.0, 25.0, 1.0, 0.2, false);
        });

        await using var service = new TelemetryService(
            new StubCpuSampler(() => new CpuSample(10.0, 6.0, 4.0, 90.0, 4)),
            new StubGpuSampler(() => new GpuSample(0.0, null, null, null, null, false)),
            new StubMemorySampler(() => new MemorySample(8.0, 16.0, 50.0, 4.0, 2.0, 1.0, 0.0, 1)),
            net,
            new StubDiskSampler(() => new DiskSample(100.0, 100.0, 200.0, 50.0, "C:")),
            new StubPowerThermalSampler(() => new PowerThermalSample(ThermalLevel.Nominal, null, null, null, null, false)),
            new StubUptimeSampler(() => TimeSpan.FromMinutes(10)),
            TimeSpan.FromSeconds(1),
            fakeTime);

        // Tick 1 succeeds at t=0.
        LiveMetrics m1 = await WaitForNextUpdateAsync(service, () => service.Start());
        Assert.Equal(100.0, m1.NetworkInKBps);

        // Tick 2 at t=1s throws in NetworkSampler; prior values are retained and _lastNetTimestamp is NOT advanced.
        failNextNetworkSample = true;
        LiveMetrics m2 = await WaitForNextUpdateAsync(service, () => fakeTime.Advance(TimeSpan.FromSeconds(1)));
        Assert.Equal(100.0, m2.NetworkInKBps);

        // Tick 3 at t=2s succeeds and observes ~2s accumulated elapsedMonotonic.
        failNextNetworkSample = false;
        await WaitForNextUpdateAsync(service, () => fakeTime.Advance(TimeSpan.FromSeconds(1)));

        TimeSpan recoveredElapsed;
        lock (observedElapsed)
        {
            Assert.Equal(2, observedElapsed.Count);
            recoveredElapsed = observedElapsed[1];
        }

        Assert.InRange(recoveredElapsed, TimeSpan.FromMilliseconds(1900), TimeSpan.FromMilliseconds(2100));
    }

    [Fact]
    public async Task MetricsUpdated_ThrowingSubscriber_DoesNotBreakSubsequentSubscribersOrNextTicks()
    {
        var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        int tick = 0;

        await using var service = new TelemetryService(
            new StubCpuSampler(() =>
            {
                double val = ++tick * 15.0;
                return new CpuSample(val, val * 0.5, val * 0.5, 100.0 - val, 4);
            }),
            new StubGpuSampler(() => new GpuSample(0.0, null, null, null, null, false)),
            new StubMemorySampler(() => new MemorySample(4.0, 16.0, 25.0, 2.0, 1.0, 1.0, 0.0, 1)),
            new StubNetworkSampler(_ => new NetworkSample(10.0, 5.0, 0.1, 0.05, false)),
            new StubDiskSampler(() => new DiskSample(100.0, 100.0, 200.0, 50.0, "C:")),
            new StubPowerThermalSampler(() => new PowerThermalSample(ThermalLevel.Nominal, null, null, null, null, false)),
            new StubUptimeSampler(() => TimeSpan.FromMinutes(1)),
            TimeSpan.FromSeconds(1),
            fakeTime);

        var firstSubscriberValues = new List<double>();
        var secondSubscriberValues = new List<double>();
        int throwCount = 0;

        service.MetricsUpdated += m =>
        {
            lock (firstSubscriberValues)
            {
                firstSubscriberValues.Add(m.CpuTotalPercent);
            }
        };
        service.MetricsUpdated += _ =>
        {
            Interlocked.Increment(ref throwCount);
            throw new InvalidOperationException("Subscriber failure");
        };
        service.MetricsUpdated += m =>
        {
            lock (secondSubscriberValues)
            {
                secondSubscriberValues.Add(m.CpuTotalPercent);
            }
        };

        LiveMetrics m1 = await WaitForNextUpdateAsync(service, () => service.Start());
        Assert.Equal(15.0, m1.CpuTotalPercent);

        LiveMetrics m2 = await WaitForNextUpdateAsync(service, () => fakeTime.Advance(TimeSpan.FromSeconds(1)));
        Assert.Equal(30.0, m2.CpuTotalPercent);

        Assert.Equal(2, Volatile.Read(ref throwCount));
        lock (firstSubscriberValues)
        {
            Assert.Equal(new[] { 15.0, 30.0 }, firstSubscriberValues);
        }

        lock (secondSubscriberValues)
        {
            Assert.Equal(new[] { 15.0, 30.0 }, secondSubscriberValues);
        }
    }

    [Fact]
    public async Task StartAndDispose_ConcurrentCalls_AreRaceFreeAndIdempotent()
    {
        for (int iteration = 0; iteration < 30; iteration++)
        {
            var fakeTime = new FakeTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
            int eventCount = 0;

            var service = new TelemetryService(
                new StubCpuSampler(() => new CpuSample(10.0, 5.0, 5.0, 90.0, 4)),
                new StubGpuSampler(() => new GpuSample(0.0, null, null, null, null, false)),
                new StubMemorySampler(() => new MemorySample(4.0, 16.0, 25.0, 2.0, 1.0, 1.0, 0.0, 1)),
                new StubNetworkSampler(_ => new NetworkSample(0.0, 0.0, 0.0, 0.0, false)),
                new StubDiskSampler(() => new DiskSample(100.0, 100.0, 200.0, 50.0, "C:")),
                new StubPowerThermalSampler(() => new PowerThermalSample(ThermalLevel.Nominal, null, null, null, null, false)),
                new StubUptimeSampler(() => TimeSpan.FromMinutes(1)),
                TimeSpan.FromSeconds(1),
                fakeTime);

            service.MetricsUpdated += _ => Interlocked.Increment(ref eventCount);

            using var barrier = new Barrier(3);

            Task startTask = Task.Run(() =>
            {
                barrier.SignalAndWait();
                try
                {
                    service.Start();
                }
                catch (ObjectDisposedException)
                {
                    // Expected if Dispose() acquires _lifecycleLock first.
                }
            });

            Task disposeTask1 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                service.Dispose();
            });

            Task disposeTask2 = Task.Run(() =>
            {
                barrier.SignalAndWait();
                service.Dispose();
            });

            await Task.WhenAll(startTask, disposeTask1, disposeTask2).WaitAsync(TimeSpan.FromSeconds(5));

            int countAtDispose = Volatile.Read(ref eventCount);
            fakeTime.Advance(TimeSpan.FromSeconds(3));
            await Task.Delay(10);

            Assert.Equal(countAtDispose, Volatile.Read(ref eventCount));
            Assert.Throws<ObjectDisposedException>(() => service.Start());
        }
    }

    private static async Task<LiveMetrics> WaitForNextUpdateAsync(TelemetryService service, Action trigger)
    {
        var tcs = new TaskCompletionSource<LiveMetrics>(TaskCreationOptions.RunContinuationsAsynchronously);
        void Handler(LiveMetrics m) => tcs.TrySetResult(m);

        service.MetricsUpdated += Handler;
        try
        {
            trigger();
            return await tcs.Task.WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally
        {
            service.MetricsUpdated -= Handler;
        }
    }

    private sealed class StubCpuSampler(Func<CpuSample> sampleFunc) : ICpuSampler
    {
        public int ResetCount { get; private set; }
        public CpuSample Sample() => sampleFunc();
        public void ResetBaseline() => ResetCount++;
    }

    private sealed class StubGpuSampler(Func<GpuSample> sampleFunc) : IGpuSampler
    {
        public GpuSample Sample() => sampleFunc();
    }

    private sealed class StubMemorySampler(Func<MemorySample> sampleFunc) : IMemorySampler
    {
        public MemorySample Sample() => sampleFunc();
    }

    private sealed class StubNetworkSampler(Func<TimeSpan, NetworkSample> sampleFunc) : INetworkSampler
    {
        public int ResetCount { get; private set; }
        public NetworkSample Sample(TimeSpan elapsedMonotonic) => sampleFunc(elapsedMonotonic);
        public void ResetBaseline() => ResetCount++;
    }

    private sealed class StubDiskSampler(Func<DiskSample> sampleFunc) : IDiskSampler
    {
        public DiskSample Sample() => sampleFunc();
    }

    private sealed class StubPowerThermalSampler(Func<PowerThermalSample> sampleFunc) : IPowerThermalSampler
    {
        public PowerThermalSample Sample() => sampleFunc();
    }

    private sealed class StubUptimeSampler(Func<TimeSpan> sampleFunc) : IUptimeSampler
    {
        public TimeSpan Sample() => sampleFunc();
    }

    /// <summary>
    /// Deterministic TimeProvider + ITimer implementation for PeriodicTimer tests without real sleeps.
    /// </summary>
    private sealed class FakeTimeProvider : TimeProvider
    {
        private readonly object _lock = new();
        private readonly List<FakeTimer> _timers = [];
        private long _utcTicks;

        public FakeTimeProvider(DateTimeOffset startUtc)
        {
            _utcTicks = startUtc.UtcTicks;
        }

        public override long TimestampFrequency => TimeSpan.TicksPerSecond;

        public override DateTimeOffset GetUtcNow()
        {
            lock (_lock)
            {
                return new DateTimeOffset(_utcTicks, TimeSpan.Zero);
            }
        }

        public override long GetTimestamp()
        {
            lock (_lock)
            {
                return _utcTicks;
            }
        }

        public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period)
        {
            var timer = new FakeTimer(this, callback, state);
            lock (_lock)
            {
                _timers.Add(timer);
            }

            timer.Change(dueTime, period);
            return timer;
        }

        public void Advance(TimeSpan delta)
        {
            if (delta < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(delta));
            }

            long targetTicks;
            lock (_lock)
            {
                targetTicks = _utcTicks + delta.Ticks;
            }

            while (true)
            {
                FakeTimer? dueTimer = null;
                long dueTick = long.MaxValue;

                lock (_lock)
                {
                    foreach (FakeTimer timer in _timers)
                    {
                        if (!timer.Disposed && timer.NextFireTicks <= targetTicks && timer.NextFireTicks < dueTick)
                        {
                            dueTick = timer.NextFireTicks;
                            dueTimer = timer;
                        }
                    }

                    if (dueTimer is null)
                    {
                        _utcTicks = targetTicks;
                        break;
                    }

                    _utcTicks = Math.Max(_utcTicks, dueTick);
                    dueTimer.AdvanceAfterFire();
                }

                dueTimer.Fire();
            }
        }

        public void SimulateSleep(TimeSpan delta)
        {
            if (delta < TimeSpan.Zero)
            {
                throw new ArgumentOutOfRangeException(nameof(delta));
            }

            lock (_lock)
            {
                _utcTicks += delta.Ticks;
                foreach (FakeTimer timer in _timers)
                {
                    if (!timer.Disposed && timer.NextFireTicks < long.MaxValue && timer.PeriodTicks > 0 && timer.PeriodTicks < long.MaxValue)
                    {
                        timer.ResetNextFireFrom(_utcTicks);
                    }
                }
            }
        }

        private void RemoveTimer(FakeTimer timer)
        {
            lock (_lock)
            {
                _timers.Remove(timer);
            }
        }

        private sealed class FakeTimer(FakeTimeProvider owner, TimerCallback callback, object? state) : ITimer
        {
            public long NextFireTicks { get; private set; } = long.MaxValue;
            public long PeriodTicks { get; private set; } = Timeout.Infinite;
            public bool Disposed { get; private set; }

            public bool Change(TimeSpan dueTime, TimeSpan period)
            {
                lock (owner._lock)
                {
                    if (Disposed)
                    {
                        return false;
                    }

                    PeriodTicks = period == Timeout.InfiniteTimeSpan ? Timeout.Infinite : Math.Max(0, period.Ticks);
                    NextFireTicks = dueTime == Timeout.InfiniteTimeSpan
                        ? long.MaxValue
                        : owner._utcTicks + Math.Max(0, dueTime.Ticks);
                    return true;
                }
            }

            public void AdvanceAfterFire()
            {
                if (PeriodTicks > 0 && PeriodTicks != Timeout.Infinite)
                {
                    NextFireTicks += PeriodTicks;
                }
                else
                {
                    NextFireTicks = long.MaxValue;
                }
            }

            public void ResetNextFireFrom(long nowTicks)
            {
                NextFireTicks = nowTicks + PeriodTicks;
            }

            public void Fire() => callback(state);

            public void Dispose()
            {
                lock (owner._lock)
                {
                    Disposed = true;
                    NextFireTicks = long.MaxValue;
                }

                owner.RemoveTimer(this);
            }

            public ValueTask DisposeAsync()
            {
                Dispose();
                return ValueTask.CompletedTask;
            }
        }
    }
}
