# Prolink PRO1201SFCU — Native Windows 11 UPS Monitor

A lightweight, standalone native Windows 11 C# WPF (.NET 8 + Fluent UI) monitoring and control application for the **Prolink PRO1201SFCU** line-interactive UPS (`VID_0665&PID_5161`, INNO TECH USB-to-Serial HID bridge, Megatec / Voltronic `QS` protocol).

Built to completely replace the bundled Java/Tomcat/WebView **ViewPower** software with a fast, low-memory native Windows experience.

## Features
- **Direct USB HID Communication (`Win32HidTransport`):** Talks directly to `VID_0665&PID_5161` via native overlapped Win32 HID interrupt reports — zero Java/Tomcat background services required.
- **Live Dashboard & Animated Power Flow:** Real-time schematic (`AC Utility → AVR/Inverter → Protected Load` + `Battery Bank`), Input V & Est. Input W, Output V & Hz, Output Load % / Est. W / VA, Battery V / % / Peukert-adjusted runtime estimate, firmware flags, and a 5-minute live trend chart.
- **Interactive Zoomable Charts & SQLite History:** Persists telemetry locally in `%LocalAppData%\ProlinkUpsMonitor\ups_data.db` with interactive `Live`, `15m`, `1h`, `6h`, `24h`, and `7d` zoomable/pannable ScottPlot 5 charts and CSV export.
- **Real-Time UPS Controls & Schedules:** 10-second / timed / until-low battery self-tests (`T`, `T<n>`, `TL`, `CT`), confirmation-gated UPS output shutdown/reboot (`S<n>`, `S<n>R<m>`, `C`), and recurring schedules.
- **PC Auto-Shutdown Protection:** Configurable shutdown, hibernate, or sleep triggers (minutes on battery, battery % threshold, UPS low-battery flag), topmost warning countdown dialog with auto-cancel on AC restore, optional pre-shutdown script, and optional UPS delayed power-off.
- **Power-Loss & Crash Forensics (`SessionRecoveryService`):** Continuously writes an atomic heartbeat of live UPS readings so if the UPS trips, battery exhausts, or PC loses power abruptly, the next bootup automatically diagnoses why the previous session ended, logs a critical event, and shows a dismissible incident report banner & toast.
- **App Uptime & Live System Tray Menu:** Displays live monitor running duration alongside estimated battery backup runtime, plus a dynamically rendered tray icon with live **Status, Input V & W, Output V & W, and Battery % / Runtime** directly in the right-click menu.
- **Protocol Diagnostics & Command Prober:** Safe read-only command prober (`QS`, `Q1`, `F`, `I`, `QID`, `GM`, `QMOD`, `QGS`, `QBV`, `QVFW`, `QPI`), raw protocol console, live TX/RX hex/ASCII packet log, and one-click ViewPower (`upsMonitor`) conflict resolver.

## Build & Run

Requires **.NET 8 SDK** on Windows 10/11:

```powershell
dotnet build ProlinkUpsMonitor.sln -c Release
dotnet test ProlinkUpsMonitor.sln -c Release
```

Launch:
```powershell
.\src\ProlinkUps.App\bin\Release\net8.0-windows10.0.19041.0\ProlinkUps.App.exe
```
