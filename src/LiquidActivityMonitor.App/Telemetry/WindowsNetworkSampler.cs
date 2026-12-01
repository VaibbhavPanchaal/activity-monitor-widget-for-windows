using System.ComponentModel;
using System.Runtime.InteropServices;
using LiquidActivityMonitor.Core.Telemetry;

namespace LiquidActivityMonitor.App.Telemetry;

/// <summary>
/// Samples Windows network throughput (KB/s) and session totals (binary GiB) via GetIfTable2.
/// Filters out loopback, tunnel, and NDIS filter/QoS pseudo-interfaces to avoid double counting.
/// </summary>
public sealed unsafe class WindowsNetworkSampler : INetworkSampler
{
    internal const uint IfOperStatusUp = 1u;
    internal const uint IfTypeSoftwareLoopback = 24u;
    internal const uint IfTypeTunnel = 131u;
    internal const byte FilterInterfaceFlag = 0x02;

    private const double BytesPerKiB = 1024.0;
    private const double BytesPerGiB = 1_073_741_824.0;

    private readonly Func<(ulong InOctets, ulong OutOctets)> _rawCountersProvider;
    private readonly object _gate = new();

    private bool _hasBaseline;
    private ulong _prevInOctets;
    private ulong _prevOutOctets;
    private ulong _sessionInBytes;
    private ulong _sessionOutBytes;

    public WindowsNetworkSampler()
        : this(QueryAggregateOctets)
    {
    }

    public WindowsNetworkSampler(Func<(ulong InOctets, ulong OutOctets)> rawCountersProvider)
    {
        _rawCountersProvider = rawCountersProvider ?? throw new ArgumentNullException(nameof(rawCountersProvider));
    }

    public NetworkSample Sample(TimeSpan elapsedMonotonic)
    {
        lock (_gate)
        {
            (ulong curIn, ulong curOut) = _rawCountersProvider();

            if (!_hasBaseline)
            {
                _prevInOctets = curIn;
                _prevOutOctets = curOut;
                _hasBaseline = true;

                return new NetworkSample(
                    InKBps: 0.0,
                    OutKBps: 0.0,
                    InTotalGB: _sessionInBytes / BytesPerGiB,
                    OutTotalGB: _sessionOutBytes / BytesPerGiB,
                    TotalsAreSessionOnly: true);
            }

            ulong dIn = curIn >= _prevInOctets ? curIn - _prevInOctets : 0UL;
            ulong dOut = curOut >= _prevOutOctets ? curOut - _prevOutOctets : 0UL;

            _prevInOctets = curIn;
            _prevOutOctets = curOut;
            _sessionInBytes += dIn;
            _sessionOutBytes += dOut;

            double dtSec = elapsedMonotonic.TotalSeconds;
            double inKBps = 0.0;
            double outKBps = 0.0;
            if (dtSec > 0.0 && double.IsFinite(dtSec))
            {
                inKBps = (dIn / dtSec) / BytesPerKiB;
                outKBps = (dOut / dtSec) / BytesPerKiB;
            }

            return new NetworkSample(
                InKBps: inKBps,
                OutKBps: outKBps,
                InTotalGB: _sessionInBytes / BytesPerGiB,
                OutTotalGB: _sessionOutBytes / BytesPerGiB,
                TotalsAreSessionOnly: true);
        }
    }

    public void ResetBaseline()
    {
        lock (_gate)
        {
            _hasBaseline = false;
        }
    }

    internal static bool ShouldIncludeInterface(in MibIfRow2 row)
    {
        if (row.OperStatus != IfOperStatusUp)
        {
            return false;
        }

        if (row.Type is IfTypeSoftwareLoopback or IfTypeTunnel)
        {
            return false;
        }

        if ((row.InterfaceAndOperStatusFlags & FilterInterfaceFlag) != 0)
        {
            return false;
        }

        return true;
    }

    internal static (ulong InOctets, ulong OutOctets) SumInterfaceOctets(ReadOnlySpan<MibIfRow2> rows)
    {
        ulong totalIn = 0UL;
        ulong totalOut = 0UL;

        for (int i = 0; i < rows.Length; i++)
        {
            ref readonly MibIfRow2 row = ref rows[i];
            if (!ShouldIncludeInterface(in row))
            {
                continue;
            }

            totalIn += row.InOctets;
            totalOut += row.OutOctets;
        }

        return (totalIn, totalOut);
    }

    private static (ulong InOctets, ulong OutOctets) QueryAggregateOctets()
    {
        uint status = GetIfTable2(out nint tablePtr);
        if (status != 0u)
        {
            throw new Win32Exception((int)status, $"GetIfTable2 failed with error {status}.");
        }

        try
        {
            if (tablePtr == 0)
            {
                return (0UL, 0UL);
            }

            uint numEntries = *(uint*)tablePtr;
            if (numEntries == 0u)
            {
                return (0UL, 0UL);
            }

            // MIB_IF_TABLE2 starts with DWORD NumEntries + 4 bytes x64 alignment padding before Table[0].
            MibIfRow2* rowsPtr = (MibIfRow2*)((byte*)tablePtr + 8);
            var rows = new ReadOnlySpan<MibIfRow2>(rowsPtr, checked((int)numEntries));
            return SumInterfaceOctets(rows);
        }
        finally
        {
            if (tablePtr != 0)
            {
                FreeMibTable(tablePtr);
            }
        }
    }

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern uint GetIfTable2(out nint table);

    [DllImport("iphlpapi.dll", ExactSpelling = true)]
    private static extern void FreeMibTable(nint memory);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    internal struct MibIfRow2
    {
        public ulong InterfaceLuid;
        public uint InterfaceIndex;
        public Guid InterfaceGuid;
        public fixed char Alias[257];
        public fixed char Description[257];
        public uint PhysicalAddressLength;
        public fixed byte PhysicalAddress[32];
        public fixed byte PermanentPhysicalAddress[32];
        public uint Mtu;
        public uint Type;
        public uint TunnelType;
        public uint MediaType;
        public uint PhysicalMediumType;
        public uint AccessType;
        public uint DirectionType;
        public byte InterfaceAndOperStatusFlags;
        public uint OperStatus;
        public uint AdminStatus;
        public uint MediaConnectState;
        public Guid NetworkGuid;
        public uint ConnectionType;
        public ulong TransmitLinkSpeed;
        public ulong ReceiveLinkSpeed;
        public ulong InOctets;
        public ulong InUcastPkts;
        public ulong InNUcastPkts;
        public ulong InDiscards;
        public ulong InErrors;
        public ulong InUnknownProtos;
        public ulong InUcastOctets;
        public ulong InMulticastOctets;
        public ulong InBroadcastOctets;
        public ulong OutOctets;
        public ulong OutUcastPkts;
        public ulong OutNUcastPkts;
        public ulong OutDiscards;
        public ulong OutErrors;
        public ulong OutUcastOctets;
        public ulong OutMulticastOctets;
        public ulong OutBroadcastOctets;
        public ulong OutQLen;
    }
}
