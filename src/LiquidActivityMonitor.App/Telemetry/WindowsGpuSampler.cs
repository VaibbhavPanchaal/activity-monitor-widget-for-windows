using System.Runtime.InteropServices;
using LiquidActivityMonitor.Core.Telemetry;

namespace LiquidActivityMonitor.App.Telemetry;

/// <summary>
/// Tiered Windows GPU utilization and VRAM sampler:
/// 1) NVIDIA NVML (nvml.dll)
/// 2) LibreHardwareMonitorLib (0.9.6)
/// 3) Standard zero-admin DXGI (adapter name + VRAM) + PDH GPU Engine/Adapter Memory
/// 4) Clean "GPU Unavailable" fallback on headless/GPU-less hosts.
/// </summary>
public sealed unsafe class WindowsGpuSampler : IGpuSampler, IDisposable
{
    private const uint DxgiAdapterFlagSoftware = 2u;
    private const uint MicrosoftVendorId = 0x1414u;
    private const uint DxgiMemorySegmentGroupLocal = 0u;
    private const int DxgiErrorNotFound = unchecked((int)0x887A0002);

    private const uint PdhMoreData = 0x800007D2u;
    private const uint PdhFmtDouble = 0x00000200u;
    private const uint PdhFmtLarge = 0x00000400u;
    private const uint PdhCStatusValidData = 0u;
    private const uint PdhCStatusNewData = 1u;
    private const double BytesPerMiB = 1_048_576.0;

    private static readonly Guid IidDxgiFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");
    private static readonly Guid IidDxgiAdapter3 = new("645967A4-1392-4310-A798-8053CE3E93FD");

    private readonly NvmlNative _nvml;
    private readonly EnhancedSensorHost _sensorHost;
    private readonly bool _ownsResources;
    private readonly object _pdhGate = new();

    private nint _pdhQuery;
    private nint _pdhEngineCounter;
    private nint _pdhMemoryCounter;
    private bool _pdhPrimed;
    private bool _pdhUnavailable;
    private bool _disposed;

    public WindowsGpuSampler()
        : this(new NvmlNative(), new EnhancedSensorHost(), ownsResources: true)
    {
    }

    internal WindowsGpuSampler(
        NvmlNative? nvml,
        EnhancedSensorHost? sensorHost,
        bool ownsResources = false)
    {
        _nvml = nvml ?? new NvmlNative();
        _sensorHost = sensorHost ?? new EnhancedSensorHost();
        _ownsResources = ownsResources;
    }

    public GpuSample Sample()
    {
        if (_disposed)
        {
            return CreateUnavailableSample();
        }

        // Tier 1: NVIDIA NVML
        if (_nvml.TryQueryPrimaryGpu(out NvmlGpuSnapshot nvmlSnap))
        {
            double util = Math.Clamp(nvmlSnap.UtilizationPercent, 0.0, 100.0);
            string name = string.IsNullOrWhiteSpace(nvmlSnap.Name) ? "NVIDIA GPU" : nvmlSnap.Name;
            return new GpuSample(
                UtilizationPercent: util,
                SubMetricA: util,
                SubMetricB: nvmlSnap.MemoryControllerPercent,
                MemoryUsedMB: nvmlSnap.MemoryUsedMB,
                Name: name,
                GpuAvailable: true);
        }

        // Tier 2: LibreHardwareMonitorLib
        EnhancedSensorSnapshot sensorSnap = _sensorHost.Sample();
        if (sensorSnap.GpuSample is { GpuAvailable: true } lhmGpu)
        {
            return lhmGpu;
        }

        // Tier 3: Standard DXGI + PDH (zero-admin Windows 10/11)
        if (TryQueryDxgiPrimaryAdapter(out DxgiAdapterInfo adapter))
        {
            PdhGpuSnapshot pdhSnap = QueryPdhGpu(adapter.LuidLowPart, adapter.LuidHighPart);
            double? vramMb = pdhSnap.DedicatedMemoryUsedMB ?? adapter.DedicatedUsageMB;

            if (pdhSnap.OverallUtilizationPercent.HasValue)
            {
                return new GpuSample(
                    UtilizationPercent: pdhSnap.OverallUtilizationPercent.Value,
                    SubMetricA: pdhSnap.ThreeDUtilizationPercent ?? pdhSnap.OverallUtilizationPercent.Value,
                    SubMetricB: pdhSnap.SecondaryUtilizationPercent,
                    MemoryUsedMB: vramMb,
                    Name: adapter.Name,
                    GpuAvailable: true);
            }

            return new GpuSample(
                UtilizationPercent: 0.0,
                SubMetricA: null,
                SubMetricB: null,
                MemoryUsedMB: vramMb,
                Name: adapter.Name,
                GpuAvailable: true);
        }

        // Tier 4: Clean unavailable fallback (headless CI / no hardware adapter)
        return CreateUnavailableSample();
    }

    private static GpuSample CreateUnavailableSample() =>
        new(0.0, null, null, null, "GPU Unavailable", false);

    private static bool TryQueryDxgiPrimaryAdapter(out DxgiAdapterInfo bestAdapter)
    {
        bestAdapter = default;
        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        nint factoryPtr = 0;
        try
        {
            Guid factoryIid = IidDxgiFactory1;
            int hr = CreateDXGIFactory1(&factoryIid, &factoryPtr);
            if (hr < 0 || factoryPtr == 0)
            {
                return false;
            }

            // IDXGIFactory1::EnumAdapters1 is vtable slot 12.
            nint* factoryVtbl = *(nint**)factoryPtr;
            var enumAdapters1 = (delegate* unmanaged[Stdcall]<nint, uint, nint*, int>)factoryVtbl[12];

            ulong bestVramBytes = 0;
            bool found = false;

            for (uint index = 0; ; index++)
            {
                nint adapter1Ptr = 0;
                int enumHr = enumAdapters1(factoryPtr, index, &adapter1Ptr);
                if (enumHr == DxgiErrorNotFound || enumHr < 0 || adapter1Ptr == 0)
                {
                    break;
                }

                try
                {
                    // IDXGIAdapter1::GetDesc1 is vtable slot 10.
                    nint* adapterVtbl = *(nint**)adapter1Ptr;
                    var getDesc1 = (delegate* unmanaged[Stdcall]<nint, DxgiAdapterDesc1*, int>)adapterVtbl[10];

                    DxgiAdapterDesc1 desc = default;
                    if (getDesc1(adapter1Ptr, &desc) < 0)
                    {
                        continue;
                    }

                    if ((desc.Flags & DxgiAdapterFlagSoftware) != 0 || desc.VendorId == MicrosoftVendorId)
                    {
                        continue;
                    }

                    ulong dedicatedVramBytes = (ulong)desc.DedicatedVideoMemory;
                    double? vramUsedMb = TryQueryAdapter3VideoMemoryUsageMb(adapter1Ptr);
                    string name = ExtractAdapterDescription(&desc);

                    if (!found || dedicatedVramBytes > bestVramBytes)
                    {
                        found = true;
                        bestVramBytes = dedicatedVramBytes;
                        bestAdapter = new DxgiAdapterInfo(
                            Name: name,
                            LuidLowPart: desc.AdapterLuid.LowPart,
                            LuidHighPart: desc.AdapterLuid.HighPart,
                            DedicatedUsageMB: vramUsedMb);
                    }
                }
                finally
                {
                    Marshal.Release(adapter1Ptr);
                }
            }

            return found;
        }
        catch
        {
            return false;
        }
        finally
        {
            if (factoryPtr != 0)
            {
                Marshal.Release(factoryPtr);
            }
        }
    }

    private static double? TryQueryAdapter3VideoMemoryUsageMb(nint adapter1Ptr)
    {
        nint adapter3Ptr = 0;
        try
        {
            // IUnknown::QueryInterface is vtable slot 0.
            nint* vtbl = *(nint**)adapter1Ptr;
            var queryInterface = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, int>)vtbl[0];
            Guid adapter3Iid = IidDxgiAdapter3;
            if (queryInterface(adapter1Ptr, &adapter3Iid, &adapter3Ptr) < 0 || adapter3Ptr == 0)
            {
                return null;
            }

            // IDXGIAdapter3::QueryVideoMemoryInfo is vtable slot 14.
            nint* vtbl3 = *(nint**)adapter3Ptr;
            var queryVideoMemoryInfo = (delegate* unmanaged[Stdcall]<nint, uint, uint, DxgiQueryVideoMemoryInfo*, int>)vtbl3[14];
            DxgiQueryVideoMemoryInfo memInfo = default;
            if (queryVideoMemoryInfo(adapter3Ptr, 0u, DxgiMemorySegmentGroupLocal, &memInfo) < 0)
            {
                return null;
            }

            return memInfo.CurrentUsage / BytesPerMiB;
        }
        catch
        {
            return null;
        }
        finally
        {
            if (adapter3Ptr != 0)
            {
                Marshal.Release(adapter3Ptr);
            }
        }
    }

    private static string ExtractAdapterDescription(DxgiAdapterDesc1* desc)
    {
        var span = new ReadOnlySpan<char>(desc->Description, 128);
        int nullIndex = span.IndexOf('\0');
        ReadOnlySpan<char> trimmed = nullIndex >= 0 ? span[..nullIndex] : span;
        string name = new string(trimmed).Trim();
        return string.IsNullOrWhiteSpace(name) ? "Hardware GPU" : name;
    }

    private PdhGpuSnapshot QueryPdhGpu(uint luidLow, int luidHigh)
    {
        if (!OperatingSystem.IsWindows())
        {
            return default;
        }

        lock (_pdhGate)
        {
            if (_disposed || _pdhUnavailable)
            {
                return default;
            }

            if (!EnsurePdhQueryOpenedLocked())
            {
                return default;
            }

            try
            {
                if (PdhCollectQueryData(_pdhQuery) != 0u)
                {
                    return default;
                }

                if (!_pdhPrimed)
                {
                    _pdhPrimed = true;
                    return default;
                }

                List<(string Name, double Value)> engineItems = ReadPdhCounterDoubleArray(_pdhEngineCounter);
                (double? overallUtil, double? threeDUtil, double? secondaryUtil) =
                    AggregatePdhEngineItems(engineItems, luidLow, luidHigh);

                double? dedicatedMemMb = null;
                if (_pdhMemoryCounter != 0)
                {
                    List<(string Name, long Value)> memItems = ReadPdhCounterLargeArray(_pdhMemoryCounter);
                    dedicatedMemMb = AggregatePdhMemoryBytes(memItems, luidLow, luidHigh) is ulong bytes
                        ? bytes / BytesPerMiB
                        : null;
                }

                return new PdhGpuSnapshot(overallUtil, threeDUtil, secondaryUtil, dedicatedMemMb);
            }
            catch
            {
                return default;
            }
        }
    }

    private bool EnsurePdhQueryOpenedLocked()
    {
        if (_pdhQuery != 0)
        {
            return true;
        }

        try
        {
            if (PdhOpenQueryW(null, 0, out nint query) != 0u || query == 0)
            {
                _pdhUnavailable = true;
                return false;
            }

            if (PdhAddEnglishCounterW(query, @"\GPU Engine(*)\Utilization Percentage", 0, out nint engineCounter) != 0u ||
                engineCounter == 0)
            {
                PdhCloseQuery(query);
                _pdhUnavailable = true;
                return false;
            }

            nint memoryCounter = 0;
            if (PdhAddEnglishCounterW(query, @"\GPU Adapter Memory(*)\Dedicated Usage", 0, out nint memCounter) == 0u)
            {
                memoryCounter = memCounter;
            }

            _pdhQuery = query;
            _pdhEngineCounter = engineCounter;
            _pdhMemoryCounter = memoryCounter;
            return true;
        }
        catch
        {
            _pdhUnavailable = true;
            return false;
        }
    }

    private static List<(string Name, double Value)> ReadPdhCounterDoubleArray(nint counter)
    {
        var items = new List<(string Name, double Value)>();
        uint bufferSize = 0u;
        uint status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufferSize, out _, 0);
        if (status != PdhMoreData || bufferSize == 0u)
        {
            return items;
        }

        nint buffer = Marshal.AllocHGlobal(checked((int)bufferSize));
        try
        {
            status = PdhGetFormattedCounterArrayW(counter, PdhFmtDouble, ref bufferSize, out uint itemCount, buffer);
            if (status != 0u || itemCount == 0u)
            {
                return items;
            }

            var ptr = (PdhFmtCounterValueItemW*)buffer;
            for (uint i = 0; i < itemCount; i++)
            {
                PdhFmtCounterValueItemW item = ptr[i];
                if (item.FmtValue.CStatus is not (PdhCStatusValidData or PdhCStatusNewData))
                {
                    continue;
                }

                string? name = Marshal.PtrToStringUni(item.SzName);
                double val = item.FmtValue.DoubleValue;
                if (!string.IsNullOrWhiteSpace(name) && double.IsFinite(val))
                {
                    items.Add((name, val));
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return items;
    }

    private static List<(string Name, long Value)> ReadPdhCounterLargeArray(nint counter)
    {
        var items = new List<(string Name, long Value)>();
        uint bufferSize = 0u;
        uint status = PdhGetFormattedCounterArrayW(counter, PdhFmtLarge, ref bufferSize, out _, 0);
        if (status != PdhMoreData || bufferSize == 0u)
        {
            return items;
        }

        nint buffer = Marshal.AllocHGlobal(checked((int)bufferSize));
        try
        {
            status = PdhGetFormattedCounterArrayW(counter, PdhFmtLarge, ref bufferSize, out uint itemCount, buffer);
            if (status != 0u || itemCount == 0u)
            {
                return items;
            }

            var ptr = (PdhFmtCounterValueItemW*)buffer;
            for (uint i = 0; i < itemCount; i++)
            {
                PdhFmtCounterValueItemW item = ptr[i];
                if (item.FmtValue.CStatus is not (PdhCStatusValidData or PdhCStatusNewData))
                {
                    continue;
                }

                string? name = Marshal.PtrToStringUni(item.SzName);
                if (!string.IsNullOrWhiteSpace(name) && item.FmtValue.LargeValue >= 0)
                {
                    items.Add((name, item.FmtValue.LargeValue));
                }
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }

        return items;
    }

    internal static (double? OverallUtilization, double? ThreeDUtilization, double? SecondaryUtilization)
        AggregatePdhEngineItems(IReadOnlyList<(string Name, double Value)> items, uint luidLow, int luidHigh)
    {
        if (items.Count == 0)
        {
            return (null, null, null);
        }

        string? luidTag = (luidLow != 0u || luidHigh != 0)
            ? $"luid_0x{luidHigh:X8}_0x{luidLow:X8}"
            : null;

        var totalsByEngine = new Dictionary<string, double>(StringComparer.OrdinalIgnoreCase);

        foreach ((string name, double value) in items)
        {
            if (luidTag is not null &&
                name.Contains("luid_", StringComparison.OrdinalIgnoreCase) &&
                !name.Contains(luidTag, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!double.IsFinite(value) || value < 0.0)
            {
                continue;
            }

            string engineType = ExtractEngineType(name);
            totalsByEngine.TryGetValue(engineType, out double existing);
            totalsByEngine[engineType] = existing + value;
        }

        if (totalsByEngine.Count == 0)
        {
            return (null, null, null);
        }

        double maxOverall = 0.0;
        double? threeD = null;
        double? secondaryMax = null;

        foreach ((string engineType, double rawSum) in totalsByEngine)
        {
            double clamped = Math.Clamp(rawSum, 0.0, 100.0);
            if (clamped > maxOverall)
            {
                maxOverall = clamped;
            }

            if (engineType.Equals("3D", StringComparison.OrdinalIgnoreCase))
            {
                threeD = clamped;
            }
            else if (engineType.Contains("Video", StringComparison.OrdinalIgnoreCase) ||
                     engineType.Equals("Copy", StringComparison.OrdinalIgnoreCase) ||
                     engineType.Equals("Compute", StringComparison.OrdinalIgnoreCase))
            {
                if (!secondaryMax.HasValue || clamped > secondaryMax.Value)
                {
                    secondaryMax = clamped;
                }
            }
        }

        return (maxOverall, threeD, secondaryMax);
    }

    internal static ulong? AggregatePdhMemoryBytes(
        IReadOnlyList<(string Name, long Value)> items,
        uint luidLow,
        int luidHigh)
    {
        if (items.Count == 0)
        {
            return null;
        }

        string? luidTag = (luidLow != 0u || luidHigh != 0)
            ? $"luid_0x{luidHigh:X8}_0x{luidLow:X8}"
            : null;

        ulong? maxBytes = null;
        foreach ((string name, long value) in items)
        {
            if (value < 0)
            {
                continue;
            }

            if (luidTag is not null &&
                name.Contains("luid_", StringComparison.OrdinalIgnoreCase) &&
                !name.Contains(luidTag, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ulong uVal = (ulong)value;
            if (!maxBytes.HasValue || uVal > maxBytes.Value)
            {
                maxBytes = uVal;
            }
        }

        return maxBytes;
    }

    private static string ExtractEngineType(string instanceName)
    {
        const string marker = "engtype_";
        int idx = instanceName.LastIndexOf(marker, StringComparison.OrdinalIgnoreCase);
        if (idx < 0)
        {
            return "Other";
        }

        string tail = instanceName[(idx + marker.Length)..].Trim();
        return string.IsNullOrEmpty(tail) ? "Other" : tail;
    }

    public void Dispose()
    {
        lock (_pdhGate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            if (_pdhQuery != 0)
            {
                try
                {
                    PdhCloseQuery(_pdhQuery);
                }
                catch
                {
                    // Ignore PDH cleanup failures.
                }

                _pdhQuery = 0;
                _pdhEngineCounter = 0;
                _pdhMemoryCounter = 0;
            }
        }

        if (_ownsResources)
        {
            _sensorHost.Dispose();
            _nvml.Dispose();
        }
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(Guid* riid, nint* ppFactory);

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhOpenQueryW(string? szDataSource, nuint dwUserData, out nint phQuery);

    [DllImport("pdh.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    private static extern uint PdhAddEnglishCounterW(
        nint hQuery,
        string szFullCounterPath,
        nuint dwUserData,
        out nint phCounter);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCollectQueryData(nint hQuery);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhGetFormattedCounterArrayW(
        nint hCounter,
        uint dwFormat,
        ref uint lpdwBufferSize,
        out uint lpdwItemCount,
        nint itemBuffer);

    [DllImport("pdh.dll", ExactSpelling = true)]
    private static extern uint PdhCloseQuery(nint hQuery);

    private readonly record struct DxgiAdapterInfo(
        string Name,
        uint LuidLowPart,
        int LuidHighPart,
        double? DedicatedUsageMB);

    private readonly record struct PdhGpuSnapshot(
        double? OverallUtilizationPercent,
        double? ThreeDUtilizationPercent,
        double? SecondaryUtilizationPercent,
        double? DedicatedMemoryUsedMB);

    [StructLayout(LayoutKind.Sequential)]
    internal struct Luid
    {
        public uint LowPart;
        public int HighPart;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct DxgiAdapterDesc1
    {
        public fixed char Description[128];
        public uint VendorId;
        public uint DeviceId;
        public uint SubSysId;
        public uint Revision;
        public nuint DedicatedVideoMemory;
        public nuint DedicatedSystemMemory;
        public nuint SharedSystemMemory;
        public Luid AdapterLuid;
        public uint Flags;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct DxgiQueryVideoMemoryInfo
    {
        public ulong Budget;
        public ulong CurrentUsage;
        public ulong AvailableForReservation;
        public ulong CurrentReservation;
    }

    [StructLayout(LayoutKind.Explicit, Size = 16)]
    internal struct PdhFmtCounterValue
    {
        [FieldOffset(0)]
        public uint CStatus;

        [FieldOffset(8)]
        public int LongValue;

        [FieldOffset(8)]
        public double DoubleValue;

        [FieldOffset(8)]
        public long LargeValue;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct PdhFmtCounterValueItemW
    {
        public nint SzName;
        public PdhFmtCounterValue FmtValue;
    }
}
