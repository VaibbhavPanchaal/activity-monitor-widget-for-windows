using System.Globalization;
using LiquidActivityMonitor.Core.Formatting;
using LiquidActivityMonitor.Core.Models;
using Xunit;

namespace LiquidActivityMonitor.Tests.Core;

public sealed class MetricFormatterTests
{
    [Fact]
    public void FormatTrayTitle_Unsampled_ReturnsPlaceholder()
    {
        LiveMetrics initial = LiveMetrics.CreateInitial();

        Assert.False(initial.HasSample);
        Assert.Equal(" --% \u00B7 --.-G", MetricFormatter.FormatTrayTitle(initial));
        Assert.Equal("Activity Widget \u2014 --% \u00B7 --.-G", MetricFormatter.FormatTrayTooltip(initial));
    }

    [Theory]
    [InlineData(5.0, 8.3, "  5% \u00B7  8.3G")]
    [InlineData(14.2, 12.4, " 14% \u00B7 12.4G")]
    [InlineData(100.0, 24.0, " 100% \u00B7 24.0G")]
    [InlineData(-4.0, -1.5, "  0% \u00B7  0.0G")]
    [InlineData(-0.0, -0.0, "  0% \u00B7  0.0G")]
    [InlineData(double.NaN, double.PositiveInfinity, "  0% \u00B7  0.0G")]
    public void FormatTrayTitle_SampledAndEdgeCases_MatchesHostAppFormat(double cpu, double memGB, string expected)
    {
        var metrics = new LiveMetrics
        {
            CpuTotalPercent = cpu,
            MemoryUsedGB = memGB,
            SampledAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };

        Assert.Equal(expected, MetricFormatter.FormatTrayTitle(metrics));
    }

    [Fact]
    public void FormatTrayTooltip_Sampled_FormatsConciseSummaryWithinWindowsLimit()
    {
        var metrics = new LiveMetrics
        {
            CpuTotalPercent = 14.2,
            MemoryUsedGB = 12.4,
            SampledAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };

        string tooltip = MetricFormatter.FormatTrayTooltip(metrics);
        Assert.Equal("Activity Widget \u2014 14% \u00B7 12.4G", tooltip);
        Assert.True(tooltip.Length < 128);
    }

    [Theory]
    [InlineData(0.0, "0 KB/s")]
    [InlineData(512.4, "512 KB/s")]
    [InlineData(1023.4, "1023 KB/s")]
    [InlineData(1024.0, "1.0 MB/s")]
    [InlineData(1536.0, "1.5 MB/s")]
    [InlineData(-10.0, "0 KB/s")]
    [InlineData(-0.0, "0 KB/s")]
    [InlineData(double.NaN, "0 KB/s")]
    [InlineData(double.PositiveInfinity, "0 KB/s")]
    public void FormatNetworkRate_ThresholdAndInvalidInputs_FormatCorrectly(double kbps, string expected)
    {
        Assert.Equal(expected, MetricFormatter.FormatNetworkRate(kbps));
    }

    [Fact]
    public void FormatNetworkTotals_TotalAndSessionOnly_MatchExpectedStrings()
    {
        Assert.Equal("Total 1.2G in \u00B7 0.5G out", MetricFormatter.FormatNetworkTotals(1.24, 0.49, sessionOnly: false));
        Assert.Equal("Session 1.2G in \u00B7 0.5G out", MetricFormatter.FormatNetworkTotals(1.24, 0.49, sessionOnly: true));
        Assert.Equal("Total 0.0G in \u00B7 0.0G out", MetricFormatter.FormatNetworkTotals(-2.0, double.NaN, sessionOnly: false));
    }

    [Fact]
    public void FormatDiskLabels_MediumAndLarge_MatchExpectedStrings()
    {
        Assert.Equal("Disk: 120 GB free", MetricFormatter.FormatDiskMedium(120.4));
        Assert.Equal("120 GB Free", MetricFormatter.FormatDiskLargeFree(120.4));
        Assert.Equal("380 / 500 GB used", MetricFormatter.FormatDiskLargeUsage(380.2, 500.0));
        Assert.Equal("0 / 0 GB used", MetricFormatter.FormatDiskLargeUsage(-5.0, double.NaN));
    }

    [Fact]
    public void FormatUptime_AllRangesAndHeader_MatchHostApp()
    {
        Assert.Equal("--", MetricFormatter.FormatUptime(TimeSpan.FromMinutes(10), hasSample: false));
        Assert.Equal("Up --", MetricFormatter.FormatUptimeHeader(TimeSpan.FromMinutes(10), hasSample: false));
        Assert.Equal("0m", MetricFormatter.FormatUptime(TimeSpan.Zero));
        Assert.Equal("45m", MetricFormatter.FormatUptime(TimeSpan.FromMinutes(45)));
        Assert.Equal("3h 5m", MetricFormatter.FormatUptime(new TimeSpan(0, 3, 5, 42)));
        Assert.Equal("2d 0h 9m", MetricFormatter.FormatUptime(new TimeSpan(2, 0, 9, 15)));
        Assert.Equal("0m", MetricFormatter.FormatUptime(TimeSpan.FromSeconds(-30)));
        Assert.Equal("Up 3h 5m", MetricFormatter.FormatUptimeHeader(new TimeSpan(0, 3, 5, 0)));
    }

    [Fact]
    public void FormatCpuAndHeaderLabels_SmallMediumLarge_MatchHostApp()
    {
        Assert.Equal("Activity Monitor \u00B7 12C", MetricFormatter.FormatHeaderTitle(12));
        Assert.Equal("Activity Monitor \u00B7 1C", MetricFormatter.FormatHeaderTitle(0));
        Assert.Equal("14%", MetricFormatter.FormatCpuSmall(14.2));
        Assert.Equal("14.2%", MetricFormatter.FormatCpuPercent(14.2));
        Assert.Equal("100.0%", MetricFormatter.FormatCpuPercent(150.0));
        Assert.Equal("Usr 10% \u00B7 Sys 4%", MetricFormatter.FormatCpuDetailMedium(10.2, 4.1));
        Assert.Equal("Usr 10% \u00B7 Sys 4% \u00B7 Idle 86%", MetricFormatter.FormatCpuDetailLarge(10.2, 4.1, 85.7));
    }

    [Fact]
    public void FormatGpuLabels_AvailableAndUnavailable_MatchExpectedStrings()
    {
        Assert.Equal("0%", MetricFormatter.FormatGpuPercent(42.0, available: false));
        Assert.Equal("0%", MetricFormatter.FormatGpuPercent(null, available: true));
        Assert.Equal("42%", MetricFormatter.FormatGpuPercent(42.4, available: true));

        var unavailable = new LiveMetrics
        {
            GpuAvailable = false,
            GpuName = "Intel Iris Xe"
        };
        Assert.Equal("Intel Iris Xe", MetricFormatter.FormatGpuDetail(unavailable));

        var unavailableNoName = new LiveMetrics { GpuAvailable = false };
        Assert.Equal("Integrated GPU", MetricFormatter.FormatGpuDetail(unavailableNoName));

        var available = new LiveMetrics
        {
            GpuAvailable = true,
            GpuUtilizationPercent = 34.0,
            GpuSubMetricA = 18.0,
            GpuSubMetricB = 12.0,
            GpuMemoryUsedMB = 512.0
        };
        Assert.Equal("3D 18% \u00B7 Mem 12% \u00B7 512M", MetricFormatter.FormatGpuDetail(available));
    }

    [Fact]
    public void FormatMemoryLabels_SmallMediumLargeAndBreakdown_MatchHostApp()
    {
        Assert.Equal("8.3G", MetricFormatter.FormatMemorySmallUsed(8.34));
        Assert.Equal("/ 24G", MetricFormatter.FormatMemorySmallTotal(24.0));
        Assert.Equal("35%", MetricFormatter.FormatMemoryMediumPercent(34.6));
        Assert.Equal("8.3", MetricFormatter.FormatMemoryMediumUsed(8.34));
        Assert.Equal("/ 24 GB", MetricFormatter.FormatMemoryMediumTotal(24.0));
        Assert.Equal("8.3 / 24 GB (35%)", MetricFormatter.FormatMemoryLargeSummary(8.34, 24.0, 34.6));
        Assert.Equal("App 5.1G", MetricFormatter.FormatMemoryApp(5.12));
        Assert.Equal("Wired 2.0G", MetricFormatter.FormatMemoryWired(2.04));
        Assert.Equal("Comp 1.2G", MetricFormatter.FormatMemoryCompressed(1.18));
        Assert.Equal("Swap 256M", MetricFormatter.FormatMemorySwap(256.3));
        Assert.Equal(
            "App 5.1G  Wired 2.0G  Comp 1.2G  Swap 256M",
            MetricFormatter.FormatMemoryBreakdown(5.12, 2.04, 1.18, 256.3));
    }

    [Theory]
    [InlineData(null, null, ThermalLevel.Nominal)]
    [InlineData(59.9, null, ThermalLevel.Nominal)]
    [InlineData(60.0, null, ThermalLevel.Fair)]
    [InlineData(74.9, 50.0, ThermalLevel.Fair)]
    [InlineData(55.0, 75.0, ThermalLevel.Serious)]
    [InlineData(89.9, 70.0, ThermalLevel.Serious)]
    [InlineData(90.0, null, ThermalLevel.Critical)]
    [InlineData(double.NaN, double.NegativeInfinity, ThermalLevel.Nominal)]
    public void ClassifyThermalLevel_Thresholds_MatchBands(double? cpuC, double? gpuC, ThermalLevel expected)
    {
        Assert.Equal(expected, MetricFormatter.ClassifyThermalLevel(cpuC, gpuC));
    }

    [Fact]
    public void FormatThermalBadgeAndTemperature_WithAndWithoutSensors_FormatCorrectly()
    {
        Assert.Equal("Nominal", MetricFormatter.FormatThermalLabel(ThermalLevel.Nominal));
        Assert.Equal("Fair", MetricFormatter.FormatThermalLabel(ThermalLevel.Fair));
        Assert.Equal("Serious", MetricFormatter.FormatThermalLabel(ThermalLevel.Serious));
        Assert.Equal("Critical", MetricFormatter.FormatThermalLabel(ThermalLevel.Critical));

        Assert.Equal("Fair", MetricFormatter.FormatThermalBadge(ThermalLevel.Fair, null, null));
        Assert.Equal("Serious \u00B7 82\u00B0C", MetricFormatter.FormatThermalBadge(ThermalLevel.Serious, 71.0, 82.4));
        Assert.Equal("68\u00B0C", MetricFormatter.FormatTemperature(68.2));
        Assert.Equal("--\u00B0C", MetricFormatter.FormatTemperature(null));
        Assert.Equal("--\u00B0C", MetricFormatter.FormatTemperature(double.NaN));
    }

    [Fact]
    public void Formatters_NegativeZeroAndNearZeroTemperatures_NeverEmitMinusZero()
    {
        var negZeroMetrics = new LiveMetrics
        {
            CpuTotalPercent = -0.0,
            CpuUserPercent = -0.0,
            CpuSystemPercent = -0.0,
            CpuIdlePercent = -0.0,
            GpuAvailable = true,
            GpuUtilizationPercent = -0.0,
            GpuSubMetricA = -0.0,
            GpuSubMetricB = -0.0,
            GpuMemoryUsedMB = -0.0,
            MemoryUsedGB = -0.0,
            MemoryTotalGB = -0.0,
            MemoryPercent = -0.0,
            MemoryAppGB = -0.0,
            MemoryWiredGB = -0.0,
            MemoryCompressedGB = -0.0,
            SwapUsedMB = -0.0,
            NetworkInKBps = -0.0,
            NetworkOutKBps = -0.0,
            NetworkInTotalGB = -0.0,
            NetworkOutTotalGB = -0.0,
            DiskFreeGB = -0.0,
            DiskUsedGB = -0.0,
            DiskTotalGB = -0.0,
            CpuTemperatureCelsius = -0.0,
            SampledAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
        };

        Assert.Equal("  0% \u00B7  0.0G", MetricFormatter.FormatTrayTitle(negZeroMetrics));
        Assert.Equal("Activity Widget \u2014 0% \u00B7 0.0G", MetricFormatter.FormatTrayTooltip(negZeroMetrics));
        Assert.Equal("0 KB/s", MetricFormatter.FormatNetworkRate(-0.0));
        Assert.Equal("Total 0.0G in \u00B7 0.0G out", MetricFormatter.FormatNetworkTotals(-0.0, -0.0));
        Assert.Equal("Disk: 0 GB free", MetricFormatter.FormatDiskMedium(-0.0));
        Assert.Equal("0 GB Free", MetricFormatter.FormatDiskLargeFree(-0.0));
        Assert.Equal("0 / 0 GB used", MetricFormatter.FormatDiskLargeUsage(-0.0, -0.0));
        Assert.Equal("0%", MetricFormatter.FormatCpuSmall(-0.0));
        Assert.Equal("0.0%", MetricFormatter.FormatCpuPercent(-0.0));
        Assert.Equal("Usr 0% \u00B7 Sys 0%", MetricFormatter.FormatCpuDetailMedium(-0.0, -0.0));
        Assert.Equal("Usr 0% \u00B7 Sys 0% \u00B7 Idle 0%", MetricFormatter.FormatCpuDetailLarge(-0.0, -0.0, -0.0));
        Assert.Equal("0%", MetricFormatter.FormatGpuPercent(-0.0, available: true));
        Assert.Equal("3D 0% \u00B7 Mem 0% \u00B7 0M", MetricFormatter.FormatGpuDetail(negZeroMetrics));
        Assert.Equal("0.0G", MetricFormatter.FormatMemorySmallUsed(-0.0));
        Assert.Equal("/ 0G", MetricFormatter.FormatMemorySmallTotal(-0.0));
        Assert.Equal("0%", MetricFormatter.FormatMemoryMediumPercent(-0.0));
        Assert.Equal("0.0 / 0 GB (0%)", MetricFormatter.FormatMemoryLargeSummary(-0.0, -0.0, -0.0));
        Assert.Equal("App 0.0G  Wired 0.0G  Comp 0.0G  Swap 0M", MetricFormatter.FormatMemoryBreakdown(-0.0, -0.0, -0.0, -0.0));

        Assert.Equal("Nominal \u00B7 0\u00B0C", MetricFormatter.FormatThermalBadge(ThermalLevel.Nominal, -0.0, null));
        Assert.Equal("Nominal \u00B7 0\u00B0C", MetricFormatter.FormatThermalBadge(ThermalLevel.Nominal, -0.4, null));
        Assert.Equal("Nominal \u00B7 0\u00B0C", MetricFormatter.FormatThermalBadge(ThermalLevel.Nominal, -0.5, null));
        Assert.Equal("Nominal \u00B7 -5\u00B0C", MetricFormatter.FormatThermalBadge(ThermalLevel.Nominal, -5.0, null));
        Assert.Equal("0\u00B0C", MetricFormatter.FormatTemperature(-0.0));
        Assert.Equal("0\u00B0C", MetricFormatter.FormatTemperature(-0.4));
        Assert.Equal("0\u00B0C", MetricFormatter.FormatTemperature(-0.49));
        Assert.Equal("0\u00B0C", MetricFormatter.FormatTemperature(-0.5));
        Assert.Equal("-1\u00B0C", MetricFormatter.FormatTemperature(-0.51));
        Assert.Equal("-5\u00B0C", MetricFormatter.FormatTemperature(-5.0));
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void Formatters_UnderCommaDecimalCultures_AlwaysUseDotSeparators(string cultureName)
    {
        CultureInfo originalCulture = CultureInfo.CurrentCulture;
        CultureInfo originalUiCulture = CultureInfo.CurrentUICulture;
        try
        {
            var commaCulture = CultureInfo.GetCultureInfo(cultureName);
            CultureInfo.CurrentCulture = commaCulture;
            CultureInfo.CurrentUICulture = commaCulture;

            var metrics = new LiveMetrics
            {
                CpuTotalPercent = 14.2,
                MemoryUsedGB = 12.4,
                MemoryTotalGB = 24.0,
                MemoryPercent = 51.7,
                SampledAtUtc = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)
            };

            string tray = MetricFormatter.FormatTrayTitle(metrics);
            string netRate = MetricFormatter.FormatNetworkRate(1536.0);
            string netTotals = MetricFormatter.FormatNetworkTotals(1.2, 0.5);
            string cpuPct = MetricFormatter.FormatCpuPercent(14.2);
            string memSummary = MetricFormatter.FormatMemoryLargeSummary(12.4, 24.0, 51.7);

            Assert.DoesNotContain(',', tray);
            Assert.DoesNotContain(',', netRate);
            Assert.DoesNotContain(',', netTotals);
            Assert.DoesNotContain(',', cpuPct);
            Assert.DoesNotContain(',', memSummary);

            Assert.Equal(" 14% \u00B7 12.4G", tray);
            Assert.Equal("1.5 MB/s", netRate);
            Assert.Equal("Total 1.2G in \u00B7 0.5G out", netTotals);
            Assert.Equal("14.2%", cpuPct);
            Assert.Equal("12.4 / 24 GB (52%)", memSummary);
        }
        finally
        {
            CultureInfo.CurrentCulture = originalCulture;
            CultureInfo.CurrentUICulture = originalUiCulture;
        }
    }

    [Fact]
    public void WidgetModeExtensions_SizeCycleAndGlassDisplayNames_MatchHostApp()
    {
        Assert.Equal(WidgetSizeMode.Medium, WidgetSizeMode.Small.Next());
        Assert.Equal(WidgetSizeMode.Large, WidgetSizeMode.Medium.Next());
        Assert.Equal(WidgetSizeMode.Small, WidgetSizeMode.Large.Next());

        Assert.Equal("Small", WidgetSizeMode.Small.ToDisplayName());
        Assert.Equal("Medium", WidgetSizeMode.Medium.ToDisplayName());
        Assert.Equal("Large", WidgetSizeMode.Large.ToDisplayName());

        Assert.Equal("Auto", GlassTintMode.Auto.ToDisplayName());
        Assert.Equal("Dark Frost", GlassTintMode.DarkFrost.ToDisplayName());
        Assert.Equal("Light Frost", GlassTintMode.LightFrost.ToDisplayName());
    }
}
