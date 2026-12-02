# Busylight 3CX

Anrufsignalisierung für die Kuando Busylight über die TAPI-Leitung des 3CX-Programms.
Ein einziges Programm, kein Python, keine Fremdsoftware dazwischen.

## Was es macht

Das Programm liest am Arbeitsplatz den Zustand der eigenen 3CX-Nebenstelle über die
Multi-Line-TAPI-Schnittstelle und schaltet danach das Kuando-Licht:

| Zustand | Licht |
| --- | --- |
| frei | **aus** |
| im Gespräch | rot (ruhig) |
| wählt / Wählton | rot, **sanft fadend** |
| klingelt (eingehender Anruf) | **blau**, sanft fadend, dazu **Klingelton** |
| Halten | amber |
| Nicht stören (DND) | rot (ruhig) |

**Blinken und Faden erzeugt der Dienst selbst**, nicht das Gerät: Ein Befehl überträgt immer
nur eine feste Farbe (Helligkeit 0–100 %), das Gerät kennt weder Blinken noch Überblenden.
Für ein weiches Faden schreibt der Dienst die Farbe in kleinen Schritten über- und wieder
ab (Standard: 2,4 s pro Durchlauf, alle 60 ms ein Schritt). Genau so hat es auch die
kuando-Software gemacht — die Zeiten stehen in der Konfiguration unter `pulse`.

## Klingelton

Das Kuando-Licht hat einen kleinen Lautsprecher. Bei einem eingehenden Anruf erklingt einmal
die Melodie **„Kuando Train"** — Ton Nr. 5 der Herstellerauswahl, also derselbe, den die alte
kuando-Software als Vorgabe spielte. Lautstärke und Dauer stehen in der Konfiguration:

| Eintrag | Bedeutung | Standard |
| --- | --- | --- |
| `ringTone` | Ton Nr. 1–10 (1 OpenOffice, 2 Quiet, 3 Funky, 4 Fairy Tale, **5 Kuando Train**, 6 Telephone Nordic, 7 Telephone Original, 8 Telephone Pick Me Up, 9/10 IM); `0` = kein Ton | `5` |
| `ringVolume` | Lautstärke 0–7 — Stufe 1 ist am Arbeitsplatz angenehm leise | `1` |
| `ringOnTime` | Ein-Zeit in Zehntelsekunden: so lange läuft die Melodie durch (`100` = 10 s). Ohne Ein-Zeit startet das Gerät den Ton ständig neu und man hört nur den ersten Ton | `100` |
| `ringPlays` | Wie oft die Melodie je Anruf erklingt: `0` = **so lange es klingelt**, sonst genau so viele Male | `0` |
| `ringPauseSeconds` | Pause zwischen zwei Melodien | `3` |
| `ringMaxSeconds` | Notbremse: nach so vielen Sekunden Klingeln verstummt der Ton von selbst (das Licht bleibt) | `180` |
| `ringMuted` | Ton abgeschaltet (schaltet das Tray-Menü um) | `false` |

**Ton an/aus im Tray-Menü:** Rechtsklick auf das Symbol unten rechts → „Klingelton ausschalten".
Die Einstellung bleibt gespeichert. Ebenso per Kommandozeile: `Busylight3CX.exe --ringtone off`.

Der Ton verstummt in jedem Fall, sobald der Anruf angenommen wird, das Klingeln endet oder
Nicht stören eingeschaltet wird — und spätestens über die Notbremse `ringMaxSeconds`.

Der Ton sitzt im selben Befehl wie die Farbe, deshalb schreibt der Dienst während der Melodie
nichts ins Licht — jeder weitere Farbbefehl würde den Ton abbrechen. Wird der Anruf
angenommen oder Nicht stören eingeschaltet, verstummt er sofort.

Zum Probehören ohne Telefonat:

```
Busylight3CX.exe --ring kuandotrain 1 8 1 100   Kuando Train, Stufe 1, Ein-Zeit 10 s
Busylight3CX.exe --ring-alle 1                  alle neun Töne der Reihe nach, je 1 s
```

Farben sind in der Konfigurationsdatei einstellbar. Das Licht wird über USB/HID direkt
angesteuert; Kuando braucht alle 10 Sekunden ein Lebenszeichen ("Keepalive"), deshalb
läuft das Programm dauerhaft im Hintergrund (Tray-Symbol).

## Installation am Arbeitsplatz

1. `Busylight3CX.exe` an einen festen Ort kopieren, z. B. `C:\Programme\Busylight3CX\`.
2. Einmal starten (`Doppelklick`). Unten rechts erscheint das Symbol „Busylight 3CX".
3. Autostart einrichten: in der Eingabeaufforderung im Programmordner
   `Busylight3CX.exe --install-autostart`
   Damit startet das Programm bei jeder Anmeldung von selbst.

Voraussetzung: Das 3CX-Programm ist installiert und **der TAPI-Treiber ist eingerichtet**
(im 3CX-Programm unter Einstellungen → Integration „Install TAPI Driver", Nebenstelle muss
mit der TAPI-Zeile übereinstimmen). Die Nebenstellenliste steht in
`C:\ProgramData\3CXMultiLineTapi\3CXTAPI.ini`.

## Bedienung

* **Tray-Symbol** (rechts unten): Status anzeigen, Nicht stören, Konfiguration öffnen,
  Protokoll öffnen, Beenden.
* **Hotkey `Strg+Alt+D`**: Nicht stören ein/aus (in der Konfiguration änderbar).
* **Kommandozeile:**

```
Busylight3CX.exe --status             aktuellen Zustand anzeigen
Busylight3CX.exe --dnd on|off|toggle  Nicht stören schalten
Busylight3CX.exe --light 255,0,0 5    Licht direkt testen (ohne Telefonie, 5 Sekunden)
Busylight3CX.exe --ring kuandotrain 1 8 1 100   Klingelton probehören (leise, ohne Anruf)
Busylight3CX.exe --ring-alle 1        alle neun Töne der Reihe nach
Busylight3CX.exe --ringtone on|off    Klingelton schalten (merkt sich das)
Busylight3CX.exe --quit               Dienst beenden
Busylight3CX.exe --install-autostart  Autostart einrichten
Busylight3CX.exe --uninstall-autostart
```

## Konfiguration

Beim ersten Start entsteht `%APPDATA%\Busylight3CX\config.json`:

```json
{
  "lineMatch": "3CX",
  "lineNameContains": "",
  "pollMilliseconds": 250,
  "keepAliveSeconds": 10,
  "keepAliveTimeoutSeconds": 15,
  "hotkey": "Ctrl+Alt+D",
  "ringTone": 5,
  "ringVolume": 1,
  "ringOnTime": 100,
  "ringPlays": 0,
  "ringPauseSeconds": 3,
  "ringMaxSeconds": 180,
  "ringMuted": false,
  "vendorId": 10171,
  "productId": 15311,
  "colours": {
    "idle": [0, 0, 0],
    "ringing": [0, 0, 255],
    "talking": [255, 0, 0],
    "hold": [255, 150, 0],
    "dialing": [255, 0, 0],
    "dnd": [255, 70, 70]
  },
  "pulse": {
    "dialing": 2400,
    "ringing": 2400
  },
  "blink": {}
}
```

* `pulse` — sanftes Faden: Dauer einer vollen Periode in Millisekunden (dunkel → hell → dunkel).
* `blink` — hartes An/Aus als Alternative, je Zustand `[an-Millisekunden, aus-Millisekunden]`,
  z. B. `"blink": { "dnd": [500, 500] }`. Steht ein Zustand in keinem der beiden Felder,
  leuchtet er ruhig.

Zum Ausprobieren ohne Telefonie:

```
Busylight3CX.exe --light 255,0,0 10 pulse:2400     rot, 10 Sekunden sanft fadend
Busylight3CX.exe --light 255,255,0 10 blink:500,500 gelb, hart blinkend
Busylight3CX.exe --light 255,255,0                 gelb ruhig, 5 Sekunden
```

`lineNameContains` begrenzt die Suche auf die eigene Nebenstelle (z. B. `"123"`) — sinnvoll,
wenn die TAPI-Installation mehrere Leitungen enthält. Leer lassen heißt: die erste Leitung
nehmen, die zu `lineMatch` passt.

## Protokoll

`%APPDATA%\Busylight3CX\busylight3cx.log` (wird ab 2 MB um eine Datei rotiert).
Dort stehen Zustandswechsel, Verbindungsaufbau und Fehler. Beim Suchen von Fehlern zuerst
hier hineinschauen.

## Bekannte Grenzen

* **Wie genau 3CX den Zustand meldet, hängt von der App-Anbindung ab.** Ist sie intakt,
  liefert TAPI einzelne Rufzustände (klingeln, sprechen, halten). Die Zählwerte der
  Nebenstelle sind unabhängig davon immer verfügbar — damit funktioniert „im Gespräch = rot"
  und „Halten = amber" auch dann, wenn die Detailanbindung gerade klemmt.
* **Nach 3CX-Updates prüfen:** Die Anbindung zwischen 3CX-App und TAPI-Treiber wurde in der
  Vergangenheit bei App-Updates zurückgesetzt. Wenn das Licht nicht mehr reagiert: 3CX-Programm
  neu starten und die Integrations-Einstellung prüfen. Das Programm selbst erkennt eine
  fehlende Leitung und sucht sie alle 15 Sekunden erneut.
* **Kein Anhalten des Lichts über den Anruf hinaus:** Nach Auflegen geht es automatisch aus
  (Zustand „frei").

## Ablösung der Kuando-/Plenom-Software

Diese Installation ersetzt `kuando Busylight for 3CX TAPI` und (optional) `kuandoHUB`.
Beide dürfen nach erfolgreichem Test deinstalliert werden — solange sie laufen, schreiben
zwei Programme auf dasselbe Licht. Für einen Test genügt es, sie zu beenden.

## Installationsprogramm

`tools\build-installer.cmd` erzeugt eine einzelne `Busylight3CX-Setup.exe`, die alles
mitbringt: Sie beendet eine laufende Signalisierung, entfernt vorhandene Kuando-/Plenom-
Software (`kuandoHUB`, `kuando Busylight for 3CX TAPI`), legt die Programmdateien unter
`Programme\Busylight3CX` ab, richtet den Autostart für alle Benutzer ein und trägt sich in
die Softwareliste ein — damit ist auch das Entfernen später über Windows möglich.

Aufrufe:

```
Busylight3CX-Setup.exe              Installation (fragt einmal nach erweiterten Rechten)
Busylight3CX-Setup.exe /quiet        ohne Rückfragen, für Verteilung
Busylight3CX-Setup.exe /uninstall    entfernen
```

Das Programm prüft beim Einrichten, ob der 3CX-TAPI-Treiber vorhanden ist, und weist
sonst darauf hin — ohne ihn kann die Anrufsignalisierung nicht funktionieren. Ein
Protokoll jedes Durchlaufs steht unter `C:\ProgramData\Busylight 3CX\setup.log`.

**Zum späteren Entfernen** die Setup-Datei aufbewahren: Der Eintrag in der Windows-
Softwareliste verweist auf den Ort, von dem aus installiert wurde. Alternativ genügt es,
den Ordner `Programme\Busylight3CX` zu löschen und den Autostart-Eintrag unter
`HKLM\Software\Microsoft\Windows\CurrentVersion\Run` zu entfernen. Einstellungen und
Protokoll bleiben unter `%APPDATA%\Busylight3CX` liegen.

## Herkunft des Geräteprotokolls

Der HID-Befehlssatz für Kuando-Geräte wurde nach der freien Bibliothek
[busylight](https://github.com/JnyJny/busylight) erstellt (Apache License 2.0) und
byteweise gegen deren Referenzrahmen geprüft. Einzelheiten in `NOTICE`.

## Selbst bauen

Voraussetzung: .NET-8-SDK (lokal im Benutzerprofil reicht, siehe `tools\sdk-installieren.ps1`).

```
build.cmd                     Anwendung als Einzeldatei
tools\build-installer.cmd     Installationsprogramm (enthält die Anwendung)
```

Ergebnis: `src\Busylight3CX\bin\Release\net8.0-windows\win-x64\publish\Busylight3CX.exe` —
eine Einzeldatei mit allem Nötigen, auf dem Zielrechner ist keine .NET-Installation nötig.

## Projektaufbau

```
src/Busylight3CX/     der Dienst (TAPI lesen, Zustand bewerten, Licht schreiben, Tray, Hotkey)
src/Spike/            Wegwerf-Programm aus der Machbarkeitsprüfung (Nachweis der Einzelteile)
docs/                 Messprotokolle und Befunde der Prüfung
```
