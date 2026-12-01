using LiquidActivityMonitor.Core.Models;
using LiquidActivityMonitor.Core.Telemetry;

namespace LiquidActivityMonitor.E2E.Harness;

/// <summary>
/// Controllable raw-DTO telemetry rig wrapping a real <see cref="TelemetryService"/> and
/// an internal deterministic <see cref="TimeProvider"/> (or <see cref="TimeProvider.System"/>).
/// Passes raw DTOs verbatim without computing derived production formulas.
/// </summary>
public sealed class OpaqueTelemetryRig : IAsyncDisposable, IDisposable
{
    private static readonly TimeSpan DefaultWaitTimeout = TimeSpan.FromSeconds(5);

    private readonly object _configLock = new();
    private readonly object _snapshotLock = new();
    private readonly object _lifecycleLock = new();

    private readonly TimeSpan _samplingInterval;
    private readonly bool _useRealClock;
    private readonly TestTimeProvider? _testTimeProvider;
    private readonly TimeProvider _activeTimeProvider;
    private readonly long _initialTimestamp;

    private readonly List<LiveMetrics> _capturedSnapshots = [];
    private readonly List<TimeSpan> _observedNetworkElapsed = [];
    private readonly List<(int TargetCount, TaskCompletionSource<LiveMetrics> Tcs)> _waiters = [];

    private CpuSample _cpuSample = new(0.0, 0.0, 0.0, 100.0, 8);
    private Exception? _cpuFault;

    private GpuSample _gpuSample = new(0.0, null, null, null, "GPU Unavailable", false);
    private Exception? _gpuFault;

    private MemorySample _memorySample = new(0.0, 16.0, 0.0, 0.0, 0.0, 0.0, 0.0, 1);

    private NetworkSample _networkSample = new(0.0, 0.0, 0.0, 0.0, true);
    private Exception? _networkFault;

    private DiskSample _diskSample = new(250.0, 250.0, 500.0, 50.0, "System (C:)");

    private PowerThermalSample _powerThermalSample = new(ThermalLevel.Nominal, null, null, null, null, false);
    private Exception? _thermalFault;

    private TimeSpan _uptimeSample = TimeSpan.Zero;

    private int _cpuBaselineResetCount;
    private int _networkBaselineResetCount;
    private bool _started;
    private bool _disposed;

    public OpaqueTelemetryRig(TimeSpan? samplingInterval = null, bool useRealClock = false)
    {
        _samplingInterval = samplingInterval ?? TimeSpan.FromSeconds(1);
        if (_samplingInterval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(samplingInterval), "Sampling interval must be positive.");
        }

        _useRealClock = useRealClock;
        _testTimeProvider = useRealClock
            ? null
            : new TestTimeProvider(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        _activeTimeProvider = _testTimeProvider ?? TimeProvider.System;
        _initialTimestamp = _activeTimeProvider.GetTimestamp();

        CpuSampler = new RigCpuSampler(this);
        GpuSampler = new RigGpuSampler(this);
        MemorySampler = new RigMemorySampler(this);
        NetworkSampler = new RigNetworkSampler(this);
        DiskSampler = new RigDiskSampler(this);
        PowerThermalSampler = new RigPowerThermalSampler(this);
        UptimeSampler = new RigUptimeSampler(this);

        Service = new TelemetryService(
            CpuSampler,
            GpuSampler,
            MemorySampler,
            NetworkSampler,
            DiskSampler,
            PowerThermalSampler,
            UptimeSampler,
            _samplingInterval,
            _activeTimeProvider);

        Service.MetricsUpdated += OnMetricsUpdated;
    }

    public TelemetryService Service { get; }

    public ICpuSampler CpuSampler { get; }

    public IGpuSampler GpuSampler { get; }

    public IMemorySampler MemorySampler { get; }

    public INetworkSampler NetworkSampler { get; }

    public IDiskSampler DiskSampler { get; }

    public IPowerThermalSampler PowerThermalSampler { get; }

    public IUptimeSampler UptimeSampler { get; }

    public int CpuBaselineResetCount => Volatile.Read(ref _cpuBaselineResetCount);

    public int NetworkBaselineResetCount => Volatile.Read(ref _networkBaselineResetCount);

    public IReadOnlyList<TimeSpan> ObservedNetworkElapsed
    {
        get
        {
            lock (_snapshotLock)
            {
                return _observedNetworkElapsed.ToArray();
            }
        }
    }

    public IReadOnlyList<LiveMetrics> CapturedSnapshots
    {
        get
        {
            lock (_snapshotLock)
            {
                return _capturedSnapshots.ToArray();
            }
        }
    }

    public LiveMetrics? LatestSnapshot
    {
        get
        {
            lock (_snapshotLock)
            {
                return _capturedSnapshots.Count > 0 ? _capturedSnapshots[^1] : null;
            }
        }
    }

    public TimeSpan CurrentMonotonicClock =>
        _activeTimeProvider.GetElapsedTime(_initialTimestamp);

    public OpaqueTelemetryRig WithCpu(
        double totalPct,
        double userPct,
        double sysPct,
        double idlePct,
        int logicalCores = 8)
    {
        lock (_configLock)
        {
            _cpuFault = null;
            _cpuSample = new CpuSample(totalPct, userPct, sysPct, idlePct, logicalCores);
        }

        return this;
    }

    public OpaqueTelemetryRig WithCpuFault(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        lock (_configLock)
        {
            _cpuFault = exception;
        }

        return this;
    }

    public OpaqueTelemetryRig WithGpu(
        double utilPct,
        double? subA,
        double? subB,
        double? vramMB,
        string? name = "NVIDIA RTX 4070",
        bool available = true)
    {
        lock (_configLock)
        {
            _gpuFault = null;
            _gpuSample = new GpuSample(utilPct, subA, subB, vramMB, name, available);
        }

        return this;
    }

    public OpaqueTelemetryRig WithGpuUnavailable(string? fallbackName = "GPU Unavailable")
    {
        lock (_configLock)
        {
            _gpuFault = null;
            _gpuSample = new GpuSample(0.0, null, null, null, fallbackName, false);
        }

        return this;
    }

    public OpaqueTelemetryRig WithGpuFault(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        lock (_configLock)
        {
            _gpuFault = exception;
        }

        return this;
    }

    public OpaqueTelemetryRig WithMemory(
        double usedGB,
        double totalGB,
        double percent,
        double appGB,
        double wiredGB,
        double compressedGB,
        double swapMB,
        int pressureLevel = 1)
    {
        lock (_configLock)
        {
            _memorySample = new MemorySample(
                usedGB,
                totalGB,
                percent,
                appGB,
                wiredGB,
                compressedGB,
                swapMB,
                pressureLevel);
        }

        return this;
    }

    public OpaqueTelemetryRig WithNetwork(
        double inKBps,
        double outKBps,
        double totalInGB,
        double totalOutGB,
        bool sessionOnly = true)
    {
        lock (_configLock)
        {
            _networkFault = null;
            _networkSample = new NetworkSample(inKBps, outKBps, totalInGB, totalOutGB, sessionOnly);
        }

        return this;
    }

    public OpaqueTelemetryRig WithNetworkFault(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        lock (_configLock)
        {
            _networkFault = exception;
        }

        return this;
    }

    public OpaqueTelemetryRig WithDisk(
        double freeGB,
        double usedGB,
        double totalGB,
        double usedPercent,
        string label = "System (C:)")
    {
        lock (_configLock)
        {
            _diskSample = new DiskSample(freeGB, usedGB, totalGB, usedPercent, label);
        }

        return this;
    }

    public OpaqueTelemetryRig WithPowerThermal(
        ThermalLevel thermalState,
        double? cpuTempC = null,
        double? gpuTempC = null,
        string? thermalSource = null,
        int? batteryPct = null,
        bool isCharging = false)
    {
        lock (_configLock)
        {
            _thermalFault = null;
            _powerThermalSample = new PowerThermalSample(
                thermalState,
                cpuTempC,
                gpuTempC,
                thermalSource,
                batteryPct,
                isCharging);
        }

        return this;
    }

    public OpaqueTelemetryRig WithThermalFault(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        lock (_configLock)
        {
            _thermalFault = exception;
        }

        return this;
    }

    public OpaqueTelemetryRig WithUptime(TimeSpan uptime)
    {
        lock (_configLock)
        {
            _uptimeSample = uptime;
        }

        return this;
    }

    public void AdvanceClock(TimeSpan delta)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        if (_testTimeProvider is null)
        {
            throw new InvalidOperationException("AdvanceClock is only supported when useRealClock is false.");
        }

        _testTimeProvider.Advance(delta);
    }

    public void SimulateSleepAndWake(TimeSpan sleepDuration)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        if (_testTimeProvider is null)
        {
            throw new InvalidOperationException("SimulateSleepAndWake is only supported when useRealClock is false.");
        }

        _testTimeProvider.SimulateSleep(sleepDuration);
        Service.NotifySystemWake();
    }

    public void Start()
    {
        bool shouldAwaitTick0 = false;
        TaskCompletionSource<LiveMetrics>? tick0Waiter = null;

        lock (_lifecycleLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_started)
            {
                _started = true;
                shouldAwaitTick0 = !_useRealClock;
            }
        }

        if (shouldAwaitTick0)
        {
            lock (_snapshotLock)
            {
                if (_capturedSnapshots.Count == 0)
                {
                    tick0Waiter = new TaskCompletionSource<LiveMetrics>(TaskCreationOptions.RunContinuationsAsynchronously);
                    _waiters.Add((1, tick0Waiter));
                }
            }
        }

        try
        {
            Service.Start();
        }
        catch
        {
            if (tick0Waiter is not null)
            {
                lock (_snapshotLock)
                {
                    _waiters.RemoveAll(w => ReferenceEquals(w.Tcs, tick0Waiter));
                }

                tick0Waiter.TrySetCanceled();
            }

            throw;
        }

        if (tick0Waiter is not null)
        {
            AwaitWithTimeoutAsync(tick0Waiter, DefaultWaitTimeout, CancellationToken.None)
                .GetAwaiter()
                .GetResult();
        }
    }

    public async Task<LiveMetrics> StepTickAsync(TimeSpan? timeout = null, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        if (_testTimeProvider is null)
        {
            throw new InvalidOperationException("StepTickAsync is only supported when useRealClock is false.");
        }

        TimeSpan effectiveTimeout = timeout ?? DefaultWaitTimeout;
        TaskCompletionSource<LiveMetrics> waiter;
        lock (_snapshotLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int targetCount = _capturedSnapshots.Count + 1;
            waiter = new TaskCompletionSource<LiveMetrics>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((targetCount, waiter));
        }

        AdvanceClock(_samplingInterval);
        return await AwaitWithTimeoutAsync(waiter, effectiveTimeout, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LiveMetrics>> StepTicksAsync(
        int count,
        TimeSpan? timeout = null,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        var snapshots = new List<LiveMetrics>(count);
        for (int i = 0; i < count; i++)
        {
            snapshots.Add(await StepTickAsync(timeout, ct).ConfigureAwait(false));
        }

        return snapshots.AsReadOnly();
    }

    public async Task<LiveMetrics> WaitForNextSnapshotAsync(TimeSpan timeout, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        TaskCompletionSource<LiveMetrics> waiter;
        lock (_snapshotLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            int targetCount = _capturedSnapshots.Count + 1;
            waiter = new TaskCompletionSource<LiveMetrics>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((targetCount, waiter));
        }

        return await AwaitWithTimeoutAsync(waiter, timeout, ct).ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<LiveMetrics>> CaptureSnapshotsAsync(
        int count,
        TimeSpan timeout,
        CancellationToken ct = default)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed), this);

        int startCount;
        int targetCount;
        TaskCompletionSource<LiveMetrics> waiter;

        lock (_snapshotLock)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            startCount = _capturedSnapshots.Count;
            targetCount = startCount + count;
            waiter = new TaskCompletionSource<LiveMetrics>(TaskCreationOptions.RunContinuationsAsynchronously);
            _waiters.Add((targetCount, waiter));
        }

        await AwaitWithTimeoutAsync(waiter, timeout, ct).ConfigureAwait(false);

        lock (_snapshotLock)
        {
            return _capturedSnapshots.GetRange(startCount, count).AsReadOnly();
        }
    }

    public void Dispose()
    {
        List<(int TargetCount, TaskCompletionSource<LiveMetrics> Tcs)> pendingWaiters;
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Service.MetricsUpdated -= OnMetricsUpdated;
        Service.Dispose();

        lock (_snapshotLock)
        {
            pendingWaiters = new List<(int, TaskCompletionSource<LiveMetrics>)>(_waiters);
            _waiters.Clear();
        }

        foreach ((_, TaskCompletionSource<LiveMetrics> tcs) in pendingWaiters)
        {
            tcs.TrySetException(new ObjectDisposedException(nameof(OpaqueTelemetryRig)));
        }
    }

    public async ValueTask DisposeAsync()
    {
        List<(int TargetCount, TaskCompletionSource<LiveMetrics> Tcs)> pendingWaiters;
        lock (_lifecycleLock)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
        }

        Service.MetricsUpdated -= OnMetricsUpdated;
        await Service.DisposeAsync().ConfigureAwait(false);

        lock (_snapshotLock)
        {
            pendingWaiters = new List<(int, TaskCompletionSource<LiveMetrics>)>(_waiters);
            _waiters.Clear();
        }

        foreach ((_, TaskCompletionSource<LiveMetrics> tcs) in pendingWaiters)
        {
            tcs.TrySetException(new ObjectDisposedException(nameof(OpaqueTelemetryRig)));
        }
    }

    private async Task<LiveMetrics> AwaitWithTimeoutAsync(
        TaskCompletionSource<LiveMetrics> waiter,
        TimeSpan timeout,
        CancellationToken ct)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be positive.");
        }

        try
        {
            using var timeoutCts = new CancellationTokenSource(timeout);
            using var linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct, timeoutCts.Token);
            try
            {
                return await waiter.Task.WaitAsync(linkedCts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !ct.IsCancellationRequested)
            {
                throw new TimeoutException($"Timed out after {timeout.TotalMilliseconds:F0}ms waiting for telemetry snapshot.");
            }
        }
        finally
        {
            lock (_snapshotLock)
            {
                _waiters.RemoveAll(w => ReferenceEquals(w.Tcs, waiter));
            }
        }
    }

    private void OnMetricsUpdated(LiveMetrics metrics)
    {
        List<TaskCompletionSource<LiveMetrics>> satisfied = [];

        lock (_snapshotLock)
        {
            _capturedSnapshots.Add(metrics);
            int currentCount = _capturedSnapshots.Count;

            for (int i = _waiters.Count - 1; i >= 0; i--)
            {
                if (currentCount >= _waiters[i].TargetCount)
                {
                    satisfied.Add(_waiters[i].Tcs);
                    _waiters.RemoveAt(i);
                }
            }
        }

        foreach (TaskCompletionSource<LiveMetrics> tcs in satisfied)
        {
            tcs.TrySetResult(metrics);
        }
    }

    private sealed class RigCpuSampler(OpaqueTelemetryRig owner) : ICpuSampler
    {
        public CpuSample Sample()
        {
            lock (owner._configLock)
            {
                if (owner._cpuFault is not null)
                {
                    throw owner._cpuFault;
                }

                return owner._cpuSample;
            }
        }

        public void ResetBaseline() => Interlocked.Increment(ref owner._cpuBaselineResetCount);
    }

    private sealed class RigGpuSampler(OpaqueTelemetryRig owner) : IGpuSampler
    {
        public GpuSample Sample()
        {
            lock (owner._configLock)
            {
                if (owner._gpuFault is not null)
                {
                    throw owner._gpuFault;
                }

                return owner._gpuSample;
            }
        }
    }

    private sealed class RigMemorySampler(OpaqueTelemetryRig owner) : IMemorySampler
    {
        public MemorySample Sample()
        {
            lock (owner._configLock)
            {
                return owner._memorySample;
            }
        }
    }

    private sealed class RigNetworkSampler(OpaqueTelemetryRig owner) : INetworkSampler
    {
        public NetworkSample Sample(TimeSpan elapsedMonotonic)
        {
            lock (owner._snapshotLock)
            {
                owner._observedNetworkElapsed.Add(elapsedMonotonic);
            }

            lock (owner._configLock)
            {
                if (owner._networkFault is not null)
                {
                    throw owner._networkFault;
                }

                return owner._networkSample;
            }
        }

        public void ResetBaseline() => Interlocked.Increment(ref owner._networkBaselineResetCount);
    }

    private sealed class RigDiskSampler(OpaqueTelemetryRig owner) : IDiskSampler
    {
        public DiskSample Sample()
        {
            lock (owner._configLock)
            {
                return owner._diskSample;
            }
        }
    }

    private sealed class RigPowerThermalSampler(OpaqueTelemetryRig owner) : IPowerThermalSampler
    {
        public PowerThermalSample Sample()
        {
            lock (owner._configLock)
            {
                if (owner._thermalFault is not null)
                {
                    throw owner._thermalFault;
                }

                return owner._powerThermalSample;
            }
        }
    }

    private sealed class RigUptimeSampler(OpaqueTelemetryRig owner) : IUptimeSampler
    {
        public TimeSpan Sample()
        {
            lock (owner._configLock)
            {
                return owner._uptimeSample;
            }
        }
    }

    /// <summary>
    /// Deterministic <see cref="TimeProvider"/> driving <see cref="PeriodicTimer"/> without wall-clock sleeps.
    /// </summary>
    private sealed class TestTimeProvider : TimeProvider
    {
        private readonly object _lock = new();
        private readonly List<TestTimer> _timers = [];
        private long _utcTicks;

        public TestTimeProvider(DateTimeOffset startUtc)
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
            var timer = new TestTimer(this, callback, state);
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
                TestTimer? dueTimer = null;
                long dueTick = long.MaxValue;

                lock (_lock)
                {
                    foreach (TestTimer timer in _timers)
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
                foreach (TestTimer timer in _timers)
                {
                    if (!timer.Disposed &&
                        timer.NextFireTicks < long.MaxValue &&
                        timer.PeriodTicks > 0 &&
                        timer.PeriodTicks < long.MaxValue)
                    {
                        timer.ResetNextFireFrom(_utcTicks);
                    }
                }
            }
        }

        private void RemoveTimer(TestTimer timer)
        {
            lock (_lock)
            {
                _timers.Remove(timer);
            }
        }

        private sealed class TestTimer(TestTimeProvider owner, TimerCallback callback, object? state) : ITimer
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

                    PeriodTicks = period == Timeout.InfiniteTimeSpan
                        ? Timeout.Infinite
                        : Math.Max(0, period.Ticks);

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
