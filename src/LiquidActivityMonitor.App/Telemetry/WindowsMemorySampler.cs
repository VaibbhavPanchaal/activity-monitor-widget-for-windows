using System.ComponentModel;
using System.Runtime.InteropServices;
using LiquidActivityMonitor.Core.Telemetry;

namespace LiquidActivityMonitor.App.Telemetry;

/// <summary>
/// Samples physical memory usage and pressure level via GlobalMemoryStatusEx and GetPerformanceInfo.
/// </summary>
public sealed class WindowsMemorySampler : IMemorySampler
{
    private const double BytesPerGiB = 1_073_741_824.0;
    private const double BytesPerMiB = 1_048_576.0;

    public WindowsMemorySampler()
    {
    }

    public MemorySample Sample()
    {
        var memStatus = MemoryStatusEx.Create();
        if (!GlobalMemoryStatusEx(ref memStatus))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GlobalMemoryStatusEx failed.");
        }

        ulong totalPhys = memStatus.TotalPhys;
        ulong availPhys = memStatus.AvailPhys;
        ulong usedPhys = totalPhys >= availPhys ? totalPhys - availPhys : 0UL;

        ulong wiredBytes = 0UL;
        ulong swapUsedBytes = 0UL;

        var perfInfo = PerformanceInformation.Create();
        if (GetPerformanceInfo(out perfInfo, (uint)Marshal.SizeOf<PerformanceInformation>()))
        {
            ulong pageSize = (ulong)perfInfo.PageSize;
            ulong kernelNonPagedPages = (ulong)perfInfo.KernelNonpaged;
            ulong commitTotalPages = (ulong)perfInfo.CommitTotal;

            wiredBytes = kernelNonPagedPages * pageSize;
            ulong commitBytes = commitTotalPages * pageSize;
            swapUsedBytes = commitBytes > usedPhys ? commitBytes - usedPhys : 0UL;
        }

        ulong appBytes = usedPhys >= wiredBytes ? usedPhys - wiredBytes : 0UL;
        const ulong compressedBytes = 0UL;

        return ComputeFromBytes(totalPhys, usedPhys, appBytes, wiredBytes, compressedBytes, swapUsedBytes);
    }

    public static MemorySample ComputeFromBytes(
        ulong totalPhysBytes,
        ulong usedPhysBytes,
        ulong appBytes,
        ulong wiredBytes,
        ulong compressedBytes,
        ulong swapUsedBytes)
    {
        double totalGb = totalPhysBytes / BytesPerGiB;
        double usedGb = usedPhysBytes / BytesPerGiB;
        double percent = totalPhysBytes > 0UL
            ? Math.Clamp((usedPhysBytes / (double)totalPhysBytes) * 100.0, 0.0, 100.0)
            : 0.0;

        double appGb = appBytes / BytesPerGiB;
        double wiredGb = wiredBytes / BytesPerGiB;
        double compressedGb = compressedBytes / BytesPerGiB;
        double swapUsedMb = swapUsedBytes / BytesPerMiB;

        int pressureLevel = percent >= 85.0 ? 4 : (percent >= 70.0 ? 2 : 1);

        return new MemorySample(
            UsedGB: usedGb,
            TotalGB: totalGb,
            Percent: percent,
            AppGB: appGb,
            WiredGB: wiredGb,
            CompressedGB: compressedGb,
            SwapUsedMB: swapUsedMb,
            PressureLevel: pressureLevel);
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GlobalMemoryStatusEx(ref MemoryStatusEx lpBuffer);

    [DllImport("psapi.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetPerformanceInfo(out PerformanceInformation pPerformanceInformation, uint cb);

    [StructLayout(LayoutKind.Sequential)]
    internal struct MemoryStatusEx
    {
        public uint Length;
        public uint MemoryLoad;
        public ulong TotalPhys;
        public ulong AvailPhys;
        public ulong TotalPageFile;
        public ulong AvailPageFile;
        public ulong TotalVirtual;
        public ulong AvailVirtual;
        public ulong AvailExtendedVirtual;

        public static MemoryStatusEx Create() => new() { Length = (uint)Marshal.SizeOf<MemoryStatusEx>() };
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PerformanceInformation
    {
        public uint Cb;
        public nuint CommitTotal;
        public nuint CommitLimit;
        public nuint CommitPeak;
        public nuint PhysicalTotal;
        public nuint PhysicalAvailable;
        public nuint SystemCache;
        public nuint KernelTotal;
        public nuint KernelPaged;
        public nuint KernelNonpaged;
        public nuint PageSize;
        public uint HandleCount;
        public uint ProcessCount;
        public uint ThreadCount;

        public static PerformanceInformation Create() =>
            new() { Cb = (uint)Marshal.SizeOf<PerformanceInformation>() };
    }
}
