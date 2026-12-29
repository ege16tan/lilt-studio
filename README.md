# ELRC Studio

Enhanced-LRC-Editor: Wort-für-Wort-Timing (Karaoke) für LRC-Dateien, als einzelne Offline-HTML-Datei.

## Nutzen

1. `elrc-editor.html` herunterladen und im Browser öffnen (Handy oder Desktop). Es läuft komplett offline, ohne Server und ohne Installation.
2. Song wählen (MP3, M4A, FLAC, OGG, WAV). Liegen synchronisierte Lyrics in den Metadaten, werden sie automatisch übernommen. Sonst LRC-Text einfügen und interpolieren.
3. In der Zeilenliste eine Zeile antippen, um den Zeilen-Editor zu öffnen: nur der Zeitbereich der Zeile wird abgespielt, Wörter werden per Tippen auf ihre Startzeit gesetzt, danach ist die Zeile in Wörter aufgeteilt.
4. Export: ELRC-Text kopieren oder herunterladen, plus Prüf-Tabelle und Warnungen.

## Aufbau

- `elrc-editor.html` – der fertige Build (diese Datei nutzt man).
- `elrc-editor/src/` – Quellen: `core.js` (Parsen, Interpolieren, ELRC-Ausgabe), `audio.js` (Lyrics aus Metadaten), `app.js` (Bedienung), `body.html`, `style.css`, `song.css`, `build.mjs`.
- `elrc-editor/tests/` – Node-Tests für Kern und Metadaten.
- `elrc-editor/fixtures/` – Demo-Dateien.
- `elrc-editor/docs/` – Recherche und Design-Notizen. Screenshots sind nicht Teil des Repos.

## Bauen

```
node elrc-editor/build.mjs
```

Erzeugt `elrc-editor.html` und `index.html` (gleicher Inhalt).

## Tests

```
node --test elrc-editor/tests/core.test.mjs elrc-editor/tests/audio.test.mjs
```
