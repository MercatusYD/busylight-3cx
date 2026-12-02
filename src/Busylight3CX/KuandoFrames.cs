// Spike: Kuando Busylight Omega over raw HID from .NET 8 (no NuGet dependencies).
// Verifies the ported command frames byte-for-byte against the reference implementation,
// then drives the real device.

using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace Busylight3CX;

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

    /// <summary>
    /// Rahmen mit einem Klingelton. Belegung: Bit 7 ist der Aktualisieren-Bit, die Klingelton-
    /// Auswahl liegt in den oberen 4 Bit des unteren Bytes (Bit 3-6) bzw. reicht bei den
    /// Herstellerwerten bis Bit 7; deshalb wird der Wert hier auf 5 Bit begrenzt (0-31).
    /// </summary>
    public static byte[] JumpWithTone(int red, int green, int blue, int tone, int volume, byte repeat = 0,
        byte onTime = 0)
    {
        var steps = new ulong[7];
        // onTime = Ein-Zeit in Zehntelsekunden. Ohne sie startet das Geraet den Klang sofort
        // wieder neu und man hoert nur den ersten Ton statt der ganzen Melodie.
        steps[0] = Step(opcode: 1, repeat: repeat, red: Scale(red), green: Scale(green), blue: Scale(blue),
            on: onTime, update: 1, ringtone: (byte)(tone & 0x1F), volume: (byte)(volume & 0x07));
        return Payload(steps);
    }

    /// <summary>
    /// Tonfolge: Das Gerät spielt seine Schritte der Reihe nach ab. Mehrere Schritte mit
    /// verschiedenen Tönen ergeben dadurch eine Melodie (so hat die kuando-Software das
    /// Klingeln erzeugt - daher melodisch und länger als ein einzelner Ton).
    /// </summary>
    public static byte[] Melody(int[] tones, int volume)
    {
        var steps = new ulong[7];
        for (int i = 0; i < 7; i++)
        {
            int tone = i < tones.Length ? tones[i] : 0;
            steps[i] = Step(opcode: 1, repeat: 0, update: 1, ringtone: (byte)(tone & 0x1F),
                volume: (byte)(volume & 0x07));
        }
        return Payload(steps);
    }

    /// <summary>Rücksetzen: beendet einen laufenden Ton und setzt das Gerät zurück.</summary>
    public static byte[] Reset()
    {
        var steps = new ulong[7];
        steps[0] = Step(opcode: 2);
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
