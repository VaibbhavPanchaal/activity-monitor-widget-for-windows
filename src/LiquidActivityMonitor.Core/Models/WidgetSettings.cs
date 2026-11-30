namespace LiquidActivityMonitor.Core.Models;

/// <summary>
/// Widget size presets matching macOS Standard Edition (Small -> Medium -> Large).
/// </summary>
public enum WidgetSizeMode
{
    Small = 0,
    Medium = 1,
    Large = 2
}

public static class WidgetSizeModeExtensions
{
    public static WidgetSizeMode Next(this WidgetSizeMode mode) => mode switch
    {
        WidgetSizeMode.Small => WidgetSizeMode.Medium,
        WidgetSizeMode.Medium => WidgetSizeMode.Large,
        WidgetSizeMode.Large => WidgetSizeMode.Small,
        _ => WidgetSizeMode.Large
    };

    public static string ToDisplayName(this WidgetSizeMode mode) => mode switch
    {
        WidgetSizeMode.Small => "Small",
        WidgetSizeMode.Medium => "Medium",
        WidgetSizeMode.Large => "Large",
        _ => "Large"
    };
}

/// <summary>
/// Glass tint modes matching macOS Standard Edition (Auto, Dark Frost, Light Frost).
/// </summary>
public enum GlassTintMode
{
    Auto = 0,
    DarkFrost = 1,
    LightFrost = 2
}

public static class GlassTintModeExtensions
{
    public static string ToDisplayName(this GlassTintMode mode) => mode switch
    {
        GlassTintMode.Auto => "Auto",
        GlassTintMode.DarkFrost => "Dark Frost",
        GlassTintMode.LightFrost => "Light Frost",
        _ => "Auto"
    };
}

/// <summary>
/// Persisted widget preferences.
/// </summary>
public sealed record WidgetSettings
{
    public WidgetSizeMode SizeMode { get; init; } = WidgetSizeMode.Large;
    public GlassTintMode GlassTint { get; init; } = GlassTintMode.Auto;
    public bool FloatOnTop { get; init; } = false;
    public bool HasCustomPosition { get; init; } = false;
    public double? CustomLeft { get; init; } = null;
    public double? CustomTop { get; init; } = null;
}
