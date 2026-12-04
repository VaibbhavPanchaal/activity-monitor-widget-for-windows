# Liquid Glass Activity Monitor for Windows (No-AI Edition)

A lightweight, native **Apple Liquid Glass** desktop activity monitor widget for **Windows 10 and Windows 11 (x64)** — zero AI features, zero cloud dependencies, 1-second live hardware telemetry.

> Looking for the macOS version? See [activity-monitor-widget-for-mac](https://github.com/VaibbhavPanchaal/activity-monitor-widget-for-mac).

---

## Features
- **Stay-on-Desktop by Default:** Pinned at the desktop layer behind normal windows, excluded from the taskbar and `Alt+Tab` (`WS_EX_TOOLWINDOW`), and persists across **Show Desktop (`Win+D`)**.
- **Apple Liquid Glass Aesthetic:** Windows 11 DWM Acrylic backdrop + rounded corners (`DwmSetWindowAttribute`) with automatic Windows 10 Acrylic fallback (`SetWindowCompositionAttribute`), plus **Auto / Dark Frost / Light Frost** tint modes.
- **Interactive Sizing & Positioning:** Drag anywhere on the desktop; **double-click** the widget to cycle **Small → Medium → Large**; position and preferences persist in `%LocalAppData%\LiquidActivityMonitor\settings.json`.
- **System Tray Controls:** Live `CPU% · MemG` tray tooltip, **Size**, **Glass Tint**, **Float Above Windows**, **Start at Login** (`HKCU\...\Run`), **Reset Position**, and **Quit**.
- **1-Second Live Telemetry (Intel & AMD x64):**
  - **CPU Load:** `GetSystemTimes` (`User / System / Idle` + 32-point sparkline + logical core count).
  - **GPU Consumption:** Tiered `NVML` (NVIDIA) → `LibreHardwareMonitorLib` (AMD/Intel/NVIDIA) → `DXGI + PDH` GPU Engine/Memory fallback + 32-point sparkline.
  - **Memory:** `GlobalMemoryStatusEx` + `GetPerformanceInfo` (`App / Wired / Commit / Swap` + pressure tinting).
  - **Network:** 64-bit `NetworkInterface` (`↓ In / ↑ Out` KB/s & MB/s + session/interface totals).
  - **Disk:** System drive Free / Used / Total GB + usage bar.
  - **Thermal & Battery:** CPU/GPU temperature sensors + `GetSystemPowerStatus` battery % & charging indicator.
  - **Uptime:** Monotonic system uptime (`Xd Xh Xm`).

---

## Quick Install (Standalone `.exe` — No .NET Required)

1. Go to [**Releases**](https://github.com/VaibbhavPanchaal/activity-monitor-widget-for-windows/releases/latest) and download **`LiquidActivityMonitor-win-x64.exe`**.
2. Double-click **`LiquidActivityMonitor-win-x64.exe`** to launch it directly on your desktop (no installer or `.NET` runtime needed).
   *(Optional: Right-click the tray icon → **Start at Login**.)*

---

## Prerequisites (Building from Source)
- **OS:** Windows 10 (build 19041+) or Windows 11 (**x64**)
- **SDK:** [.NET 8 SDK (x64)](https://dotnet.microsoft.com/download/dotnet/8.0)

---

## Build & Run on Windows (PowerShell)

```powershell
git clone https://github.com/VaibbhavPanchaal/activity-monitor-widget-for-windows.git
cd activity-monitor-widget-for-windows

# Restore & build (Release x64)
dotnet restore LiquidActivityMonitor.sln -p:Platform=x64
dotnet build LiquidActivityMonitor.sln --configuration Release -p:Platform=x64 --no-restore

# Run unit & integration tests
dotnet test LiquidActivityMonitor.sln --configuration Release -p:Platform=x64 --no-build

# Run the Desktop Widget
dotnet run --project src/LiquidActivityMonitor.App/LiquidActivityMonitor.App.csproj --configuration Release -p:Platform=x64
```

### Optional: Publish Standalone Folder
```powershell
dotnet publish src/LiquidActivityMonitor.App/LiquidActivityMonitor.App.csproj --configuration Release -p:Platform=x64 -r win-x64 --self-contained false --output publish/win-x64
.\publish\win-x64\LiquidActivityMonitor.App.exe
```

---

## Sensor & Elevation Notes
- **Standard User (No Admin Required):** CPU, Memory, Network, Disk, Battery, Uptime, NVIDIA NVML GPU stats, and Windows PDH/DXGI GPU counters all work out of the box without elevation.
- **Optional Elevation (Run as Administrator):** Some motherboard/CPU MSR temperature sensors (`LibreHardwareMonitorLib` / `MSAcpi_ThermalZoneTemperature`) require Administrator privileges on Windows. If run as a standard user, unavailable thermal sensors degrade gracefully without errors.
