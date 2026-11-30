using System.Globalization;
using LiquidActivityMonitor.Core.Models;

namespace LiquidActivityMonitor.Core.Formatting;

/// <summary>
/// Culture-invariant metric formatting matching macOS HostApp.swift parity.
/// </summary>
public static class MetricFormatter
{
    public const string UnsampledTrayTitle = " --% \u00B7 --.-G";
    public const string UnsampledTrayTooltip = "Activity Widget \u2014 --% \u00B7 --.-G";

    public static string FormatTrayTitle(LiveMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);

        if (!metrics.HasSample)
        {
            return UnsampledTrayTitle;
        }

        double cpu = SanitizePercent(metrics.CpuTotalPercent);
        double mem = SanitizeNonNegative(metrics.MemoryUsedGB);
        return string.Create(CultureInfo.InvariantCulture, $" {cpu,2:F0}% \u00B7 {mem,4:F1}G");
    }

    public static string FormatTrayTooltip(LiveMetrics metrics)
    {
        ArgumentNullException.ThrowIfNull(metrics);

        if (!metrics.HasSample)
        {
            return UnsampledTrayTooltip;
        }

        double cpu = SanitizePercent(metrics.CpuTotalPercent);
        double mem = SanitizeNonNegative(metrics.MemoryUsedGB);
        return string.Create(CultureInfo.InvariantCulture, $"Activity Widget \u2014 {cpu:F0}% \u00B7 {mem:F1}G");
    }

    public static string FormatNetworkRate(double kbps)
    {
        double value = SanitizeNonNegative(kbps);
        if (value >= 1024.0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{value / 1024.0:F1} MB/s");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{value:F0} KB/s");
    }

    public static string FormatNetworkTotals(double inGB, double outGB, bool sessionOnly = false)
    {
        double safeIn = SanitizeNonNegative(inGB);
        double safeOut = SanitizeNonNegative(outGB);
        string prefix = sessionOnly ? "Session" : "Total";
        return string.Create(CultureInfo.InvariantCulture, $"{prefix} {safeIn:F1}G in \u00B7 {safeOut:F1}G out");
    }

    public static string FormatDiskMedium(double freeGB)
    {
        double safeFree = SanitizeNonNegative(freeGB);
        return string.Create(CultureInfo.InvariantCulture, $"Disk: {safeFree:F0} GB free");
    }

    public static string FormatDiskLargeFree(double freeGB)
    {
        double safeFree = SanitizeNonNegative(freeGB);
        return string.Create(CultureInfo.InvariantCulture, $"{safeFree:F0} GB Free");
    }

    public static string FormatDiskLargeUsage(double usedGB, double totalGB)
    {
        double safeUsed = SanitizeNonNegative(usedGB);
        double safeTotal = SanitizeNonNegative(totalGB);
        return string.Create(CultureInfo.InvariantCulture, $"{safeUsed:F0} / {safeTotal:F0} GB used");
    }

    public static string FormatUptime(TimeSpan uptime, bool hasSample = true)
    {
        if (!hasSample)
        {
            return "--";
        }

        long totalSeconds = (long)Math.Max(0.0, Math.Truncate(uptime.TotalSeconds));
        long days = totalSeconds / 86400;
        long hrs = (totalSeconds % 86400) / 3600;
        long mins = (totalSeconds % 3600) / 60;

        if (days > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{days}d {hrs}h {mins}m");
        }

        if (hrs > 0)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{hrs}h {mins}m");
        }

        return string.Create(CultureInfo.InvariantCulture, $"{mins}m");
    }

    public static string FormatUptimeHeader(TimeSpan uptime, bool hasSample = true)
    {
        return $"Up {FormatUptime(uptime, hasSample)}";
    }

    public static string FormatHeaderTitle(int cores)
    {
        int safeCores = Math.Max(1, cores);
        return string.Create(CultureInfo.InvariantCulture, $"Activity Monitor \u00B7 {safeCores}C");
    }

    public static string FormatCpuSmall(double cpuTotal)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{SanitizePercent(cpuTotal):F0}%");
    }

    public static string FormatCpuPercent(double cpuTotal)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{SanitizePercent(cpuTotal):F1}%");
    }

    public static string FormatCpuDetailMedium(double user, double sys)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Usr {SanitizePercent(user):F0}% \u00B7 Sys {SanitizePercent(sys):F0}%");
    }

    public static string FormatCpuDetailLarge(double user, double sys, double idle)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"Usr {SanitizePercent(user):F0}% \u00B7 Sys {SanitizePercent(sys):F0}% \u00B7 Idle {SanitizePercent(idle):F0}%");
    }

    public static string FormatGpuPercent(double? gpuUtil, bool available = true)
    {
        if (available && gpuUtil.HasValue)
        {
            return string.Create(CultureInfo.InvariantCulture, $"{SanitizePercent(gpuUtil.Value):F0}%");
        }

        return "0%";
    }

    public static string FormatGpuDetail(LiveMetrics metrics, string labelA = "3D", string labelB = "Mem")
    {
        ArgumentNullException.ThrowIfNull(metrics);

        if (metrics.GpuAvailable &&
            (metrics.GpuSubMetricA.HasValue || metrics.GpuSubMetricB.HasValue || metrics.GpuMemoryUsedMB.HasValue))
        {
            var parts = new List<string>(3);
            if (metrics.GpuSubMetricA.HasValue)
            {
                parts.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{labelA} {SanitizePercent(metrics.GpuSubMetricA.Value):F0}%"));
            }

            if (metrics.GpuSubMetricB.HasValue)
            {
                parts.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{labelB} {SanitizePercent(metrics.GpuSubMetricB.Value):F0}%"));
            }

            if (metrics.GpuMemoryUsedMB.HasValue)
            {
                parts.Add(string.Create(
                    CultureInfo.InvariantCulture,
                    $"{SanitizeNonNegative(metrics.GpuMemoryUsedMB.Value):F0}M"));
            }

            return string.Join(" \u00B7 ", parts);
        }

        return string.IsNullOrWhiteSpace(metrics.GpuName) ? "Integrated GPU" : metrics.GpuName;
    }

    public static string FormatMemorySmallUsed(double usedGB)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{SanitizeNonNegative(usedGB):F1}G");
    }

    public static string FormatMemorySmallTotal(double totalGB)
    {
        return string.Create(CultureInfo.InvariantCulture, $"/ {SanitizeNonNegative(totalGB):F0}G");
    }

    public static string FormatMemoryMediumPercent(double pct)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{SanitizePercent(pct):F0}%");
    }

    public static string FormatMemoryMediumUsed(double usedGB)
    {
        return string.Create(CultureInfo.InvariantCulture, $"{SanitizeNonNegative(usedGB):F1}");
    }

    public static string FormatMemoryMediumTotal(double totalGB)
    {
        return string.Create(CultureInfo.InvariantCulture, $"/ {SanitizeNonNegative(totalGB):F0} GB");
    }

    public static string FormatMemoryLargeSummary(double usedGB, double totalGB, double pct)
    {
        return string.Create(
            CultureInfo.InvariantCulture,
            $"{SanitizeNonNegative(usedGB):F1} / {SanitizeNonNegative(totalGB):F0} GB ({SanitizePercent(pct):F0}%)");
    }

    public static string FormatMemoryApp(double appGB)
    {
        return string.Create(CultureInfo.InvariantCulture, $"App {SanitizeNonNegative(appGB):F1}G");
    }

    public static string FormatMemoryWired(double wiredGB)
    {
        return string.Create(CultureInfo.InvariantCulture, $"Wired {SanitizeNonNegative(wiredGB):F1}G");
    }

    public static string FormatMemoryCompressed(double compGB)
    {
        return string.Create(CultureInfo.InvariantCulture, $"Comp {SanitizeNonNegative(compGB):F1}G");
    }

    public static string FormatMemorySwap(double swapMB)
    {
        return string.Create(CultureInfo.InvariantCulture, $"Swap {SanitizeNonNegative(swapMB):F0}M");
    }

    public static string FormatMemoryBreakdown(double appGB, double wiredGB, double compGB, double swapMB)
    {
        return $"{FormatMemoryApp(appGB)}  {FormatMemoryWired(wiredGB)}  {FormatMemoryCompressed(compGB)}  {FormatMemorySwap(swapMB)}";
    }

    public static ThermalLevel ClassifyThermalLevel(double? cpuC, double? gpuC)
    {
        double? c = cpuC.HasValue && double.IsFinite(cpuC.Value) ? cpuC.Value : null;
        double? g = gpuC.HasValue && double.IsFinite(gpuC.Value) ? gpuC.Value : null;

        if (!c.HasValue && !g.HasValue)
        {
            return ThermalLevel.Nominal;
        }

        double maxTemp = (c.HasValue && g.HasValue) ? Math.Max(c.Value, g.Value) : (c ?? g!.Value);

        if (maxTemp >= 90.0)
        {
            return ThermalLevel.Critical;
        }

        if (maxTemp >= 75.0)
        {
            return ThermalLevel.Serious;
        }

        if (maxTemp >= 60.0)
        {
            return ThermalLevel.Fair;
        }

        return ThermalLevel.Nominal;
    }

    public static string FormatThermalLabel(ThermalLevel level) => level switch
    {
        ThermalLevel.Nominal => "Nominal",
        ThermalLevel.Fair => "Fair",
        ThermalLevel.Serious => "Serious",
        ThermalLevel.Critical => "Critical",
        _ => "Nominal"
    };

    public static string FormatThermalBadge(ThermalLevel level, double? cpuC, double? gpuC)
    {
        string label = FormatThermalLabel(level);
        double? c = cpuC.HasValue && double.IsFinite(cpuC.Value) ? cpuC.Value : null;
        double? g = gpuC.HasValue && double.IsFinite(gpuC.Value) ? gpuC.Value : null;

        if (!c.HasValue && !g.HasValue)
        {
            return label;
        }

        double primaryTemp = (c.HasValue && g.HasValue) ? Math.Max(c.Value, g.Value) : (c ?? g!.Value);
        primaryTemp = NormalizeTemperatureForDisplay(primaryTemp);
        return string.Create(CultureInfo.InvariantCulture, $"{label} \u00B7 {primaryTemp:F0}\u00B0C");
    }

    public static string FormatTemperature(double? celsius)
    {
        if (celsius.HasValue && double.IsFinite(celsius.Value))
        {
            double normalized = NormalizeTemperatureForDisplay(celsius.Value);
            return string.Create(CultureInfo.InvariantCulture, $"{normalized:F0}\u00B0C");
        }

        return "--\u00B0C";
    }

    private static double NormalizeTemperatureForDisplay(double celsius)
    {
        double rounded = Math.Round(celsius, 0, MidpointRounding.AwayFromZero);
        return rounded == 0.0 ? 0.0 : celsius;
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
}
