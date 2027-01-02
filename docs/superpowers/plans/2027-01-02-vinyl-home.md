# Vinyl home implementation plan

> **For agentic workers:** Use superpowers:executing-plans for inline work.

**Goal** — Replace the ring decorations with an animated vinyl start screen.

**Architecture** — PlayerWindow owns navigation. A home-only artwork control
separates the fixed reflection from the spinning print. A small layout model
keeps its bounds independent from the text and the recent list.

**Tech stack** — .NET 10, Windows App SDK 1.8, WinUI 3 and Composition.

**Spec** — [Vinyl home](../specs/2027-01-02-vinyl-home-design.md)

## Global constraints

Preserve local song selection, keyboard access, German copy, monochrome
colors and the separate editors. Keep the playback clock out of the home UI.

## Review focus

Check narrow windows, long recent titles, Windows animations off, returning
from the timing editor and a missing thumbnail. The actions must remain
usable in each case.

### Task 1 — Responsive placement and motion

- [x] Cover layout and visibility rules in tests/PlayerMotion/Program.cs.
      Link HomeLayout.cs from the test project. Run
      `dotnet run --project tests/PlayerMotion` and check for the missing type.
- [x] Implement HomeLayout.For(width, height) in prototypes/winui/HomeLayout.cs.
      Check that the plate fits its slot and that short and narrow windows
      have a usable route to every action. Rerun the tests to green.

### Task 2 — Start screen

- [x] Replace the ring helper in PlayerMotion.cs and the old BuildHome in
      PlayerWindow.cs. Add HomeVinyl.xaml and its backing class. Rotate the
      print linearly, keep the grooves lit from one direction and pause
      the animation when hidden. Preserve status and recent-song actions.
- [x] Build via `dotnet build prototypes/winui -c Release`. Expect zero
      errors. Launch the build, verify the EXE path and inspect the startup
      frame, rotation, keyboard focus, resize and studio round trip.
- [x] Review the source diff and rerun the tests.

## Release check

Match the Windows package to the versioned source and verify the full ZIP
before release. Use the WinUI preview channel on ege16tan/lilt-studio.
