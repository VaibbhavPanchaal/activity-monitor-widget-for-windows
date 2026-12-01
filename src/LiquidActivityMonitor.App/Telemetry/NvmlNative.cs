using System.IO;
using System.Runtime.InteropServices;
using System.Text;

namespace LiquidActivityMonitor.App.Telemetry;

internal readonly record struct NvmlGpuSnapshot(
    string Name,
    double UtilizationPercent,
    double? MemoryControllerPercent,
    double? MemoryUsedMB,
    double? TemperatureCelsius);

/// <summary>
/// Safe dynamic loader for NVIDIA Management Library (nvml.dll).
/// Degrades cleanly when NVIDIA drivers or nvml.dll are absent.
/// </summary>
internal sealed unsafe class NvmlNative : IDisposable
{
    internal const int NvmlSuccess = 0;
    internal const uint NvmlTemperatureGpu = 0u;
    internal const uint NvmlMemoryV2Version = 0x02000028u;
    private const double BytesPerMiB = 1_048_576.0;

    private readonly object _gate = new();
    private nint _libHandle;
    private bool _initialized;
    private bool _unavailable;
    private bool _disposed;

    private delegate* unmanaged[Cdecl]<int> _nvmlInitV2;
    private delegate* unmanaged[Cdecl]<int> _nvmlShutdown;
    private delegate* unmanaged[Cdecl]<uint*, int> _nvmlDeviceGetCountV2;
    private delegate* unmanaged[Cdecl]<uint, nint*, int> _nvmlDeviceGetHandleByIndexV2;
    private delegate* unmanaged[Cdecl]<nint, byte*, uint, int> _nvmlDeviceGetName;
    private delegate* unmanaged[Cdecl]<nint, NvmlUtilization*, int> _nvmlDeviceGetUtilizationRates;
    private delegate* unmanaged[Cdecl]<nint, NvmlMemory*, int> _nvmlDeviceGetMemoryInfo;
    private delegate* unmanaged[Cdecl]<nint, NvmlMemoryV2*, int> _nvmlDeviceGetMemoryInfoV2;
    private delegate* unmanaged[Cdecl]<nint, uint, uint*, int> _nvmlDeviceGetTemperature;

    public bool TryQueryPrimaryGpu(out NvmlGpuSnapshot snapshot)
    {
        snapshot = default;

        lock (_gate)
        {
            if (!EnsureInitializedLocked())
            {
                return false;
            }

            uint deviceCount = 0;
            if (_nvmlDeviceGetCountV2(&deviceCount) != NvmlSuccess || deviceCount == 0)
            {
                return false;
            }

            NvmlGpuSnapshot? best = null;
            for (uint index = 0; index < deviceCount; index++)
            {
                nint device = 0;
                if (_nvmlDeviceGetHandleByIndexV2(index, &device) != NvmlSuccess || device == 0)
                {
                    continue;
                }

                NvmlUtilization utilization = default;
                if (_nvmlDeviceGetUtilizationRates(device, &utilization) != NvmlSuccess)
                {
                    continue;
                }

                string name = ReadDeviceName(device);
                double? memoryUsedMb = ReadMemoryUsedMb(device);
                double? tempC = ReadTemperatureCelsius(device);

                var candidate = new NvmlGpuSnapshot(
                    Name: name,
                    UtilizationPercent: Math.Clamp((double)utilization.Gpu, 0.0, 100.0),
                    MemoryControllerPercent: Math.Clamp((double)utilization.Memory, 0.0, 100.0),
                    MemoryUsedMB: memoryUsedMb,
                    TemperatureCelsius: tempC);

                if (best is null || candidate.UtilizationPercent > best.Value.UtilizationPercent)
                {
                    best = candidate;
                }
            }

            if (best is null)
            {
                return false;
            }

            snapshot = best.Value;
            return true;
        }
    }

    private bool EnsureInitializedLocked()
    {
        if (_disposed || _unavailable)
        {
            return false;
        }

        if (_initialized)
        {
            return true;
        }

        if (!OperatingSystem.IsWindows())
        {
            _unavailable = true;
            return false;
        }

        if (!TryLoadLibrary(out nint handle))
        {
            _unavailable = true;
            return false;
        }

        if (!TryResolveExports(handle))
        {
            NativeLibrary.Free(handle);
            _unavailable = true;
            return false;
        }

        try
        {
            if (_nvmlInitV2() != NvmlSuccess)
            {
                NativeLibrary.Free(handle);
                ClearExports();
                _unavailable = true;
                return false;
            }
        }
        catch
        {
            NativeLibrary.Free(handle);
            ClearExports();
            _unavailable = true;
            return false;
        }

        _libHandle = handle;
        _initialized = true;
        return true;
    }

    private static bool TryLoadLibrary(out nint handle)
    {
        foreach (string candidate in GetCandidateLibraryPaths())
        {
            if (NativeLibrary.TryLoad(candidate, out handle))
            {
                return true;
            }
        }

        handle = 0;
        return false;
    }

    private static IEnumerable<string> GetCandidateLibraryPaths()
    {
        string? programFiles64 = Environment.GetEnvironmentVariable("ProgramW6432");
        if (string.IsNullOrWhiteSpace(programFiles64))
        {
            programFiles64 = Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles);
        }

        if (!string.IsNullOrWhiteSpace(programFiles64))
        {
            yield return Path.Combine(programFiles64, "NVIDIA Corporation", "NVSMI", "nvml.dll");
        }

        if (!string.IsNullOrWhiteSpace(Environment.SystemDirectory))
        {
            yield return Path.Combine(Environment.SystemDirectory, "nvml.dll");
        }

        yield return "nvml.dll";
    }

    private bool TryResolveExports(nint handle)
    {
        if (!NativeLibrary.TryGetExport(handle, "nvmlInit_v2", out nint initPtr) ||
            !NativeLibrary.TryGetExport(handle, "nvmlShutdown", out nint shutdownPtr) ||
            !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetCount_v2", out nint countPtr) ||
            !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetHandleByIndex_v2", out nint handlePtr) ||
            !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetName", out nint namePtr) ||
            !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetUtilizationRates", out nint utilPtr) ||
            !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetMemoryInfo", out nint memPtr) ||
            !NativeLibrary.TryGetExport(handle, "nvmlDeviceGetTemperature", out nint tempPtr))
        {
            return false;
        }

        _nvmlInitV2 = (delegate* unmanaged[Cdecl]<int>)initPtr;
        _nvmlShutdown = (delegate* unmanaged[Cdecl]<int>)shutdownPtr;
        _nvmlDeviceGetCountV2 = (delegate* unmanaged[Cdecl]<uint*, int>)countPtr;
        _nvmlDeviceGetHandleByIndexV2 = (delegate* unmanaged[Cdecl]<uint, nint*, int>)handlePtr;
        _nvmlDeviceGetName = (delegate* unmanaged[Cdecl]<nint, byte*, uint, int>)namePtr;
        _nvmlDeviceGetUtilizationRates = (delegate* unmanaged[Cdecl]<nint, NvmlUtilization*, int>)utilPtr;
        _nvmlDeviceGetMemoryInfo = (delegate* unmanaged[Cdecl]<nint, NvmlMemory*, int>)memPtr;
        _nvmlDeviceGetTemperature = (delegate* unmanaged[Cdecl]<nint, uint, uint*, int>)tempPtr;

        if (NativeLibrary.TryGetExport(handle, "nvmlDeviceGetMemoryInfo_v2", out nint memV2Ptr))
        {
            _nvmlDeviceGetMemoryInfoV2 = (delegate* unmanaged[Cdecl]<nint, NvmlMemoryV2*, int>)memV2Ptr;
        }

        return true;
    }

    private void ClearExports()
    {
        _nvmlInitV2 = null;
        _nvmlShutdown = null;
        _nvmlDeviceGetCountV2 = null;
        _nvmlDeviceGetHandleByIndexV2 = null;
        _nvmlDeviceGetName = null;
        _nvmlDeviceGetUtilizationRates = null;
        _nvmlDeviceGetMemoryInfo = null;
        _nvmlDeviceGetMemoryInfoV2 = null;
        _nvmlDeviceGetTemperature = null;
    }

    private string ReadDeviceName(nint device)
    {
        Span<byte> buffer = stackalloc byte[128];
        buffer.Clear();

        fixed (byte* ptr = buffer)
        {
            if (_nvmlDeviceGetName(device, ptr, (uint)buffer.Length) != NvmlSuccess)
            {
                return "NVIDIA GPU";
            }
        }

        int nullIndex = buffer.IndexOf((byte)0);
        ReadOnlySpan<byte> slice = nullIndex >= 0 ? buffer[..nullIndex] : buffer;
        string decoded = Encoding.UTF8.GetString(slice).Trim();
        return string.IsNullOrWhiteSpace(decoded) ? "NVIDIA GPU" : decoded;
    }

    private double? ReadMemoryUsedMb(nint device)
    {
        if (_nvmlDeviceGetMemoryInfoV2 is not null)
        {
            NvmlMemoryV2 memV2 = NvmlMemoryV2.Create();
            if (_nvmlDeviceGetMemoryInfoV2(device, &memV2) == NvmlSuccess)
            {
                return memV2.Used / BytesPerMiB;
            }
        }

        NvmlMemory mem = default;
        if (_nvmlDeviceGetMemoryInfo(device, &mem) == NvmlSuccess)
        {
            return mem.Used / BytesPerMiB;
        }

        return null;
    }

    private double? ReadTemperatureCelsius(nint device)
    {
        uint tempC = 0;
        if (_nvmlDeviceGetTemperature(device, NvmlTemperatureGpu, &tempC) == NvmlSuccess &&
            tempC is > 0 and < 150)
        {
            return tempC;
        }

        return null;
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            if (_initialized && _nvmlShutdown is not null)
            {
                try
                {
                    _nvmlShutdown();
                }
                catch
                {
                    // Ignore shutdown failures during teardown.
                }
            }

            if (_libHandle != 0)
            {
                try
                {
                    NativeLibrary.Free(_libHandle);
                }
                catch
                {
                    // Ignore library unload failures during teardown.
                }

                _libHandle = 0;
            }

            _initialized = false;
            ClearExports();
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NvmlUtilization
    {
        public uint Gpu;
        public uint Memory;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NvmlMemory
    {
        public ulong Total;
        public ulong Free;
        public ulong Used;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct NvmlMemoryV2
    {
        public uint Version;
        public ulong Total;
        public ulong Reserved;
        public ulong Free;
        public ulong Used;

        public static NvmlMemoryV2 Create() => new() { Version = NvmlMemoryV2Version };
    }
}
