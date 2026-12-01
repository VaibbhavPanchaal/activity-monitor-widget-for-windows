using System.Runtime.InteropServices;
using LiquidActivityMonitor.App.Telemetry;
using Xunit;

namespace LiquidActivityMonitor.Tests.Integration;

public sealed unsafe class WindowsStructLayoutTests
{
    [Fact]
    public void MemoryStatusEx_MatchesWin32X64Layout()
    {
        Assert.Equal(64, sizeof(WindowsMemorySampler.MemoryStatusEx));
        Assert.Equal(64, Marshal.SizeOf<WindowsMemorySampler.MemoryStatusEx>());
        Assert.Equal(64u, WindowsMemorySampler.MemoryStatusEx.Create().Length);
    }

    [Fact]
    public void PerformanceInformation_MatchesWin32X64Layout()
    {
        Assert.Equal(8, IntPtr.Size);
        Assert.Equal(104, sizeof(WindowsMemorySampler.PerformanceInformation));
        Assert.Equal(104, Marshal.SizeOf<WindowsMemorySampler.PerformanceInformation>());
        Assert.Equal(104u, WindowsMemorySampler.PerformanceInformation.Create().Cb);
    }

    [Fact]
    public void SystemPowerStatus_MatchesWin32Layout()
    {
        Assert.Equal(12, sizeof(WindowsThermalBatterySampler.SystemPowerStatus));
        Assert.Equal(12, Marshal.SizeOf<WindowsThermalBatterySampler.SystemPowerStatus>());
    }

    [Fact]
    public void MibIfRow2_MatchesWin32X64LayoutAndOffsets()
    {
        Assert.Equal(8, IntPtr.Size);
        Assert.Equal(1352, sizeof(WindowsNetworkSampler.MibIfRow2));

        WindowsNetworkSampler.MibIfRow2 row = default;
        byte* basePtr = (byte*)&row;

        long flagsOffset = (byte*)&row.InterfaceAndOperStatusFlags - basePtr;
        long operStatusOffset = (byte*)&row.OperStatus - basePtr;
        long inOctetsOffset = (byte*)&row.InOctets - basePtr;
        long outOctetsOffset = (byte*)&row.OutOctets - basePtr;

        Assert.Equal(1152L, flagsOffset);
        Assert.Equal(1156L, operStatusOffset);
        Assert.Equal(1208L, inOctetsOffset);
        Assert.Equal(1280L, outOctetsOffset);
    }

    [Fact]
    public void NvmlStructs_MatchX64AbiAndVersionTag()
    {
        Assert.Equal(8, sizeof(NvmlNative.NvmlUtilization));
        Assert.Equal(24, sizeof(NvmlNative.NvmlMemory));
        Assert.Equal(40, sizeof(NvmlNative.NvmlMemoryV2));
        Assert.Equal(0x02000028u, NvmlNative.NvmlMemoryV2.Create().Version);

        NvmlNative.NvmlMemoryV2 v2 = default;
        byte* basePtr = (byte*)&v2;
        Assert.Equal(0L, (byte*)&v2.Version - basePtr);
        Assert.Equal(8L, (byte*)&v2.Total - basePtr);
        Assert.Equal(16L, (byte*)&v2.Reserved - basePtr);
        Assert.Equal(24L, (byte*)&v2.Free - basePtr);
        Assert.Equal(32L, (byte*)&v2.Used - basePtr);
    }

    [Fact]
    public void DxgiAndPdhStructs_MatchWin32X64LayoutAndOffsets()
    {
        Assert.Equal(8, IntPtr.Size);
        Assert.Equal(312, sizeof(WindowsGpuSampler.DxgiAdapterDesc1));
        Assert.Equal(32, sizeof(WindowsGpuSampler.DxgiQueryVideoMemoryInfo));
        Assert.Equal(24, sizeof(WindowsGpuSampler.PdhFmtCounterValueItemW));

        WindowsGpuSampler.PdhFmtCounterValueItemW item = default;
        byte* basePtr = (byte*)&item;
        Assert.Equal(0L, (byte*)&item.SzName - basePtr);
        Assert.Equal(8L, (byte*)&item.FmtValue.CStatus - basePtr);
        Assert.Equal(16L, (byte*)&item.FmtValue.DoubleValue - basePtr);
        Assert.Equal(16L, (byte*)&item.FmtValue.LargeValue - basePtr);
    }
}
