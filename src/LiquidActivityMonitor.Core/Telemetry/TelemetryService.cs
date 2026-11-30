using LiquidActivityMonitor.Core.Models;

namespace LiquidActivityMonitor.Core.Telemetry;

/// <summary>
/// 1-second background telemetry sampling coordinator with per-sampler exception isolation,
/// clamping/sanitization guards, 32-point ring-buffer histories, and sleep/wake baseline reset.
/// </summary>
public sealed class TelemetryService : IDisposable, IAsyncDisposable
{
    private readonly ICpuSampler _cpuSampler;
    private readonly IGpuSampler _gpuSampler;
    private readonly IMemorySampler _memorySampler;
    private readonly INetworkSampler _networkSampler;
    private readonly IDiskSampler _diskSampler;
    private readonly IPowerThermalSampler _powerThermalSampler;
    private readonly IUptimeSampler _uptimeSampler;
    private readonly TimeSpan _samplingInterval;
    private readonly TimeProvider _timeProvider;

    private readonly SemaphoreSlim _sampleGate = new(1, 1);
    private readonly object _stateLock = new();
    private readonly object _lifecycleLock = new();
    private readonly RingBuffer<double> _cpuHistory = new(LiveMetrics.HistoryCapacity, 0.0);
    private readonly RingBuffer<double> _gpuHistory = new(LiveMetrics.HistoryCapacity, 0.0);
    private readonly AsyncLocal<bool> _inLoopCallback = new();

    private LiveMetrics _latestMetrics;
    private long _lastNetTimestamp;
    private CancellationTokenSource? _cts;
    private PeriodicTimer? _timer;
    private Task? _loopTask;
    private int _started;
    private int _disposed;

    public TelemetryService(
        ICpuSampler cpuSampler,
        IGpuSampler gpuSampler,
        IMemorySampler memorySampler,
        INetworkSampler networkSampler,
        IDiskSampler diskSampler,
        IPowerThermalSampler powerThermalSampler,
        IUptimeSampler uptimeSampler,
        TimeSpan? samplingInterval = null,
        TimeProvider? timeProvider = null)
    {
        _cpuSampler = cpuSampler ?? throw new ArgumentNullException(nameof(cpuSampler));
        _gpuSampler = gpuSampler ?? throw new ArgumentNullException(nameof(gpuSampler));
        _memorySampler = memorySampler ?? throw new ArgumentNullException(nameof(memorySampler));
        _networkSampler = networkSampler ?? throw new ArgumentNullException(nameof(networkSampler));
        _diskSampler = diskSampler ?? throw new ArgumentNullException(nameof(diskSampler));
        _powerThermalSampler = powerThermalSampler ?? throw new ArgumentNullException(nameof(powerThermalSampler));
        _uptimeSampler = uptimeSampler ?? throw new ArgumentNullException(nameof(uptimeSampler));

        TimeSpan interval = samplingInterval ?? TimeSpan.FromSeconds(1);
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(samplingInterval), "Sampling interval must be positive.");
        }

        _samplingInterval = interval;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _latestMetrics = LiveMetrics.CreateInitial();
        _lastNetTimestamp = _timeProvider.GetTimestamp();
    }

    public LiveMetrics LatestMetrics
    {
        get
        {
            lock (_stateLock)
            {
                return _latestMetrics;
            }
        }
    }

    public event Action<LiveMetrics>? MetricsUpdated;

    public void Start()
    {
        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed != 0, this);

            if (_started != 0)
            {
                return;
            }

            _started = 1;
            var cts = new CancellationTokenSource();
            var timer = new PeriodicTimer(_samplingInterval, _timeProvider);
            _cts = cts;
            _timer = timer;
            _lastNetTimestamp = _timeProvider.GetTimestamp();
            CancellationToken token = cts.Token;
            _loopTask = Task.Run(() => RunLoopAsync(timer, token), CancellationToken.None);
        }
    }

    public void NotifySystemWake()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        bool acquired = false;
        try
        {
            _sampleGate.Wait();
            acquired = true;

            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            try
            {
                _cpuSampler.ResetBaseline();
            }
            catch
            {
                // Preserve loop stability even if sampler reset fails.
            }

            try
            {
                _networkSampler.ResetBaseline();
            }
            catch
            {
                // Preserve loop stability even if sampler reset fails.
            }

            _lastNetTimestamp = _timeProvider.GetTimestamp();
        }
        catch (ObjectDisposedException)
        {
            // Disposing concurrently; ignore wake reset.
        }
        finally
        {
            if (acquired)
            {
                try
                {
                    _sampleGate.Release();
                }
                catch (ObjectDisposedException)
                {
                    // Ignore if disposed during release.
                }
            }
        }
    }

    private async Task RunLoopAsync(PeriodicTimer timer, CancellationToken cancellationToken)
    {
        try
        {
            await SampleOnceAsync(cancellationToken).ConfigureAwait(false);

            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                await SampleOnceAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            // Normal shutdown.
        }
        catch (ObjectDisposedException)
        {
            // Normal shutdown if timer/gate disposed during stop.
        }
    }

    private async Task SampleOnceAsync(CancellationToken cancellationToken)
    {
        if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        LiveMetrics snapshot;
        await _sampleGate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            LiveMetrics prev;
            lock (_stateLock)
            {
                prev = _latestMetrics;
            }

            // CPU
            double cpuTotal = prev.CpuTotalPercent;
            double cpuUser = prev.CpuUserPercent;
            double cpuSys = prev.CpuSystemPercent;
            double cpuIdle = prev.CpuIdlePercent;
            int logicalCores = prev.LogicalCores;
            try
            {
                CpuSample cpu = _cpuSampler.Sample();
                cpuTotal = SanitizePercent(cpu.TotalPercent);
                cpuUser = SanitizePercent(cpu.UserPercent);
                cpuSys = SanitizePercent(cpu.SystemPercent);
                cpuIdle = SanitizePercent(cpu.IdlePercent);
                logicalCores = Math.Max(1, cpu.LogicalCores);
            }
            catch
            {
                // Retain previous CPU values.
            }

            // GPU
            double gpuUtil = prev.GpuUtilizationPercent;
            double? gpuSubA = prev.GpuSubMetricA;
            double? gpuSubB = prev.GpuSubMetricB;
            double? gpuMemMB = prev.GpuMemoryUsedMB;
            string? gpuName = prev.GpuName;
            bool gpuAvailable = prev.GpuAvailable;
            try
            {
                GpuSample gpu = _gpuSampler.Sample();
                gpuAvailable = gpu.GpuAvailable;
                gpuUtil = gpuAvailable ? SanitizePercent(gpu.UtilizationPercent) : 0.0;
                gpuSubA = gpu.SubMetricA.HasValue ? SanitizePercent(gpu.SubMetricA.Value) : null;
                gpuSubB = gpu.SubMetricB.HasValue ? SanitizePercent(gpu.SubMetricB.Value) : null;
                gpuMemMB = gpu.MemoryUsedMB.HasValue ? SanitizeNonNegative(gpu.MemoryUsedMB.Value) : null;
                gpuName = gpu.Name;
            }
            catch
            {
                // Retain previous GPU values.
            }

            // Memory
            double memUsedGB = prev.MemoryUsedGB;
            double memTotalGB = prev.MemoryTotalGB;
            double memPercent = prev.MemoryPercent;
            double memAppGB = prev.MemoryAppGB;
            double memWiredGB = prev.MemoryWiredGB;
            double memCompGB = prev.MemoryCompressedGB;
            double swapUsedMB = prev.SwapUsedMB;
            int memPressure = prev.MemoryPressureLevel;
            try
            {
                MemorySample mem = _memorySampler.Sample();
                memUsedGB = SanitizeNonNegative(mem.UsedGB);
                memTotalGB = SanitizeNonNegative(mem.TotalGB);
                memPercent = SanitizePercent(mem.Percent);
                memAppGB = SanitizeNonNegative(mem.AppGB);
                memWiredGB = SanitizeNonNegative(mem.WiredGB);
                memCompGB = SanitizeNonNegative(mem.CompressedGB);
                swapUsedMB = SanitizeNonNegative(mem.SwapUsedMB);
                memPressure = NormalizePressureLevel(mem.PressureLevel);
            }
            catch
            {
                // Retain previous memory values.
            }

            // Network (with monotonic elapsed time)
            long nowTimestamp = _timeProvider.GetTimestamp();
            TimeSpan elapsedMonotonic = _timeProvider.GetElapsedTime(_lastNetTimestamp, nowTimestamp);
            if (elapsedMonotonic < TimeSpan.Zero)
            {
                elapsedMonotonic = TimeSpan.Zero;
            }

            double netInKBps = prev.NetworkInKBps;
            double netOutKBps = prev.NetworkOutKBps;
            double netInTotalGB = prev.NetworkInTotalGB;
            double netOutTotalGB = prev.NetworkOutTotalGB;
            bool netSessionOnly = prev.NetworkTotalsAreSessionOnly;
            try
            {
                NetworkSample net = _networkSampler.Sample(elapsedMonotonic);
                _lastNetTimestamp = nowTimestamp;
                netInKBps = SanitizeNonNegative(net.InKBps);
                netOutKBps = SanitizeNonNegative(net.OutKBps);
                netInTotalGB = SanitizeNonNegative(net.InTotalGB);
                netOutTotalGB = SanitizeNonNegative(net.OutTotalGB);
                netSessionOnly = net.TotalsAreSessionOnly;
            }
            catch
            {
                // Retain previous network values and _lastNetTimestamp so elapsed time accumulates on retry.
            }

            // Disk
            double diskFreeGB = prev.DiskFreeGB;
            double diskUsedGB = prev.DiskUsedGB;
            double diskTotalGB = prev.DiskTotalGB;
            double diskUsedPct = prev.DiskUsedPercent;
            string diskLabel = prev.DiskLabel;
            try
            {
                DiskSample disk = _diskSampler.Sample();
                diskFreeGB = SanitizeNonNegative(disk.FreeGB);
                diskUsedGB = SanitizeNonNegative(disk.UsedGB);
                diskTotalGB = SanitizeNonNegative(disk.TotalGB);
                diskUsedPct = SanitizePercent(disk.UsedPercent);
                diskLabel = string.IsNullOrWhiteSpace(disk.Label) ? "System" : disk.Label;
            }
            catch
            {
                // Retain previous disk values.
            }

            // Thermal & Battery
            ThermalLevel thermalState = prev.ThermalState;
            double? cpuTempC = prev.CpuTemperatureCelsius;
            double? gpuTempC = prev.GpuTemperatureCelsius;
            string? thermalSource = prev.ThermalSource;
            int? batteryPct = prev.BatteryPercent;
            bool batteryCharging = prev.IsBatteryCharging;
            try
            {
                PowerThermalSample pwr = _powerThermalSampler.Sample();
                thermalState = Enum.IsDefined(pwr.ThermalState) ? pwr.ThermalState : ThermalLevel.Nominal;
                cpuTempC = NormalizeTemperature(pwr.CpuTemperatureCelsius);
                gpuTempC = NormalizeTemperature(pwr.GpuTemperatureCelsius);
                thermalSource = pwr.ThermalSource;
                batteryPct = pwr.BatteryPercent.HasValue
                    ? Math.Clamp(pwr.BatteryPercent.Value, 0, 100)
                    : null;
                batteryCharging = pwr.IsBatteryCharging;
            }
            catch
            {
                // Retain previous thermal/battery values.
            }

            // Uptime
            TimeSpan uptime = prev.Uptime;
            try
            {
                TimeSpan sampledUptime = _uptimeSampler.Sample();
                uptime = sampledUptime < TimeSpan.Zero ? TimeSpan.Zero : sampledUptime;
            }
            catch
            {
                // Retain previous uptime.
            }

            _cpuHistory.Push(cpuTotal);
            _gpuHistory.Push(gpuAvailable ? gpuUtil : 0.0);

            snapshot = new LiveMetrics
            {
                CpuTotalPercent = cpuTotal,
                CpuUserPercent = cpuUser,
                CpuSystemPercent = cpuSys,
                CpuIdlePercent = cpuIdle,
                LogicalCores = logicalCores,
                CpuHistory = _cpuHistory.Snapshot(),

                GpuUtilizationPercent = gpuUtil,
                GpuSubMetricA = gpuSubA,
                GpuSubMetricB = gpuSubB,
                GpuMemoryUsedMB = gpuMemMB,
                GpuName = gpuName,
                GpuAvailable = gpuAvailable,
                GpuHistory = _gpuHistory.Snapshot(),

                MemoryUsedGB = memUsedGB,
                MemoryTotalGB = memTotalGB,
                MemoryPercent = memPercent,
                MemoryAppGB = memAppGB,
                MemoryWiredGB = memWiredGB,
                MemoryCompressedGB = memCompGB,
                SwapUsedMB = swapUsedMB,
                MemoryPressureLevel = memPressure,

                NetworkInKBps = netInKBps,
                NetworkOutKBps = netOutKBps,
                NetworkInTotalGB = netInTotalGB,
                NetworkOutTotalGB = netOutTotalGB,
                NetworkTotalsAreSessionOnly = netSessionOnly,

                DiskFreeGB = diskFreeGB,
                DiskUsedGB = diskUsedGB,
                DiskTotalGB = diskTotalGB,
                DiskUsedPercent = diskUsedPct,
                DiskLabel = diskLabel,

                ThermalState = thermalState,
                CpuTemperatureCelsius = cpuTempC,
                GpuTemperatureCelsius = gpuTempC,
                ThermalSource = thermalSource,
                BatteryPercent = batteryPct,
                IsBatteryCharging = batteryCharging,

                Uptime = uptime,
                SampledAtUtc = _timeProvider.GetUtcNow()
            };

            lock (_stateLock)
            {
                _latestMetrics = snapshot;
            }
        }
        finally
        {
            _sampleGate.Release();
        }

        if (Volatile.Read(ref _disposed) != 0 || cancellationToken.IsCancellationRequested)
        {
            return;
        }

        PublishMetrics(snapshot);
    }

    private void PublishMetrics(LiveMetrics snapshot)
    {
        Action<LiveMetrics>? handler = MetricsUpdated;
        if (handler is null)
        {
            return;
        }

        _inLoopCallback.Value = true;
        try
        {
            foreach (Delegate subscriber in handler.GetInvocationList())
            {
                if (Volatile.Read(ref _disposed) != 0)
                {
                    break;
                }

                try
                {
                    ((Action<LiveMetrics>)subscriber).Invoke(snapshot);
                }
                catch
                {
                    // Isolate faulty subscriber so remaining subscribers and the 1 Hz loop survive.
                }
            }
        }
        finally
        {
            _inLoopCallback.Value = false;
        }
    }

    public void Dispose()
    {
        CancellationTokenSource? cts;
        PeriodicTimer? timer;
        Task? loopTask;

        lock (_lifecycleLock)
        {
            if (_disposed != 0)
            {
                return;
            }

            Volatile.Write(ref _disposed, 1);
            cts = _cts;
            timer = _timer;
            loopTask = _loopTask;
            _cts = null;
            _timer = null;
            _loopTask = null;
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        timer?.Dispose();

        if (loopTask is not null && !_inLoopCallback.Value)
        {
            try
            {
                loopTask.GetAwaiter().GetResult();
            }
            catch
            {
                // Loop cancellation / cleanup.
            }
        }

        cts?.Dispose();
        _sampleGate.Dispose();
    }

    public async ValueTask DisposeAsync()
    {
        CancellationTokenSource? cts;
        PeriodicTimer? timer;
        Task? loopTask;

        lock (_lifecycleLock)
        {
            if (_disposed != 0)
            {
                return;
            }

            Volatile.Write(ref _disposed, 1);
            cts = _cts;
            timer = _timer;
            loopTask = _loopTask;
            _cts = null;
            _timer = null;
            _loopTask = null;
        }

        try
        {
            cts?.Cancel();
        }
        catch (ObjectDisposedException)
        {
        }

        timer?.Dispose();

        if (loopTask is not null && !_inLoopCallback.Value)
        {
            try
            {
                await loopTask.ConfigureAwait(false);
            }
            catch
            {
                // Loop cancellation / cleanup.
            }
        }

        cts?.Dispose();
        _sampleGate.Dispose();
    }

    private static double SanitizePercent(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0.0;
        }

        double clamped = Math.Clamp(value, 0.0, 100.0);
        return clamped == 0.0 ? 0.0 : clamped;
    }

    private static double SanitizeNonNegative(double value)
    {
        if (!double.IsFinite(value))
        {
            return 0.0;
        }

        double nonNegative = Math.Max(0.0, value);
        return nonNegative == 0.0 ? 0.0 : nonNegative;
    }

    private static double? NormalizeTemperature(double? value)
    {
        if (!value.HasValue || !double.IsFinite(value.Value))
        {
            return null;
        }

        return value.Value == 0.0 ? 0.0 : value.Value;
    }

    private static int NormalizePressureLevel(int level) =>
        level >= 4 ? 4 : (level >= 2 ? 2 : 1);
}
