# Architecture

Seamline is a multi-monitor alignment utility for Windows and Linux (GNOME):
C# on .NET 10 (LTS). On Windows: WPF + WinForms with
[CsWin32](https://github.com/microsoft/CsWin32) source-generated interop, shipped
as one self-contained exe. On Linux: GTK4/libadwaita via
[Gir.Core](https://gircore.github.io/) and Mutter's D-Bus API via
[Tmds.DBus.Protocol](https://github.com/tmds/Tmds.DBus), shipped as one
self-contained binary. Both share the same `Core`. This document describes how it
works inside. The exact user-visible behavior is specified in [BEHAVIOR.md](BEHAVIOR.md);
build/release/maintenance topics live in [DEVELOPMENT.md](DEVELOPMENT.md).

## Why this stack

Longevity is the project's #1 goal — Seamline replaces a Python/PySide2 tool that
died of dependency rot. Every piece of the stack is Microsoft-shipped and in-box:
the runtime, both UI frameworks, and the interop generator (a build-time-only
dependency whose generated output is additionally snapshotted into the repo).

The app is a **WPF + WinForms hybrid** (M8), split along the DPI requirement:

- The **session overlays are WinForms**, because under Per-Monitor-V2 DPI
  awareness WinForms is the only mainstream .NET UI stack that works natively in
  **physical device pixels** — `Screen` bounds, form bounds, cursor position,
  and GDI+ painting map 1:1 onto the Win32 virtual-screen coordinates the whole
  domain model uses. WPF and WinUI lay out in scaled logical units, which is
  exactly the coordinate translation the measurement surfaces exist to avoid.
- The **main window and About dialog are WPF** with the in-box Fluent theme
  (`ThemeMode.System`): system dark/light with live switching and Win11
  styling, none of it hand-painted. The main window is informational — no
  physical-pixel requirement — so WPF's logical units are harmless there.

Both frameworks share the one STA thread; the WPF dispatcher pumps the message
loop. That sharing has two hard requirements, both learned the empirical way:

- `WindowsFormsHost.EnableWindowsFormsInterop()` must run before `app.Run`,
  because the WPF pump performs no WinForms keyboard preprocessing for modeless
  forms — without it `ProcessCmdKey` never fires and the overlays ignore every
  movement key and Escape (the `--align` path keeps a pure WinForms loop and
  masks the failure).
- `SystemEvents` handlers arrive on a broadcast thread under the WPF pump
  (a pure WinForms app receives them on the UI thread) — they must marshal via
  `Dispatcher.BeginInvoke` before touching anything UI-bound, or the
  cross-thread exception is swallowed and the window silently goes stale.

## Solution layout

```
Seamline.slnx
├─ src/Core/      net10.0          zero dependencies, no OS references
├─ src/Win32/     net10.0-windows  CsWin32 interop only
├─ src/App/       net10.0-windows  WPF + WinForms exe (seamline.exe)
├─ src/Linux/     net10.0          Mutter D-Bus backend (Tmds.DBus.Protocol)
├─ src/LinuxApp/  net10.0          GTK4/libadwaita binary (seamline)
├─ tests/Core.Tests/               xUnit against a FakeBackend
└─ tests/Linux.Tests/              xUnit for the pure Mutter layout mapping
```

`Core` holds every fiddly semantic and is fully unit-tested; `Win32` / `Linux`
implement the single OS seam; `App` / `LinuxApp` are UI glue. The whole
solution builds on both operating systems (`EnableWindowsTargeting` in
`Directory.Build.props`); each app only *runs* on its own OS.

`Core` also hosts the platform-neutral helpers both front ends share:
`SettingsStore` (per-user JSON settings) and `CliHarness` (`--dump`, `--move`).

## Core

- **`MonitorInfo`** — observable monitor state (10 fields; `DeviceName` is the
  write-once identity, e.g. `\\.\DISPLAY1`). Property setters are
  equality-suppressed; snapshot restore goes **through the setters** so the UI
  repaints on rollback.
- **`MonitorSnapshot`** — immutable capture used for session rollback. Rollback
  is purely in-memory; only Apply touches the OS.
- **`MonitorLayout`** — the monitor set, keyed by device name, insertion-ordered.
  **Event contract:** `LayoutChanged` fires on membership changes and — via
  `NotifyLayoutChanged` — after an OS-level apply; a member's pending in-memory
  edit raises `MonitorChanged` only. Overlay/overview *geometry* binds to
  `LayoutChanged`, never to `MonitorChanged` (otherwise overlays would physically
  move on every keypress).
- **`AlignController`** — the session state machine
  (`Idle → Aligning → Applying → Confirming`). The participant set and snapshots
  freeze at session start. It is hardened against re-entrancy: a session
  generation counter makes teardown idempotent, layout membership changes
  mid-session invalidate the session (in-memory restore, no OS writes), an
  invalidation arriving while the backend runs (ChangeDisplaySettingsEx
  dispatches `WM_DISPLAYCHANGE` synchronously) is deferred and processed after
  the call returns, and `Shutdown()` is a no-throw teardown for app close
  (aborts while aligning; full OS revert while the countdown shows).
- **`AlignmentReference`** — resolves which monitor anchors the alignment lines
  for a selected screen: the primary whenever it shares the selected screen's
  row/column, otherwise the nearest static neighbor. Rows (vertical overlap)
  anchor the horizontal lines; columns (horizontal overlap) anchor the vertical
  lines used for stacked layouts. The reference is always a monitor that stays
  still during the adjustment, so the lines move on the screen being moved.
- **`LineGeometry`** — pure line math in physical pixels, local to each overlay:
  `local = referenceCenter − monitorPosition`. Mid line spans the full
  width/height; the two offset lines (± spacing) are stubs of a fifth of the
  span, anchored at the edges.
- **`IDisplayBackend`** — the OS seam, with the two-phase repositioning protocol
  typed into the interface: `StagePosition(...)` per monitor, then one
  `CommitStaged()`. Results carry the raw `DISP_CHANGE_*` codes and are always
  surfaced.

## Win32

CsWin32 (pinned version) generates SDK-accurate structs and P/Invoke signatures
from `NativeMethods.txt` at build time. As rot insurance, the generated sources
are snapshotted into `src/Win32/Generated.snapshot/` (excluded from the build;
refresh instructions in that folder's README) — if the generator ever dies, the
snapshot builds the project forever.

**Enumeration** is a faithful port of the original tool's two-pass approach:

1. `QueryDisplayConfig(QDC_ONLY_ACTIVE_PATHS)` + `DisplayConfigGetDeviceInfo`
   build a device-path → friendly-name map (case-insensitive join; failures
   degrade to empty names, never break discovery).
2. `EnumDisplayDevices` enumerates adapters, then each adapter's monitors with
   `EDD_GET_DEVICE_INTERFACE_NAME` (the join key). A `FALSE` return is the
   normal end of enumeration; mirroring pseudo-adapters are filtered on the
   adapter's flags; one entry per adapter (GDI clone mode cannot produce
   duplicate keys); a device without a readable registry mode skips that
   adapter's remaining monitors instead of aborting discovery.
3. Geometry comes from `EnumDisplaySettings(ENUM_REGISTRY_SETTINGS)` — the
   registry settings, on **both** the read and the write path.

**Repositioning** is the staged dance, verified on hardware:

```
per monitor: EnumDisplaySettings(REGISTRY) → dmPosition = (x, y)
             dmFields = DM_POSITION            // assignment, NOT or-ing
             ChangeDisplaySettingsEx(dev, &dm, NULL,
                 CDS_UPDATEREGISTRY | CDS_GLOBAL | CDS_NORESET, NULL)
finally:     ChangeDisplaySettingsEx(NULL, NULL, NULL, 0, NULL)   // atomic commit
```

Monitors are never applied one at a time (transient invalid layouts get
rejected); the primary is never moved and `CDS_SET_PRIMARY` is never used.

**Sharp edges** (observed on real hardware):

- Windows **silently normalizes** staged layouts that would overlap or
  disconnect monitors — every call still returns `DISP_CHANGE_SUCCESSFUL`.
  Success codes are never proof a position was applied; re-enumerate to confirm.
- Registry-settings reads see stale geometry if another tool changed the live
  mode without a registry write. Faithful to the original by design.

Small DWM/UX helpers also live here: corner-preference control (overlays are
explicitly never rounded on Windows 11 — they must cover their monitor to the
exact corner pixel), Mica backdrop (best-effort), the Windows accent color, and
the Per-Monitor-V2 awareness check backing the startup assert.

## App

**Per-monitor DPI has two regimes.** The WPF main window works in logical
units — WPF handles per-monitor rescaling natively, and nothing in the window
needs physical pixels (the overview miniature is a purely proportional map, so
physical-pixel monitor coordinates render correctly at any scale). The WinForms
overlays opt out entirely: `AutoScaleMode.None`, manual bounds set to the
monitor's physical rectangle before `Show()` — WinForms' rescaling machinery
never touches the drawing surface, and a borderless window exactly covering one
monitor never straddles a DPI boundary. PMv2 awareness is declared three ways:
app.manifest, `ApplicationHighDpiMode`, and a runtime assert; WPF respects the
manifest.

**Main-window layout (WPF).** One `Grid`: a star row for the overview (absorbs
all extra height) above auto rows for the section label, the cards and the
buttons. `CardWrapPanel` wraps the monitor cards into as many equal-width
columns as fit (cards 270–480 logical px, stretched to share the row at equal
heights) via a plain `Measure`/`Arrange` pair — the mid-layout staleness the
WinForms grid had to heal around is structurally impossible in WPF's two-pass
protocol. Cards are a `DataTemplate` bound straight to `MonitorInfo` (its
`INotifyPropertyChanged` drives live position/orientation updates; membership
changes rebuild the `ItemsSource`). Launch height comes from
`SizeToContent="Height"` (the overview starts with an explicit height, handed
to the star row in `Loaded`), clamped to the work area; the minimum size is
content-derived so the card wrap at minimum width always stays visible.
`ThemeMode.System` supplies the Fluent look; `WpfTheme` bridges the shared
`ModernTheme` palette into app-level `DynamicResource` brushes that refresh on
theme switches — including shadowing the Fluent `AccentButtonStyle` state
brushes, so the accent button uses the same luminance-gated accent as every
other Seamline surface instead of the raw system accent.

**Alignment session UI.** `AlignSessionCoordinator` creates one `OverlayForm`
per monitor, routes keys to the controller, runs Apply → rollback-countdown →
confirm/revert, and closes every overlay when the session ends — however it
ends (Escape, Close, Alt+F4 on an overlay, invalidation, app shutdown).
Selection = OS focus; the focused overlay shows a badge and re-resolves the
row/column line references. Overlay surfaces stay white with pinned colors in
every theme: they are measurement surfaces, not chrome.

**Theming.** `ModernTheme` remains the single palette authority: system
dark/light detection and the Windows accent color gated to a usable luminance
band (a too-light/too-dark system accent falls back to the Seamline blue). The
WPF side consumes it through `WpfTheme`'s brush bridge; the WinForms side
(RollbackDialog's owner-drawn `FluentButton`, the overlay panels) keeps using
it directly. Owner-drawn WinForms controls resolve their backdrop via the
nearest *opaque* ancestor color — `Color.Transparent` parents blit as opaque
black/white in GDI+ double buffers. Overlay surfaces stay white with pinned
colors in every theme: they are measurement surfaces, not chrome.

## Linux (GNOME)

### Backend: Mutter over D-Bus (`src/Linux`)

Linux has no cross-desktop API for positioning outputs; each compositor has
its own. Seamline targets **GNOME (Mutter)**, on Wayland and X11 alike, through
`org.gnome.Mutter.DisplayConfig` on the session bus — the same interface GNOME
Settings uses. `MutterDisplayConfig` is a thin synchronous client
(Tmds.DBus.Protocol, pure managed — no libdbus/GIO dependency in the backend);
`MutterLayout` holds the translation as pure functions, unit-tested against the
development rig's real layout.

- **Read**: `GetCurrentState` → physical monitors (connector, EDID strings,
  modes with an `is-current` flag, properties) and logical monitors (x, y,
  scale, transform 0–7, primary flag, connectors). Sizes are the current mode,
  width/height swapped for odd transforms, divided by the scale in Mutter's
  *logical* layout mode (GNOME's Wayland default). Identity is the connector
  name (`DP-5`); a mirrored logical monitor maps to its first connector.
- **Coordinates**: Mutter normalizes its layout so the top-left-most monitor
  sits at (0,0); the primary can be anywhere. The model stays **primary-
  relative** like on Windows: reading subtracts the primary's Mutter position,
  writing adds it back and re-normalizes the whole layout to a (0,0) origin
  (Mutter rejects anything else). Both directions anchor on the primary, which
  never moves, so the translation is stable across applies.
- **Write**: `ApplyMonitorsConfig` takes the *whole* layout in one call, so the
  stage/commit protocol maps directly — `StagePosition` only records the target,
  `CommitStaged` reads a fresh state (its serial must be echoed; a stale one is
  rejected), rebuilds the complete layout keeping every mode, scale, transform,
  primary flag and the per-monitor properties Mutter would otherwise reset
  (color mode, RGB range, underscanning), and applies it atomically.
- **Methods**: `Verify` (validate only — `--verify`), `Temporary` (not stored —
  `--move`), `Persistent` (stored in `~/.config/monitors.xml`; GNOME Shell then
  shows its own keep/revert prompt with auto-revert — the GUI's Apply).
- **Sharp edges (inverse of Windows)**: Mutter *rejects* layouts with gaps or
  overlaps (`Logical monitors not adjacent`) instead of silently normalizing
  them; the error surfaces as the commit result and nothing changes. A commit
  that would not move anything is skipped entirely (no modeset, and no GNOME
  prompt for a no-op revert).
- **Display adapter**: not part of Mutter's API; resolved best-effort from
  sysfs (`/sys/class/drm/card*-<connector>` → PCI vendor/device → `pci.ids`).
- **Change notification**: Mutter's `MonitorsChanged` signal arrives on a D-Bus
  worker thread and is marshaled to the GLib main loop (`GLib.Functions.IdleAdd`)
  before touching anything — the same rule as `SystemEvents` on Windows.

### UI: GTK4 + libadwaita (`src/LinuxApp`)

One GLib main loop, one thread; Gir.Core bindings, no subclassing (windows are
composed, not derived). The main window follows the system theme and accent
live (libadwaita); `MonitorText`/`OverviewArea`/`MainWindow` mirror the WPF
window's content.

**Overlays.** Wayland forbids clients from positioning windows, so the Windows
approach (manual physical bounds) is impossible. Each overlay is instead
**fullscreened on its own `Gdk.Monitor`** (matched by connector name) — the
compositor then covers that output exactly, top bar included, independent of
rotation. The drawing surface works in the compositor's layout units, the same
units as the model positions; at scale 1 these are physical pixels.
`--overlaycheck` asserts per overlay: fullscreen, on the monitor with its
connector, exactly the monitor's size. Axis-aligned lines are filled
integer-aligned rectangles (crisp at any antialiasing setting).

Selection = window activation (`is-active`); keys go through an
`EventControllerKey` — capture phase on secondaries (arrows never move focus
first), bubble phase on the primary (its spin buttons keep the arrows). The
info/control boxes are pinned-dark cards on a `Gtk.Fixed` layer, draggable by
their title (the drag gesture lives on the stationary layer). Cursor
coordinates are monitor position + surface-local pointer position (Wayland
exposes nothing global).

**Apply flow.** `Persistent` apply → controller `Confirming` → immediately
`ConfirmApplied`: GNOME Shell owns the keep/revert decision and its timeout from
there (crash-safe: the compositor reverts even if Seamline is gone), and the
overlays close so they do not cover the prompt. On failure the session stays
open with a warning, exactly like Windows.
