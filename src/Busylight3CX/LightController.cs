// Steuerung des Kuando-Lichts: öffnet das Gerät, schreibt Farben, hält die Verbindung
// mit Keepalive am Leben und öffnet das Gerät nach Abstöpseln von selbst wieder.

using Microsoft.Win32.SafeHandles;

namespace Busylight3CX;

internal sealed class LightController : IDisposable
{
    private readonly Config _config;
    private readonly Action<string> _say;
    private SafeFileHandle? _handle;
    private DateTime _lastWriteUtc;
    private DateTime _lastOpenAttemptUtc = DateTime.MinValue;

    public (int R, int G, int B) Current { get; private set; } = (0, 0, 0);
    public string DevicePath { get; private set; } = "";
    public int OutputReportLength { get; private set; }
    public bool IsOpen => _handle is { IsInvalid: false };

    public LightController(Config config, Action<string> say)
    {
        _config = config;
        _say = say;
    }

    public bool EnsureOpen()
    {
        if (IsOpen)
            return true;
        if ((DateTime.UtcNow - _lastOpenAttemptUtc).TotalSeconds < 5)
            return false;
        _lastOpenAttemptUtc = DateTime.UtcNow;

        List<string> paths = Hid.DevicePaths((ushort)_config.VendorId, (ushort)_config.ProductId).ToList();
        if (paths.Count == 0)
            return false;
        foreach (string path in paths)
        {
            try
            {
                (SafeFileHandle handle, int outputLength) = Hid.Open(path);
                _handle = handle;
                DevicePath = path;
                OutputReportLength = outputLength;
                Current = (0, 0, 0);
                _say($"Licht verbunden ({path.Split('#')[1]}, Report {outputLength} Byte)");
                return true;
            }
            catch (Exception exc)
            {
                _say($"Licht konnte nicht geöffnet werden: {exc.Message}");
            }
        }
        return false;
    }

    /// <summary>Schreibt die Farbe nur, wenn sie sich geändert hat.</summary>
    public void Apply((int R, int G, int B) colour, bool force = false)
    {
        if (!EnsureOpen())
            return;
        if (!force && colour == Current)
            return;
        try
        {
            Hid.Write(_handle!, KuandoFrames.Jump(colour.R, colour.G, colour.B));
            Current = colour;
            _lastWriteUtc = DateTime.UtcNow;
        }
        catch (Exception exc)
        {
            _say($"Schreibfehler am Licht: {exc.Message}");
            Close();
        }
    }

    /// <summary>Schreibt einen fertigen Rahmen (z. B. mit Klingelton) direkt ans Gerät.</summary>
    public void ApplyRaw(byte[] frame)
    {
        if (!EnsureOpen())
            return;
        try
        {
            Hid.Write(_handle!, frame);
            _lastWriteUtc = DateTime.UtcNow;
        }
        catch (Exception exc)
        {
            _say($"Schreibfehler am Licht: {exc.Message}");
            Close();
        }
    }

    /// <summary>
    /// Spielt einen Klingelton mit der angegebenen Farbe. Der Ton hängt am Rahmen selbst, es gibt
    /// keinen eigenen Ton-Befehl. <paramref name="onTime"/> ist die Ein-Zeit in Zehntelsekunden -
    /// sie lässt die Melodie durchlaufen (ohne sie hört man nur den ersten Ton).
    /// </summary>
    public void PlayTone((int R, int G, int B) colour, int tone, int volume, int onTime)
    {
        ApplyRaw(KuandoFrames.JumpWithTone(colour.R, colour.G, colour.B, tone, Math.Clamp(volume, 0, 7),
            onTime: (byte)Math.Clamp(onTime, 0, 255)));
        Current = colour;
    }

    /// <summary>Schaltet einen laufenden Ton sicher stumm: Ton aus, Farbe aus, Lebenszeichen.</summary>
    public void SilenceTone()
    {
        ApplyRaw(KuandoFrames.JumpWithTone(0, 0, 0, 0, 0));
        ApplyRaw(KuandoFrames.Jump(0, 0, 0));
        Thread.Sleep(150);
        ApplyRaw(KuandoFrames.KeepAlive(_config.KeepAliveTimeoutSeconds));
        Current = (0, 0, 0);
    }

    /// <summary>Kuando hält eine Farbe nur, wenn regelmäßig ein Keepalive kommt.</summary>
    public void KeepAliveIfDue()
    {
        if (!IsOpen || Current == (0, 0, 0))
            return;
        if ((DateTime.UtcNow - _lastWriteUtc).TotalSeconds < _config.KeepAliveSeconds)
            return;
        try
        {
            Hid.Write(_handle!, KuandoFrames.KeepAlive(_config.KeepAliveTimeoutSeconds));
            _lastWriteUtc = DateTime.UtcNow;
        }
        catch (Exception exc)
        {
            _say($"Keepalive fehlgeschlagen: {exc.Message}");
            Close();
        }
    }

    public void Close()
    {
        try
        {
            _handle?.Dispose();
        }
        catch
        {
            // egal
        }
        _handle = null;
        Current = (0, 0, 0);
    }

    public void Dispose() => Close();
}
