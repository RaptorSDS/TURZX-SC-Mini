# TURZX SC Mini

**Star Citizen auf dem 3,5"-Zusatzdisplay.** Eine kleine Windows-Tray-App, die die lokale Star-Citizen-Telemetrie
liest, daraus ein Cockpit-Dashboard malt (Schiff oben, Pilot unten) und es direkt über USB an ein oder zwei
günstige 3,5"-Displays schickt (Turzx, XuanFang / Turing Rev. B). Größere Turzx-USB-Displays (4,6", 5,2" …)
bekommen dasselbe Bild hochskaliert.

![Dashboard im Querformat](docs/vorschau-quer.png)

Erstellt von **Tobias Baumann ([@RaptorSDS](https://github.com/RaptorSDS))**. Nur für nicht-kommerzielle Nutzung,
siehe [Lizenz](#lizenz).

> Inoffizielles Fan-Projekt. Nicht verbunden mit Cloud Imperium Games, Roberts Space Industries oder dem
> Hersteller der Displays. Star Citizen® ist eine Marke von Cloud Imperium Rights LLC.

## Funktionen

- Ein Programm, kein Hintergrunddienst: Telemetrie (gRPC, `127.0.0.1:2942`) → Dashboard → COM-Port
- Bis zu zwei Displays gleichzeitig, pro Display eigener Anschluss, Protokoll, Helligkeit und Ausrichtung
- Hochkant 320 × 480 oder quer 480 × 320, um 180° drehbar
- Nach dem ersten ganzen Bild werden nur noch geänderte Bildkacheln gesendet
- Schiffsbilder für 18 Schiffsklassen, alle ~300 Schiffe und Fahrzeuge zugeordnet; eigene Bilder einfach in
  den Ordner `ships` legen
- Abgesteckte Displays werden automatisch wieder verbunden
- Sterne als Bildschirmschoner, wenn das Spiel länger aus ist

## Download

Fertige Programme gibt es unter **[Releases](../../releases/latest)**:

| Datei | Inhalt |
| --- | --- |
| `TURZX-SC-Mini-<version>-win-x64.zip` | `TURZX.SC.Mini.exe` + DLLs + `ships\` (klein, braucht die [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/download/dotnet/10.0)) |
| `TURZX-SC-Mini-<version>-win-x64-standalone.zip` | eine einzelne EXE (~50 MB, läuft ohne installiertes .NET) + `ships\` |

ZIP entpacken, `TURZX.SC.Mini.exe` starten. Der Ordner `ships` muss neben der EXE liegen; ohne ihn werden
einfache Umrisse statt Bilder gezeichnet.

> Manche Virenscanner melden selbst gebaute, unsignierte .NET-Programme fälschlich. Die EXE wird
> öffentlich per GitHub Actions aus genau diesem Quellcode gebaut; im Zweifel selbst bauen (siehe unten).

## Star Citizen vorbereiten

Die Telemetrie-Schnittstelle des Spiels ist standardmäßig aus. Im Tray-Menü
**Telemetrie in Star Citizen einschalten…** wählen und den Ordner `…\StarCitizen\LIVE` angeben, oder von Hand:

- **4.x:** Benutzer-Umgebungsvariable `GRPC_CLIENT_SERVER_ENABLED=true` setzen
- **5.x:** in `LIVE\user.cfg` die Zeile `server.game.telemetry.enabled = 1` eintragen

Danach Star Citizen neu starten.

## Bedienung (Klick aufs Tray-Symbol, links oder rechts)

| Menü | Wirkung |
| --- | --- |
| **Display 1 / Display 2 → Anschluss** | COM-Port wählen oder `Aus`. Erkannte Displays stehen dabei (`COM3 (Turzx)`, `COM7 (XuanFang)`), darunter große Turzx-USB-Displays (`USB 5.2 inch (1280x720) – skaliert`). Ein Anschluss gehört immer nur einem Display. |
| **→ Protokoll** | `Automatisch` (aus der USB-Seriennummer, sonst Turzx), `Turzx` oder `XuanFang (Rev. B)` |
| **→ Helligkeit** | 0 (dunkel) bis 100 %, wirkt sofort |
| **→ Ausrichtung** | `Hochkant` 320 × 480 (Schiff oben, Pilot unten) oder `Quer 90°` 480 × 320 (Schiff links, Pilot rechts) |
| **→ Um 180° drehen**, **Neu senden** | Anschluss neu öffnen und ganzes Bild senden |
| **Vorschau** | aktuelles Bild von Display 1 |
| **Telemetrie in Star Citizen einschalten…** | schaltet die Schnittstelle wie oben beschrieben ein |
| **Schiffsbilder-Ordner öffnen** | Ordner `ships` neben der EXE |
| **Sterne nach 15 min offline** | Bildschirmschoner: Ist das Spiel 15 min zu oder nur im Menü, ziehen 4–5 kleine Sterne um den Ring langsam nach außen. Ab Werk an. |
| **Mit Windows starten** | Eintrag unter `HKCU\…\Run` |

Beim ersten Start wird ein Turzx-Port automatisch Display 1 und ein XuanFang-Port Display 2 zugeordnet.
Einstellungen liegen in `%APPDATA%\TURZX.SC.Mini\settings.json`. Ein anderes Programm (z. B. die
Hersteller-Software) darf nicht gleichzeitig denselben Anschluss benutzen.

### Eigene Schiffsbilder

Im Ordner `ships` wird in dieser Reihenfolge gesucht (`.png`, `.jpg` oder `.bmp`, erster Treffer gewinnt):

1. die volle Schiffsklasse, z. B. `AEGS_Gladius.png`
2. der Anzeigename, z. B. `Gladius.png`
3. kürzere Teile der Klasse, z. B. `DRAK_Cutlass.png` für alle Cutlass-Varianten oder `AEGS.png` für alle Aegis-Schiffe
4. das Bild der Schiffsart (`_fighter.png`, `_freighter.png`, …) laut `ship-kinds.json`

Am besten ein transparentes PNG von oben, Nase nach oben. Details in [ships/README.txt](ships/README.txt).

### Große Turzx-Displays (USB)

Das 320 × 480-Bild wird hochskaliert (Seitenverhältnis bleibt, Rest schwarz), bei Bedarf gedreht und als JPEG
gesendet. Voraussetzung ist der WinUSB-Treiber der Turzx-Software. Diese Unterstützung ist noch nicht an
echter Hardware getestet.

![Skaliert auf ein großes USB-Display](docs/vorschau-usb-skaliert.png)

## Selbst bauen

Voraussetzung: [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Gebaut wird für Windows x64
(auch unter Linux/macOS möglich, das Programm läuft aber nur unter Windows).

```powershell
git clone https://github.com/RaptorSDS/TURZX-SC-Mini
cd TURZX-SC-Mini

# EXE + DLLs + ships\ (braucht die .NET 10 Desktop Runtime)
dotnet publish src/TURZX.SC.Mini -c Release -o out/framework

# eine einzelne EXE (~50 MB, ohne .NET lauffähig) + ships\
dotnet publish src/TURZX.SC.Mini -c Release -p:SelfContained=true -p:PublishSingleFile=true -o out/standalone
```

### Release mit fertiger EXE

Der Workflow [`.github/workflows/release.yml`](.github/workflows/release.yml) baut beide Varianten auf einem
Windows-Runner und hängt die ZIPs an den Release:

1. Auf GitHub **Releases → Draft a new release**, neuen Tag wie `v1.0.1` anlegen, **Publish release**.
2. Nach ein paar Minuten liegen beide ZIPs unter dem Release. Die Versionsnummer der EXE kommt aus dem Tag.

Jeder Push und Pull Request wird außerdem probeweise gebaut (Artefakte unter **Actions**).

## Projektaufbau

| Ordner | Inhalt |
| --- | --- |
| `src/TURZX.SC.Mini` | Tray-App: Menü, Einstellungen, Ausgabe an die Displays |
| `src/Shared/Display` | Display-Protokolle (Turzx seriell, XuanFang Rev. B, skalierte USB-Displays), Port-Erkennung |
| `src/Shared/Telemetry` | gRPC-Telemetrie, Werte, Dashboard-Zeichnung, Schiffsbilder-Auswahl |
| `src/TURZX.WinUsbDisplay` | WinUSB-Zugriff auf die großen Turzx-Displays |
| `ships` | Schiffsklassen-Bilder und Zuordnung `ship-kinds.json` |

## Quellen und Danksagung

- **TURZX Open Source** von xushouzun ([github.com/xushouzun/TurzxOpenSource](https://github.com/xushouzun/TurzxOpenSource),
  MIT-Lizenz): Grundlage für die Display-Protokolle und den WinUSB-Zugriff.
- **sc-telemetry-api** von SpartanWolf723 ([github.com/SpartanWolf723/sc-telemetry-api](https://github.com/SpartanWolf723/sc-telemetry-api)):
  Beschreibung der Star-Citizen-Telemetrie (`sc_telemetry_v1.proto`); Schnittstelle und Feldnamen stammen von
  Cloud Imperium Games.
- **Star Citizen Wiki API** ([api.star-citizen.wiki](https://api.star-citizen.wiki), [StarCitizenWiki](https://github.com/StarCitizenWiki)):
  Liste aller Schiffe und Fahrzeuge für `ships/ship-kinds.json`.
- NuGet-Pakete: Grpc.Net.Client und Grpc.Tools (Apache 2.0), Google.Protobuf (BSD-3-Clause),
  System.IO.Ports (MIT).

Vollständige Hinweise und Lizenztexte der Fremdteile: [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

## Lizenz

Copyright © 2026 Tobias Baumann ([@RaptorSDS](https://github.com/RaptorSDS)).

Dieses Projekt steht unter der **[PolyForm Noncommercial License 1.0.0](LICENSE.md)**:

- ✅ privat nutzen, ändern, weitergeben, für Hobby, Bildung, Forschung und gemeinnützige Zwecke
- ✅ Bedingung: der Hinweis auf den Ersteller (`Required Notice` in [LICENSE.md](LICENSE.md)) muss bei jeder Weitergabe erhalten bleiben
- ❌ keine kommerzielle Nutzung (z. B. Verkauf, Beilage zu verkaufter Hardware, Einbau in kommerzielle Produkte)

Für eine kommerzielle Nutzung bitte vorher den Ersteller fragen. Übernommene Teile von Dritten behalten ihre
eigene Lizenz (siehe [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md)).
