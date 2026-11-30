using LiquidActivityMonitor.Core.Models;

namespace LiquidActivityMonitor.Core.Telemetry;

public sealed record CpuSample(
    double TotalPercent,
    double UserPercent,
    double SystemPercent,
    double IdlePercent,
    int LogicalCores);

public sealed record GpuSample(
    double UtilizationPercent,
    double? SubMetricA,
    double? SubMetricB,
    double? MemoryUsedMB,
    string? Name,
    bool GpuAvailable);

public sealed record MemorySample(
    double UsedGB,
    double TotalGB,
    double Percent,
    double AppGB,
    double WiredGB,
    double CompressedGB,
    double SwapUsedMB,
    int PressureLevel);

public sealed record NetworkSample(
    double InKBps,
    double OutKBps,
    double InTotalGB,
    double OutTotalGB,
    bool TotalsAreSessionOnly);

public sealed record DiskSample(
    double FreeGB,
    double UsedGB,
    double TotalGB,
    double UsedPercent,
    string Label);

public sealed record PowerThermalSample(
    ThermalLevel ThermalState,
    double? CpuTemperatureCelsius,
    double? GpuTemperatureCelsius,
    string? ThermalSource,
    int? BatteryPercent,
    bool IsBatteryCharging);

public interface ICpuSampler
{
    CpuSample Sample();
    void ResetBaseline();
}

public interface IGpuSampler
{
    GpuSample Sample();
}

public interface IMemorySampler
{
    MemorySample Sample();
}

public interface INetworkSampler
{
    NetworkSample Sample(TimeSpan elapsedMonotonic);
    void ResetBaseline();
}

public interface IDiskSampler
{
    DiskSample Sample();
}

public interface IPowerThermalSampler
{
    PowerThermalSample Sample();
}

public interface IUptimeSampler
{
    TimeSpan Sample();
}
