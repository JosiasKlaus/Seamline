# Development

## Build, test, run

Requires the .NET 10 SDK (Fedora: `sudo dnf install dotnet-sdk-10.0`). The
whole solution builds and tests on Windows and Linux alike.

```
dotnet build Seamline.slnx -c Release
dotnet test  Seamline.slnx -c Release

# Windows app
dotnet run --project src/App/Seamline.App.csproj -c Release
dotnet publish src/App/Seamline.App.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish

# Linux app (needs a GNOME session; GTK4 + libadwaita ≥ 1.6 from the system)
dotnet run --project src/LinuxApp/Seamline.LinuxApp.csproj -c Release
dotnet publish src/LinuxApp/Seamline.LinuxApp.csproj -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish-linux
packaging/linux/install.sh publish-linux/seamline   # ~/.local: binary, .desktop entry, icon
```

Builds are kept at **zero warnings**. `Core` is fully unit-tested against a
`FakeBackend` that records the exact backend call sequence — tests assert the
literal stage/commit order, not just outcomes.

## Hidden dev/test flags

`seamline.exe` accepts headless modes (output goes to stdout — from PowerShell
use the pipe form, a plain `>` captures nothing from a windowed exe):

| Flag | Purpose |
|---|---|
| `--dump` | Print the monitor configuration as Seamline sees it (first thing to request in bug reports) |
| `--dpicheck` | Exit 0 if the process runs Per-Monitor-V2 DPI aware |
| `--overlaycheck` | Start a session, verify every overlay covers its monitor exactly (bounds; per-monitor DPI printed for inspection), abort, exit 0/4 |
| `--move <device> <dx> <dy>` | Stage+commit a move, verify, revert (e.g. `--move \\.\DISPLAY2 10 0`) |
| `--align` | Run an alignment session without the main window |
| `--smoketest` | Normal GUI launch that closes itself once the main window has rendered; exit 0, or 5 if nothing rendered within 30 s. The only flag that loads WPF — CI runs it against the published exe |

The Linux binary `seamline` has the same flags (plain stdout) except
`--dpicheck`, plus:

| Flag | Purpose |
|---|---|
| `--verify <connector> <dx> <dy>` | Ask Mutter whether the moved layout would be accepted (method *verify*); nothing changes |
| `--move <connector> <dx> <dy>` | As on Windows, but applied *temporarily* (never stored, no GNOME prompt) and reverted |
| `--overlaycheck` | Every overlay must be fullscreen, on the monitor with its connector, at exactly the monitor's size |
| `--smoketest` | Needs a GNOME session (not available in CI, which runs `--version` instead) |
| `--version` | Print the version |

## Hardware testing

VMs lie about DPI and modesets — the interesting behavior only exists on real
monitors. The matrix that matters:

| Scenario | Verify |
|---|---|
| Mixed DPI (e.g. 125 % laptop + 100 % externals) | overlays exactly edge-to-edge; a 3 px line is 3 physical px on both; `--overlaycheck` green |
| Monitors left of / above the primary (negative coordinates) | enumeration matches Settings; move + apply + revert |
| Row without the primary / stacked pairs | row/column reference resolution; vertical lines align the stacked seam |
| Rollback countdown expiry | full OS revert; Yes-path persists across a reboot |
| 3+ monitors | control box only on the primary; atomic commit |
| Display change while the app is idle / mid-session | overview refreshes / session invalidates cleanly |

On Linux, add: rotated monitors, fractional scaling (lines stay crisp, steps
are logical pixels), Apply → GNOME's keep/revert prompt (both answers), a
deliberately invalid move (gap) → rejection warning with the session kept open,
and keys tested from the normal GUI launch.

Remember the Windows constraint: monitors only slide **along shared edges**;
staged positions that would overlap are silently normalized back (with success
return codes) — re-enumerate to see what actually happened.

## Release pipeline

Pushing a tag `v*` runs `.github/workflows/release.yml`: test → publish
(single-file, self-contained, **version derived from the tag**) → smoke test
→ SHA-256 (LF-only, `sha256sum -c` compatible) → GitHub release with both
assets. A second job (`release-linux`, after the Windows job created the
release) builds the Linux binary and attaches `seamline-linux-x64.tar.gz`
(binary + `install.sh` + `.desktop` entry + icon) and its SHA-256. CI
(`ci.yml`) builds, tests and publishes on both OSes for pushes to `main` and
PRs; the Windows job smoke-tests the exe, the Linux job checks the standalone
binary starts (`--version`).

The Linux binary bundles the .NET runtime and managed code only; GTK4,
libadwaita and their stack come from the system (every GNOME desktop has them;
libadwaita ≥ 1.6 is needed for the accent-color API).

The release is **the exe alone**, so it must be complete on its own.
`PublishSingleFile` bundles managed assemblies only; WPF's native libraries
are embedded via `IncludeNativeLibrariesForSelfExtract` in the App project
(they self-extract to `%TEMP%\.net` on first launch). Without it they land
next to the exe in `publish/`, never reach the release, and the exe crashes
at startup — v1.0.0 shipped that way. The smoke test guards this: it copies
the exe into an empty folder and runs `--smoketest`. Keep that step if the
pipeline changes, and never test from inside `publish/`.

The exe is unsigned; SmartScreen shows its interstitial until the file hash
accrues reputation. Revisit code-signing only if AV false positives become a
real support burden.

## Maintenance

- **LTS treadmill**: the self-contained exe bundles the runtime. Retarget the
  `TargetFramework` to the next LTS (one-line change) by **November 2028** and
  rebuild, so releases keep shipping a security-patched runtime. A stale exe
  keeps running; it just stops receiving runtime fixes.
- **CsWin32**: the package is version-pinned. After changing
  `src/Win32/NativeMethods.txt`, refresh the vendored generated-code snapshot —
  instructions in `src/Win32/Generated.snapshot/README.md`. If the generator
  ever dies, delete the package reference and build from the snapshot.
- **Experimental-API pragmas**: `WPF0001` (Fluent `ThemeMode`) and `WFO5001`
  (WinForms dark mode) are suppressed with justifying comments. When a .NET
  release stabilizes either API, drop the pragma. If a WPF update changes the
  Fluent `AccentButton*` resource keys, the accent button silently reverts to
  the raw system accent — `WpfTheme.ApplyTo` shadows those keys by name.
- **Gir.Core / Tmds.DBus.Protocol** (Linux): version-pinned NuGet packages,
  both MIT. Gir.Core is pre-1.0 — expect API renames on upgrades; the compiler
  finds them all. GTK itself comes from the system and keeps its ABI within 4.x.
- **Licensing discipline**: Seamline (MIT) is a behavior-derived rewrite of the
  GPL HwMonitorAlignment. Never copy or translate code/assets from the original
  repository; reading it to verify behavior is fine. All deliberate behavioral
  differences are recorded in [BEHAVIOR.md](BEHAVIOR.md).

## Backlog & outlook

- **More Linux desktops** — the Linux app supports GNOME (Mutter) only. Each
  further desktop needs its own `IDisplayBackend`: KDE Plasma
  (`kde-output-management` / KScreen D-Bus), wlroots compositors such as Sway
  or Hyprland (`wlr-output-management`), plain X11 (XRandR). The GTK front end
  is reusable except where a compositor lacks fullscreen-on-output for the
  overlays; its rollback flow would then need Seamline's own countdown dialog
  (GNOME's prompt is Mutter-specific).
- **Linux packaging** — a Flatpak would need a D-Bus permission for
  `org.gnome.Mutter.DisplayConfig` (`--talk-name`); the tarball + `install.sh`
  covers the current need.
