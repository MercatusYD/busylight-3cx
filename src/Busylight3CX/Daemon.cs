// Der eigentliche Dienst: TAPI-Zustand lesen, Zustand bewerten (inkl. DND),
// Licht setzen, Keepalive halten, Fehler wegstecken und weiterlaufen.

namespace Busylight3CX;

internal sealed class Daemon : IDisposable
{
    private readonly Config _config;
    private readonly Log _log;
    private readonly LightController _light;
    private readonly Tapi.Monitor _monitor = new();
    private readonly CancellationTokenSource _cts = new();
    private readonly object _gate = new();
    private Thread? _worker;
    private int _tapiFailures;
    private DateTime _stateSinceUtc = DateTime.UtcNow;
    private int _sleepMs = 250;
    private int _lastRingMode = int.MinValue;
    private bool _toneActive;
    private int _tonePlaysLeft;
    private DateTime _toneUntilUtc = DateTime.MinValue;
    private DateTime _toneNextUtc = DateTime.MinValue;
    private DateTime _toneStartedUtc = DateTime.MinValue;
    private const int FadeStepMs = 60;
    private Action<Action> _toUi = action => action();

    public Daemon(Config config, Log log)
    {
        _config = config;
        _log = log;
        _light = new LightController(config, Log);
        // Meldungen des TAPI-Lesers (Meldungen des Treibers, Verbindungsaufbau) mitschreiben
        _monitor.Log += message => Log(message);
    }

    public bool Dnd { get; private set; }
    public string StateName { get; private set; } = "startet";
    public string TapiStatus { get; private set; } = "nicht verbunden";
    public (int R, int G, int B) Colour => _light.Current;

    public event Action<string>? StatusChanged;

    /// <summary>Wird ausgelöst, wenn beendet werden soll (Tray-Menü oder --quit).</summary>
    public event Action? QuitRequested;

    private readonly ManualResetEventSlim _quit = new(false);

    public void WaitForQuit() => _quit.Wait();

    public void AttachUi(Action<Action> toUi) => _toUi = toUi;

    private void Log(string message)
    {
        _log.Write(message);
        Console.WriteLine(message);
    }

    public void Start()
    {
        _worker = new Thread(Worker) { IsBackground = true, Name = "busylight3cx-worker" };
        _worker.Start();
        var pipeThread = new Thread(() => ControlPipe.Serve(HandleCommand, _cts.Token))
        {
            IsBackground = true,
            Name = "busylight3cx-pipe",
        };
        pipeThread.Start();
        Log("Dienst gestartet.");
    }

    private void Worker()
    {
        DateTime lastTapiAttempt = DateTime.MinValue;
        while (!_cts.IsCancellationRequested)
        {
            try
            {
                if (TapiStatus == "nicht verbunden")
                {
                    if ((DateTime.UtcNow - lastTapiAttempt).TotalSeconds >= 15)
                    {
                        lastTapiAttempt = DateTime.UtcNow;
                        try
                        {
                            _monitor.Start(_config.LineMatch, _config.LineNameContains);
                            TapiStatus = _monitor.LineName.Length > 0 ? _monitor.LineName : "verbunden";
                            _tapiFailures = 0;
                            Log($"TAPI-Leitung verbunden: {TapiStatus} ({_monitor.Provider})");
                        }
                        catch (Exception exc)
                        {
                            Log($"TAPI nicht verfügbar: {exc.Message}");
                        }
                    }
                }
                else
                {
                    _monitor.Poll();

                    // Antwortet die Leitung nicht mehr (z. B. nachdem das 3CX-Programm neu gestartet
                    // wurde), dann wird sie geschlossen und neu geöffnet - sonst bliebe das Licht
                    // stumm auf "frei" stehen.
                    if (_monitor.AddressCounts().Active < 0)
                    {
                        _tapiFailures++;
                        if (_tapiFailures == 8)
                            Log("TAPI-Leitung antwortet nicht mehr - wird neu gesucht (Rechner/3CX neu gestartet?).");
                        if (_tapiFailures >= 8)
                        {
                            _monitor.Dispose();
                            TapiStatus = "nicht verbunden";
                            _tapiFailures = 0;
                            _cts.Token.WaitHandle.WaitOne(1000);
                            continue;
                        }
                    }
                    else
                    {
                        _tapiFailures = 0;
                    }
                }

                // Ringmodus mitprotokollieren: er könnte verraten, ob gerade ein Anruf klingelt,
                // auch wenn der Treiber keine Rufdetails herausgibt.
                (int ringMode, uint deviceFlags) = _monitor.DeviceRing();
                if (ringMode != _lastRingMode)
                {
                    _lastRingMode = ringMode;
                    Log($"Leitung: Ringmodus={ringMode} Kennzeichen=0x{deviceFlags:x8}");
                }

                (string name, (int R, int G, int B) colour) = Resolve();
                if (name != StateName)
                {
                    StateName = name;
                    _stateSinceUtc = DateTime.UtcNow;
                    (int textOn, int textOff) = _config.BlinkPattern(name);
                    int textPulse = _config.PulsePeriod(name);
                    string effect = textPulse > 0
                        ? $" (fadet alle {textPulse / 1000.0:0.0}s sanft auf und ab)"
                        : textOn > 0
                            ? $" (blinkt {textOn / 1000.0:0.0}s an / {textOff / 1000.0:0.0}s aus)"
                            : "";
                    Log($"Zustand: {name} -> rgb({colour.R},{colour.G},{colour.B}){effect}");
                    _toUi(() => StatusChanged?.Invoke(name));
                }

                // Klingelton bei eingehendem Anruf. Der Ton sitzt im Rahmen selbst, und jeder
                // weitere Farbrahmen würde ihn abbrechen - deshalb genau EIN Rahmen mit Farbe und
                // Melodie, danach bleibt das Licht bis zum Ende der Melodie unberührt.
                if (name == "klingelt" && !Dnd && _config.RingtoneEnabled)
                {
                    DateTime now = DateTime.UtcNow;
                    if (!_toneActive)
                    {
                        _toneActive = true;
                        _toneStartedUtc = now;
                        _tonePlaysLeft = Math.Clamp(_config.RingPlays, 0, 99);
                        _toneNextUtc = DateTime.MinValue;
                    }
                    bool unbegrenzt = _config.RingPlays == 0;
                    bool inZeit = (now - _toneStartedUtc).TotalSeconds <
                                  Math.Clamp(_config.RingMaxSeconds, 10, 3600);
                    if (inZeit && (unbegrenzt || _tonePlaysLeft > 0) && now >= _toneNextUtc)
                    {
                        if (!unbegrenzt)
                            _tonePlaysLeft--;
                        int onTime = Math.Clamp(_config.RingOnTime, 0, 255);
                        int volume = Math.Clamp(_config.RingVolume, 0, 7);
                        _light.PlayTone(colour, _config.RingTone, volume, onTime);
                        _toneUntilUtc = now.AddMilliseconds(onTime * 100);
                        _toneNextUtc = _toneUntilUtc.AddSeconds(Math.Clamp(_config.RingPauseSeconds, 1, 60));
                        Log($"Klingelton {_config.RingTone} (Lautstärke {volume}, {onTime / 10.0:0.0}s)" +
                            (unbegrenzt ? " - so lange es klingelt." : $" - {Math.Clamp(_config.RingPlays, 0, 99) - _tonePlaysLeft}. von {_config.RingPlays}."));
                    }
                    if (DateTime.UtcNow < _toneUntilUtc)
                    {
                        // Die Melodie läuft: Licht nicht anfassen, nur warten.
                        _sleepMs = 100;
                        _cts.Token.WaitHandle.WaitOne(_sleepMs);
                        continue;
                    }
                }
                else if (_toneActive)
                {
                    // Anruf angenommen/beendet oder Nicht-stören: sofort stumm schalten.
                    _toneActive = false;
                    _tonePlaysLeft = 0;
                    _light.SilenceTone();
                    Log("Klingelton beendet.");
                }

                // Effekt: Das Gerät kann weder dauerhaft blinken noch faden, deshalb macht der
                // Dienst das selbst - entweder hartes An/Aus (Blinken) oder weiches Über-/Ausblenden
                // (Faden), jeweils aus der Konfiguration je Zustand.
                (int on, int off) = _config.BlinkPattern(name);
                int pulse = _config.PulsePeriod(name);
                _sleepMs = pulse > 0 ? FadeStepMs : Math.Max(100, _config.PollMilliseconds);
                if (pulse > 0)
                {
                    // Dreiecksverlauf 0 -> 1 -> 0 über die Periodendauer
                    double phase = (DateTime.UtcNow - _stateSinceUtc).TotalMilliseconds % pulse / pulse;
                    double level = phase < 0.5 ? phase * 2 : (1 - phase) * 2;
                    _light.Apply(((int)Math.Round(colour.R * level), (int)Math.Round(colour.G * level),
                        (int)Math.Round(colour.B * level)));
                }
                else if (on > 0)
                {
                    int phase = (int)((DateTime.UtcNow - _stateSinceUtc).TotalMilliseconds % (on + off));
                    _light.Apply(phase < on ? colour : (0, 0, 0));
                }
                else
                {
                    _light.Apply(colour);
                }
                _light.KeepAliveIfDue();
            }
            catch (Exception exc)
            {
                Log($"Fehler in der Hauptschleife: {exc.Message}");
                TapiStatus = "nicht verbunden";
                Thread.Sleep(2000);
            }

            _cts.Token.WaitHandle.WaitOne(_sleepMs);
        }
    }

    /// <summary>Bewertet den Zustand. Ruf-Details, wenn der TSP sie liefert — sonst die Zählwerte.</summary>
    private (string, (int, int, int)) Resolve()
    {
        if (Dnd)
            return ("DND", _config.Colour("dnd"));

        IReadOnlyCollection<uint> states = _monitor.CallStates();
        if (states.Count > 0)
        {
            if (states.Any(s => s == Tapi.StateConnected))
                return ("im Gespräch", _config.Colour("talking"));
            if (states.Any(s => s == Tapi.StateOffering))
                return ("klingelt", _config.Colour("ringing"));
            if (states.Any(s => s is Tapi.StateOnHold or Tapi.StateOnHoldPendingTransfer or Tapi.StateOnHoldPendingConference))
                return ("halten", _config.Colour("hold"));
            if (states.Any(s => s is Tapi.StateDialing or Tapi.StateDialtone or Tapi.StateRingback or Tapi.StateProceeding))
                return ("wählt", _config.Colour("dialing"));
        }

        (int active, int onHold, int inUse, int rings) = _monitor.AddressCounts();
        if (onHold > 0)
            return ("halten", _config.Colour("hold"));
        if (active > 0)
            return ("im Gespräch", _config.Colour("talking"));
        return ("frei", _config.Colour("idle"));
    }

    public string StatusLine()
    {
        (string name, (int R, int G, int B) colour) = Resolve();
        string light = _light.IsOpen ? "verbunden" : "nicht gefunden";
        (int Active, int OnHold, int InUse, int RingsNoAnswer) counts = _monitor.AddressCounts();
        (int on, int off) = _config.BlinkPattern(name);
        int pulse = _config.PulsePeriod(name);
        string blink = pulse > 0
            ? $" | Faden: {pulse / 1000.0:0.0}s"
            : on > 0 ? $" | Blinken: {on / 1000.0:0.0}s/{off / 1000.0:0.0}s" : "";
        string ton = _config.RingtoneEnabled
            ? $"an (Ton {_config.RingTone}, Stufe {_config.RingVolume})"
            : "aus";
        return $"Zustand: {name} | Farbe: rgb({colour.R},{colour.G},{colour.B}){blink} | DND: {(Dnd ? "an" : "aus")} | " +
               $"Klingelton: {ton} | " +
               $"TAPI: {TapiStatus} | TSP-Zählung: aktiv={counts.Active} halten={counts.OnHold} | Licht: {light}";
    }

    public void ToggleDnd() => SetDnd(!Dnd);

    /// <summary>Ist der Klingelton eingeschaltet?</summary>
    public bool RingtoneOn => _config.RingtoneEnabled;

    /// <summary>Schaltet den Klingelton ein oder aus und merkt sich das in der Konfiguration.</summary>
    public void SetRingtone(bool on)
    {
        _config.RingMuted = !on;
        _config.Save();
        if (!on && _toneActive)
        {
            // Nicht vergessen: Ein laufender Ton muss sofort verstummen.
            _toneActive = false;
            _tonePlaysLeft = 0;
            _light.SilenceTone();
        }
        Log($"Klingelton {(on ? "eingeschaltet" : "ausgeschaltet")}.");
        _toUi(() => StatusChanged?.Invoke(StateName));
    }

    public void ToggleRingtone() => SetRingtone(!RingtoneOn);

    public void SetDnd(bool value)
    {
        lock (_gate)
        {
            Dnd = value;
        }
        Log($"DND {(value ? "eingeschaltet" : "ausgeschaltet")} (Hotkey {_config.Hotkey}).");
        _toUi(() => StatusChanged?.Invoke(StateName));
    }

    private string HandleCommand(string command)
    {
        string trimmed = command.Trim();
        switch (trimmed.ToLowerInvariant())
        {
            case "ping":
                return "ok";
            case "status":
                return StatusLine();
            case "dnd on":
                SetDnd(true);
                return StatusLine();
            case "dnd off":
                SetDnd(false);
                return StatusLine();
            case "dnd toggle":
                ToggleDnd();
                return StatusLine();
            case "ringtone on":
                SetRingtone(true);
                return StatusLine();
            case "ringtone off":
                SetRingtone(false);
                return StatusLine();
            case "ringtone toggle":
                ToggleRingtone();
                return StatusLine();
            case "quit":
                _cts.Cancel();
                _quit.Set();
                QuitRequested?.Invoke();
                return "beende";
            default:
                return "unbekannt: " + trimmed;
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        if (_toneActive)
        {
            _toneActive = false;
            _light.SilenceTone();
        }
        _light.Dispose();
        _monitor.Dispose();
        _log.Write("Dienst beendet.");
    }
}
