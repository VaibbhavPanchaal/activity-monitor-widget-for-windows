using System.ComponentModel;
using System.Runtime.InteropServices;
using LiquidActivityMonitor.Core.Telemetry;

namespace LiquidActivityMonitor.App.Telemetry;

/// <summary>
/// Samples Windows CPU utilization (Total, User, System, Idle) via Win32 GetSystemTimes.
/// </summary>
public sealed class WindowsCpuSampler : ICpuSampler
{
    private readonly Func<(ulong Idle, ulong Kernel, ulong User)> _rawTimesProvider;
    private readonly Func<int> _logicalCoresProvider;
    private readonly object _gate = new();

    private bool _hasBaseline;
    private ulong _prevIdle;
    private ulong _prevKernel;
    private ulong _prevUser;

    public WindowsCpuSampler()
        : this(QuerySystemTimes, static () => Environment.ProcessorCount)
    {
    }

    public WindowsCpuSampler(
        Func<(ulong Idle, ulong Kernel, ulong User)> rawTimesProvider,
        Func<int>? logicalCoresProvider = null)
    {
        _rawTimesProvider = rawTimesProvider ?? throw new ArgumentNullException(nameof(rawTimesProvider));
        _logicalCoresProvider = logicalCoresProvider ?? (static () => Environment.ProcessorCount);
    }

    public CpuSample Sample()
    {
        lock (_gate)
        {
            int cores = Math.Max(1, _logicalCoresProvider());
            (ulong idle, ulong kernel, ulong user) = _rawTimesProvider();

            if (!_hasBaseline)
            {
                _prevIdle = idle;
                _prevKernel = kernel;
                _prevUser = user;
                _hasBaseline = true;
                return new CpuSample(0.0, 0.0, 0.0, 100.0, cores);
            }

            ulong dIdle = idle >= _prevIdle ? idle - _prevIdle : 0UL;
            ulong dKernelRaw = kernel >= _prevKernel ? kernel - _prevKernel : 0UL;
            ulong dUser = user >= _prevUser ? user - _prevUser : 0UL;

            _prevIdle = idle;
            _prevKernel = kernel;
            _prevUser = user;

            // Win32 GetSystemTimes KernelTime includes IdleTime.
            ulong dSys = dKernelRaw >= dIdle ? dKernelRaw - dIdle : 0UL;
            ulong total = dUser + dSys + dIdle;

            if (total == 0UL)
            {
                return new CpuSample(0.0, 0.0, 0.0, 100.0, cores);
            }

            double userPct = Math.Clamp((dUser / (double)total) * 100.0, 0.0, 100.0);
            double sysPct = Math.Clamp((dSys / (double)total) * 100.0, 0.0, 100.0);
            double idlePct = Math.Clamp((dIdle / (double)total) * 100.0, 0.0, 100.0);
            double totalPct = Math.Clamp(userPct + sysPct, 0.0, 100.0);

            return new CpuSample(totalPct, userPct, sysPct, idlePct, cores);
        }
    }

    public void ResetBaseline()
    {
        lock (_gate)
        {
            _hasBaseline = false;
        }
    }

    private static (ulong Idle, ulong Kernel, ulong User) QuerySystemTimes()
    {
        if (!GetSystemTimes(out FileTime idle, out FileTime kernel, out FileTime user))
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), "GetSystemTimes failed.");
        }

        return (idle.ToUInt64(), kernel.ToUInt64(), user.ToUInt64());
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetSystemTimes(
        out FileTime lpIdleTime,
        out FileTime lpKernelTime,
        out FileTime lpUserTime);

    [StructLayout(LayoutKind.Sequential)]
    internal struct FileTime
    {
        public uint LowDateTime;
        public uint HighDateTime;

        public readonly ulong ToUInt64() => ((ulong)HighDateTime << 32) | LowDateTime;
    }
}
