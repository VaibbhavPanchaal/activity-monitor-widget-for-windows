namespace LiquidActivityMonitor.Core.Models;

/// <summary>
/// Thermal classification levels matching macOS ProcessInfo.ThermalState.
/// </summary>
public enum ThermalLevel
{
    Nominal = 0,
    Fair = 1,
    Serious = 2,
    Critical = 3
}

/// <summary>
/// Immutable telemetry snapshot published on every sampling tick.
/// </summary>
public sealed record LiveMetrics
{
    public const int HistoryCapacity = 32;

    private static readonly IReadOnlyList<double> EmptyHistory =
        Array.AsReadOnly(new double[HistoryCapacity]);

    // CPU
    public double CpuTotalPercent { get; init; }
    public double CpuUserPercent { get; init; }
    public double CpuSystemPercent { get; init; }
    public double CpuIdlePercent { get; init; } = 100.0;
    public int LogicalCores { get; init; } = Math.Max(1, Environment.ProcessorCount);
    public IReadOnlyList<double> CpuHistory { get; init; } = EmptyHistory;

    // GPU
    public double GpuUtilizationPercent { get; init; }
    public double? GpuSubMetricA { get; init; }
    public double? GpuSubMetricB { get; init; }
    public double? GpuMemoryUsedMB { get; init; }
    public string? GpuName { get; init; }
    public bool GpuAvailable { get; init; }
    public IReadOnlyList<double> GpuHistory { get; init; } = EmptyHistory;

    // Memory
    public double MemoryUsedGB { get; init; }
    public double MemoryTotalGB { get; init; }
    public double MemoryPercent { get; init; }
    public double MemoryAppGB { get; init; }
    public double MemoryWiredGB { get; init; }
    public double MemoryCompressedGB { get; init; }
    public double SwapUsedMB { get; init; }
    public int MemoryPressureLevel { get; init; } = 1;

    // Network
    public double NetworkInKBps { get; init; }
    public double NetworkOutKBps { get; init; }
    public double NetworkInTotalGB { get; init; }
    public double NetworkOutTotalGB { get; init; }
    public bool NetworkTotalsAreSessionOnly { get; init; }

    // Disk
    public double DiskFreeGB { get; init; }
    public double DiskUsedGB { get; init; }
    public double DiskTotalGB { get; init; }
    public double DiskUsedPercent { get; init; }
    public string DiskLabel { get; init; } = "System";

    // Thermal & Battery
    public ThermalLevel ThermalState { get; init; } = ThermalLevel.Nominal;
    public double? CpuTemperatureCelsius { get; init; }
    public double? GpuTemperatureCelsius { get; init; }
    public string? ThermalSource { get; init; }
    public int? BatteryPercent { get; init; }
    public bool IsBatteryCharging { get; init; }

    // Uptime & Timestamp
    public TimeSpan Uptime { get; init; } = TimeSpan.Zero;
    public DateTimeOffset SampledAtUtc { get; init; } = DateTimeOffset.MinValue;

    public bool HasSample => SampledAtUtc != DateTimeOffset.MinValue;

    public static LiveMetrics CreateInitial(int? logicalCores = null) => new()
    {
        LogicalCores = Math.Max(1, logicalCores ?? Environment.ProcessorCount),
        CpuIdlePercent = 100.0,
        MemoryPressureLevel = 1,
        DiskLabel = "System",
        CpuHistory = EmptyHistory,
        GpuHistory = EmptyHistory,
        SampledAtUtc = DateTimeOffset.MinValue
    };
}
