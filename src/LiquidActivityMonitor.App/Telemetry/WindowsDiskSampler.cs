using System.IO;
using LiquidActivityMonitor.Core.Telemetry;

namespace LiquidActivityMonitor.App.Telemetry;

/// <summary>
/// Samples system drive free/used/total storage in decimal GB (1,000,000,000 bytes).
/// </summary>
public sealed class WindowsDiskSampler : IDiskSampler
{
    private const double BytesPerDecimalGB = 1_000_000_000.0;

    public WindowsDiskSampler()
    {
    }

    public DiskSample Sample()
    {
        string? root = Path.GetPathRoot(Environment.SystemDirectory);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = @"C:\";
        }

        string driveLetter = root.TrimEnd('\\', '/');
        if (string.IsNullOrWhiteSpace(driveLetter))
        {
            driveLetter = "C:";
        }

        try
        {
            var drive = new DriveInfo(root);
            if (!drive.IsReady)
            {
                return ComputeFromBytes(0UL, 0UL, $"System ({driveLetter})");
            }

            ulong freeBytes = drive.AvailableFreeSpace > 0 ? (ulong)drive.AvailableFreeSpace : 0UL;
            ulong totalBytes = drive.TotalSize > 0 ? (ulong)drive.TotalSize : 0UL;
            string rawLabel = string.Empty;
            try
            {
                rawLabel = drive.VolumeLabel;
            }
            catch
            {
                // Some restricted or virtual volumes throw when reading VolumeLabel.
            }

            string label = string.IsNullOrWhiteSpace(rawLabel)
                ? $"System ({driveLetter})"
                : $"{rawLabel.Trim()} ({driveLetter})";

            return ComputeFromBytes(freeBytes, totalBytes, label);
        }
        catch
        {
            return ComputeFromBytes(0UL, 0UL, $"System ({driveLetter})");
        }
    }

    public static DiskSample ComputeFromBytes(ulong freeBytes, ulong totalBytes, string? volumeLabel)
    {
        double totalGb = totalBytes / BytesPerDecimalGB;
        double freeGb = freeBytes / BytesPerDecimalGB;
        double usedGb = Math.Max(0.0, totalGb - freeGb);
        double usedPercent = totalGb > 0.0
            ? Math.Clamp((usedGb / totalGb) * 100.0, 0.0, 100.0)
            : 0.0;

        string label = string.IsNullOrWhiteSpace(volumeLabel) ? "System" : volumeLabel.Trim();

        return new DiskSample(
            FreeGB: freeGb,
            UsedGB: usedGb,
            TotalGB: totalGb,
            UsedPercent: usedPercent,
            Label: label);
    }
}
