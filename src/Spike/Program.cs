// Spike: Kuando Busylight Omega over raw HID from .NET 8 (no NuGet dependencies).
// Verifies the ported command frames byte-for-byte against the reference implementation,
// then drives the real device.

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Busylight3cx;

internal static class KuandoFrames
{
    private const int WordCount = 8; // 7 steps + footer

    public static byte[] BigEndian(ulong value)
    {
        var bytes = new byte[8];
        for (int i = 0; i < 8; i++)
            bytes[i] = (byte)(value >> (56 - 8 * i));
        return bytes;
    }

    /// <summary>Device colour scale is 0..100; the API uses 0..255 (truncated like the reference implementation).</summary>
    public static byte Scale(int value) => (byte)((int)((value / 255.0) * 100.0));

    public static ulong Step(byte opcode = 0, byte operand = 0, byte repeat = 0, byte red = 0, byte green = 0,
        byte blue = 0, byte on = 0, byte off = 0, byte update = 0, byte ringtone = 0, byte volume = 0)
    {
        ulong word = 0;
        word |= (ulong)opcode << 60;
        word |= (ulong)operand << 56;
        word |= (ulong)repeat << 48;
        word |= (ulong)red << 40;
        word |= (ulong)green << 32;
        word |= (ulong)blue << 24;
        word |= (ulong)on << 16;
        word |= (ulong)off << 8;
        word |= (ulong)update << 7;
        word |= (ulong)ringtone << 3;
        word |= (ulong)volume;
        return word;
    }

    public static ulong Footer(ulong[] steps)
    {
        ulong footer = 0xFFFUL << 16; // pad
        int sum = 0;
        byte[] footerBytes = BigEndian(footer);
        for (int i = 0; i < 6; i++)
            sum += footerBytes[i];
        for (int w = 0; w < 7; w++)
            foreach (byte b in BigEndian(steps[w]))
                sum += b;
        return footer | (ulong)(uint)(sum & 0xFFFF);
    }

    public static byte[] Payload(ulong[] steps)
    {
        var words = new ulong[WordCount];
        Array.Copy(steps, words, 7);
        words[7] = Footer(steps);
        var payload = new byte[64];
        for (int i = 0; i < WordCount; i++)
            BigEndian(words[i]).CopyTo(payload, i * 8);
        return payload;
    }

    public static byte[] Jump(int red, int green, int blue)
    {
        var steps = new ulong[7];
        steps[0] = Step(opcode: 1, red: Scale(red), green: Scale(green), blue: Scale(blue));
        return Payload(steps);
    }

    public static byte[] KeepAlive(int seconds)
    {
        var steps = new ulong[7];
        steps[0] = Step(opcode: 8, operand: (byte)(seconds & 0xF));
        return Payload(steps);
    }
}

internal static class Hid
{
    private const uint DigcfPresent = 0x02;
    private const uint DigcfDeviceInterface = 0x10;
    private const uint GenericRead = 0x80000000;
    private const uint GenericWrite = 0x40000000;
    private static readonly Guid HidInterfaceGuid = new("4D1E55B2-F16F-11CF-88CB-001111000030");

    [StructLayout(LayoutKind.Sequential)]
    private struct SpDeviceInterfaceData
    {
        public uint cbSize;
        public Guid InterfaceClassGuid;
        public uint Flags;
        public IntPtr Reserved;
    }

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr SetupDiGetClassDevs(ref Guid classGuid, IntPtr enumerator, IntPtr hwndParent, uint flags);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiEnumDeviceInterfaces(IntPtr deviceInfoSet, IntPtr deviceInfoData,
        ref Guid interfaceClassGuid, uint memberIndex, ref SpDeviceInterfaceData deviceInterfaceData);

    [DllImport("setupapi.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetupDiGetDeviceInterfaceDetail(IntPtr deviceInfoSet,
        ref SpDeviceInterfaceData deviceInterfaceData, IntPtr detail, uint detailSize, out uint requiredSize,
        IntPtr deviceInfoData);

    [DllImport("setupapi.dll", SetLastError = true)]
    private static extern bool SetupDiDestroyDeviceInfoList(IntPtr deviceInfoSet);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string fileName, uint desiredAccess, uint shareMode,
        IntPtr securityAttributes, uint creationDisposition, uint flagsAndAttributes, IntPtr templateFile);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool WriteFile(SafeFileHandle file, byte[] buffer, uint bytesToWrite,
        out uint bytesWritten, IntPtr overlapped);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_GetPreparsedData(SafeFileHandle device, out IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern bool HidD_FreePreparsedData(IntPtr preparsedData);

    [DllImport("hid.dll", SetLastError = true)]
    private static extern int HidP_GetCaps(IntPtr preparsedData, IntPtr capabilities);

    public static IEnumerable<string> DevicePaths(ushort vendorId, ushort productId)
    {
        Guid guid = HidInterfaceGuid;
        IntPtr set = SetupDiGetClassDevs(ref guid, IntPtr.Zero, IntPtr.Zero, DigcfPresent | DigcfDeviceInterface);
        if (set == IntPtr.Zero || set == new IntPtr(-1))
            yield break;
        try
        {
            uint index = 0;
            while (true)
            {
                var data = new SpDeviceInterfaceData { cbSize = (uint)Marshal.SizeOf<SpDeviceInterfaceData>() };
                if (!SetupDiEnumDeviceInterfaces(set, IntPtr.Zero, ref guid, index++, ref data))
                    yield break;
                SetupDiGetDeviceInterfaceDetail(set, ref data, IntPtr.Zero, 0, out uint required, IntPtr.Zero);
                IntPtr buffer = Marshal.AllocHGlobal((int)required);
                try
                {
                    Marshal.WriteInt32(buffer, IntPtr.Size == 8 ? 8 : 6); // cbSize of SP_DEVICE_INTERFACE_DETAIL_DATA
                    if (SetupDiGetDeviceInterfaceDetail(set, ref data, buffer, required, out _, IntPtr.Zero))
                    {
                        string path = Marshal.PtrToStringUni(buffer + 4) ?? string.Empty;
                        if (path.Contains($"vid_{vendorId:x4}", StringComparison.OrdinalIgnoreCase) &&
                            path.Contains($"pid_{productId:x4}", StringComparison.OrdinalIgnoreCase))
                            yield return path;
                    }
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
        }
        finally
        {
            SetupDiDestroyDeviceInfoList(set);
        }
    }

    public static (SafeFileHandle Handle, int OutputReportLength) Open(string path)
    {
        SafeFileHandle handle = CreateFileW(path, GenericRead | GenericWrite, 3, IntPtr.Zero, 3, 0, IntPtr.Zero);
        if (handle.IsInvalid)
            throw new InvalidOperationException($"CreateFile failed ({Marshal.GetLastWin32Error()}) for {path}");
        IntPtr caps = Marshal.AllocHGlobal(256);
        try
        {
            if (HidD_GetPreparsedData(handle, out IntPtr preparsed))
            {
                try
                {
                    if (HidP_GetCaps(preparsed, caps) >= 0)
                    {
                        // HIDP_CAPS: Usage(0) UsagePage(2) InputReportByteLength(4) OutputReportByteLength(6) Feature(8)
                        int outputLength = Marshal.ReadInt16(caps, 6);
                        return (handle, outputLength);
                    }
                }
                finally
                {
                    HidD_FreePreparsedData(preparsed);
                }
            }
            return (handle, 0);
        }
        finally
        {
            Marshal.FreeHGlobal(caps);
        }
    }

    public static void Write(SafeFileHandle handle, byte[] payload)
    {
        // hidapi writes report id 0x00 first on Windows, then the 64 payload bytes.
        var buffer = new byte[payload.Length + 1];
        payload.CopyTo(buffer, 1);
        if (!WriteFile(handle, buffer, (uint)buffer.Length, out uint written, IntPtr.Zero))
            throw new InvalidOperationException($"WriteFile failed ({Marshal.GetLastWin32Error()})");
        if (written != buffer.Length)
            throw new InvalidOperationException($"short write: {written}/{buffer.Length}");
    }
}

internal static class Program
{
    private static readonly (string Name, byte[] Payload)[] Reference =
    {
        ("off", Convert.FromHexString("1000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000fff011e")),
        ("red", Convert.FromHexString("1000640000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000fff0182")),
        ("green", Convert.FromHexString("1000006400000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000fff0182")),
        ("amber", Convert.FromHexString("1000644a00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000fff01cc")),
        ("keepalive15", Convert.FromHexString("8f00000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000000fff019d")),
    };

    private static bool SelfCheck()
    {
        bool ok = true;
        foreach ((string name, byte[] expected) in Reference)
        {
            byte[] actual = name switch
            {
                "off" => KuandoFrames.Jump(0, 0, 0),
                "red" => KuandoFrames.Jump(255, 0, 0),
                "green" => KuandoFrames.Jump(0, 255, 0),
                "amber" => KuandoFrames.Jump(255, 191, 0),
                "keepalive15" => KuandoFrames.KeepAlive(15),
                _ => throw new InvalidOperationException(name),
            };
            bool same = actual.SequenceEqual(expected);
            ok &= same;
            Console.WriteLine($"  [{(same ? "PASS" : "FAIL")}] {name,-12} {Convert.ToHexString(actual).ToLowerInvariant()}");
            if (!same)
                Console.WriteLine($"         expected {Convert.ToHexString(expected).ToLowerInvariant()}");
        }
        return ok;
    }

    private static int Main(string[] args)
    {
        string mode = args.Length > 0 ? args[0].ToLowerInvariant() : "light";
        int seconds = args.Length > 1 && int.TryParse(args[1], out int parsed) ? parsed : 900;
        string? logFile = args.Length > 2 ? args[2] : null;
        DateTime watchEnd = DateTime.UtcNow.AddSeconds(seconds);

        if (mode == "light")
        {
            Console.WriteLine("Frame check against busylight-core reference:");
            if (!SelfCheck())
            {
                Console.WriteLine("FRAMES MISMATCH - abort");
                return 2;
            }
            var (lightHandle, outputLength) = OpenLight();
            Console.WriteLine($"opened, OutputReportByteLength={outputLength}");
            using (lightHandle)
            {
                Console.WriteLine("-> red");
                Hid.Write(lightHandle, KuandoFrames.Jump(255, 0, 0));
                Thread.Sleep(4000);
                Console.WriteLine("-> green");
                Hid.Write(lightHandle, KuandoFrames.Jump(0, 255, 0));
                Thread.Sleep(4000);
                Console.WriteLine("-> off");
                Hid.Write(lightHandle, KuandoFrames.Jump(0, 0, 0));
            }
            Console.WriteLine("DONE");
            return 0;
        }

        StreamWriter? log = logFile is null ? null : new StreamWriter(logFile, append: true) { AutoFlush = true };
        void Say(string message)
        {
            string line = $"[{DateTime.Now:HH:mm:ss.fff}] {message}";
            Console.WriteLine(line);
            log?.WriteLine(line);
            log?.Flush();
        }

        using var monitor = new Tapi.Monitor();
        monitor.Log += Say;
        monitor.StateChanged += (_, previous, current, caller) =>
            Say($"CALL {Tapi.StateName(previous)} -> {Tapi.StateName(current)}{(caller.Length > 0 ? $" nr={caller}" : "")}");

        DateTime lastStatus = DateTime.MinValue;
        void Instrument(bool force)
        {
            foreach (string notification in monitor.DrainNotifications())
                Say(notification);
            if (!force && (DateTime.UtcNow - lastStatus).TotalSeconds < 2)
                return;
            lastStatus = DateTime.UtcNow;
            Say(monitor.AddressStatus());
            bool any = false;
            foreach (string detail in monitor.Details)
            {
                Say("  " + detail);
                any = true;
            }
            if (!any)
                Say("  (TSP kennt aktuell keinen Call)");
        }

        try
        {
            monitor.Start();
        }
        catch (Exception exc)
        {
            Say($"TAPI start failed: {exc.Message}");
            return 3;
        }

        if (mode == "pipe")
        {
            string command = args.Length > 1 ? args[1] : "status";
            using var client = new System.IO.Pipes.NamedPipeClientStream(".", "busylight3cx.control",
                System.IO.Pipes.PipeDirection.InOut);
            client.Connect(3000);
            Console.WriteLine("verbunden");
            using var writer = new System.IO.StreamWriter(client, new System.Text.UTF8Encoding(false)) { AutoFlush = true };
            writer.WriteLine(command);
            writer.Flush();
            Console.WriteLine("gesendet");
            using var reader = new System.IO.StreamReader(client, System.Text.Encoding.UTF8);
            string? response = reader.ReadLine();
            Console.WriteLine("Antwort: " + (response ?? "<null>"));
            return response is null ? 1 : 0;
        }

        if (mode is "counter" or "bridge2")
        {
            SafeFileHandle lamp;
            try
            {
                (lamp, int outputLength) = OpenLight();
                Say($"light opened (OutputReportByteLength={outputLength}), Steuerung über die Zählwerte des TSP");
            }
            catch (Exception exc)
            {
                Say($"light open failed: {exc.Message}");
                return 4;
            }
            using (lamp)
            {
                (int R, int G, int B) current = (0, 0, 0);
                DateTime lastPing = DateTime.UtcNow;
                DateTime counterEnd = DateTime.UtcNow.AddSeconds(seconds);
                while (DateTime.UtcNow < counterEnd)
                {
                    monitor.Poll();
                    foreach (string notification in monitor.DrainNotifications())
                        Say(notification);
                    (int active, int onHold, int inUse, int rings) = monitor.AddressCounts();
                    (int R, int G, int B) wanted = onHold > 0 ? (255, 150, 0)
                        : active > 0 ? (255, 0, 0)
                        : (0, 0, 0);
                    if (wanted != current)
                    {
                        Hid.Write(lamp, KuandoFrames.Jump(wanted.R, wanted.G, wanted.B));
                        Say($"active={active} onHold={onHold} inUse={inUse} rings={rings} -> rgb({wanted.R},{wanted.G},{wanted.B})");
                        current = wanted;
                        lastPing = DateTime.UtcNow;
                        foreach (string detail in monitor.Details)
                            Say("  " + detail);
                    }
                    else if (current != (0, 0, 0) && (DateTime.UtcNow - lastPing).TotalSeconds >= 10)
                    {
                        Hid.Write(lamp, KuandoFrames.KeepAlive(15));
                        lastPing = DateTime.UtcNow;
                    }
                    Thread.Sleep(250);
                }
                Hid.Write(lamp, KuandoFrames.Jump(0, 0, 0));
                Say("end (light off)");
            }
            return 0;
        }

        if (mode == "initex")
        {
            foreach ((string label, uint options) in new (string, uint)[]
                     {
                         ("nur Ereignis (USEEVENT)", 0x2),
                         ("Ereignis + Anrufverfolgung", 0x80000002),
                         ("verstecktes Fenster", 0x1),
                         ("verstecktes Fenster + Anrufverfolgung", 0x80000001),
                         ("Fertigstellungsport", 0x3),
                         ("Fertigstellungsport + Anrufverfolgung", 0x80000003),
                     })
            {
                IntPtr buffer = Marshal.AllocHGlobal(64);
                try
                {
                    for (int i = 0; i < 64; i += 4)
                        Marshal.WriteInt32(buffer, i, 0);
                    Marshal.WriteInt32(buffer, 0, 64);
                    Marshal.WriteInt32(buffer, 12, (int)options);
                    IntPtr app = IntPtr.Zero;
                    uint apiVersion = 0x00020002;
                    int rc = Tapi.LineInitializeExProbe(out app, ref apiVersion, buffer, out uint devices);
                    IntPtr eventHandle = Marshal.ReadIntPtr(buffer, 16);
                    Console.WriteLine($"  {label,-38} rc=0x{rc:x8} Geräte={devices} Ereignis={(eventHandle == IntPtr.Zero ? "keins" : "vorhanden")}");
                    if (rc == 0)
                        Tapi.LineShutdownProbe(app);
                }
                finally
                {
                    Marshal.FreeHGlobal(buffer);
                }
            }
            return 0;
        }

        if (mode == "caps")
        {
            using var capsMonitor = new Tapi.Monitor();
            capsMonitor.Log += Console.WriteLine;
            capsMonitor.Start();
            Console.WriteLine(capsMonitor.CapsReport());
            return 0;
        }

        if (mode == "watch")
        {
            Say($"beobachte {seconds}s im 100-ms-Takt");
            using var watchMonitor = new Tapi.Monitor();
            watchMonitor.Start();
            while (DateTime.UtcNow < watchEnd)
            {
                // Muss dieselbe Datei nutzen, die Say() bereits offen hält - sonst Dateikonflikt.
                string line = $"[{DateTime.Now:HH:mm:ss.fff}] {watchMonitor.AddressDetail()} || {watchMonitor.DeviceStatus()}";
                Console.WriteLine(line);
                log?.WriteLine(line);
                Thread.Sleep(100);
            }
            Console.WriteLine("fertig");
            return 0;
        }

        if (mode == "probe")
        {
            Say($"probing {seconds}s (monitor vs owner, line vs address)");
            DateTime probeEnd = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < probeEnd)
            {
                monitor.Poll();
                foreach (string notification in monitor.DrainNotifications())
                    Say(notification);
                Say("PROBE " + monitor.Probe());
                Thread.Sleep(500);
            }
            Say("end.");
            return 0;
        }

        if (mode == "tapi")
        {
            Say($"listening {seconds}s (log only)");
            DateTime stopAt = DateTime.UtcNow.AddSeconds(seconds);
            while (DateTime.UtcNow < stopAt)
            {
                monitor.Poll();
                Instrument(false);
                Thread.Sleep(250);
            }
            Say("end.");
            return 0;
        }

        // bridge mode: TAPI -> light
        SafeFileHandle handle;
        try
        {
            (handle, int outputLength) = OpenLight();
            Say($"light opened (OutputReportByteLength={outputLength})");
        }
        catch (Exception exc)
        {
            Say($"light open failed: {exc.Message}");
            return 4;
        }

        static (int R, int G, int B) ColorOf(uint state) => state switch
        {
            Tapi.StateOffering => (0, 90, 255),   // ringing: blue
            Tapi.StateConnected => (255, 0, 0),   // talking: red
            Tapi.StateOnHold => (255, 150, 0),    // hold: amber
            Tapi.StateDialing => (255, 60, 0),    // dialling/ringback: orange
            _ => (0, 0, 0),                       // free: off (user's preference)
        };

        using (handle)
        {
            (int r, int g, int b) = ColorOf(monitor.CurrentState());
            Hid.Write(handle, KuandoFrames.Jump(r, g, b));
            Say($"start colour rgb({r},{g},{b})");

            DateTime stopAt = DateTime.UtcNow.AddSeconds(seconds);
            DateTime lastKeepAlive = DateTime.UtcNow;
            (int R, int G, int B) last = (r, g, b);

            while (DateTime.UtcNow < stopAt)
            {
                try
                {
                    monitor.Poll();
                    uint state = monitor.CurrentState();
                    (int nr, int ng, int nb) = ColorOf(state);
                    if ((nr, ng, nb) != last)
                    {
                        Hid.Write(handle, KuandoFrames.Jump(nr, ng, nb));
                        Say($"state {Tapi.StateName(state)} -> rgb({nr},{ng},{nb})");
                        last = (nr, ng, nb);
                        lastKeepAlive = DateTime.UtcNow;
                        Instrument(true);
                    }
                    else if (last != (0, 0, 0) && (DateTime.UtcNow - lastKeepAlive).TotalSeconds >= 10)
                    {
                        Hid.Write(handle, KuandoFrames.KeepAlive(15));
                        lastKeepAlive = DateTime.UtcNow;
                    }
                    Instrument(false);
                }
                catch (Exception exc)
                {
                    Say($"loop error: {exc.Message}");
                }
                Thread.Sleep(250);
            }
            Hid.Write(handle, KuandoFrames.Jump(0, 0, 0));
            Say("end (light off)");
        }
        return 0;
    }

    private static (SafeFileHandle Handle, int OutputLength) OpenLight()
    {
        List<string> paths = Hid.DevicePaths(0x27BB, 0x3BCF).ToList();
        if (paths.Count == 0)
            throw new InvalidOperationException("no Kuando device (27bb:3bcf) found");
        Exception? last = null;
        foreach (string path in paths)
        {
            try
            {
                return Hid.Open(path);
            }
            catch (Exception exc)
            {
                last = exc;
            }
        }
        throw new InvalidOperationException($"device found but could not be opened: {last?.Message}");
    }
}
