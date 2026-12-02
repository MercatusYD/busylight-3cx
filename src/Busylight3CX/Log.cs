// Knappes Dateiprotokoll mit Rotation.

namespace Busylight3CX;

internal sealed class Log
{
    private readonly object _gate = new();
    private readonly string _path;
    private readonly long _maxBytes;
    private StreamWriter? _writer;

    public Log(string path, long maxBytes = 2_000_000)
    {
        _path = path;
        _maxBytes = maxBytes;
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Rotate();
        _writer = new StreamWriter(_path, append: true) { AutoFlush = true };
    }

    private void Rotate()
    {
        try
        {
            if (File.Exists(_path) && new FileInfo(_path).Length > _maxBytes)
            {
                string old = _path + ".1";
                if (File.Exists(old))
                    File.Delete(old);
                File.Move(_path, old);
            }
        }
        catch
        {
            // Protokollrotation darf den Dienst nie stoppen
        }
    }

    public void Write(string message)
    {
        string line = $"[{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff}] {message}";
        lock (_gate)
        {
            _writer?.WriteLine(line);
        }
    }
}
