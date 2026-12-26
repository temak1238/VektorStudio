# VektorStudio

Wandelt Bilder auf dem eigenen [SwarmUI](https://github.com/mcmonkeyprojects/SwarmUI)-Server in bearbeitbare SVG-Dateien um, für Windows und Android.

- Bild öffnen, hineinziehen, einfügen (Strg+V) oder auf Android aus einer anderen App teilen
- Bildtyp wählen (Grafik, Zeichnung, Foto) und zusehen, wie die SVG entsteht
- Original und SVG mit einem Schieberegler vergleichen, zoomen und verschieben
- als SVG oder PNG speichern, alle Ergebnisse bleiben im Verlauf
- **Schwarz-Weiß-Zeichnungen direkt nachzeichnen**, ohne KI und ohne Server: aus Datei, Scan oder Handyfoto wird eine Schnittdatei, die genau den Linien folgt. Schatten werden ausgeglichen, zu dünne Linien lassen sich gezielt auf eine Mindestbreite bringen. Gedacht zum Beispiel für Flexfolie auf T-Shirts (in Design Space „Spiegeln“ einschalten)
- **für den Plotter exportieren** (z. B. Cricut Design Space): je Farbe eine Lage mit geschlossenen Schnittpfaden, Breite in Millimetern, Warnung bei zu dünnen Stegen und zu kleinen Teilen
- die App darf währenddessen geschlossen werden, der Server rechnet weiter; auf Android meldet eine Benachrichtigung das fertige Bild
- helles und dunkles Design, Größe der Bedienung einstellbar

Am besten gelingen Logos, Diagramme und klare Zeichnungen. Fotos werden zu vereinfachten Illustrationen. Das Ergebnis schreibt ein Sprachmodell: Einzelheiten, Gesichter und Texte können vom Original abweichen.

Die Dauer hängt vom Bild ab. Auf einer RTX 3060 brauchte ein einfaches Logo rund 35 Sekunden, ein detailreiches Foto 22 Minuten.

## Server vorbereiten
Nötig sind ComfyUI ab 0.46 und nach Angabe der Node etwa 9 GB Grafikspeicher.

1. [ComfyUI-UnlimitedSVG](https://github.com/jtydhr88/ComfyUI-UnlimitedSVG) in den Ordner `custom_nodes` von ComfyUI legen (bei SwarmUI unter Windows `dlbackend\comfy\ComfyUI\custom_nodes`).
2. [`unlimited_svg.safetensors`](https://huggingface.co/jtydhr88/Unlimited-SVG-ComfyUI/blob/main/unlimited_svg.safetensors) (6,7 GB) in den Modellordner `text_encoders` legen.
3. Backend neu starten und in VektorStudio unter ☰ → „Server einrichten“ die Adresse eintragen, z. B. `192.168.1.20:7801`.

SwarmUI mit eigener Anmeldung wird noch nicht unterstützt.

## Installieren
**Windows:** `VektorStudio-<Version>-win-x64.zip` aus den [Releases](https://github.com/temak1238/VektorStudio/releases/latest) entpacken und `VektorStudio.exe` starten. Das Programm ist nicht signiert, Windows fragt deshalb beim ersten Start nach. Neue Versionen meldet es selbst.

**Android 8 oder neuer:** In [Obtainium](https://github.com/ImranR98/Obtainium) „App hinzufügen“ und als Quelle `https://github.com/temak1238/VektorStudio` eintragen.

## Daten
Bilder gehen nur an den eingetragenen Server. Die fertigen SVG-Dateien bleiben dort im Ausgabeordner von ComfyUI unter `svg` liegen. Das Windows-Programm fragt beim Start außerdem bei GitHub nach einer neuen Version.

## Bauen
.NET 10 SDK, für Android zusätzlich der Workload `android` und das Android SDK.

```powershell
dotnet run --project src/VektorStudio.Desktop
dotnet test tests/VektorStudio.Tests
pwsh build/Build-Package.ps1   # Windows-Paket und APK nach publish\
```

| Projekt | Inhalt |
|---|---|
| `src/VektorStudio.Core` | Verbindung, Aufträge, SVG bereinigen |
| `src/VektorStudio.App` | gemeinsame Oberfläche (Avalonia, Skia) |
| `src/VektorStudio.Desktop`, `src/VektorStudio.Android` | Startprogramme |

## Lizenz
[MIT](LICENSE). Node und Modell stehen unter ihren eigenen Lizenzen und gehören nicht zu diesem Projekt.
