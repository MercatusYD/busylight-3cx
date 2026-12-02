// TAPI 2.x reader for the 3CX Multi-Line TAPI line.
//
// Notifications from the 3CX TSP are unreliable/undocumented, so the state is read by
// polling the documented path: lineGetNewCalls (call handles) -> lineGetCallStatus (state).

using System.Collections.Concurrent;
using System.Runtime.InteropServices;

namespace Busylight3CX;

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
    private static extern int lineGetLineDevStatus(IntPtr hLine, IntPtr lineDevStatus);

    // TAPI 2.2: lineInitializeEx erlaubt eine Ereignis-Variante ohne Nachrichtenschleife.
    // Ohne diese (oder eine Fenster-Schleife) liefert TAPI einer Anwendung überhaupt keine
    // Meldungen - genau daran hing unsere erste Fassung.
    // Achtung: lineInitializeEx hat nur SIEBEN Parameter (kein extVersion).
    [DllImport("tapi32.dll", SetLastError = true, CharSet = CharSet.Ansi)]
    private static extern int lineInitializeEx(out IntPtr hLineApp, IntPtr hInstance, LineCallback? callback,
        string appName, out uint numDevices, ref uint apiVersion, IntPtr initParams);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetMessage(IntPtr hLineApp, out LineMessage message, int waitTime);

    [StructLayout(LayoutKind.Sequential)]
    private struct LineInitializeExParams
    {
        public int TotalSize;
        public int NeededSize;
        public int UsedSize;
        public uint Options;
        public IntPtr Event;
        public int CompletionKey;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct LineMessage
    {
        public uint Device;
        public uint MessageId;
        public IntPtr CallbackInstance;
        public IntPtr Param1;
        public IntPtr Param2;
        public IntPtr Param3;
    }

    private const uint InitOptionUseEvent = 0x00000002;
    private const uint InitOptionCallHubTracking = 0x80000000;
    private const uint MessageCallState = 2;
    private const uint MessageAddressState = 0;
    private const uint MessageLineDevState = 8;
    private const uint MessageCallInfo = 1;

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetCallInfo(IntPtr hCall, IntPtr callInfo);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetCallStatus(IntPtr hCall, IntPtr callStatus);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineGetAddressStatus(IntPtr hLine, uint addressId, IntPtr addressStatus);

    [DllImport("tapi32.dll", SetLastError = true)]
    private static extern int lineSetStatusMessages(IntPtr hLine, uint lineStates, uint addressStates,
        uint callStates);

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

        private Thread? _eventThread;
        private volatile bool _stopEvents;
        private int _notificationCount;
        /// <summary>Meldungen, die der Treiber von sich aus geschickt hat (Rohform, für die Auswertung).</summary>
        public ConcurrentQueue<string> Events { get; } = new();
        public bool CallHubTracking { get; private set; }
        public string LineName { get; private set; } = "";
        public string LastDetail { get; private set; } = "";
        private readonly Dictionary<IntPtr, string> _details = new();
        public IEnumerable<string> Details => _details.Values;

        /// <summary>Aktuelle Zustände aller bekannten Ruf-Handles (leer, wenn der TSP keine liefert).</summary>
        public IReadOnlyCollection<uint> CallStates()
        {
            lock (_details)
            {
                return _states.Values.ToArray();
            }
        }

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

        public void Start(string lineMatch = "3CX", string lineNameContains = "")
        {
            // Nach einem erneuten Verbinden (z. B. weil 3CX neu gestartet wurde) darf nichts
            // aus der alten Sitzung übrig bleiben.
            _states.Clear();
            _seen.Clear();
            _details.Clear();
            _handleEntrySize = 0;
            _notifications.Clear();
            LineName = "";
            LastDetail = "";

            _callback = null;
            uint apiVersion = ApiVersion22;
            int rc;
            (rc, uint devices) = InitializeEx(InitOptionUseEvent | InitOptionCallHubTracking, ref apiVersion);
            CallHubTracking = rc == 0;
            if (!CallHubTracking)
            {
                // Nicht jeder Treiber mag die Kombination - dann ohne Mitverfolgung versuchen.
                (rc, devices) = InitializeEx(InitOptionUseEvent, ref apiVersion);
            }
            if (rc != 0)
                throw new InvalidOperationException($"lineInitializeEx failed rc=0x{rc:x8}");
            Say($"lineInitializeEx ok, {devices} line device(s)" +
                (CallHubTracking ? ", Anrufe anderer Programme werden mitverfolgt" : ""));

            _stopEvents = false;
            _eventThread = new Thread(EventLoop) { IsBackground = true, Name = "busylight3cx-tapi-events" };
            _eventThread.Start();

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
                    bool matches = provider.Contains(lineMatch, StringComparison.OrdinalIgnoreCase) ||
                                   name.Contains(lineMatch, StringComparison.OrdinalIgnoreCase);
                    if (lineNameContains.Length > 0)
                        matches &= name.Contains(lineNameContains, StringComparison.OrdinalIgnoreCase);
                    if (capsRc == 0 && matches)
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

        /// <summary>
        /// lineInitializeEx mit Ereignis-Variante. Der Parameterblock wird als roher Puffer
        /// übergeben (der Treiber verlangt mehr Platz als die reine Feldstruktur) - dwTotalSize
        /// steht an Offset 0, dwOptions an Offset 12.
        /// </summary>
        private (int Rc, uint Devices) InitializeEx(uint options, ref uint apiVersion)
        {
            IntPtr buffer = Marshal.AllocHGlobal(64);
            try
            {
                for (int i = 0; i < 64; i += 4)
                    Marshal.WriteInt32(buffer, i, 0);
                Marshal.WriteInt32(buffer, 0, 64);
                Marshal.WriteInt32(buffer, 12, (int)options);
                int rc = lineInitializeEx(out _hApp, IntPtr.Zero, null, "Busylight3CX", out uint devices,
                    ref apiVersion, buffer);
                return (rc, devices);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }

        /// <summary>Holt TAPI-Meldungen ab. Ohne diesen Aufruf schickt TAPI gar nichts.</summary>
        private void EventLoop()
        {
            while (!_stopEvents)
            {
                try
                {
                    int rc = lineGetMessage(_hApp, out LineMessage message, 500);
                    if (rc != 0)
                        continue; // Zeitablauf oder Verbindung beendet
                    HandleNotification(message);
                }
                catch (Exception exc)
                {
                    Events.Enqueue($"Fehler beim Abholen der TAPI-Meldungen: {exc.Message}");
                    Thread.Sleep(1000);
                }
            }
        }

        private void HandleNotification(LineMessage message)
        {
            if (message.MessageId == MessageCallState)
            {
                lock (_details)
                {
                    _states[(IntPtr)message.Device] = (uint)message.Param1;
                }
                _seen.Add((IntPtr)message.Device);
            }

            string text = message.MessageId switch
            {
                MessageCallState => $"Rufzustand htCall={message.Device} -> {StateName((uint)message.Param1)}",
                MessageAddressState => $"Adresszustand 0x{(uint)message.Param1:x8}",
                MessageLineDevState => $"Leitungszustand 0x{(uint)message.Param1:x8}",
                MessageCallInfo => $"Rufinfo htCall={message.Device} Felder=0x{(uint)message.Param1:x8}",
                _ => $"Meldung {message.MessageId} Gerät={message.Device} p1=0x{(uint)message.Param1:x8}",
            };
            Events.Enqueue(text);
            if (Interlocked.Increment(ref _notificationCount) <= 200)
                Say(text);
        }

        /// <summary>Ringmodus und Zustandskennzeichen der Leitung - verrät evtl., ob es gerade klingelt.</summary>
        public (int RingMode, uint Flags) DeviceRing()
        {
            IntPtr dev = Marshal.AllocHGlobal(1024);
            try
            {
                Marshal.WriteInt32(dev, 1024);
                if (lineGetLineDevStatus(_hLine, dev) != 0)
                    return (-1, 0);
                return (Marshal.ReadInt32(dev, 40), (uint)Marshal.ReadInt32(dev, 56));
            }
            finally
            {
                Marshal.FreeHGlobal(dev);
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

        public void Dispose()
        {
            _stopEvents = true;
            _eventThread?.Join(1500);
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
