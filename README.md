![Overlay Session](docs/banner.png)

> Align your physical multi-monitor setup with the virtual screen layout of Windows or GNOME — pixel by pixel.

[![Latest release](https://img.shields.io/github/v/release/JosiasKlaus/Seamline?label=download&color=0f7dc1&style=flat-square)](https://github.com/JosiasKlaus/Seamline/releases/latest)
[![CI](https://img.shields.io/github/actions/workflow/status/JosiasKlaus/Seamline/ci.yml?style=flat-square&label=CI)](https://github.com/JosiasKlaus/Seamline/actions/workflows/ci.yml)
[![Downloads](https://img.shields.io/github/downloads/JosiasKlaus/Seamline/total?style=flat-square)](https://github.com/JosiasKlaus/Seamline/releases)
![Windows 10/11](https://img.shields.io/badge/platform-Windows%2010%2F11-0078d4?style=flat-square)
![Linux GNOME](https://img.shields.io/badge/platform-Linux%20(GNOME)-4a86cf?style=flat-square)
![.NET 10](https://img.shields.io/badge/.NET-10%20LTS-512bd4?style=flat-square)
[![MIT](https://img.shields.io/github/license/JosiasKlaus/Seamline?style=flat-square)](LICENSE)

---

Windows and GNOME let you drag monitors around in the display settings, but getting the virtual arrangement to *exactly* match how your monitors sit on the desk is nearly impossible by eye. The result: the mouse cursor and windows "jump" when crossing between screens.

Seamline fixes this by drawing reference lines across your monitors. You nudge each screen's position with the keyboard until the lines continue seamlessly across the bezels, then apply the layout — with an automatic rollback in case something goes wrong.

![Monitor Alignment](docs/alignment.png)

## How it works

1. **Adjust** opens a white overlay with alignment lines on every screen.
2. Click the screen you want to move — a "Selected" badge marks it. The lines anchor to the primary monitor's row, or to the nearest neighbor when you select a screen in a different row.
3. Nudge with <kbd>↑</kbd>/<kbd>↓</kbd> (1 px) or <kbd>PageUp</kbd>/<kbd>PageDown</kbd> (10 px) until the lines meet across the bezel.
4. For screens stacked **above/below** each other, enable **vertical lines** in the Control Box and nudge with <kbd>←</kbd>/<kbd>→</kbd> (hold <kbd>Shift</kbd> for 10 px).
5. **Apply**. A 15-second countdown appears — confirm to keep the layout, or let it expire to restore the previous one automatically. *(The dialog is currently German, faithful to the original tool: „Ja" keeps the layout, „Nein" or the timeout reverts.)*
6. Windows and your cursor stop jumping at monitor borders.

The primary monitor never moves (everything aligns relative to it), and <kbd>Esc</kbd> always exits without changing anything.

## Download & run

Grab `seamline.exe` from the [latest release](https://github.com/JosiasKlaus/Seamline/releases/latest) and run it — one self-contained exe, no installer, no .NET to install, no admin rights. Windows 10 (1607+) / Windows 11, x64 (runs on Windows-on-ARM via the built-in emulation). Per-Monitor-V2 DPI aware, so mixed-scaling setups (e.g. a 125 % laptop next to 100 % externals) work correctly.

> **SmartScreen note:** the exe is not code-signed, so Windows may show "Windows protected your PC" — click **More info → Run anyway**. Each release ships a SHA-256 checksum you can verify against.

## Linux (GNOME)

Seamline also runs on Linux under **GNOME** (Wayland or X11) — the same alignment session, built on GTK4/libadwaita. Download `seamline-linux-x64.tar.gz` from the [latest release](https://github.com/JosiasKlaus/Seamline/releases/latest), then:

```
tar -xzf seamline-linux-x64.tar.gz
seamline-linux-x64/install.sh            # installs to ~/.local — no root needed
```

Seamline then appears in the app grid (`install.sh --uninstall` removes it). The binary is self-contained (.NET bundled); GTK4 and libadwaita come with every GNOME desktop.

Differences from Windows: **Apply** hands the keep/revert decision to GNOME's own *"Keep these display settings?"* prompt instead of Seamline's countdown dialog, and GNOME refuses layouts with gaps or overlaps outright — move screens only along the edge they share. Other desktops (KDE Plasma, Sway, Hyprland, …) are not supported yet. Details: [docs/BEHAVIOR.md](docs/BEHAVIOR.md#linux-gnome-platform-differences).

## Reporting issues

Please attach a dump of your monitor configuration exactly as Seamline sees it. From the folder containing `seamline.exe`, run:

- **cmd:** `seamline.exe --dump > dump.txt`
- **PowerShell:** `.\seamline.exe --dump | Out-File dump.txt`

(In PowerShell, a plain `>` redirect does not capture output from a windowed exe — it leaves `dump.txt` empty, so use the pipe form above.)

- **Linux:** `seamline --dump > dump.txt`

## Building from source

Requires the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0):

```
dotnet build Seamline.slnx -c Release        # build (works on Windows and Linux)
dotnet test  Seamline.slnx -c Release        # run the test suite
dotnet run --project src/App/Seamline.App.csproj -c Release             # Windows app
dotnet run --project src/LinuxApp/Seamline.LinuxApp.csproj -c Release   # Linux app (GNOME)
dotnet publish src/App/Seamline.App.csproj -c Release -r win-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish
dotnet publish src/LinuxApp/Seamline.LinuxApp.csproj -c Release -r linux-x64 --self-contained -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true -o publish-linux
```

Maintenance note: the self-contained exe bundles the .NET runtime, so releases should be rebuilt against the then-current LTS every ~3 years (next: retarget from .NET 10 by November 2028 — a one-line `TargetFramework` change) to keep shipping a security-patched runtime. A stale exe keeps *running*; it just stops receiving runtime fixes.

See [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) for how Seamline works inside, [docs/BEHAVIOR.md](docs/BEHAVIOR.md) for the exact behavioral contract, and [docs/DEVELOPMENT.md](docs/DEVELOPMENT.md) for testing, releases, and the backlog.

## Acknowledgements

Seamline was heavily inspired by [HwMonitorAlignment](https://github.com/Chrisg2000/HwMonitorAlignment) by Chrisg2000. Seamline replicates its behavior but shares no code with it; the original project and its releases remain under their own GPL license.
