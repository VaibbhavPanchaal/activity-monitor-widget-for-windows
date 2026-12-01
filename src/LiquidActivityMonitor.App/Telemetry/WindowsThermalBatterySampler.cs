using System.Globalization;
using System.Management;
using System.Runtime.InteropServices;
using LiquidActivityMonitor.Core.Formatting;
using LiquidActivityMonitor.Core.Models;
using LiquidActivityMonitor.Core.Telemetry;

namespace LiquidActivityMonitor.App.Telemetry;

/// <summary>
/// Samples Windows battery presence/charge via GetSystemPowerStatus and CPU/GPU temperatures
/// via LibreHardwareMonitorLib, NVML, and WMI MSAcpi_ThermalZoneTemperature fallbacks.
/// </summary>
public sealed class WindowsThermalBatterySampler : IPowerThermalSampler, IDisposable
{
    private readonly EnhancedSensorHost _sensorHost;
    private readonly NvmlNative _nvml;
    private readonly bool _ownsResources;

    private volatile bool _acpiThermalUnsupported;
    private bool _disposed;

    public WindowsThermalBatterySampler()
        : this(new EnhancedSensorHost(), new NvmlNative(), ownsResources: true)
    {
    }

    internal WindowsThermalBatterySampler(
        EnhancedSensorHost? sensorHost,
        NvmlNative? nvml,
        bool ownsResources = false)
    {
        _sensorHost = sensorHost ?? new EnhancedSensorHost();
        _nvml = nvml ?? new NvmlNative();
        _ownsResources = ownsResources;
    }

    public PowerThermalSample Sample()
    {
        (int? batteryPercent, bool isCharging) = QueryBatteryStatus();

        double? cpuTempC = null;
        double? gpuTempC = null;
        var sourceParts = new List<string>(2);

        EnhancedSensorSnapshot sensorSnap = _sensorHost.Sample();
        if (sensorSnap.CpuTemperatureCelsius.HasValue)
        {
            cpuTempC = sensorSnap.CpuTemperatureCelsius.Value;
        }

        if (sensorSnap.GpuTemperatureCelsius.HasValue)
        {
            gpuTempC = sensorSnap.GpuTemperatureCelsius.Value;
        }

        if (cpuTempC.HasValue || gpuTempC.HasValue)
        {
            sourceParts.Add("LibreHardwareMonitor");
        }

        if (!gpuTempC.HasValue &&
            _nvml.TryQueryPrimaryGpu(out NvmlGpuSnapshot nvmlSnap) &&
            nvmlSnap.TemperatureCelsius.HasValue)
        {
            gpuTempC = nvmlSnap.TemperatureCelsius.Value;
            sourceParts.Add("NVML");
        }

        if (!cpuTempC.HasValue && !_acpiThermalUnsupported)
        {
            double? acpiTempC = TryQueryAcpiThermalZoneCelsius();
            if (acpiTempC.HasValue)
            {
                cpuTempC = acpiTempC.Value;
                sourceParts.Add("ACPI Thermal Zone");
            }
        }

        string? thermalSource = sourceParts.Count > 0 ? string.Join(" + ", sourceParts) : null;
        ThermalLevel thermalState = MetricFormatter.ClassifyThermalLevel(cpuTempC, gpuTempC);

        return new PowerThermalSample(
            ThermalState: thermalState,
            CpuTemperatureCelsius: cpuTempC,
            GpuTemperatureCelsius: gpuTempC,
            ThermalSource: thermalSource,
            BatteryPercent: batteryPercent,
            IsBatteryCharging: isCharging);
    }

    private static (int? BatteryPercent, bool IsCharging) QueryBatteryStatus()
    {
        if (!OperatingSystem.IsWindows())
        {
            return (null, false);
        }

        try
        {
            bool ok = GetSystemPowerStatus(out SystemPowerStatus status);
            return ComputeBatteryStatus(ok, status.ACLineStatus, status.BatteryFlag, status.BatteryLifePercent);
        }
        catch
        {
            return (null, false);
        }
    }

    internal static (int? BatteryPercent, bool IsCharging) ComputeBatteryStatus(
        bool ok,
        byte acLineStatus,
        byte batteryFlag,
        byte batteryLifePercent)
    {
        _ = acLineStatus;

        // BatteryFlag 128 = No system battery; 255 = Unknown status; BatteryLifePercent 255 = Unknown percentage.
        if (!ok || (batteryFlag & 128) != 0 || batteryFlag == 255 || batteryLifePercent == 255)
        {
            return (null, false);
        }

        int clampedPercent = Math.Clamp((int)batteryLifePercent, 0, 100);
        bool isCharging = (batteryFlag & 8) != 0;
        return (clampedPercent, isCharging);
    }

    internal static double? ConvertAcpiTenthsKelvinToCelsius(double kelvinTenths)
    {
        if (!double.IsFinite(kelvinTenths))
        {
            return null;
        }

        double celsius = (kelvinTenths - 2732.0) / 10.0;
        if (!double.IsFinite(celsius) || celsius <= -20.0 || celsius >= 150.0)
        {
            return null;
        }

        return celsius;
    }

    private double? TryQueryAcpiThermalZoneCelsius()
    {
        if (!OperatingSystem.IsWindows() || _acpiThermalUnsupported)
        {
            return null;
        }

        try
        {
            using var searcher = new ManagementObjectSearcher(
                @"root\WMI",
                "SELECT CurrentTemperature FROM MSAcpi_ThermalZoneTemperature");
            using ManagementObjectCollection results = searcher.Get();

            double? maxCelsius = null;
            foreach (ManagementBaseObject item in results)
            {
                using (item)
                {
                    object? rawValue = item["CurrentTemperature"];
                    if (rawValue is null)
                    {
                        continue;
                    }

                    double kelvinTenths = Convert.ToDouble(rawValue, CultureInfo.InvariantCulture);
                    double? celsius = ConvertAcpiTenthsKelvinToCelsius(kelvinTenths);
                    if (celsius.HasValue && (!maxCelsius.HasValue || celsius.Value > maxCelsius.Value))
                    {
                        maxCelsius = celsius.Value;
                    }
                }
            }

            if (!maxCelsius.HasValue)
            {
                _acpiThermalUnsupported = true;
            }

            return maxCelsius;
        }
        catch
        {
            _acpiThermalUnsupported = true;
            return null;
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        if (_ownsResources)
        {
            _sensorHost.Dispose();
            _nvml.Dispose();
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemPowerStatus(out SystemPowerStatus lpSystemPowerStatus);

    [StructLayout(LayoutKind.Sequential)]
    internal struct SystemPowerStatus
    {
        public byte ACLineStatus;
        public byte BatteryFlag;
        public byte BatteryLifePercent;
        public byte SystemStatusFlag;
        public uint BatteryLifeTime;
        public uint BatteryFullLifeTime;
    }
}
