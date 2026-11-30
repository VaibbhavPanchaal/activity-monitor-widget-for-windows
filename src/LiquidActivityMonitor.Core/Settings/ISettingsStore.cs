using LiquidActivityMonitor.Core.Models;

namespace LiquidActivityMonitor.Core.Settings;

public interface ISettingsStore
{
    WidgetSettings Load();
    void Save(WidgetSettings settings);
}
