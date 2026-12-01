using System.Text;
using LiquidActivityMonitor.Core.Settings;

namespace LiquidActivityMonitor.E2E.Harness;

/// <summary>
/// Allocates per-test isolated directories, JSON settings store, registry subkey identifiers,
/// and mutex names so tests never read or mutate production user state.
/// </summary>
public sealed class TempStateScope : IDisposable
{
    public TempStateScope()
    {
        string id = Guid.NewGuid().ToString("N");
        RootDirectory = Path.Combine(Path.GetTempPath(), "LiquidActivityMonitor.E2E", id);
        Directory.CreateDirectory(RootDirectory);

        SettingsFilePath = Path.Combine(RootDirectory, "settings.json");
        SettingsStore = new JsonSettingsStore(SettingsFilePath);
        RegistryTestSubKeyPath = $@"Software\LiquidActivityMonitor.E2E.Tests\{id}\Run";
        RegistryValueName = "LiquidActivityMonitorTest";
        UniqueMutexName = $@"Local\LiquidActivityMonitor.E2E.{id}";
    }

    public string RootDirectory { get; }

    public string SettingsFilePath { get; }

    public JsonSettingsStore SettingsStore { get; }

    public string RegistryTestSubKeyPath { get; }

    public string RegistryValueName { get; }

    public string UniqueMutexName { get; }

    public void WriteRawSettingsFile(string content)
    {
        ArgumentNullException.ThrowIfNull(content);

        string? directory = Path.GetDirectoryName(SettingsFilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        File.WriteAllText(SettingsFilePath, content, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
    }

    public string ReadRawSettingsFile()
    {
        return File.ReadAllText(SettingsFilePath);
    }

    public void Dispose()
    {
        if (!Directory.Exists(RootDirectory))
        {
            return;
        }

        try
        {
            Directory.Delete(RootDirectory, recursive: true);
        }
        catch
        {
            // Best-effort cleanup of temp directory.
        }
    }
}
