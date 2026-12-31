# LILT Studio

- Die WinUI-App in `prototypes/winui` ist die Vorderseite. Dort wählt man Songs aus, spielt sie ab und sieht synchronisierte Lyrics. Das Studio zum Bearbeiten von Timing und Animationen ist ein separater Bereich.
- Nach UI-Änderungen den aktualisierten Windows-Build starten. Vor Desktop-Prüfungen den Pfad der laufenden EXE kontrollieren.

## GitHub und Releases

- Für dieses Projekt immer [ege16tan/lilt-studio](https://github.com/ege16tan/lilt-studio) als GitHub-Ziel für Branches, Pushes und Releases verwenden. Vor jedem Push oder Release das Ziel prüfen. `ege16tan/lilt` gehört zu einem anderen Projekt.
- Für jede fertige Windows-Version einen eigenen Versions-Tag und ein GitHub-Release anlegen. Der Tag muss auf den Quellcode des veröffentlichten Builds zeigen.
- Den vollständigen WinUI-Release-Ordner als ZIP anhängen, einschließlich EXE und benötigten DLLs. Im Release die Startdatei und Laufzeitvoraussetzungen nennen.
- Build-Ordner, Paket-Caches, temporäre Audiodateien, private Musik und Zugangsdaten nicht einchecken oder hochladen. Zwischenbuilds bleiben lokal.
