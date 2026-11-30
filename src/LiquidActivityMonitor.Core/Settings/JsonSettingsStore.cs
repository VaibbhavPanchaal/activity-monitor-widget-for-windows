using System.Text.Json;
using System.Text.Json.Serialization;
using LiquidActivityMonitor.Core.Models;

namespace LiquidActivityMonitor.Core.Settings;

/// <summary>
/// Persists WidgetSettings as UTF-8 JSON with atomic write+move and tolerant fallback on corrupt input.
/// </summary>
public sealed class JsonSettingsStore : ISettingsStore
{
    private static readonly JsonSerializerOptions SerializerOptions = CreateSerializerOptions();

    public string FilePath { get; }

    public JsonSettingsStore()
        : this(GetDefaultSettingsPath())
    {
    }

    public JsonSettingsStore(string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);
        FilePath = filePath;
    }

    public static string GetDefaultSettingsPath()
    {
        string localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        return Path.Combine(localAppData, "LiquidActivityMonitor", "settings.json");
    }

    public WidgetSettings Load()
    {
        try
        {
            if (!File.Exists(FilePath))
            {
                return new WidgetSettings();
            }

            string json = File.ReadAllText(FilePath);
            if (string.IsNullOrWhiteSpace(json))
            {
                return new WidgetSettings();
            }

            return JsonSerializer.Deserialize<WidgetSettings>(json, SerializerOptions)
                   ?? new WidgetSettings();
        }
        catch (Exception ex) when (ex is JsonException or IOException or UnauthorizedAccessException or NotSupportedException)
        {
            return new WidgetSettings();
        }
    }

    public void Save(WidgetSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);

        string? directory = Path.GetDirectoryName(FilePath);
        if (!string.IsNullOrEmpty(directory))
        {
            Directory.CreateDirectory(directory);
        }

        string tempPath = $"{FilePath}.{Guid.NewGuid():N}.tmp";
        try
        {
            using (var stream = new FileStream(tempPath, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            {
                JsonSerializer.Serialize(stream, settings, SerializerOptions);
                stream.Flush(flushToDisk: true);
            }

            File.Move(tempPath, FilePath, overwrite: true);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                try
                {
                    File.Delete(tempPath);
                }
                catch
                {
                    // Best-effort cleanup of orphaned temp file.
                }
            }
        }
    }

    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
            WriteIndented = true,
            AllowTrailingCommas = true,
            ReadCommentHandling = JsonCommentHandling.Skip
        };
        options.Converters.Add(new TolerantWidgetSizeModeConverter());
        options.Converters.Add(new TolerantGlassTintModeConverter());
        return options;
    }

    private sealed class TolerantWidgetSizeModeConverter : JsonConverter<WidgetSizeMode>
    {
        public override bool HandleNull => true;

        public override WidgetSizeMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return WidgetSizeMode.Large;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
                string? raw = reader.GetString()?.Trim();
                if (string.Equals(raw, "Small", StringComparison.OrdinalIgnoreCase))
                {
                    return WidgetSizeMode.Small;
                }

                if (string.Equals(raw, "Medium", StringComparison.OrdinalIgnoreCase))
                {
                    return WidgetSizeMode.Medium;
                }

                if (string.Equals(raw, "Large", StringComparison.OrdinalIgnoreCase))
                {
                    return WidgetSizeMode.Large;
                }

                return WidgetSizeMode.Large;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num) && Enum.IsDefined(typeof(WidgetSizeMode), num))
            {
                return (WidgetSizeMode)num;
            }

            reader.Skip();
            return WidgetSizeMode.Large;
        }

        public override void Write(Utf8JsonWriter writer, WidgetSizeMode value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.ToDisplayName());
        }
    }

    private sealed class TolerantGlassTintModeConverter : JsonConverter<GlassTintMode>
    {
        public override bool HandleNull => true;

        public override GlassTintMode Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.Null)
            {
                return GlassTintMode.Auto;
            }

            if (reader.TokenType == JsonTokenType.String)
            {
                string normalized = (reader.GetString() ?? string.Empty).Replace(" ", string.Empty).Trim();
                if (string.Equals(normalized, "Auto", StringComparison.OrdinalIgnoreCase))
                {
                    return GlassTintMode.Auto;
                }

                if (string.Equals(normalized, "DarkFrost", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalized, "Dark", StringComparison.OrdinalIgnoreCase))
                {
                    return GlassTintMode.DarkFrost;
                }

                if (string.Equals(normalized, "LightFrost", StringComparison.OrdinalIgnoreCase) ||
                    string.Equals(normalized, "Light", StringComparison.OrdinalIgnoreCase))
                {
                    return GlassTintMode.LightFrost;
                }

                return GlassTintMode.Auto;
            }

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int num) && Enum.IsDefined(typeof(GlassTintMode), num))
            {
                return (GlassTintMode)num;
            }

            reader.Skip();
            return GlassTintMode.Auto;
        }

        public override void Write(Utf8JsonWriter writer, GlassTintMode value, JsonSerializerOptions options)
        {
            writer.WriteStringValue(value.ToDisplayName());
        }
    }
}
