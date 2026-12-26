# VektorStudio – Konzept und Stand

Bilder auf dem eigenen SwarmUI-Server in bearbeitbare SVG-Dateien umwandeln, mit derselben App für Windows und Android.

## Entscheidungen
- **Umwandlung:** Nodes aus [ComfyUI-UnlimitedSVG](https://github.com/jtydhr88/ComfyUI-UnlimitedSVG) mit dem Modell Unlimited-SVG von Baidu. Es schreibt Formen, Linien und echten Text als SVG, statt Farbflächen nachzuzeichnen.
- **Avalonia** wie StichIT: eine Oberfläche für beide Geräte. SVG zeichnet Svg.Skia (5.1.x, weil ab 5.2 SkiaSharp 4 nötig wäre, das nicht zu Avalonia 12.2 passt).
- **Verbindung** über `/ComfyBackendDirect` von SwarmUI, damit nur ein Port offen sein muss. Ohne SwarmUI geht auch ComfyUI direkt.
- **Status per Abfrage** (`history`, `queue`), die Live-Vorschau per WebSocket. Fällt der WebSocket aus, etwa weil Android die App schlafen legt, läuft der Auftrag trotzdem weiter. Seine Nummer wird gemerkt. Ist der Server weg, versucht die App es alle 30 Sekunden, beim Zurückkehren in die App und beim Neustart erneut. Zeit, in der das Gerät schläft, zählt nicht als Störung.
- **Android im Hintergrund:** Ein Vordergrunddienst hält die App während einer Umwandlung wach und zeigt den Stand (`JobService`). Ist der Server 15 Minuten weg, endet er, um den Akku zu schonen. Die fertige Meldung kommt nur, wenn die App nicht zu sehen ist, und öffnet das Ergebnis.
- **Abbrechen** immer mit der Nummer des Auftrags, damit nie eine fremde Generierung endet.
- **Bild als temporärer Upload:** ComfyUI schreibt den Workflow in die Metadaten der SVG. Mit einem Bild als Base64 stünde dort das ganze Foto.
- **SVG wird bereinigt**, bevor sie gezeigt oder gespeichert wird: keine Metadaten, Skripte, eingebetteten Bilder oder Verweise nach außen.
- **Bildtyp statt Temperatur:** Grafik 0, Zeichnung 0,3, Foto 0,6, nach der Empfehlung der Node.
- Bilder gehen mit höchstens 2048 Punkten zum Server, mehr wertet das Modell nicht aus.

- **Plotter-Export über ein gezeichnetes Bild** statt über die Formen selbst: Verläufe, Unschärfe, Deckkraft, Linien und Text ergeben so ohne Sonderfälle geschlossene Flächen. Gezeichnet wird ohne Kantenglättung, damit keine Mischfarben als Lagen entstehen. Konturverfolgung aus dem eigenen Prototyp FotoZuPlot.
- **Lagen unterlegen** nur um 1 mm unter angrenzende und ganz unter umschlossene Farben, das spart Folie.
- Abstände in Millimetern: Kurven weichen höchstens rund 0,1 mm ab, Stege unter 1 mm werden gemeldet, ebenso weggefallene Kleinteile.

- **Direktes Nachzeichnen** (`LineBuilder`) für Schwarz-Weiß: Die Kontur folgt den Graustufen am Linienrand statt einem harten Schwarz-Weiß-Bild. Papierton und Schatten werden vorher herausgerechnet, die Kontur zwischen den Ecken geglättet. Gemessen an einer Zeichnung mit bekannter Form (180 mm breit): größte Abweichung 0,25 mm, auch bei einem künstlich verschlechterten Foto (`LineTests`).

- **Dünne Linien verstärken** (`ThinLines`): Um die Mittellinie zu schmaler Stellen kommt die Mindestbreite, breitere Stellen bleiben unverändert, der Übergang läuft weich aus. Laufen dabei Zwischenräume zu, meldet die App es.
- **Weichzeichnen** der Kanten spart dünne Linien und Spalte aus, sonst verschwänden sie bei kleinen Motiven.

## Stufen
| | Inhalt | Stand |
|---|---|---|
| 1 | Umwandeln, Vorschau, Vergleich, Verlauf, SVG und PNG speichern | fertig |
| 2 | Plotter-Export (Cricut): geschlossene Pfade je Farbe, Linien und Text als Flächen, Größe in mm | fertig, Test in Design Space offen |
| 2b | Schwarz-Weiß-Zeichnung direkt nachzeichnen, ohne KI | fertig |
| 3 | Mehrere Bilder nacheinander | offen |
