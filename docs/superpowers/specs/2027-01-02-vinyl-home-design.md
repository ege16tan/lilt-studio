# LILT Studio · Vinyl home

The WinUI start screen should look alive before the first track is loaded.
Make the record the only continuous motion. Give local playback priority,
keep the timing editor a separate action and leave the player unchanged.

## Approaches

The original five rings only draw once. Spinning a perfect outline would
look stationary. An open line that becomes a waveform would preserve the
sketch but could suggest audio is already playing. The chosen vinyl design
borrows the record from LILT's player. The asymmetry of a handwritten paper
label shows the rotation under a fixed light. Echo the original loops in the
signature. Leave the text and all hit targets still.

```
wide                              compact
     ____                           ( vinyl )
   /      \   LILT   | Zuletzt       LILT
  |   •    |  Song   | cover  song   Song auswählen
   \______/   Lyrics | cover  song   Lyrics bearbeiten
                                     Zuletzt geöffnet
```

Paper #FFFFFF, sleeve #F7F7F7, rule #D5D5D5, graphite #585858,
ink #181818. Use heavy Segoe UI Variable Display for the wordmark,
Segoe UI Variable for actions and recent tracks. Align the actions
with the wordmark. Keep one dark action and one quiet editing action.
Avoid a second pair of equal cards, repeated instructions and extra badges.
Only show status for work or errors. Keep the recent list scrollable.

Use native WinUI Composition with no new dependencies. Respect disabled
Windows animation, stop hidden movement and show a useful first frame.
Private library files and artwork stay local.
