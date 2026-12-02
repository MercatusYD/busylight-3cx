# Mitwirken

Kurz und sachlich — das Projekt ist klein und soll es bleiben.

## Grundsätze

* **Eine Einzeldatei, keine Abhängigkeiten.** Die Anwendung wird selbsttragend als eine
  EXE gebaut; auf den Arbeitsplätzen läuft kein Python und keine Zusatzinstallation.
* **Fremdsoftware wird nicht vorausgesetzt.** Das Licht wird direkt über USB/HID
  angesprochen, nicht über die Software des Herstellers.
* **Änderungen am Geräteprotokoll byteweise belegen.** Das Gerät gibt nichts zurück.
  Wer den Rahmenaufbau anfasst, prüft ihn gegen die Referenzrahmen aus
  `src/Busylight3CX/KuandoFrames.cs` (Selbstprüfung beim Start) — sonst schlägt der
  Fehler still zu: kein Fehler, kein Licht.
* **Kein Test gegen die laufende Telefonanlage.** Mitprotokollieren bei echten Gesprächen
  ist in Ordnung; Anrufe auslösen oder fremde Nebenstellen anfassen nicht.

## Bauen

```
build.cmd                       Anwendung als Einzeldatei
tools\build-installer.cmd       Installationsprogramm mit eingebetteter Anwendung
```

Beides lokal, nie über eine Pipeline. Fehlt das .NET-8-SDK, hilft
`tools\sdk-installieren.ps1` (installiert im Benutzerprofil, keine Administratorrechte).

## Prüfen

Es gibt keine Testsuite. Was stattdessen zählt:

1. `--light R,G,B [Sekunden] [pulse:periodMs | blink:anMs,ausMs]` schreibt jeden Wert mit
   Zeitstempel mit — damit sind Farbe und Effekt ohne Telefonie nachweisbar.
2. `--status` zeigt den berechneten Zustand, die Farbe, den aktiven Effekt und die
   Zählwerte des Treibers.
3. Nach Änderungen an der TAPI-Anbindung: echte Testanrufe (einer ausgehend, einer
   eingehend) und im Protokoll nach `Rufzustand htCall=` sehen.

## Sprache

Kommentare, Protokollausgaben und Dokumentation auf Deutsch, Bezeichner im Quelltext
ebenfalls deutsch, wo es natürlich wirkt. Fehlermeldungen an Benutzer immer auf Deutsch.
