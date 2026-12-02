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
