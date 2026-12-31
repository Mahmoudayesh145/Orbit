<div align="center">

<img src="docs/images/logo.png" alt="OrbitLauncher Logo" width="96" height="96" />

# Orbit

**A lightweight, always-on-top floating desktop application launcher for Windows 10 and Windows 11.**

[![Platform](https://img.shields.io/badge/Platform-Windows%2010%20%7C%20Windows%2011-0078D4?style=flat-square&logo=windows)](https://github.com/Mahmoudayesh145/Orbit)
[![Runtime](https://img.shields.io/badge/.NET%20Framework-4.8%20(x64)-512BD4?style=flat-square)](https://dotnet.microsoft.com/)
[![UI](https://img.shields.io/badge/UI-WPF%20Hardware%20Accelerated-7C8CFF?style=flat-square)](https://github.com/Mahmoudayesh145/Orbit)
[![Dependencies](https://img.shields.io/badge/External%20Dependencies-None-5CE1E6?style=flat-square)](https://github.com/Mahmoudayesh145/Orbit)

*Keep a minimal circular orb floating anywhere on your desktop—click it to smoothly expand a dark translucent launcher for your apps, Store/PWA shortcuts, and web links.*

</div>

---

## Table of Contents

- [Overview](#overview)
- [Screenshots](#screenshots)
- [Key Features](#key-features)
- [Quick Start](#quick-start)
- [Usage & Controls](#usage--controls)
- [Architecture](#architecture)
- [Project Structure](#project-structure)
- [Configuration & Persistence](#configuration--persistence)
- [Testing](#testing)
- [Uninstalling](#uninstalling)

---

## Overview

**Orbit** (`OrbitLauncher`) is a native Windows desktop utility engineered to provide instant, low-friction access to your daily tools without cluttering the taskbar or desktop wallpaper.

It runs as two decoupled, hardware-accelerated WPF windows (`FloatingOrbWindow` and `LauncherPanelWindow`) backed by Win32 and COM Shell APIs:

- **Zero external runtimes or third-party packages required**: Builds cleanly with Windows' built-in `.NET Framework 4.8` MSBuild toolchain and produces a lightweight ~96 KB native x64 executable.
- **Non-intrusive focus model**: Hovering, clicking, or dragging the floating orb never steals keyboard focus from your active application and stays completely hidden from `Alt+Tab` and the taskbar.
- **Multi-monitor & Per-Monitor V2 DPI precision**: Physical-pixel positioning keeps the orb and expanded panel crisp and accurately clamped across mixed-DPI displays, negative coordinates, and any taskbar edge.

---

## Key Features

### 1. Independent Floating Orb
- **Always-on-top circular dock**: `52×52` DIP dark glass orb with a subtle rim sheen, soft unclipped drop shadow, and animated active indicator ring.
- **Click-through shadow padding**: Outer transparent margin passes clicks directly to underlying windows so it never blocks nearby desktop elements.
- **Free multi-monitor dragging**: Drag anywhere across screens; coordinates persist in physical pixels and automatically recover to the nearest active monitor if a display is disconnected.
- **Focus-safe (`WS_EX_NOACTIVATE` / `MA_NOACTIVATE`)**: Does not appear in `Alt+Tab` (`WS_EX_TOOLWINDOW`) and never interrupts typing in other applications while dragging or hovering.

### 2. Smart Expandable Launcher Panel
- **Quadrant-aware placement**: Automatically opens to the left, right, above, or below the orb based on available monitor `WorkArea`, preventing overlap with the orb or taskbar.
- **Fluid animations**: Scale, opacity, and directional slide animations (`CubicEase`) bloom directly outward from the orb's direction.
- **Predictable dismissal**: Collapses smoothly when clicking outside (`Deactivated` + active-only `WH_MOUSE_LL` outside-click hook), pressing `Esc`, clicking the orb again, or launching an app.

### 3. Universal Application & Shortcut Management
- **Quick Add Installed Apps (`+`)**: Natively scans `FOLDERID_AppsFolder` to list desktop apps, Windows Store/UWP apps, System Tools (e.g., Snipping Tool), and Edge/Chrome PWAs (e.g., WhatsApp Web, Google Drive) with live search and one-click pinning.
- **Flexible Sources**: Supports `.exe` executables, `.lnk` Windows shortcuts, `.url` internet shortcuts, `shell:AppsFolder\<AppID>` entries, and direct `http://` / `https://` web URLs.
- **Explorer Drag-and-Drop**: Drop `.exe`, `.lnk`, or `.url` files straight from File Explorer or the Desktop onto the launcher panel.
- **Automatic Metadata & High-DPI Icons**: Resolves `.lnk` target paths, arguments, working directories, friendly names, and extracts `96×96` alpha-blended icons cached locally as PNGs.
- **Catchy Modern System & Web App Icons & Icon Customization**: Automatically replaces flat monochrome Windows UWP tiles and boxed Edge PWA tiles (**Settings**, **Calculator**, **Calendar**, **Camera**, **Clock**, **Photos**, **Mail**, **Weather**, **Microsoft Store**, **Voice Recorder**, **Snip & Sketch**, **WhatsApp Web**, **Google Drive**, **Clipchamp**, **ELZAH**) with crisp `96×96` transparent-background or glossy squircle vector icons, and lets you customize any app's icon via right-click → **Icon** (`Choose Image or Icon File...`, `Modern System Icons`, or `Reset to Default Icon`).
- **Fluid Aurora Transitions & Move Animations**: Drag-and-drop tile reordering smoothly glides shifted tiles into their new slots with a spring landing pulse, while dragging or resetting the floating orb animates a spinning aurora halo and smooth glide transition.
- **Grid Organization**:
  - Drag and drop tiles to reorder.
  - Organize apps into optional custom categories/groups (filter pills hide automatically when unused).
  - Right-click context menu on tiles for **Launch**, **Run as Administrator**, **Rename**, **Category**, **Open File Location**, **Locate Target**, and **Remove**.
- **Missing Target Recovery**: Detects moved or deleted shortcuts cleanly with a warning badge and inline **Locate...** / **Remove** banner instead of failing silently.

### 4. Windows Desktop Integration
- **Windows Search & Start Menu ready**: `install.ps1` registers a Start Menu shortcut, `App Paths` (`Win+R` → `OrbitLauncher`), and `Uninstall` metadata in Windows Settings → Apps.
- **Configurable Auto-Start**: Toggle **Start automatically with Windows** (`HKCU\Software\Microsoft\Windows\CurrentVersion\Run`, no admin rights required).
- **Single-Instance Guard**: Named mutex and IPC pipe bring up the existing launcher if started a second time.
- **System Tray Control**: Minimalist tray icon to open/collapse the launcher, hide/show the floating orb, reset position, toggle startup, or exit.

---

## Quick Start

### Prerequisites
- **OS**: Windows 10 (1703+) or Windows 11 (64-bit)
- **Runtime / Build Tools**: `.NET Framework 4.8` (pre-installed on Windows 10 & Windows 11 — no extra Visual Studio or SDK download required)

### Clone, Build & Install

```powershell
git clone https://github.com/Mahmoudayesh145/Orbit.git
cd Orbit
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Configuration Release -Install -Run
```

What `-Install` sets up (per-user, no administrator elevation required):
- Installs executable to `%LocalAppData%\Programs\OrbitLauncher\OrbitLauncher.exe`
- Adds Start Menu shortcut at `%AppData%\Microsoft\Windows\Start Menu\Programs\OrbitLauncher.lnk` (discoverable immediately in **Windows Search**)
- Registers `HKCU\Software\Microsoft\Windows\CurrentVersion\App Paths\OrbitLauncher.exe` (launchable via `Win+R` → `OrbitLauncher`)
- Registers `HKCU\Software\Microsoft\Windows\CurrentVersion\Uninstall\OrbitLauncher` (listed in **Windows Settings → Apps**)

### Build & Run Without Installing

```powershell
powershell -ExecutionPolicy Bypass -File .\build.ps1 -Configuration Release -Run
```

---

## Usage & Controls

| Target | Action | Behavior |
| :--- | :--- | :--- |
| **Floating Orb** | Left-click | Toggle expand / collapse launcher panel |
| **Floating Orb** | Left-drag | Move orb freely across monitors and save new position |
| **Floating Orb** | Right-click | Open quick menu (Open/Collapse, Add App, Autostart, Reset Position, Exit) |
| **Launcher Panel** | Click outside / `Esc` | Collapse panel smoothly back to the orb |
| **Launcher Panel** | Drop `.exe` / `.lnk` / `.url` | Add dropped shortcuts directly into the active category |
| **App Tile** | Left-click | Launch application (or prompt inline recovery if path is missing) |
| **App Tile** | Hover | Display app name in sleek tooltip and bottom status bar |
| **App Tile** | Drag & drop onto tile | Reorder application icons persistently |
| **App Tile** | Right-click | Launch, Run as Admin, Rename, Assign Category, Open Location, Locate, Remove |
| **Add (`+`) View** | Search / `+ Add` / `Browse File...` / `Add URL...` | Pin installed Windows apps, executables, shortcuts, or websites |
| **Tray Icon** | Left-click / Right-click | Toggle panel, hide/show floating orb, reset position, toggle startup, or exit |

---

## Architecture

```mermaid
flowchart LR
    App["App.xaml.cs\n(Lifecycle, Tray, Single-Instance IPC)"] --> Orb["FloatingOrbWindow\n(WS_EX_NOACTIVATE, Drag/Click)"]
    App --> Panel["LauncherPanelWindow\n(Grid, Quick Add, Settings, WH_MOUSE_LL)"]
    Panel --> Pos["WindowPositioningService\n(EnumDisplayMonitors, Per-Monitor DPI)"]
    Orb --> Pos
    Panel --> Shell["ShellLinkResolver\n(IShellLinkW, IShellItemImageFactory, AppsFolder)"]
    Panel --> Launch["AppLauncherService\n(Validation, Launch, UAC, Explorer)"]
    Panel --> Store["ConfigStore\n(Atomic JSON + PNG Icon Cache)"]
    App --> Startup["StartupService\n(HKCU Run Key)"]
```

### Engineering Highlights
- **Physical Pixel Multi-Monitor Math (`WindowPositioningService.cs`)**: Converts between physical virtual-screen coordinates and per-monitor DPI (`GetDpiForMonitor` / `GetDpiForWindow`) and handles `WM_DPICHANGED` so dragging across 100% / 125% / 150% displays never drifts or jumps.
- **Native Shell & Icon Extraction (`ShellLinkResolver.cs`)**: Uses pure COM interop (`IShellLinkW`, `IPersistFile`, `SHGetKnownFolderItem`, `IEnumShellItems`, and `IShellItemImageFactory`) with zero external COM wrapper DLLs (`IWshRuntimeLibrary` is not needed).
- **Reliable Outside-Click Dismissal (`LauncherPanelWindow.xaml.cs`)**: Pairs `Window.Deactivated` with a temporary `WH_MOUSE_LL` hook installed **only while expanded** and unhooked immediately on collapse, guaranteeing outside clicks collapse the panel even when triggered from the tray or background single-instance activation.

---

## Project Structure

```text
Orbit/
├── OrbitLauncher.csproj                # MSBuild project (WPF, .NET Framework 4.8, x64)
├── app.manifest                        # PerMonitorV2 DPI awareness & Windows 10/11 manifest
├── App.config                          # .NET 4.8 Per-Monitor DPI scaling configuration
├── build.ps1                           # Build script (-Configuration, -Install, -Run)
├── install.ps1                         # Per-user installer (Start Menu, App Paths, Settings)
├── uninstall.ps1                       # Clean uninstaller
├── assets/
│   └── OrbitLauncher.ico               # Multi-resolution embedded application icon
├── docs/
│   └── images/                         # README screenshots & hero logo
├── src/
│   ├── App.xaml / App.xaml.cs          # Dark theme resource dictionary, tray, lifecycle
│   ├── Properties/AssemblyInfo.cs      # Assembly metadata
│   ├── Models/
│   │   ├── AppEntry.cs                 # Shortcut item model
│   │   └── LauncherConfig.cs           # Persisted launcher configuration model
│   ├── Interop/
│   │   ├── NativeMethods.cs            # Win32 P/Invoke definitions
│   │   └── ShellLinkResolver.cs        # .lnk/.url parser, AppsFolder enumerator, icon extractor
│   ├── Services/
│   │   ├── AppLauncherService.cs       # Target validation & safe process launching
│   │   ├── ConfigStore.cs              # Atomic JSON store & PNG icon cache
│   │   ├── IconAssetService.cs         # Programmatic tray, web, and fallback icons
│   │   ├── SingleInstanceService.cs    # Mutex + NamedPipe single-instance guard
│   │   ├── StartupService.cs           # HKCU Run startup toggle
│   │   ├── SystemAppIconService.cs     # Modern 96x96 vector icons for UWP/System apps & custom images
│   │   └── WindowPositioningService.cs # Multi-monitor clamping & panel placement engine
│   └── Views/
│       ├── FloatingOrbWindow.xaml(.cs) # Always-on-top circular floating icon
│       ├── LauncherPanelWindow.xaml(.cs)# Expandable grid, Quick Add picker, settings
│       └── PromptDialog.xaml(.cs)      # Minimalist dark modal prompt
└── tests/
    ├── TestRunner.cs                   # Automated verification test suite
    └── run-tests.ps1                   # Test compiler & runner script
```

---

## Configuration & Persistence

All user data is stored locally under `%LocalAppData%\OrbitLauncher\`:

| Path | Purpose |
| :--- | :--- |
| `%LocalAppData%\OrbitLauncher\config.json` | Atomic JSON configuration storing orb coordinates (`OrbCenterXPx`, `OrbCenterYPx`), preferences, categories, and ordered shortcut entries |
| `%LocalAppData%\OrbitLauncher\icons\<id>.png` | Cached `96×96` PNG icons extracted from executables, shortcuts, and Windows Store/PWA apps for instant startup |

Corrupted or externally edited files with UTF-8 BOMs are handled safely (`ConfigStore.cs` strips UTF-8 BOMs cleanly and backs up unparseable files with a `.corrupt_*` timestamp rather than silently discarding data).

---

## Testing

Compile and execute the automated verification suite:

```powershell
powershell -ExecutionPolicy Bypass -File .\tests\run-tests.ps1
```

Verified test coverage includes:
- **`MultiMonitor_ClampingAndDisconnectedRecovery`** — Negative-coordinate mixed-DPI work-area clamping and nearest-monitor fallback when displays disconnect.
- **`MultiMonitor_PanelQuadrantPlacementAndNonOverlap`** — Quadrant placement and narrow portrait fallback without overlapping the floating orb.
- **`ShellLink_ResolveExeAndIcon`** — Friendly executable name resolution and `96×96` icon extraction.
- **`ShellLink_ResolveRealLnkShortcutAndIcon`** — COM `IShellLinkW` parsing of target path, arguments, working directory, and icon.
- **`ShellLink_ResolveUrlAndWebShortcut`** — `.url` parsing and `http://`/`https://` web URL validation.
- **`ShellAppsFolder_EnumerateAndValidateUserApps`** — Live `FOLDERID_AppsFolder` enumeration, icon extraction, `shell:AppsFolder` target resolution for elevation, and uninstalled app detection.
- **`SystemIcons_ModernPresetsAndCustomImage`** — `96×96` modern system preset rendering and custom PNG/image icon loading.
- **`Persistence_RoundTripJsonAndCachedIcons`** — Atomic JSON save/load, position persistence, and PNG icon cache round-tripping.
- **`AppLauncher_MissingAndBrokenShortcutHandling`** — Graceful detection and failure handling for deleted targets.
- **`StartupService_ToggleSafety`** — Safe registry read checks.

---

## Uninstalling

To remove the installed binary, Start Menu shortcut, registry keys, and optional startup entry cleanly:

```powershell
powershell -ExecutionPolicy Bypass -File .\uninstall.ps1
```

*(Or uninstall **OrbitLauncher** directly from **Windows Settings → Apps → Installed apps**.)*
