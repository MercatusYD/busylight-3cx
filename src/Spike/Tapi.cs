// TAPI 2.x reader for the 3CX Multi-Line TAPI line.
//
// Notifications from the 3CX TSP are unreliable/undocumented, so the state is read by
// polling the documented path: lineGetNewCalls (call handles) -> lineGetCallStatus (state).

using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;

namespace Busylight3cx;

internal static class Tapi
{
    public const uint CallSelectLine = 0x2;
    public const uint PrivilegeMonitor = 0x2;
    public const uint PrivilegeOwner = 0x4;
    public const uint CallSelectAddress = 0x4;
    public const uint MediaInteractiveVoice = 0x4;
    public const uint MediaAutomatedVoice = 0x8;
    public const uint MediaUnknown = 0x10;
    public const uint ApiVersion22 = 0x00020002;
    public const int MsgCallState = 2;
    public const int MsgCallInfo = 1;

    public const uint StateIdle = 0x0001;
    public const uint StateOffering = 0x0002;
    public const uint StateAccepted = 0x0004;
    public const uint StateDialtone = 0x0008;
    public const uint StateDialing = 0x0010;
    public const uint StateRingback = 0x0020;
    public const uint StateBusy = 0x0040;
    public const uint StateConnected = 0x0100;
    public const uint StateProceeding = 0x0200;
    public const uint StateOnHold = 0x0400;
    public const uint StateOnHoldPendingTransfer = 0x0800;
    public const uint StateOnHoldPendingConference = 0x1000;
    public const uint StateDisconnected = 0x2000;
    public const uint StateUnknown = 0x8000;

    // --- Bitzuordnungen aus tapi.h (mingw-w64-Kopf, Stand 2026) ---
    private static readonly (uint Bit, string Name)[] CallStateBits =
    [
        (0x0001, "IDLE"), (0x0002, "OFFERING(Angebot)"), (0x0004, "ACCEPTED"), (0x0008, "DIALTONE(Freizeichen)"),
        (0x0010, "DIALING(Waehlen)"), (0x0020, "RINGBACK(Waehlton)"), (0x0040, "BUSY(Besetzt)"),
        (0x0080, "SPECIALINFO"), (0x0100, "CONNECTED(Verbunden)"), (0x0200, "PROCEEDING(Wird verarbeitet)"),
        (0x0400, "ONHOLD(Gehalten)"), (0x0800, "CONFERENCED"), (0x1000, "ONHOLDPENDCONF"),
        (0x2000, "ONHOLDPENDTRANSFER"), (0x4000, "DISCONNECTED(Getrennt)"), (0x8000, "UNKNOWN"),
    ];

    private static readonly (uint Bit, string Name)[] AddrFeatureBits =
    [
        (0x0001, "FORWARD(Weiterleitung)"), (0x0002, "MAKECALL(Anruf einleiten)"), (0x0004, "PICKUP"),
        (0x0008, "SETMEDIACONTROL"), (0x0010, "SETTERMINAL"), (0x0020, "SETUPCONF"), (0x0040, "UNCOMPLETECALL"),
        (0x0080, "UNPARK"), (0x0100, "PICKUPHELD"), (0x0200, "PICKUPGROUP"), (0x0400, "PICKUPDIRECT"),
        (0x0800, "PICKUPWAITING"), (0x1000, "FORWARDFWD(Weiterleitung an Ziel)"), (0x2000, "FORWARDDND(Nicht stoeren)"),
    ];

    private static readonly (uint Bit, string Name)[] LineFeatureBits =
    [
        (0x0001, "DEVSPECIFIC"), (0x0002, "DEVSPECIFICFEAT"), (0x0004, "FORWARD"), (0x0008, "MAKECALL"),
        (0x0010, "SETMEDIACONTROL"), (0x0020, "SETTERMINAL"), (0x0040, "SETDEVSTATUS(Geraetestatus setzen)"),
        (0x0080, "FORWARDFWD"), (0x0100, "FORWARDDND(Nicht stoeren)"),
    ];

    private static readonly (uint Bit, string Name)[] DevStatusFlagBits =
    [
        (0x0001, "CONNECTED(verbunden)"), (0x0002, "MSGWAIT(Nachricht wartet)"),
        (0x0004, "INSERVICE(in Betrieb)"), (0x0008, "LOCKED(gesperrt)"),
    ];

    private static readonly (uint Bit, string Name)[] AddressStateBits =
    [
        (0x0001, "OTHER"), (0x0002, "DEVSPECIFIC"), (0x0004, "INUSEZERO"), (0x0008, "INUSEONE"),
        (0x0010, "INUSEMANY"), (0x0020, "NUMCALLS"), (0x0040, "FORWARD(Weiterleitung geaendert)"),
        (0x0080, "TERMINALS"), (0x0100, "CAPSCHANGE"),
    ];

    private static readonly (uint Bit, string Name)[] DevCapFlagBits =
    [
        (0x0001, "CROSSADDRCONF"), (0x0002, "HIGHLEVCOMP"), (0x0004, "LOWLEVCOMP"), (0x0008, "MEDIACONTROL"),
        (0x0010, "MULTIPLEADDR"), (0x0020, "CLOSEDROP"), (0x0040, "DIALBILLING"), (0x0080, "DIALQUIET"),
        (0x0100, "DIALDIALTONE(Freizeichen waehlbar)"), (0x0200, "MSP"), (0x0400, "CALLHUB"),
        (0x0800, "CALLHUBTRACKING"), (0x1000, "PRIVATEOBJECTS"), (0x2000, "LOCAL"),
    ];

    private static readonly (uint Bit, string Name)[] ForwardModeBits =
    [
        (0x0001, "UNCOND(immer)"), (0x0002, "UNCONDINTERNAL"), (0x0004, "UNCONDEXTERNAL"), (0x0008, "UNCONDSPECIFIC"),
        (0x0010, "BUSY"), (0x0020, "BUSYINTERNAL"), (0x0040, "BUSYEXTERNAL"), (0x0080, "BUSYSPECIFIC"),
        (0x0100, "NOANSW"), (0x0200, "NOANSWINTERNAL"), (0x0400, "NOANSWEXTERNAL"), (0x0800, "NOANSWSPECIFIC"),
        (0x1000, "BUSYNA"), (0x2000, "BUSYNAINTERNAL"), (0x4000, "BUSYNAEXTERNAL"), (0x8000, "BUSYNASPECIFIC"),
        (0x10000, "UNKNOWN"), (0x20000, "UNAVAIL(nicht verfuegbar)"),
    ];

    private static string Decode(uint value, (uint Bit, string Name)[] table)
    {
        if (value == 0)
            return "nichts";
        List<string> names = [];
        uint known = 0;
        foreach ((uint bit, string name) in table)
        {
            known |= bit;
            if ((value & bit) != 0)
                names.Add(name);
        }
        uint rest = value & ~known;
        if (rest != 0)
            names.Add($"unbekannt 0x{rest:x8}");
        return string.Join(", ", names);
    }

    [DllImport("tapi32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int lineInitializeEx(out IntPtr hLineApp, IntPtr hInstance, LineCallback? callback,
        string appName, out uint numDevices, ref uint apiVersion, IntPtr initParams);

    public static int LineInitializeExProbe(out IntPtr hLineApp, ref uint apiVersion, IntPtr initParams,
        out uint devices) =>
        lineInitializeEx(out hLineApp, IntPtr.Zero, null, "Busylight3CX-probe", out devices,
            ref apiVersion, initParams);

    public static int LineShutdownProbe(IntPtr hLineApp) => lineShutdown(hLineApp);

    public delegate void LineCallback(uint device, uint message, IntPtr instance, IntPtr p1, IntPtr p2, IntPtr p3);

    [DllImport("tapi32.dll", CharSet = CharSet.Ansi, SetLastError = true)]
    private static extern int lineInitialize(out IntPtr hLineApp, IntPtr hInstance, LineCallback callback,
        string appName, out uint numDevices);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetDevCaps(IntPtr hLineApp, uint deviceId, uint apiVersion, uint extVersion,
        IntPtr deviceCaps);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineOpen(IntPtr hLineApp, uint deviceId, out IntPtr hLine, uint apiVersion,
        uint extVersion, IntPtr callbackInstance, uint privileges, uint mediaModes, IntPtr callParams);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetNewCalls(IntPtr hLine, IntPtr hCall, uint select, IntPtr callList);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetCallStatus(IntPtr hCall, IntPtr callStatus);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetCallInfo(IntPtr hCall, IntPtr callInfo);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetAddressStatus(IntPtr hLine, uint addressId, IntPtr addressStatus);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineSetStatusMessages(IntPtr hLine, uint lineStates, uint addressStates,
        uint callStates);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetAddressCaps(IntPtr hLineApp, uint deviceId, uint addressId, uint apiVersion,
        uint extVersion, IntPtr addressCaps);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetLineDevStatus(IntPtr hLine, IntPtr lineDevStatus);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineClose(IntPtr hLine);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineShutdown(IntPtr hLineApp);

    public static string StateName(uint state) => state switch
    {
        StateIdle => "IDLE",
        StateOffering => "OFFERING(ringing)",
        StateAccepted => "ACCEPTED",
        StateDialtone => "DIALTONE",
        StateDialing => "DIALING",
        StateRingback => "RINGBACK",
        StateBusy => "BUSY",
        StateConnected => "CONNECTED(talking)",
        StateProceeding => "PROCEEDING",
        StateOnHold => "ONHOLD",
        StateOnHoldPendingTransfer => "ONHOLD(pending transfer)",
        StateOnHoldPendingConference => "ONHOLD(pending conference)",
        StateDisconnected => "DISCONNECTED",
        StateUnknown => "UNKNOWN",
        _ => $"0x{state:x}",
    };

    private static string ReadString(IntPtr buffer, int offsetField, int sizeField)
    {
        int size = Marshal.ReadInt32(buffer, sizeField);
        int offset = Marshal.ReadInt32(buffer, offsetField);
        if (size <= 0 || offset <= 0)
            return string.Empty;
        string raw = Marshal.PtrToStringAnsi(buffer + offset, size) ?? string.Empty;
        int nul = raw.IndexOf('\0');
        return nul >= 0 ? raw[..nul] : raw;
    }

    public sealed class Monitor : IDisposable
    {
        private IntPtr _hApp = IntPtr.Zero;
        private IntPtr _hLine = IntPtr.Zero;
        private IntPtr _hLineOwner = IntPtr.Zero;
        private LineCallback? _callback; // must stay alive
        private readonly Dictionary<IntPtr, uint> _states = new();
        private readonly HashSet<IntPtr> _seen = new();
        private readonly ConcurrentQueue<string> _notifications = new();
        private int _handleEntrySize;

        public string LineName { get; private set; } = "";
        public string LastDetail { get; private set; } = "";
        private readonly Dictionary<IntPtr, string> _details = new();
        public IEnumerable<string> Details => _details.Values;

        /// <summary>Zählwerte des TSP für diese Nebenstelle (funktioniert auch ohne Ruf-Handles).</summary>
        public (int Active, int OnHold, int InUse, int RingsNoAnswer) AddressCounts()
        {
            IntPtr status = Marshal.AllocHGlobal(512);
            try
            {
                Marshal.WriteInt32(status, 512);
                if (lineGetAddressStatus(_hLine, 0, status) != 0)
                    return (-1, -1, -1, -1);
                return (Marshal.ReadInt32(status, 16), Marshal.ReadInt32(status, 20),
                        Marshal.ReadInt32(status, 12), Marshal.ReadInt32(status, 32));
            }
            finally
            {
                Marshal.FreeHGlobal(status);
            }
        }
        public string Provider { get; private set; } = "";
        public uint LineDeviceId { get; private set; }

        public event Action<string>? Log;
        public event Action<IntPtr, uint, uint, string>? StateChanged; // handle, oldState, newState, caller

        private void Say(string message) => Log?.Invoke(message);

        public void Start(string appName = "Busylight3CX", string lineMatch = "3CX")
        {
            _callback = (device, message, instance, p1, p2, p3) =>
                _notifications.Enqueue($"NOTIFY msg={message} dev/htLine={device} p1={p1} p2={p2} p3={p3}");
            int rc = lineInitialize(out _hApp, IntPtr.Zero, _callback, appName, out uint devices);
            if (rc != 0)
                throw new InvalidOperationException($"lineInitialize failed rc=0x{rc:x8}, devices={devices}");
            Say($"lineInitialize ok, {devices} line device(s)");

            for (uint dev = 0; dev < devices; dev++)
            {
                IntPtr caps = Marshal.AllocHGlobal(16384);
                try
                {
                    Marshal.WriteInt32(caps, 16384);
                    int capsRc = lineGetDevCaps(_hApp, dev, ApiVersion22, 0, caps);
                    string provider = ReadString(caps, 16, 12);
                    string name = ReadString(caps, 36, 32);
                    Say(capsRc == 0
                        ? $"  dev {dev}: provider='{provider}' line='{name}'"
                        : $"  dev {dev}: lineGetDevCaps rc=0x{capsRc:x8}");
                    if (capsRc == 0 && (provider.Contains(lineMatch, StringComparison.OrdinalIgnoreCase) ||
                                        name.Contains(lineMatch, StringComparison.OrdinalIgnoreCase)))
                    {
                        LineDeviceId = dev;
                        Provider = provider;
                        LineName = name;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(caps);
                }
            }

            if (LineName.Length == 0)
                throw new InvalidOperationException($"no line matching '{lineMatch}' found");

            int openRc = lineOpen(_hApp, LineDeviceId, out _hLine, ApiVersion22, 0, IntPtr.Zero, PrivilegeMonitor,
                MediaInteractiveVoice | MediaAutomatedVoice | MediaUnknown, IntPtr.Zero);
            if (openRc != 0)
                throw new InvalidOperationException($"lineOpen failed rc=0x{openRc:x8}");
            Say($"lineOpen ok on '{LineName}' (monitor privilege)");

            int ownerRc = lineOpen(_hApp, LineDeviceId, out _hLineOwner, ApiVersion22, 0, IntPtr.Zero,
                PrivilegeOwner, MediaInteractiveVoice | MediaAutomatedVoice | MediaUnknown, IntPtr.Zero);
            Say(ownerRc == 0
                ? $"lineOpen ok on '{LineName}' (OWNER privilege, handle {_hLineOwner})"
                : $"lineOpen OWNER failed rc=0x{ownerRc:x8}");

            // diagnostics: which call-state messages does the TSP accept?
            foreach (uint mask in (uint[])[0x0000FFFF, 0x0000B77F, 0x00002503, 0x00000101])
            {
                int msgRc = lineSetStatusMessages(_hLine, 0, 0, mask);
                Say($"  lineSetStatusMessages(0x{mask:x4}) rc=0x{msgRc:x8}{(msgRc == 0 ? " (accepted)" : "")}");
            }
        }

        public IEnumerable<string> DrainNotifications()
        {
            while (_notifications.TryDequeue(out string? line))
                yield return line!;
        }

        /// <summary>LINEADDRESSSTATUS: how many calls the TSP itself counts on this address.</summary>
        public string AddressStatus()
        {
            IntPtr status = Marshal.AllocHGlobal(512);
            try
            {
                Marshal.WriteInt32(status, 512);
                int rc = lineGetAddressStatus(_hLine, 0, status);
                if (rc != 0)
                    return $"lineGetAddressStatus rc=0x{rc:x8}";
                return $"address: inUse={Marshal.ReadInt32(status, 12)} activeCalls={Marshal.ReadInt32(status, 16)} " +
                       $"onHold={Marshal.ReadInt32(status, 20)} onHoldPending={Marshal.ReadInt32(status, 24)}";
            }
            finally
            {
                Marshal.FreeHGlobal(status);
            }
        }

        private static string StateEntryTime(IntPtr status)
        {
            // LYNCALLSTATUS: tStateEntryTime (SYSTEMTIME, 16 bytes) at offset 40
            int year = Marshal.ReadInt16(status, 40);
            if (year < 1990)
                return "";
            int month = Marshal.ReadInt16(status, 42);
            int day = Marshal.ReadInt16(status, 46);
            int hour = Marshal.ReadInt16(status, 48);
            int minute = Marshal.ReadInt16(status, 50);
            int second = Marshal.ReadInt16(status, 52);
            return $" since {year:0000}-{month:00}-{day:00} {hour:00}:{minute:00}:{second:00}";
        }

        /// <summary>One poll tick: pick up new calls and refresh known ones.</summary>
        public void Poll()
        {
            IntPtr list = Marshal.AllocHGlobal(16384);
            try
            {
                Marshal.WriteInt32(list, 16384);
                int rc = lineGetNewCalls(_hLine, IntPtr.Zero, CallSelectLine, list);
                if (rc == 0)
                {
                    int entries = Marshal.ReadInt32(list, 12);
                    int callsSize = Marshal.ReadInt32(list, 16);
                    int callsOffset = Marshal.ReadInt32(list, 20);
                    if (entries > 0 && _handleEntrySize == 0)
                    {
                        _handleEntrySize = callsSize / entries;
                        Say($"new call handles: {entries} (entry size {_handleEntrySize} bytes)");
                    }
                    for (int i = 0; i < entries; i++)
                    {
                        IntPtr handle = _handleEntrySize == 8
                            ? (IntPtr)Marshal.ReadInt64(list, callsOffset + i * 8)
                            : (IntPtr)Marshal.ReadInt32(list, callsOffset + i * 4);
                        if (_seen.Add(handle))
                            Say($"new call handle {handle}");
                    }
                }
                else if (rc != 0 && _handleEntrySize == 0)
                {
                    Say($"lineGetNewCalls rc=0x{rc:x8}");
                }

                foreach (IntPtr handle in _seen.ToList())
                {
                    IntPtr status = Marshal.AllocHGlobal(256);
                    try
                    {
                        Marshal.WriteInt32(status, 256);
                        int statusRc = lineGetCallStatus(handle, status);
                        if (statusRc != 0)
                        {
                            // handle is gone: call ended
                            _seen.Remove(handle);
                            uint previous = _states.TryGetValue(handle, out uint p) ? p : 0;
                            _states.Remove(handle);
                            if (previous != StateDisconnected)
                                StateChanged?.Invoke(handle, previous, StateDisconnected, "");
                            continue;
                        }
                        uint state = (uint)Marshal.ReadInt32(status, 12);
                        if (!_states.TryGetValue(handle, out uint old) || old != state)
                        {
                            _states[handle] = state;
                            StateChanged?.Invoke(handle, old, state, Caller(handle));
                        }
                        LastDetail = $"handle {handle}: {StateName(state)}{StateEntryTime(status)} " +
                                     $"mode={Marshal.ReadInt32(status, 16)} privilege={Marshal.ReadInt32(status, 20)}";
                        _details[handle] = LastDetail;
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(status);
                    }
                }
            }
            finally
            {
                Marshal.FreeHGlobal(list);
            }
        }

        /// <summary>Vergleicht beide Zugriffsarten (Mithörer/Besitzer) und beide Auswahlarten.</summary>
        public string Probe()
        {
            var parts = new List<string> { AddressStatusOf(_hLine), AddressStatusOf(_hLineOwner) };
            foreach ((string label, IntPtr handle) in new[] { ("monitor", _hLine), ("owner", _hLineOwner) })
            {
                if (handle == IntPtr.Zero)
                    continue;
                foreach ((string selectName, uint select) in new[] { ("line", CallSelectLine), ("address", CallSelectAddress) })
                {
                    IntPtr list = Marshal.AllocHGlobal(8192);
                    try
                    {
                        Marshal.WriteInt32(list, 8192);
                        int rc = lineGetNewCalls(handle, IntPtr.Zero, select, list);
                        int entries = rc == 0 ? Marshal.ReadInt32(list, 12) : -1;
                        string extra = "";
                        if (entries > 0)
                        {
                            int size = Marshal.ReadInt32(list, 16);
                            int offset = Marshal.ReadInt32(list, 20);
                            int stride = size / entries;
                            for (int i = 0; i < entries; i++)
                            {
                                IntPtr call = stride == 8
                                    ? (IntPtr)Marshal.ReadInt64(list, offset + i * 8)
                                    : (IntPtr)Marshal.ReadInt32(list, offset + i * 4);
                                extra += $" [htCall={call} {CallStatusOf(call)}]";
                            }
                        }
                        parts.Add($"{label}/{selectName}: rc=0x{rc:x8} entries={entries}{extra}");
                    }
                    finally
                    {
                        Marshal.FreeHGlobal(list);
                    }
                }
            }
            return string.Join(" | ", parts);
        }

        private static string AddressStatusOf(IntPtr hLine)
        {
            if (hLine == IntPtr.Zero)
                return "address: (kein Handle)";
            IntPtr status = Marshal.AllocHGlobal(512);
            try
            {
                Marshal.WriteInt32(status, 512);
                int rc = lineGetAddressStatus(hLine, 0, status);
                return rc != 0
                    ? $"address rc=0x{rc:x8}"
                    : $"address active={Marshal.ReadInt32(status, 16)} onHold={Marshal.ReadInt32(status, 20)}";
            }
            finally
            {
                Marshal.FreeHGlobal(status);
            }
        }

        private static string CallStatusOf(IntPtr call)
        {
            IntPtr status = Marshal.AllocHGlobal(256);
            try
            {
                Marshal.WriteInt32(status, 256);
                int rc = lineGetCallStatus(call, status);
                if (rc != 0)
                    return $"status rc=0x{rc:x8}";
                return $"state={StateName((uint)Marshal.ReadInt32(status, 12))}";
            }
            finally
            {
                Marshal.FreeHGlobal(status);
            }
        }

        public uint CurrentState()
        {
            uint result = 0;
            foreach (uint state in _states.Values)
            {
                if (state == StateConnected)
                    return StateConnected;
                if (state == StateOnHold || state == StateOnHoldPendingTransfer || state == StateOnHoldPendingConference)
                    result = Math.Max(result, StateOnHold);
                else if (state == StateOffering)
                    result = Math.Max(result, StateOffering);
                else if (state is StateDialtone or StateDialing or StateRingback or StateProceeding or StateAccepted)
                    result = Math.Max(result, StateDialing);
            }
            return result;
        }

        private string Caller(IntPtr handle)
        {
            IntPtr info = Marshal.AllocHGlobal(8192);
            try
            {
                Marshal.WriteInt32(info, 8192);
                if (lineGetCallInfo(handle, info) != 0)
                    return "";
                string number = ReadString(info, 116, 112); // LineCallInfo: callerId size/offset
                string name = ReadString(info, 124, 120);
                return number.Length == 0 ? name : (name.Length == 0 ? number : $"{number} ({name})");
            }
            finally
            {
                Marshal.FreeHGlobal(info);
            }
        }

        /// <summary>Alle Felder des Adressstatus, inkl. Weiterleitungs-Zähler (möglicher DND-Hinweis).</summary>
        public string AddressDetail()
        {
            IntPtr st = Marshal.AllocHGlobal(512);
            try
            {
                Marshal.WriteInt32(st, 512);
                int rc = lineGetAddressStatus(_hLine, 0, st);
                if (rc != 0)
                    return $"lineGetAddressStatus rc=0x{rc:x8}";
                return $"inUse={Marshal.ReadInt32(st, 12)} aktiv={Marshal.ReadInt32(st, 16)} " +
                       $"gehalten={Marshal.ReadInt32(st, 20)} haltenAusstehend={Marshal.ReadInt32(st, 24)} " +
                       $"funktionen=0x{Marshal.ReadInt32(st, 28):x8} klKlingeln={Marshal.ReadInt32(st, 32)} " +
                       $"weiterleitungen={Marshal.ReadInt32(st, 36)}";
            }
            finally
            {
                Marshal.FreeHGlobal(st);
            }
        }

        /// <summary>LINEDEVSTATUS: Zustand der Leitung selbst.</summary>
        public string DeviceStatus()
        {
            IntPtr dev = Marshal.AllocHGlobal(1024);
            try
            {
                Marshal.WriteInt32(dev, 1024);
                int rc = lineGetLineDevStatus(_hLine, dev);
                if (rc != 0)
                    return $"lineGetLineDevStatus rc=0x{rc:x8}";
                return $"offen={Marshal.ReadInt32(dev, 12)} aktiv={Marshal.ReadInt32(dev, 20)} " +
                       $"gehalten={Marshal.ReadInt32(dev, 24)} haltenAusstehend={Marshal.ReadInt32(dev, 28)} " +
                       $"ringModus={Marshal.ReadInt32(dev, 40)} statusFlags={Decode((uint)Marshal.ReadInt32(dev, 56), DevStatusFlagBits)}";
            }
            finally
            {
                Marshal.FreeHGlobal(dev);
            }
        }

        /// <summary>Was der 3CX-Treiber als Fähigkeiten meldet - beantwortet, welche Zustände überhaupt übertragbar sind.</summary>
        public string CapsReport()
        {
            StringBuilder sb = new();
            IntPtr caps = Marshal.AllocHGlobal(16384);
            try
            {
                Marshal.WriteInt32(caps, 16384);
                int rc = lineGetDevCaps(_hApp, LineDeviceId, ApiVersion22, 0, caps);
                if (rc != 0)
                    sb.AppendLine($"lineGetDevCaps rc=0x{rc:x8}");
                else
                {
                    sb.AppendLine("== Leitungsfähigkeiten (LINEDEVCAPS) ==");
                    sb.AppendLine($"  Treiber : {ReadString(caps, 16, 12)}");
                    sb.AppendLine($"  Vermittlung : {ReadString(caps, 24, 20)}");
                    sb.AppendLine($"  Adressen: {Marshal.ReadInt32(caps, 48)} | max. aktive Rufe: {Marshal.ReadInt32(caps, 116)} | Ringmodi: {Marshal.ReadInt32(caps, 124)}");
                    sb.AppendLine($"  Medien: 0x{Marshal.ReadInt32(caps, 60):x8} | Adressmodi: 0x{Marshal.ReadInt32(caps, 44):x8}");
                    sb.AppendLine($"  Leitung kann melden : {Decode((uint)Marshal.ReadInt32(caps, 128), CallStateBits)}");
                    sb.AppendLine($"  Leitungsfunktionen : {Decode((uint)Marshal.ReadInt32(caps, 236), LineFeatureBits)}");
                    sb.AppendLine($"  setzbarer Gerätestatus : 0x{Marshal.ReadInt32(caps, 240):x8}");
                    sb.AppendLine($"  Kennzeichen : {Decode((uint)Marshal.ReadInt32(caps, 112), DevCapFlagBits)}");
                }
            }
            finally
            {
                Marshal.FreeHGlobal(caps);
            }

            for (uint addr = 0; addr < 4; addr++)
            {
                IntPtr acaps = Marshal.AllocHGlobal(16384);
                try
                {
                    Marshal.WriteInt32(acaps, 16384);
                    int rc = lineGetAddressCaps(_hApp, LineDeviceId, addr, ApiVersion22, 0, acaps);
                    if (rc != 0)
                    {
                        if (addr == 0)
                            sb.AppendLine($"lineGetAddressCaps rc=0x{rc:x8}");
                        break;
                    }
                    sb.AppendLine($"== Adresse {addr}: '{ReadString(acaps, 16, 4)}' ==");
                    sb.AppendLine($"  Rufzustände, die gemeldet werden können : {Decode((uint)Marshal.ReadInt32(acaps, 64), CallStateBits)}");
                    sb.AppendLine($"  Adressfunktionen : {Decode((uint)Marshal.ReadInt32(acaps, 176), AddrFeatureBits)}");
                    sb.AppendLine($"  Weiterleitungsmodi : {Decode((uint)Marshal.ReadInt32(acaps, 128), ForwardModeBits)} | max. Einträge: {Marshal.ReadInt32(acaps, 132)}");
                    sb.AppendLine($"  Adresszustände (Meldungen) : {Decode((uint)Marshal.ReadInt32(acaps, 36), AddressStateBits)}");
                    sb.AppendLine($"  max. aktive Rufe: {Marshal.ReadInt32(acaps, 84)} | Teilen: 0x{Marshal.ReadInt32(acaps, 32):x8} | Ruf-Funktionen: 0x{Marshal.ReadInt32(acaps, 108):x8}");
                    sb.AppendLine($"  Rufinfo-Felder: 0x{Marshal.ReadInt32(acaps, 40):x8}");
                }
                finally
                {
                    Marshal.FreeHGlobal(acaps);
                }
            }

            sb.AppendLine("== Zustand jetzt ==");
            sb.AppendLine($"  Gerät : {DeviceStatus()}");
            sb.AppendLine($"  Adresse : {AddressDetail()}");
            return sb.ToString();
        }

        public void Dispose()
        {
            if (_hLineOwner != IntPtr.Zero)
                lineClose(_hLineOwner);
            if (_hLine != IntPtr.Zero)
                lineClose(_hLine);
            if (_hApp != IntPtr.Zero)
                lineShutdown(_hApp);
            _hLine = _hApp = IntPtr.Zero;
        }
    }
}
