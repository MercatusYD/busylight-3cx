// Konfiguration: wird beim ersten Start angelegt und danach nur gelesen.

using System.Text.Json;
using System.Text.Json.Serialization;

namespace Busylight3CX;

internal sealed class ColourConfig
{
    public int[] Idle { get; set; } = [0, 0, 0];

    /// <summary>Eingehender Anruf - blau, genau wie es die alte kuando-Software zeigte.</summary>
    public int[] Ringing { get; set; } = [0, 0, 255];

    /// <summary>Gespräch - sattes Rot.</summary>
    public int[] Talking { get; set; } = [255, 0, 0];

    public int[] Hold { get; set; } = [255, 150, 0];

    /// <summary>Ausgehender Anruf - rot wie im Gespräch (blinkt, siehe Blink).</summary>
    public int[] Dialing { get; set; } = [255, 0, 0];

    /// <summary>Nicht stören - volles Rot.</summary>
    public int[] Dnd { get; set; } = [255, 0, 0];
}

internal sealed class Config
{
    public string LineMatch { get; set; } = "3CX";
    public string LineNameContains { get; set; } = "";
    public int PollMilliseconds { get; set; } = 250;
    public int KeepAliveSeconds { get; set; } = 10;
    public int KeepAliveTimeoutSeconds { get; set; } = 15;
    public string Hotkey { get; set; } = "Ctrl+Alt+D";
    public int VendorId { get; set; } = 0x27BB;
    public int ProductId { get; set; } = 0x3BCF;
    public bool WriteLog { get; set; } = true;

    /// <summary>
    /// Klingelton bei eingehendem Anruf (Nummer der Herstellerauswahl):
    /// 1 OpenOffice, 2 Quiet, 3 Funky, 4 Fairy Tale, 5 Kuando Train, 6 Telephone Nordic,
    /// 7 Telephone Original, 8 Telephone Pick Me Up, 9/10 IM. 5 war die Vorgabe der alten
    /// kuando-Software - dieser Ton klingt wieder wie früher. 0 = kein Ton.
    /// </summary>
    public int RingTone { get; set; } = 5;

    /// <summary>Lautstärke des Klingeltons (0-7). Stufe 1 ist am Arbeitsplatz angenehm leise.</summary>
    public int RingVolume { get; set; } = 1;

    /// <summary>
    /// Ein-Zeit in Zehntelsekunden: so lange läuft die Melodie durch (100 = 10 s).
    /// Ohne Ein-Zeit startet das Gerät den Ton sofort neu und man hört nur den ersten Ton.
    /// </summary>
    public int RingOnTime { get; set; } = 100;

    /// <summary>
    /// Wie oft die Melodie je Anruf erklingt: 0 = solange es klingelt (höchstens bis
    /// <see cref="RingMaxSeconds"/>), sonst genau so viele Male.
    /// </summary>
    public int RingPlays { get; set; } = 0;

    /// <summary>Pause zwischen zwei Melodien in Sekunden.</summary>
    public int RingPauseSeconds { get; set; } = 3;

    /// <summary>
    /// Notbremse: Nach so vielen Sekunden Klingeln verstummt der Ton von selbst (das Licht
    /// kündet weiter). Schützt davor, dass ein hängender Anruf dauerhaft läutet.
    /// </summary>
    public int RingMaxSeconds { get; set; } = 180;

    /// <summary>Klingelton über das Tray-Menü abgeschaltet; bleibt beim nächsten Start aus.</summary>
    public bool RingMuted { get; set; }

    /// <summary>Ist der Klingelton eingeschaltet?</summary>
    [JsonIgnore]
    public bool RingtoneEnabled => !RingMuted && RingTone > 0;

    public ColourConfig Colours { get; set; } = new();

    /// <summary>
    /// Blinkmuster je Zustand: [an-Millisekunden, aus-Millisekunden]. Zustände, die hier nicht
    /// stehen, leuchten ruhig. Das Gerät blinkt nicht von selbst - das Muster schaltet der Dienst.
    /// </summary>
    /// <summary>Hartes An/Aus als Alternative zum Faden, z. B. "blink": { "dnd": [500, 500] }. Standard: nichts.</summary>
    public Dictionary<string, int[]> Blink { get; set; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>
    /// Sanftes Faden (Pulsieren) je Zustand: Dauer einer vollen Periode in Millisekunden
    /// (dunkel -> hell -> dunkel). Das Gerät kann nicht faden - der Dienst blendet die Farbe
    /// selbst in kleinen Schritten über und wieder ab, so wie es die Kuando-Software machte.
    /// </summary>
    public Dictionary<string, int> Pulse { get; set; } = new(StringComparer.OrdinalIgnoreCase)
    {
        ["dialing"] = 2400,
        ["ringing"] = 2400,
    };

    /// <summary>Blinkmuster zu einem Zustandsnamen; (0,0) heißt "leuchtet ruhig".</summary>
    public (int On, int Off) BlinkPattern(string state)
    {
        if (Blink.TryGetValue(Key(state), out int[]? pattern) && pattern.Length >= 2 && pattern[0] > 0 && pattern[1] > 0)
            return (Math.Clamp(pattern[0], 100, 10000), Math.Clamp(pattern[1], 100, 10000));
        return (0, 0);
    }

    /// <summary>Periodendauer des Fadens in Millisekunden; 0 heißt "leuchtet ruhig".</summary>
    public int PulsePeriod(string state) =>
        Pulse.TryGetValue(Key(state), out int ms) && ms >= 200 ? Math.Clamp(ms, 200, 60000) : 0;

    /// <summary>Übersetzt den angezeigten Zustandsnamen in den Schlüssel der Konfiguration.</summary>
    private static string Key(string state) => state switch
    {
        "wählt" => "dialing",
        "klingelt" => "ringing",
        "im Gespräch" => "talking",
        "halten" => "hold",
        "DND" => "dnd",
        _ => "idle",
    };

    [JsonIgnore]
    public static string Directory =>
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "Busylight3CX");

    [JsonIgnore]
    public static string FilePath => Path.Combine(Directory, "config.json");

    [JsonIgnore]
    public string LogFilePath => Path.Combine(Directory, "busylight3cx.log");

    private static readonly JsonSerializerOptions Options = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        AllowTrailingCommas = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
    };

    public static Config Load()
    {
        try
        {
            if (File.Exists(FilePath))
            {
                Config? loaded = JsonSerializer.Deserialize<Config>(File.ReadAllText(FilePath), Options);
                if (loaded is not null)
                    return loaded;
            }
            Config fresh = new();
            fresh.Save();
            return fresh;
        }
        catch
        {
            return new Config();
        }
    }

    public void Save()
    {
        try
        {
            System.IO.Directory.CreateDirectory(Directory);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(this, Options));
        }
        catch
        {
            // Konfiguration ist Komfort, kein Muss
        }
    }

    public (int R, int G, int B) Colour(string name) => name switch
    {
        "ringing" => Triple(Colours.Ringing),
        "talking" => Triple(Colours.Talking),
        "hold" => Triple(Colours.Hold),
        "dialing" => Triple(Colours.Dialing),
        "dnd" => Triple(Colours.Dnd),
        _ => Triple(Colours.Idle),
    };

    private static (int, int, int) Triple(int[] value)
    {
        if (value.Length < 3)
            return (0, 0, 0);
        return (Math.Clamp(value[0], 0, 255), Math.Clamp(value[1], 0, 255), Math.Clamp(value[2], 0, 255));
    }
}
