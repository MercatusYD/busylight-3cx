# Befunde der Machbarkeitsprüfung (01.12.2026)

Rechner: Windows 11, Arbeitsplatz mit Kuando Busylight und 3CX-Programm (Store-Version).

## Gerät (Licht)

| Punkt | Wert |
| --- | --- |
| USB-Kennung | `VID_27BB` / `PID_3BCF` (Kuando Busylight Omega) |
| Anbindung | HID, vom Hersteller definiertes Gerät — direkt ansteuerbar, kein Kuando-Treiber nötig |
| Windows-Meldung | OutputReportByteLength = 65 Byte (1 Byte Report-ID `0x00` + 64 Byte Befehl) |
| Besonderheit | Kuando hält die Farbe nur mit Keepalive: alle 10 s senden, Zeitfenster 15 s |
| Auflage | Gerät gibt nichts zurück — Funktion ist nur **sichtbar** prüfbar |

Der Befehlssatz wurde aus der Python-Bibliothek `busylight-core` nach C# übertragen und
**bytegleich** gegen Referenzrahmen geprüft (aus, rot, grün, amber, Keepalive: 5/5 Treffer).

Wichtig: Die Bibliothek schreibt unter Windows erst ab Version **2.5.0** korrekt (davor
fehlte das Report-ID-Byte, Schreibvorgänge verschwanden still — Symptom: „kein Fehler,
kein Licht" bei Windows 11).

## Telefonie (TAPI)

| Punkt | Befund |
| --- | --- |
| Treiber | `3CXMultilineTAPI 1.0.33`, Anbieter `3CXTapiSrvProvML.tsp`, Dienst „Telephony" läuft |
| Leitung | Provider `3CX Multiline TAPI Service Provider`, Zeile `123 : Beispiel-Nebenstelle` |
| Nebenstellenbindung | `C:\ProgramData\3CXMultiLineTapi\3CXTAPI.ini` (muss zur App-Nebenstelle passen) |
| Öffnen als Mithörer | funktioniert (`lineOpen` Monitor-Rechte, ohne Fenster, ohne COM) |
| Öffnen als Besitzer | funktioniert ebenfalls (Rückgabe 0) |
| Ruf-Handles | **kommen an, sobald die Anmeldung stimmt** (siehe Korrektur unten): `htCall=…` je Anruf |
| Benachrichtigungen | **kommen an** (`OFFERING`, `RINGBACK`, `CONNECTED`, `IDLE`) — siehe Korrektur unten |
| Adressstatus | funktioniert zusätzlich und ist live: `dwNumActiveCalls` geht im Gespräch von 0 auf 1, danach zurück auf 0 |
| Zählwerk „RingsNoAnswer" | während des Anrufs unverändert (10) — als Signal nicht brauchbar |
| Ringmodus (`LINEDEVSTATUS`) | bleibt 0, auch beim Klingeln — als Signal nicht brauchbar |

### Korrektur vom 02.12.2026 — die erste Auswertung war falsch

Die erste Fassung las aus den leeren Ergebnissen, der Treiber liefere grundsätzlich keine
Rufdetails. Das war ein Fehler in **unserer** Anmeldung, und zwar gleich dreifach:

1. `lineInitializeEx` hat **sieben** Parameter (kein `extVersion`). Unsere Signatur hatte
   acht — dadurch las TAPI den falschen Zeiger und lehnte mit `0x8000004d`
   (`LINEERR_STRUCTURETOOSMALL`) ab. Der Parameterblock muss außerdem als roher Puffer
   übergeben werden: `dwTotalSize` an Offset 0, `dwOptions` an Offset 12.
2. **Ohne Abholung der Meldungen schickt TAPI gar nichts.** Anmeldung über
   `lineInitializeEx` mit `LINEINITIALIZEEXOPTION_USEEVENT` (0x2) und ein eigener Thread,
   der `lineGetMessage` in einer Schleife aufruft.
3. Ohne **`LINEINITIALIZEEXOPTION_CALLHUBTRACKING`** (0x80000000) darf ein zweites Programm
   die Anrufe des 3CX-Programms auf derselben Leitung nicht sehen. Der 3CX-Treiber nimmt
   `0x80000002` (Ereignis + Mitverfolgung) an — geprüft mit allen Varianten, alle Rückgaben 0.

Sobald Punkt 1–3 erfüllt sind, kommen die Rufzustände an (Messung 02.12.2026, echte Anrufe):
`RINGBACK` beim Wählen, `OFFERING` beim Klingeln, `CONNECTED` im Gespräch, `IDLE` danach.

**Lehre:** Ein leerer Ergebnisstand ist erst dann ein Befund über den Treiber, wenn die
Anmeldung nachweislich korrekt war. Der Zählwerks-Weg bleibt als Rückfall nützlich — er
kann aber „klingelt" nicht von „im Gespräch" unterscheiden, weil ein klingelnder Anruf dort
schon als belegt zählt (genau der Grund, warum das Licht beim Klingeln rot statt gelb war).

Messung während eines echten Anrufs (Zählwert-Brücke, Protokoll `counter-log.txt`):

```
[17:52:06] active=1 onHold=0 inUse=1 rings=10 -> rgb(255,0,0)   (im Gespräch: rot)
[17:52:20] active=0 onHold=0 inUse=1 rings=10 -> rgb(0,0,0)     (aufgelegt: aus)
```

**Folge für den Dienst:** Er bewertet zuerst Ruf-Details (falls der Treiber sie liefert) und
fällt sonst auf die Zählwerte zurück. Damit ist „im Gespräch = rot" und „Halten = amber"
immer gegeben; „klingelt" und „wählt" nur, wenn die Detailanbindung steht.

## Fehler, die während der Prüfung gefunden wurden

* **`lineSetStatusMessages` mit `0xFFFFFFFF` für Leitung/Adresse** scheitert
  (`0x8000002C`, ungültiger Call-State). Mit `0` an diesen Stellen wird jede Maske bis
  `0xFFFF` akzeptiert. Standardmäßig ist die Statusmeldung ohnehin **abgeschaltet** —
  reines Zuhören hört also nichts, deshalb aktives Abfragen im 250-ms-Takt.
* **`RandomAccess.Write` / `FileStream` auf einem HID-Handle** wirft
  `NotSupportedException: Stream does not support seeking` — Schreiben muss über
  `WriteFile` (P/Invoke) laufen.
* **Zwei Stream-Wrapper auf derselben Named Pipe** werfen beim Aufräumen
  `ObjectDisposedException: Cannot access a closed pipe`, nachdem die Gegenseite beendet hat —
  die Antwort ist dann schon gelesen, wird aber durch die Ausnahme verworfen. Abhilfe:
  `leaveOpen: true` beim Writer/Reader und nur den Pipe-Client selbst schließen.
* **Die Plenom-Software blockiert das Gerät nicht.** Während `kuandoHUB` und
  `Busylight for 3CX TAPI` liefen, ließ sich das Licht öffnen und beschreiben. Für einen
  Test genügt es daher, die Programme zu beenden; Deinstallieren ist erst nach erfolgreichem
  Umbau nötig.


## Fähigkeitsabfrage des 3CX-Treibers (01.12.2026, nur lesend)

`lineGetDevCaps` und `lineGetAddressCaps` (Modus `caps` der Prüfsonde) melden:

| Abfrage | Ergebnis |
| --- | --- |
| Meldbare Rufzustände der Adresse | IDLE, OFFERING, ACCEPTED, **DIALING (Wählen)**, RINGBACK, BUSY, CONNECTED, PROCEEDING, DISCONNECTED, UNKNOWN |
| Adressfunktionen | **nur MAKECALL** — kein FORWARD, kein FORWARDDND |
| Weiterleitungsmodi | keine (0), max. Einträge 0 |
| Adresszustände (Meldungen) | keine |
| setzbarer Gerätestatus | 0 |
| Leitungsfunktionen | nur MAKECALL |
| max. aktive Rufe je Adresse | 1 |
| Adressen | 1 (Adress-IDs 0–3 liefern dieselben Fähigkeiten, ohne Namen) |

Gleichzeitig liefert der Treiber **keine Ruf-Handles** (`lineGetNewCalls` immer leer)
und **keine Meldungen**. Er behauptet also, Rufzustände melden zu können, gibt sie aber
nicht heraus — ein weiteres Indiz, dass die Anbindung zwischen 3CX-Programm und
TAPI-Treiber gestört ist und nicht unsere Abfrage.

**Folgerungen**

* „Wählt" ist im TAPI-Interface vorgesehen (DIALING/RINGBACK/PROCEEDING sind zugesagt).
  Sobald der Treiber wieder Rufdetails liefert, ist die Anzeige umsetzbar.
* **„Nicht stören" ist über TAPI nicht übertragbar.** Der Treiber kennt weder
  Weiterleitung noch Nicht-stören; es gibt kein Feld, das den 3CX-Status trägt.
* Das 3CX-Programm in Version 20 hat auch sonst **keine Status-Schnittstelle**. Im
  3CX-Forum ist der Fall genau beschrieben (Kuando-Lichter, die deshalb nur „im Gespräch"
  erkennen und Nicht-stören als „verfügbar" anzeigen) — ohne Lösung von 3CX.
* Offizieller Weg für Statusdaten wäre die **Call Control API**. Laut 3CX-Dokumentation
  nur mit **8SC+ AI-Lizenz**, es kann **nur ein Programm gleichzeitig** verbinden und
  Anfragen werden **nur vom PBX-Rechner selbst** beantwortet.
* Die lokalen Dateien des 3CX-Programms enthalten keinen lesbaren Status
  (nur eine 1,7 kB große Binärdatei) — als Quelle unbrauchbar.

## Verwendete Werkzeuge der Prüfung

Die Prüfsonde kennt die Modi `caps` (Fähigkeiten), `watch` (100-ms-Mitschrift aller
Zählwerte), `counter`, `probe`, `tapi`, `pipe`, `light`.

## Versionen

* 3CX-Programm: Store-Version `20.0.1076` (V5.4, Januar 2026)
* Plenom: `kuandoHUB 2.1.4`, `kuando Busylight for 3CX TAPI 1.0.11` (32 Bit, `Atapi.dll`)
* .NET auf diesem Rechner: nur Laufzeit 8.0.34 — SDK wurde lokal nachinstalliert

## Klingelton — was die alte Software wirklich machte (02.12.2026)

Frage war, wie das melodische Klingeln von früher erzeugt wurde. Die Beweise lagen noch auf
dem Rechner: Das Installationspaket der alten TAPI-Software stand unverändert in `%TEMP%`
(eine Deinstallation räumt den Zwischenspeicher nicht auf), ihre Konfiguration in
`HKCU\Software\Busylight`, und das Programm selbst ließ sich mit einem Zwischensprache-Leser
(Mono.Cecil) zerlegen.

| Befund | Ergebnis |
| --- | --- |
| Tondateien im Paket | **keine** — im ganzen Paket kein RIFF/WAVE-Block; alle Töne kommen aus dem Gerät |
| Vorgabe-Lautstärke | 25 % (`ActualBusylightVolume`) |
| Farbe beim Klingeln | blau (`Ringing`: Blue 100, Red 0, Green 0) |
| Ton beim Klingeln | Eintrag `SoundClip`, Vorgabe **5** |
| Klangauswahl des Programms | `BusylightSoundClip`: 1 OpenOffice, 2 Quiet, 3 Funky, 4 FairyTale, **5 KuandoTrain**, 6 TelephoneNordic, 7 TelephoneOriginal, 8 TelephonePickMeUp, 9/10 IM |
| Weg des Anrufs | `TapiManager_LineRinging` → `Busylight.Ringing` → `Alert(Farbe, SoundClip, Lautstärke)` |
| `BusyInCallSequence` (4/40/85/100/85/45/12) | **Helligkeitsverlauf des Lichts** (Faden), kein Ton |

Der alte Klingelton war also **„Kuando Train"** (Klang Nr. 5, Gerätewert 21), dazu blaues Licht
bei 25 % Tonlautstärke.

**Der Stolperstein:** Der Ton sitzt im selben Rahmen wie die Farbe, und die Ein-Zeit
(Feld `duty cycle on`, in Zehntelsekunden) entscheidet, ob die Melodie durchläuft. Mit
Ein-Zeit 0 startet das Gerät den Klang sofort wieder neu — man hört dann nur den ersten Ton
in Dauerschleife. Mit Ein-Zeit 100 (10 s) läuft die Melodie sauber durch. Am Gerät geprüft:
Ein-Zeit 0 = „wiederholt nur den ersten Ton", Ein-Zeit 100 = volle Melodie.

Der Dienst spielt den Ton deshalb als **einen** Rahmen (Farbe + Melodie) und schreibt während
der Melodie nichts ins Licht — jeder weitere Farbbefehl würde ihn abbrechen. Beim Annehmen
des Anrufs oder bei Nicht stören wird er sofort stummgeschaltet.
