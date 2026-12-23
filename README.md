<div align="center">

# ⚡ Prolink UPS Monitor

**A native Windows 10/11 WPF monitoring, 3D power-topology, analytics, and auto-shutdown suite for Prolink PRO1201SFCU & compatible Megatec / Voltronic USB HID UPS units.**

[![CI Build & Test](https://github.com/Abilash554/prolink-ups-monitor/actions/workflows/ci.yml/badge.svg)](https://github.com/Abilash554/prolink-ups-monitor/actions/workflows/ci.yml)
[![Latest Release](https://img.shields.io/github/v/release/Abilash554/prolink-ups-monitor?color=10B981&label=release)](https://github.com/Abilash554/prolink-ups-monitor/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%20%2F%2011%20(x64)-0284C7)](#installation)
[![.NET 8](https://img.shields.io/badge/.NET-8.0%20WPF-512BD4)](#build-from-source)
[![License: MIT](https://img.shields.io/badge/license-MIT-34D399)](LICENSE)

<br/>

![Prolink UPS Monitor — Dark Obsidian Dashboard](docs/screenshots/dashboard-dark.png)

</div>

---

## Why Prolink UPS Monitor?

Most Prolink and Voltronic/Megatec UPS units ship with **ViewPower**—a heavyweight Java + Apache Tomcat + WebView stack that runs local web servers in the background just to show your battery percentage.

**Prolink UPS Monitor** replaces ViewPower completely with a **fast, low-memory, single-file native C# WPF (.NET 8) application** that talks directly to the UPS over Win32 USB HID (`VID_0665&PID_5161`), featuring a live 3D isometric digital-twin topology, flowing power-conduit animations, SQLite telemetry history, automated safe Windows shutdown, and instant theme switching.

---

## Screenshots

<table>
  <tr>
    <td width="50%">
      <strong>Daylight Mint (Light Theme)</strong><br/>
      <img src="docs/screenshots/dashboard-light.png" alt="Dashboard Light Theme"/>
    </td>
    <td width="50%">
      <strong>Power Consumption &amp; SQLite History</strong><br/>
      <img src="docs/screenshots/power-history.png" alt="Power and History Analytics"/>
    </td>
  </tr>
  <tr>
    <td colspan="2">
      <strong>Settings — Visual Theme Switcher &amp; Hardware Calibration</strong><br/>
      <img src="docs/screenshots/settings-themes.png" alt="Settings and Theme Switcher"/>
    </td>
  </tr>
</table>

---

## Key Features

- **3D Isometric Digital-Twin Power Topology:** Visualizes **AC Utility → Prolink UPS → 24V Battery Bank → Protected Load** with 60fps directional energy-flow pulses along the 3D floor conduits, translucent HUD leader-line callouts, and automatic state-driven lighting (emerald/cyan on AC Online, amber during AVR Boost/Buck, volumetric crimson surge on Battery Outage).
- **Direct Win32 USB HID Transport (`Win32HidTransport`):** Communicates directly with `VID_0665&PID_5161` via native overlapped Win32 HID interrupt reports—zero Java/Tomcat services required. Includes one-click **ViewPower (`upsMonitor`) conflict detection & resolution**.
- **Precision Radial Gauges & Live 5-Minute Sparkline:** Smoothly animated 250° radial gauges for Connected Load (`%` / `~W` / `~VA`) and Battery Pack (`%` / `V` / Peukert-adjusted backup runtime), Voltage Regulation band (`IN → OUT`), and a live auto-updating ScottPlot 5 telemetry chart.
- **SQLite Telemetry Archive & Power Analytics:** Logs readings locally to `%LocalAppData%\ProlinkUpsMonitor\ups_data.db` with segmented `Live`, `1h`, `6h`, `24h`, `7d`, and `This Month` views, Current / Average / Peak / kWh cards, interactive crosshair hover inspection, zoom reset, and one-click CSV export.
- **Real-Time Megatec UPS Controls & Schedules:** Trigger 10-second (`T`) or until-low (`TL`) battery self-tests, cancel tests (`CT`), toggle buzzer (`Q`), manage confirmation-gated UPS output shutdown/reboot (`S<n>`, `S<n>R<m>`, `C`), and schedule recurring tests or power plans.
- **PC Auto-Shutdown Protection:** Configure Shutdown, Hibernate, or Sleep triggers (minutes on battery, battery `%` threshold, or hardware Low Battery flag), topmost warning countdown modal with `+5 min` postpone & automatic AC-restore cancel, optional pre-shutdown script (`.bat`/`.ps1`/`.exe`), and optional delayed UPS socket shutoff.
- **Power-Loss & Crash Forensics (`SessionRecoveryService`):** Continuously persists an atomic heartbeat so if utility power fails, the battery exhausts, or the PC shuts down abruptly, the next boot automatically diagnoses the outage, logs a critical event, and surfaces a dismissible forensics banner & Windows toast notification.
- **5 Built-In Themes (Inside Settings):** Switch instantaneously between **System Default**, **Obsidian Emerald (Dark)**, **Daylight Mint (Light)**, **Graphite Amber (Dark)**, and **Midnight Slate (Dark)**—automatically re-theming every card, 3D scene asset, ScottPlot chart, DataGrid, and modal.
- **Hardware Diagnostics & Live System Tray:** Read-only firmware command prober (`QS`, `Q1`, `F`, `I`, `QID`, `GM`, `QMOD`, `QGS`, `QBV`, `QVFW`, `QPI`), raw Megatec protocol console, live TX/RX hex/ASCII packet log, and a live system tray icon with instant status telemetry.

---

## Installation

### Windows Setup Installer (Recommended)

1. Go to the [**Releases**](https://github.com/Abilash554/prolink-ups-monitor/releases/latest) page.
2. Download **`ProlinkUpsMonitor-Setup-v2.2-win-x64.exe`** (self-contained Windows 10/11 x64 installer—no .NET installation required).
3. Run the Setup wizard to install to `%LocalAppData%\Programs\ProlinkUpsMonitor` with Start Menu and optional Desktop shortcuts (no admin prompt required; pass `/ALLUSERS` for a system-wide Program Files install).
   - **Upgrading an existing installation:** Run the new Setup directly—it automatically closes any running instance of Prolink UPS Monitor and updates the app in-place while preserving all settings, SQLite telemetry history, events, and schedules in `%LocalAppData%\ProlinkUpsMonitor`.
4. *(Optional)* Verify integrity using the published `SHA256SUMS.txt`:
   ```powershell
   Get-FileHash .\ProlinkUpsMonitor-Setup-v2.2-win-x64.exe -Algorithm SHA256
   ```

### Portable Standalone EXE

If you prefer running without installing, download **`ProlinkUpsMonitor-v2.2-win-x64.exe`** from the same release and launch it directly.

### Try Without a UPS (`--demo` Mode)

You can preview the full UI, flowing 3D conduits, charts, self-test states, and theme switcher on any Windows PC without connecting a UPS:

```powershell
"$env:LOCALAPPDATA\Programs\ProlinkUpsMonitor\ProlinkUpsMonitor.exe" --demo
```

> **Note for existing ViewPower users:** Only one Windows process can hold the UPS USB HID endpoint at a time. If ViewPower (`upsMonitor`) is running, Prolink UPS Monitor automatically detects the conflict and offers a one-click **Stop ViewPower (Admin)** button.

---

## Hardware Compatibility

| Property | Tested Default | Notes |
| --- | --- | --- |
| **UPS Model** | Prolink **PRO1201SFCU** (1200 VA / 720 W) | Rated VA, Watts, Battery Count/Voltage/Ah, and Peukert calibration are fully customizable in **Settings**. |
| **USB Bridge** | `VID_0665 & PID_5161` | INNO TECH / Cypress USB-to-Serial HID bridge used across Prolink, Voltronic, Mustek, PowerWalker, and similar Megatec UPS models. |
| **Protocol** | Megatec / Voltronic `QS` / `Q1` | Supports standard `QS`, `Q1`, `F`, `I`, `T`, `TL`, `CT`, `S<n>`, `S<n>R<m>`, `C`, `Q`. |

---

## Build From Source

**Prerequisites:** Windows 10/11 x64 and the [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0).

```powershell
# Clone repository
git clone https://github.com/Abilash554/prolink-ups-monitor.git
cd prolink-ups-monitor

# Build & run unit tests
dotnet build ProlinkUpsMonitor.sln -c Release
dotnet test ProlinkUpsMonitor.sln -c Release

# Run the app
.\src\ProlinkUps.App\bin\Release\net8.0-windows10.0.19041.0\ProlinkUpsMonitor.exe
```

To publish a standalone single-file `.exe` locally:

```powershell
dotnet publish src/ProlinkUps.App/ProlinkUps.App.csproj `
  -c Release -r win-x64 --self-contained true `
  -p:PublishSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:EnableCompressionInSingleFile=true `
  -o publish/win-x64
```

To build the Windows Setup installer locally (requires [Inno Setup 6](https://jrsoftware.org/isinfo.php)):

```powershell
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" `
  /DMyAppVersion=2.2.0 /DMyReleaseTag=v2.2 `
  installer\ProlinkUpsMonitor.iss
```

---

## Project Structure

```text
prolink-ups-monitor/
├── .github/workflows/
│   ├── ci.yml                     # Automated Release build & unit tests on push / PR
│   └── release.yml                # Automated Setup Installer + single-file Win64 EXE build & GitHub Release on v* tags
├── docs/screenshots/              # Application UI screenshots
├── installer/
│   └── ProlinkUpsMonitor.iss      # Inno Setup 6 Windows installer (auto-close & data-preserving in-place upgrade)
├── src/
│   ├── ProlinkUps.Core/           # Protocol parser, Peukert estimator, Win32 HID transport, SQLite, auto-shutdown
│   └── ProlinkUps.App/            # .NET 8 WPF UI, 3D digital-twin PowerFlowDiagram, RadialArcGauge, Themes, ViewModels
├── tests/
│   └── ProlinkUps.Core.Tests/     # xUnit test suite (Megatec parser, power estimator, SQLite, auto-shutdown, forensics)
├── LICENSE                        # MIT License
└── ProlinkUpsMonitor.sln
```

---

## Automated Releases

Pushing a version tag (e.g., `git tag v2.2 && git push origin v2.2`) or manually triggering **Build & Publish Release** in the **Actions** tab automatically runs all unit tests, publishes the self-contained Windows app, compiles the Inno Setup installer (`ProlinkUpsMonitor-Setup-<tag>-win-x64.exe`), generates `SHA256SUMS.txt`, and creates the corresponding GitHub Release.

---

## License

Distributed under the **MIT License**. See [LICENSE](LICENSE) for full details.
