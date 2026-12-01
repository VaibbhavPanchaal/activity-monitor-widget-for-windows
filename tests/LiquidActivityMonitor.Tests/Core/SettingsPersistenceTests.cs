using System.IO;
using LiquidActivityMonitor.Core.Models;
using LiquidActivityMonitor.Core.Settings;
using Xunit;

namespace LiquidActivityMonitor.Tests.Core;

public sealed class SettingsPersistenceTests : IDisposable
{
    private readonly string _tempRoot;

    public SettingsPersistenceTests()
    {
        _tempRoot = Path.Combine(Path.GetTempPath(), $"LiquidActivityMonitor_Tests_{Guid.NewGuid():N}");
    }

    public void Dispose()
    {
        if (Directory.Exists(_tempRoot))
        {
            try
            {
                Directory.Delete(_tempRoot, recursive: true);
            }
            catch
            {
                // Best-effort cleanup.
            }
        }
    }

    [Fact]
    public void Load_MissingFile_ReturnsDefaultSettings()
    {
        string path = Path.Combine(_tempRoot, "missing.json");
        var store = new JsonSettingsStore(path);

        WidgetSettings loaded = store.Load();

        Assert.Equal(WidgetSizeMode.Large, loaded.SizeMode);
        Assert.Equal(GlassTintMode.Auto, loaded.GlassTint);
        Assert.False(loaded.FloatOnTop);
        Assert.False(loaded.HasCustomPosition);
        Assert.Null(loaded.CustomLeft);
        Assert.Null(loaded.CustomTop);
    }

    [Theory]
    [InlineData(WidgetSizeMode.Small, GlassTintMode.Auto, false, false)]
    [InlineData(WidgetSizeMode.Medium, GlassTintMode.DarkFrost, true, true)]
    [InlineData(WidgetSizeMode.Large, GlassTintMode.LightFrost, true, false)]
    public void SaveAndLoad_AllEnumCombinations_RoundTripAccurately(
        WidgetSizeMode sizeMode,
        GlassTintMode glassTint,
        bool floatOnTop,
        bool hasCustomPos)
    {
        string path = Path.Combine(_tempRoot, "nested", "settings.json");
        var store = new JsonSettingsStore(path);

        var input = new WidgetSettings
        {
            SizeMode = sizeMode,
            GlassTint = glassTint,
            FloatOnTop = floatOnTop,
            HasCustomPosition = hasCustomPos,
            CustomLeft = hasCustomPos ? 120.5 : null,
            CustomTop = hasCustomPos ? 48.0 : null
        };

        store.Save(input);
        WidgetSettings loaded = store.Load();

        Assert.Equal(input, loaded);
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(path)!, "*.tmp"));
    }

    [Theory]
    [InlineData("{bad")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("null")]
    public void Load_CorruptOrEmptyJson_ReturnsDefaultsWithoutThrowing(string content)
    {
        Directory.CreateDirectory(_tempRoot);
        string path = Path.Combine(_tempRoot, "corrupt.json");
        File.WriteAllText(path, content);

        var store = new JsonSettingsStore(path);
        WidgetSettings loaded = store.Load();

        Assert.Equal(WidgetSizeMode.Large, loaded.SizeMode);
        Assert.Equal(GlassTintMode.Auto, loaded.GlassTint);
        Assert.False(loaded.FloatOnTop);
        Assert.False(loaded.HasCustomPosition);
    }

    [Fact]
    public void Load_UnknownEnumStrings_FallbackGracefullyWithoutLosingValidFields()
    {
        Directory.CreateDirectory(_tempRoot);
        string path = Path.Combine(_tempRoot, "unknown_enum.json");
        File.WriteAllText(path, """
            {
              "sizeMode": "Giant",
              "glassTint": "Neon",
              "floatOnTop": true,
              "hasCustomPosition": true
            }
            """);

        var store = new JsonSettingsStore(path);
        WidgetSettings loaded = store.Load();

        Assert.Equal(WidgetSizeMode.Large, loaded.SizeMode);
        Assert.Equal(GlassTintMode.Auto, loaded.GlassTint);
        Assert.True(loaded.FloatOnTop);
        Assert.True(loaded.HasCustomPosition);
    }

    [Fact]
    public void Load_NullEnumProperties_FallbackToDefaultsWithoutLosingSiblingFields()
    {
        Directory.CreateDirectory(_tempRoot);
        string path = Path.Combine(_tempRoot, "null_enum.json");
        File.WriteAllText(path, """
            {
              "sizeMode": null,
              "glassTint": null,
              "floatOnTop": true,
              "hasCustomPosition": true,
              "customLeft": 320.5,
              "customTop": 44.0
            }
            """);

        var store = new JsonSettingsStore(path);
        WidgetSettings loaded = store.Load();

        Assert.Equal(WidgetSizeMode.Large, loaded.SizeMode);
        Assert.Equal(GlassTintMode.Auto, loaded.GlassTint);
        Assert.True(loaded.FloatOnTop);
        Assert.True(loaded.HasCustomPosition);
        Assert.Equal(320.5, loaded.CustomLeft);
        Assert.Equal(44.0, loaded.CustomTop);
    }

    [Fact]
    public void Load_SingleNullEnumProperty_PreservesOtherValidEnumAndSiblingFields()
    {
        Directory.CreateDirectory(_tempRoot);
        string path = Path.Combine(_tempRoot, "single_null_enum.json");
        File.WriteAllText(path, """
            {
              "sizeMode": null,
              "glassTint": "Dark Frost",
              "floatOnTop": true
            }
            """);

        var store = new JsonSettingsStore(path);
        WidgetSettings loaded = store.Load();

        Assert.Equal(WidgetSizeMode.Large, loaded.SizeMode);
        Assert.Equal(GlassTintMode.DarkFrost, loaded.GlassTint);
        Assert.True(loaded.FloatOnTop);
    }

    [Fact]
    public void Load_CompactEnumNames_ParseCaseInsensitively()
    {
        Directory.CreateDirectory(_tempRoot);
        string path = Path.Combine(_tempRoot, "compact_enum.json");
        File.WriteAllText(path, """
            {
              "sizeMode": "small",
              "glassTint": "darkfrost"
            }
            """);

        var store = new JsonSettingsStore(path);
        WidgetSettings loaded = store.Load();

        Assert.Equal(WidgetSizeMode.Small, loaded.SizeMode);
        Assert.Equal(GlassTintMode.DarkFrost, loaded.GlassTint);
    }

    [Fact]
    public void Save_OverwriteMultipleTimes_LeavesZeroTempFiles()
    {
        string dir = Path.Combine(_tempRoot, "atomic");
        string path = Path.Combine(dir, "settings.json");
        var store = new JsonSettingsStore(path);

        store.Save(new WidgetSettings { SizeMode = WidgetSizeMode.Small, FloatOnTop = true });
        store.Save(new WidgetSettings { SizeMode = WidgetSizeMode.Medium, GlassTint = GlassTintMode.DarkFrost });

        WidgetSettings loaded = store.Load();
        Assert.Equal(WidgetSizeMode.Medium, loaded.SizeMode);
        Assert.Equal(GlassTintMode.DarkFrost, loaded.GlassTint);
        Assert.False(loaded.FloatOnTop);
        Assert.Empty(Directory.GetFiles(dir, "*.tmp"));
    }

    [Fact]
    public void GetDefaultSettingsPath_TargetsLiquidActivityMonitorUnderLocalAppData()
    {
        string defaultPath = JsonSettingsStore.GetDefaultSettingsPath();
        string expectedSuffix = Path.Combine("LiquidActivityMonitor", "settings.json");

        Assert.EndsWith(expectedSuffix, defaultPath, StringComparison.Ordinal);
        Assert.Equal(defaultPath, new JsonSettingsStore().FilePath);
    }
}
