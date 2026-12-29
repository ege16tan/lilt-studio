# Enhanced LRC / A2 – Recherche für den Editor

## Die 8 wichtigsten Regeln

1. Eine Enhanced-LRC-Zeile hat üblicherweise einen Zeilenzeitstempel in `[…]` und Inline-Zeitstempel in `<…>`.
2. In A2 markieren `<Zeit>` den **Beginn des folgenden Textsegments**; es ist also nicht grundsätzlich ein Endzeit-Format.
   Quelle: https://amll.dev/en/guides/lyric/formats.html
3. Übliche Zeitformen sind `mm:ss`, `mm:ss.f`, `mm:ss.xx` und `mm:ss.xxx`. Es gibt keine durchgängig verbindliche Spezifikation.
4. `hh:mm:ss.xx` ist in den geprüften A2-Quellen nicht als Standardform bestätigt. Für Interoperabilität auf `mm:ss.xx` setzen.
5. Ein abschließendes `<Zeit>` wird von manchen Varianten als explizite Grenze/Ende verwendet; andere lassen es weg. Unser Profil schreibt es nach dem letzten Wort jeder Zeile.
6. Leerzeichen sind Text. Erhaltet sie zwischen Segmenten; beide Schreibweisen (mit/ohne Abstand um `<…>`) kommen vor. Unser Profil: ein Leerzeichen zwischen Wörtern, Zeitstempel direkt am Wort.
7. `[offset:+/-N]` ist ein Millisekunden-Offset. A2-Implementierungen können abweichen; der Editor übernimmt den Tag unverändert und rechnet ihn nicht in die Zeiten ein.
8. ESLyric ist nicht einfach A2 mit anderen Klammern: In der ESLyric-Variante stehen eckige Inline-Marken für Wort-Enden; A2/SPL nutzen spitze Klammern für Segmentanfänge.

## Zeitstempel

AMLL beschreibt `<mm:ss.xx>`: jede Marke gibt den Beginn des folgenden Textsegments an. Nicht passende Klammertexte gelten als normaler Text.
Quelle: https://amll.dev/en/guides/lyric/formats.html

AirLyrics dokumentiert Beispiele mit keinem bis drei Nachkommastellen sowie Punkt- und Doppelpunktvarianten (`[00:12]`, `[00:12.34]`, `[00:12:34]`, `[00:12.345]`); dieselben Formen sind in spitzen Wortmarken nutzbar.
Quelle: https://github.com/AirLyrics/AirLyrics/blob/main/docs/LYRICS_FORMAT.md

## Segmentenden, Leerzeichen, Silben

- A2-Startmarken bestimmen Segmentanfänge; das Ende ergibt sich aus der nächsten Marke. Der AMLL-Generator schreibt zusätzlich eine abschließende Zeitmarke für das letzte Wort.
  Quelle: https://github.com/amll-dev/applemusic-like-lyrics/blob/main/packages/lyric/src/formats/lrc/generator.ts
- EasyLRC beschreibt zwei Layouts: Tags mit Abständen und abschließendem Tag, oder Tags direkt am Wort ohne Abschluss.
  Quelle: https://easylrc.com/blog/enhanced-lrc-format-examples
- Silben-Timing ist in A2/SPL technisch dasselbe wie Wort-Timing: Jede Marke begrenzt ein Textsegment, das auch eine Silbe sein kann. Der Editor trennt Wörter deshalb nur mit einer Heuristik in Silben.

## Metadaten, Wiederholungen, Leerzeilen

- Übliche Tags: `[ar:]`, `[ti:]`, `[al:]`, `[by:]`, `[offset:]`, `[length:]`, `[re:]`. Sie sind Metadaten, keine Zeitmarken.
  Quelle: https://github.com/Subtitld/subtitld/blob/master/src/subtitld/modules/lrc.py
- Mehrere Zeilenzeitstempel vor einem Text wiederholen die Zeile; Parser erzeugen daraus mehrere Einträge.
  Quellen: https://github.com/Borewit/music-metadata/blob/master/lib/lrc/LyricsParser.ts
- Blankzeilen und Metadaten werden von gängigen Parsern übersprungen; der Editor lässt Blankzeilen weg.
- Positiver `[offset:]` verschiebt gewöhnliche LRC-Zeiten (Lyrics erscheinen früher). Wirkung auf Inline-Marken ist playerabhängig.

## Beispiele aus Quellen

A2 (AMLL):
```text
[00:00.00] <00:00.04> When <00:00.16> the <00:00.82> truth <00:01.29> is
```
A2 (AirLyrics):
```text
[00:12.34]<00:12.34>I <00:12.60>love <00:12.95>you
```
A2 mit Abschluss-Tag (AMLL-Generator-Test):
```text
[00:01.120]<00:01.120>Hello <00:02.120>World<00:03.000>
```

## Unsicherheiten

Keine einheitliche Norm. Unterschiede bei Abschluss-Tags, Abständen und Segmentgröße. Der Editor liest tolerant, erhält Text verlustfrei und exportiert ein dokumentiertes Profil: `[mm:ss.xx]`, `<mm:ss.xx>` direkt am Wort, ein Leerzeichen zwischen Wörtern, Abschluss-Tag nach dem letzten Wort, keine Leerzeilen.
