using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using LiquidActivityMonitor.App.Interop;
using LiquidActivityMonitor.Core.Formatting;
using LiquidActivityMonitor.Core.Models;

namespace LiquidActivityMonitor.App;

public partial class MainWindow : Window
{
    private readonly Action _onDoubleClickCycleSize;
    private readonly Action<double, double> _onPositionChanged;
    private DateTime _lastClickUtc = DateTime.MinValue;

    public MainWindow(Action onDoubleClickCycleSize, Action<double, double> onPositionChanged)
    {
        _onDoubleClickCycleSize = onDoubleClickCycleSize;
        _onPositionChanged = onPositionChanged;
        InitializeComponent();
        ApplyGlassTheme(GlassTintMode.Auto);
    }

    public void ApplySettings(WidgetSettings settings)
    {
        Width = settings.SizeMode == WidgetSizeMode.Small ? 188 : 386;

        SmallPanel.Visibility = settings.SizeMode == WidgetSizeMode.Small ? Visibility.Visible : Visibility.Collapsed;
        MediumPanel.Visibility = settings.SizeMode == WidgetSizeMode.Medium ? Visibility.Visible : Visibility.Collapsed;
        LargePanel.Visibility = settings.SizeMode == WidgetSizeMode.Large ? Visibility.Visible : Visibility.Collapsed;

        ApplyGlassTheme(settings.GlassTint);
    }

    public void ApplyPosition(WidgetSettings settings)
    {
        if (settings.HasCustomPosition && settings.CustomLeft.HasValue && settings.CustomTop.HasValue)
        {
            Left = settings.CustomLeft.Value;
            Top = settings.CustomTop.Value;
            return;
        }

        ResetToTopRight();
    }

    public void ResetToTopRight()
    {
        Rect area = SystemParameters.WorkArea;
        UpdateLayout();
        double w = Width;
        Left = Math.Max(area.Left, area.Right - w - 24);
        Top = area.Top + 24;
    }

    public void ApplyGlassTheme(GlassTintMode mode)
    {
        bool isDark = DwmGlassHelper.ResolveIsDark(mode);
        IntPtr hwnd = new WindowInteropHelper(this).Handle;
        if (hwnd != IntPtr.Zero)
        {
            DwmGlassHelper.ApplyGlass(hwnd, mode);
        }

        if (isDark)
        {
            Foreground = new SolidColorBrush(Color.FromArgb(0xF2, 0xFF, 0xFF, 0xFF));
            ShellBackgroundBrush.Color = Color.FromArgb(0x7A, 0x18, 0x1C, 0x2C);
            ShellBorderBrush.Color = Color.FromArgb(0x47, 0xFF, 0xFF, 0xFF);
            Resources["SecondaryTextBrush"] = new SolidColorBrush(Color.FromArgb(0xA6, 0xFF, 0xFF, 0xFF));
            Resources["TileBackgroundBrush"] = new SolidColorBrush(Color.FromArgb(0x14, 0xFF, 0xFF, 0xFF));
            Resources["TileBorderBrush"] = new SolidColorBrush(Color.FromArgb(0x33, 0xFF, 0xFF, 0xFF));
        }
        else
        {
            Foreground = new SolidColorBrush(Color.FromArgb(0xEA, 0x0F, 0x17, 0x2A));
            ShellBackgroundBrush.Color = Color.FromArgb(0x8A, 0xFF, 0xFF, 0xFF);
            ShellBorderBrush.Color = Color.FromArgb(0xB8, 0xFF, 0xFF, 0xFF);
            Resources["SecondaryTextBrush"] = new SolidColorBrush(Color.FromArgb(0x9E, 0x0F, 0x17, 0x2A));
            Resources["TileBackgroundBrush"] = new SolidColorBrush(Color.FromArgb(0x66, 0xFF, 0xFF, 0xFF));
            Resources["TileBorderBrush"] = new SolidColorBrush(Color.FromArgb(0x55, 0x0F, 0x17, 0x2A));
        }
    }

    public void UpdateMetrics(LiveMetrics m)
    {
        Color thermalColor = m.ThermalState switch
        {
            ThermalLevel.Fair => Color.FromRgb(0xFB, 0xBF, 0x24),
            ThermalLevel.Serious => Color.FromRgb(0xFB, 0x92, 0x3C),
            ThermalLevel.Critical => Color.FromRgb(0xFB, 0x71, 0x85),
            _ => Color.FromRgb(0x34, 0xD3, 0x99)
        };
        var thermalBrush = new SolidColorBrush(thermalColor);

        Color memColor = (m.MemoryPressureLevel >= 4 || m.MemoryPercent >= 85)
            ? Color.FromRgb(0xFB, 0x71, 0x85)
            : (m.MemoryPressureLevel >= 2 || m.MemoryPercent >= 70)
                ? Color.FromRgb(0xFB, 0x92, 0x3C)
                : Color.FromRgb(0x38, 0xBD, 0xF8);
        var memBrush = new SolidColorBrush(memColor);

        // Small
        SmallThermalDot.Fill = thermalBrush;
        SmallCpuText.Text = MetricFormatter.FormatCpuSmall(m.CpuTotalPercent);
        SetBarWidth(SmallCpuBar, m.CpuTotalPercent, 160);
        SmallMemUsedText.Text = MetricFormatter.FormatMemorySmallUsed(m.MemoryUsedGB);
        SmallMemTotalText.Text = " " + MetricFormatter.FormatMemorySmallTotal(m.MemoryTotalGB);
        SmallMemBar.Background = memBrush;
        SetBarWidth(SmallMemBar, m.MemoryPercent, 160);

        // Medium
        MediumThermalDot.Fill = thermalBrush;
        MediumHeaderText.Text = MetricFormatter.FormatHeaderTitle(m.LogicalCores);
        MediumBatteryText.Text = FormatBatteryText(m);
        MediumCpuText.Text = MetricFormatter.FormatCpuPercent(m.CpuTotalPercent);
        SetBarWidth(MediumCpuBar, m.CpuTotalPercent, 152);
        MediumCpuDetailText.Text = MetricFormatter.FormatCpuDetailMedium(m.CpuUserPercent, m.CpuSystemPercent);
        MediumMemPctText.Text = MetricFormatter.FormatMemoryMediumPercent(m.MemoryPercent);
        MediumMemPctText.Foreground = memBrush;
        MediumMemUsedText.Text = MetricFormatter.FormatMemoryMediumUsed(m.MemoryUsedGB);
        MediumMemTotalText.Text = " " + MetricFormatter.FormatMemoryMediumTotal(m.MemoryTotalGB);
        MediumMemBar.Background = memBrush;
        SetBarWidth(MediumMemBar, m.MemoryPercent, 152);
        MediumDiskText.Text = MetricFormatter.FormatDiskMedium(m.DiskFreeGB);

        // Large
        LargeThermalDot.Fill = thermalBrush;
        LargeHeaderText.Text = MetricFormatter.FormatHeaderTitle(m.LogicalCores);
        LargeThermalText.Text = MetricFormatter.FormatThermalBadge(m.ThermalState, m.CpuTemperatureCelsius, m.GpuTemperatureCelsius);
        LargeThermalText.Foreground = thermalBrush;
        LargeThermalPill.Background = new SolidColorBrush(Color.FromArgb(0x28, thermalColor.R, thermalColor.G, thermalColor.B));
        LargeUptimeText.Text = MetricFormatter.FormatUptimeHeader(m.Uptime, m.HasSample);
        LargeBatteryText.Text = FormatBatteryText(m);

        LargeCpuText.Text = MetricFormatter.FormatCpuPercent(m.CpuTotalPercent);
        CpuSparkline.Values = m.CpuHistory;
        LargeCpuDetailText.Text = MetricFormatter.FormatCpuDetailLarge(m.CpuUserPercent, m.CpuSystemPercent, m.CpuIdlePercent);

        LargeGpuText.Text = MetricFormatter.FormatGpuPercent(m.GpuUtilizationPercent, m.GpuAvailable);
        GpuSparkline.Values = m.GpuHistory;
        LargeGpuDetailText.Text = MetricFormatter.FormatGpuDetail(m);

        LargeMemSummaryText.Text = MetricFormatter.FormatMemoryLargeSummary(m.MemoryUsedGB, m.MemoryTotalGB, m.MemoryPercent);
        LargeMemBar.Background = memBrush;
        SetBarWidth(LargeMemBar, m.MemoryPercent, 338);
        LargeMemBreakdownText.Text = MetricFormatter.FormatMemoryBreakdown(
            m.MemoryAppGB, m.MemoryWiredGB, m.MemoryCompressedGB, m.SwapUsedMB);

        LargeNetInText.Text = MetricFormatter.FormatNetworkRate(m.NetworkInKBps);
        LargeNetOutText.Text = MetricFormatter.FormatNetworkRate(m.NetworkOutKBps);
        LargeNetTotalsText.Text = MetricFormatter.FormatNetworkTotals(m.NetworkInTotalGB, m.NetworkOutTotalGB, m.NetworkTotalsAreSessionOnly);

        LargeDiskLabelText.Text = m.DiskLabel.ToUpperInvariant();
        LargeDiskFreeText.Text = MetricFormatter.FormatDiskLargeFree(m.DiskFreeGB);
        SetBarWidth(LargeDiskBar, m.DiskUsedPercent, 152);
        LargeDiskUsageText.Text = MetricFormatter.FormatDiskLargeUsage(m.DiskUsedGB, m.DiskTotalGB);
    }

    private static string FormatBatteryText(LiveMetrics m)
    {
        if (!m.BatteryPercent.HasValue)
        {
            return string.Empty;
        }

        string icon = m.IsBatteryCharging ? "⚡" : "🔋";
        return $"{icon} {m.BatteryPercent.Value}%";
    }

    private static void SetBarWidth(FrameworkElement bar, double percent, double maxWidth)
    {
        double p = double.IsFinite(percent) ? Math.Clamp(percent, 0.0, 100.0) : 0.0;
        bar.Width = Math.Max(6.0, maxWidth * (p / 100.0));
    }

    private void Window_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        DateTime now = DateTime.UtcNow;
        if ((now - _lastClickUtc).TotalMilliseconds <= 350)
        {
            _lastClickUtc = DateTime.MinValue;
            _onDoubleClickCycleSize();
            return;
        }

        _lastClickUtc = now;
        try
        {
            DragMove();
        }
        catch
        {
            // Ignore DragMove if mouse released
        }
    }

    private void Window_MouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        _onPositionChanged(Left, Top);
    }
}
