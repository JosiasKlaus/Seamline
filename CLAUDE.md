# CLAUDE.md

Seamline: multi-monitor alignment utility for Windows and Linux (GNOME).
C# / .NET 10 LTS, one shared `Core`. Windows: WPF-Fluent main window +
WinForms session overlays (hybrid, one STA thread), CsWin32 interop, one
self-contained exe. Linux: GTK4/libadwaita (Gir.Core) + Mutter D-Bus backend
(Tmds.DBus.Protocol), one self-contained binary. MIT-licensed,
behavior-derived rewrite of the GPL HwMonitorAlignment.

Docs: [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) (how it works),
[docs/BEHAVIOR.md](docs/BEHAVIOR.md) (the behavioral contract + deliberate
deviations), [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) (build/test/release/
maintenance/backlog).

## Commands

```
dotnet build Seamline.slnx -c Release        # keep builds at ZERO warnings (both OSes)
dotnet test  Seamline.slnx -c Release
dotnet run --project src/App/Seamline.App.csproj -c Release             # Windows
dotnet run --project src/LinuxApp/Seamline.LinuxApp.csproj -c Release   # Linux/GNOME
```

Headless verification on real hardware (PowerShell: pipe output, a plain `>`
captures nothing from a WinExe): `--dump`, `--dpicheck`, `--overlaycheck`, `--smoketest`,
`--move <device> <dx> <dy>`, `--align`. Run `--overlaycheck` after touching
anything DPI- or overlay-related; run `--dump` before assuming a monitor
layout — it changes between sessions. Linux has the same flags (plain stdout)
plus `--verify <connector> <dx> <dy>` (Mutter validates, nothing changes);
its `--move` applies temporarily. Linux overlay checks: `--overlaycheck`.

## Invariants — do not "fix" these

- **Physical pixels on the overlays.** PMv2 DPI declared in app.manifest +
  `ApplicationHighDpiMode` + runtime assert. Overlays are WinForms with
  `AutoScaleMode.None` and manual physical bounds — nothing may ever rescale
  them, and DWM must never round their corners. The WPF main window works in
  logical units (fine: it is informational; the overview map is purely
  proportional). Never move overlay/session surfaces to WPF — logical units
  are the exact coordinate translation they exist to avoid.
- **Hybrid message loop.** The WPF dispatcher pumps for both frameworks.
  `WindowsFormsHost.EnableWindowsFormsInterop()` before `app.Run` is
  load-bearing: without it, modeless WinForms windows get no keyboard
  preprocessing — overlay movement keys and Escape go dead, and only in the
  GUI path (`--align` keeps a WinForms loop and masks it). Test session keys
  from the normal GUI launch, not just `--align`. Also: `SystemEvents`
  handlers arrive on a broadcast thread here (on the UI thread in a pure
  WinForms app) — every handler must marshal via `Dispatcher.BeginInvoke`
  before touching the controller or UI, or the failure is silently swallowed.
- **Interop protocol** (`src/Win32/Win32DisplayBackend.cs`): geometry read AND
  written via `ENUM_REGISTRY_SETTINGS`; `dmFields = DM_POSITION` by assignment,
  never OR; stage all monitors (`CDS_UPDATEREGISTRY|CDS_GLOBAL|CDS_NORESET`)
  then ONE `ChangeDisplaySettingsEx(NULL, NULL, NULL, 0, NULL)` commit — never
  apply monitors individually. Check every `DISP_CHANGE` result. Windows
  silently normalizes overlapping layouts while returning success — always
  re-enumerate to confirm a position stuck.
- **Sign conventions**: Up = `PositionY + 1` and the lines move UP; Left =
  `PositionX + 1` and the lines move LEFT (`local = reference − position`;
  the line follows the key). Verified on hardware; inverting these is the
  historical bug, not the fix.
- **The primary monitor never moves**; `CDS_SET_PRIMARY` is never used.
- **Event contract** (`MonitorLayout`): `LayoutChanged` = membership changes +
  post-OS-apply only — overlay/overview GEOMETRY binds to it. Pending in-memory
  edits raise `MonitorChanged` — line REPAINTS bind to that. Mixing these makes
  overlays physically move on every keypress.
- **Overlays stay white with pinned colors in every theme** (they are
  measurement surfaces). Only the main window themes. Owner-drawn controls must
  resolve their backdrop via `ModernTheme.EffectiveBackColor` (transparent
  parents blit as opaque black/white).
- **Rollback dialog is deliberately German**; „Nein" is default, accent, and
  the Esc/timeout answer.

### Linux invariants

- **Primary-relative model, Mutter-normalized wire format.** `MutterLayout`
  subtracts the primary's Mutter position on read, adds it back and
  re-normalizes to a (0,0) origin on write. Keep the translation in the
  backend; `Core` stays primary-relative on both OSes.
- **Apply = the whole layout**, rebuilt from a FRESH `GetCurrentState` at
  commit (serial echoed), keeping modes, scales, transforms, primary flag and
  the round-tripped monitor properties (color-mode, rgb-range, underscanning) —
  never send a partial layout or drop properties. No-op commits are skipped
  (no GNOME prompt for nothing).
- **Mutter rejects, never normalizes**: gaps/overlaps fail the apply; that is
  surfaced, not worked around.
- **Overlays are fullscreened on their `Gdk.Monitor`** (by connector), never
  positioned — Wayland forbids it. Never set visibility/labels from inside a
  draw function (mid-snapshot); update before `QueueDraw`.
- **GUI Apply is `Persistent`** and GNOME Shell's keep/revert prompt is the
  rollback dialog; the controller confirms immediately and the overlays close.
  `--move` stays `Temporary`.
- **D-Bus signals arrive on a worker thread** — marshal with
  `GLib.Functions.IdleAdd` before touching the controller or widgets.

## Licensing rule (hard)

Never copy or translate code/assets from the original GPL repository
(HwMonitorAlignment). Reading it to verify behavior is allowed. Implement from
docs/BEHAVIOR.md. New behavioral differences must be recorded there.

## Working conventions

- Zero-warning builds; fix analyzer findings properly (platform attributes,
  designer-serialization) rather than suppressing — existing suppressions
  (WFO0003, WFO5001) carry justifying comments.
- Core semantics get xUnit tests against `FakeBackend`, asserting the exact
  backend call sequence, not just outcomes.
- Hardware-verify anything touching DPI, overlays, or interop; VMs lie.
  On Linux: `--dump`, `--verify`, `--overlaycheck`, then the GUI — it needs a
  real GNOME session (the dev rig: four monitors, two rotated, stacked
  ultrawides, primary not at Mutter's origin).
- After changing `src/Win32/NativeMethods.txt`, refresh
  `src/Win32/Generated.snapshot/` (instructions in its README).
- The user commits at feature boundaries; releases are tag-driven (`v*` tags —
  the tag is the version). Maintenance duties and the backlog are in
  docs/DEVELOPMENT.md.
