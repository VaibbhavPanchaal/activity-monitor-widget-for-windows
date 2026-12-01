using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;
using LiquidActivityMonitor.App.Interop;
using LiquidActivityMonitor.App.Startup;
using LiquidActivityMonitor.App.Telemetry;
using LiquidActivityMonitor.App.Tray;
using LiquidActivityMonitor.Core.Models;
using LiquidActivityMonitor.Core.Settings;
using LiquidActivityMonitor.Core.Telemetry;
using Microsoft.Win32;

namespace LiquidActivityMonitor.App;

public partial class App : Application
{
    private const string SingleInstanceMutexName = @"Local\LiquidActivityMonitor_SingleInstance_Mutex";

    private Mutex? _singleInstanceMutex;
    private JsonSettingsStore? _settingsStore;
    private WidgetSettings _settings = new();
    private TelemetryService? _telemetry;
    private Win32DesktopInterop? _desktopInterop;
    private TrayIconService? _trayIcon;
    private MainWindow? _window;
    private DispatcherTimer? _winDWatchdog;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        _singleInstanceMutex = new Mutex(initiallyOwned: true, SingleInstanceMutexName, out bool createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _settingsStore = new JsonSettingsStore();
        _settings = _settingsStore.Load();

        _window = new MainWindow(OnCycleSize, OnPositionChanged);
        _window.ApplySettings(_settings);
        _window.ApplyPosition(_settings);
        _window.Show();

        IntPtr hwnd = new WindowInteropHelper(_window).Handle;
        _desktopInterop = new Win32DesktopInterop();
        _desktopInterop.Attach(_window, _settings.FloatOnTop);
        DwmGlassHelper.ApplyGlass(hwnd, _settings.GlassTint);

        _trayIcon = new TrayIconService(
            getSettings: () => _settings,
            getStartAtLogin: WindowsStartupService.IsEnabled,
            onSizeSelected: mode => UpdateSettings(_settings with { SizeMode = mode }),
            onTintSelected: tint => UpdateSettings(_settings with { GlassTint = tint }),
            onToggleFloat: () => UpdateSettings(_settings with { FloatOnTop = !_settings.FloatOnTop }),
            onToggleStartAtLogin: () => _ = WindowsStartupService.Toggle(),
            onResetPosition: () =>
            {
                _window.ResetToTopRight();
                UpdateSettings(_settings with { HasCustomPosition = false, CustomLeft = null, CustomTop = null });
            },
            onQuit: () => Shutdown());
        _trayIcon.Initialize(hwnd);

        _telemetry = new TelemetryService(
            new WindowsCpuSampler(),
            new WindowsGpuSampler(),
            new WindowsMemorySampler(),
            new WindowsNetworkSampler(),
            new WindowsDiskSampler(),
            new WindowsThermalBatterySampler(),
            new WindowsUptimeSampler(),
            samplingInterval: TimeSpan.FromSeconds(1));

        _telemetry.MetricsUpdated += OnMetricsUpdated;
        _telemetry.Start();

        SystemEvents.PowerModeChanged += OnPowerModeChanged;

        // Light 2s check to keep widget visible on desktop after Show Desktop (Win+D)
        _winDWatchdog = new DispatcherTimer(DispatcherPriority.Background)
        {
            Interval = TimeSpan.FromSeconds(2)
        };
        _winDWatchdog.Tick += (_, _) => _desktopInterop?.EnsureDesktopVisibility();
        _winDWatchdog.Start();
    }

    private void OnMetricsUpdated(object? sender, LiveMetrics metrics)
    {
        Dispatcher.BeginInvoke(() =>
        {
            _window?.UpdateMetrics(metrics);
            _trayIcon?.UpdateMetrics(metrics);
        });
    }

    private void OnPowerModeChanged(object sender, PowerModeChangedEventArgs e)
    {
        if (e.Mode == PowerModes.Resume)
        {
            _telemetry?.ResetBaselines();
        }
    }

    private void OnCycleSize()
    {
        UpdateSettings(_settings with { SizeMode = _settings.SizeMode.Next() });
    }

    private void OnPositionChanged(double left, double top)
    {
        UpdateSettings(_settings with { HasCustomPosition = true, CustomLeft = left, CustomTop = top }, applyPosition: false);
    }

    private void UpdateSettings(WidgetSettings next, bool applyPosition = false)
    {
        _settings = next;
        _settingsStore?.Save(next);
        _window?.ApplySettings(next);
        _desktopInterop?.SetFloatOnTop(next.FloatOnTop);
        if (applyPosition)
        {
            _window?.ApplyPosition(next);
        }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        SystemEvents.PowerModeChanged -= OnPowerModeChanged;
        _winDWatchdog?.Stop();

        if (_telemetry is not null)
        {
            _telemetry.MetricsUpdated -= OnMetricsUpdated;
            _telemetry.Dispose();
        }

        _trayIcon?.Dispose();
        _desktopInterop?.Dispose();
        _singleInstanceMutex?.Dispose();
        base.OnExit(e);
    }
}
