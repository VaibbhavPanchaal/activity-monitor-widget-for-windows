using LibreHardwareMonitor.Hardware;
using LiquidActivityMonitor.Core.Telemetry;

namespace LiquidActivityMonitor.App.Telemetry;

internal readonly record struct EnhancedSensorSnapshot(
    double? CpuTemperatureCelsius,
    GpuSample? GpuSample,
    double? GpuTemperatureCelsius);

/// <summary>
/// Safe LibreHardwareMonitorLib (0.9.6) host wrapper for multi-vendor GPU and CPU/GPU temperature readings.
/// Never throws or requests elevation when PawnIO / hardware sensors are unavailable.
/// </summary>
internal sealed class EnhancedSensorHost : IDisposable
{
    private readonly object _gate = new();
    private Computer? _computer;
    private bool _opened;
    private bool _faulted;
    private bool _disposed;

    public EnhancedSensorSnapshot Sample()
    {
        lock (_gate)
        {
            if (!EnsureOpenedLocked())
            {
                return default;
            }

            try
            {
                double? cpuTempC = null;
                GpuSample? bestGpu = null;
                double? bestGpuTempC = null;

                foreach (IHardware hardware in _computer!.Hardware)
                {
                    UpdateHardwareTree(hardware);

                    if (hardware.HardwareType == HardwareType.Cpu)
                    {
                        cpuTempC ??= ExtractCpuTemperature(hardware);
                    }
                    else if (IsGpuHardware(hardware.HardwareType))
                    {
                        (GpuSample gpu, double? gpuTempC) = ExtractGpuMetrics(hardware);
                        if (bestGpu is null ||
                            (!bestGpu.GpuAvailable && gpu.GpuAvailable) ||
                            (gpu.GpuAvailable && gpu.UtilizationPercent > bestGpu.UtilizationPercent))
                        {
                            bestGpu = gpu;
                            bestGpuTempC = gpuTempC ?? bestGpuTempC;
                        }
                        else if (!bestGpuTempC.HasValue && gpuTempC.HasValue)
                        {
                            bestGpuTempC = gpuTempC;
                        }
                    }
                }

                return new EnhancedSensorSnapshot(cpuTempC, bestGpu, bestGpuTempC);
            }
            catch
            {
                return default;
            }
        }
    }

    private bool EnsureOpenedLocked()
    {
        if (_disposed || _faulted)
        {
            return false;
        }

        if (_opened)
        {
            return _computer is not null;
        }

        if (!OperatingSystem.IsWindows())
        {
            _faulted = true;
            return false;
        }

        try
        {
            var computer = new Computer
            {
                IsCpuEnabled = true,
                IsGpuEnabled = true
            };
            computer.Open();
            _computer = computer;
            _opened = true;
            return true;
        }
        catch
        {
            _faulted = true;
            _computer = null;
            return false;
        }
    }

    private static void UpdateHardwareTree(IHardware hardware)
    {
        try
        {
            hardware.Update();
        }
        catch
        {
            // Ignore transient per-hardware update errors on unprivileged hosts.
        }

        foreach (IHardware sub in hardware.SubHardware)
        {
            UpdateHardwareTree(sub);
        }
    }

    private static bool IsGpuHardware(HardwareType type) =>
        type is HardwareType.GpuNvidia or HardwareType.GpuAmd or HardwareType.GpuIntel;

    private static IEnumerable<ISensor> EnumerateSensors(IHardware hardware)
    {
        foreach (ISensor sensor in hardware.Sensors)
        {
            yield return sensor;
        }

        foreach (IHardware sub in hardware.SubHardware)
        {
            foreach (ISensor sensor in EnumerateSensors(sub))
            {
                yield return sensor;
            }
        }
    }

    private static double? ExtractCpuTemperature(IHardware cpu)
    {
        List<ISensor> temps = EnumerateSensors(cpu)
            .Where(static s => s.SensorType == SensorType.Temperature && IsValidCelsius(s.Value))
            .ToList();

        if (temps.Count == 0)
        {
            return null;
        }

        ISensor? preferred =
            temps.FirstOrDefault(static s => s.Name.Contains("CPU Package", StringComparison.OrdinalIgnoreCase)) ??
            temps.FirstOrDefault(static s => s.Name.Contains("Tctl/Tdie", StringComparison.OrdinalIgnoreCase)) ??
            temps.FirstOrDefault(static s => s.Name.Contains("Core Average", StringComparison.OrdinalIgnoreCase)) ??
            temps.FirstOrDefault(static s => s.Name.Contains("Core Max", StringComparison.OrdinalIgnoreCase)) ??
            temps[0];

        return preferred.Value;
    }

    private static (GpuSample Gpu, double? GpuTempC) ExtractGpuMetrics(IHardware gpu)
    {
        List<ISensor> sensors = EnumerateSensors(gpu).ToList();

        List<ISensor> loads = sensors
            .Where(static s => s.SensorType == SensorType.Load && s.Value.HasValue && float.IsFinite(s.Value.Value))
            .ToList();

        ISensor? coreLoad =
            loads.FirstOrDefault(static s => s.Name.Equals("GPU Core", StringComparison.OrdinalIgnoreCase)) ??
            loads.FirstOrDefault(static s => s.Name.Equals("D3D 3D", StringComparison.OrdinalIgnoreCase)) ??
            loads.FirstOrDefault(static s => s.Name.Contains("Core", StringComparison.OrdinalIgnoreCase)) ??
            loads.FirstOrDefault(static s => s.Name.Contains("3D", StringComparison.OrdinalIgnoreCase));

        ISensor? memLoad =
            loads.FirstOrDefault(static s => s.Name.Contains("Memory Controller", StringComparison.OrdinalIgnoreCase)) ??
            loads.FirstOrDefault(static s => s.Name.Equals("GPU Memory", StringComparison.OrdinalIgnoreCase));

        double? vramUsedMb = null;
        ISensor? smallVram = sensors.FirstOrDefault(static s =>
            s.SensorType == SensorType.SmallData &&
            s.Name.Contains("Memory Used", StringComparison.OrdinalIgnoreCase) &&
            s.Value.HasValue &&
            float.IsFinite(s.Value.Value));

        if (smallVram?.Value is float smallMb)
        {
            vramUsedMb = Math.Max(0.0, smallMb);
        }
        else
        {
            ISensor? dataVram = sensors.FirstOrDefault(static s =>
                s.SensorType == SensorType.Data &&
                s.Name.Contains("Memory Used", StringComparison.OrdinalIgnoreCase) &&
                s.Value.HasValue &&
                float.IsFinite(s.Value.Value));

            if (dataVram?.Value is float dataGb)
            {
                vramUsedMb = Math.Max(0.0, dataGb * 1024.0);
            }
        }

        List<ISensor> temps = sensors
            .Where(static s => s.SensorType == SensorType.Temperature && IsValidCelsius(s.Value))
            .ToList();

        ISensor? gpuTempSensor =
            temps.FirstOrDefault(static s => s.Name.Contains("GPU Core", StringComparison.OrdinalIgnoreCase)) ??
            temps.FirstOrDefault(static s => s.Name.Contains("Hot Spot", StringComparison.OrdinalIgnoreCase)) ??
            temps.FirstOrDefault();

        double? gpuTempC = gpuTempSensor?.Value;

        if (coreLoad?.Value is float coreVal)
        {
            double util = Math.Clamp((double)coreVal, 0.0, 100.0);
            double? subB = memLoad?.Value is float memVal
                ? Math.Clamp((double)memVal, 0.0, 100.0)
                : null;
            string name = string.IsNullOrWhiteSpace(gpu.Name) ? "GPU" : gpu.Name.Trim();

            return (new GpuSample(util, util, subB, vramUsedMb, name, true), gpuTempC);
        }

        string fallbackName = string.IsNullOrWhiteSpace(gpu.Name) ? "GPU Unavailable" : gpu.Name.Trim();
        return (new GpuSample(0.0, null, null, vramUsedMb, fallbackName, false), gpuTempC);
    }

    private static bool IsValidCelsius(float? value) =>
        value.HasValue && float.IsFinite(value.Value) && value.Value > 0.0f && value.Value < 150.0f;

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_computer is not null)
            {
                try
                {
                    _computer.Close();
                }
                catch
                {
                    // Ignore teardown errors.
                }

                _computer = null;
            }

            _opened = false;
        }
    }
}
