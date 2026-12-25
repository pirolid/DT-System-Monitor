# DT Visual System Monitor v0.2.5 Beta

A compact Windows system and network monitor built on .NET 10 WinForms and Microsoft Edge WebView2.

## Download & Updates

- Public download page: <a href="https://dennis-tech.com/software/visual-system-monitor/" target="_blank" rel="noopener noreferrer">https://dennis-tech.com/software/visual-system-monitor/</a>
- GitHub Releases: <a href="https://github.com/pirolid/DT-System-Monitor/releases" target="_blank" rel="noopener noreferrer">https://github.com/pirolid/DT-System-Monitor/releases</a>
- Update manifest: <a href="https://dennis-tech.com/software/visual-system-monitor/version.json" target="_blank" rel="noopener noreferrer">https://dennis-tech.com/software/visual-system-monitor/version.json</a>

The app checks `version.json` on startup (after a short delay) and every 6 hours, or manually from **Settings → Check updates**. When a newer version is available, an update button appears in the title bar and Settings to download the ZIP directly into your `Downloads` folder and verify its SHA-256 checksum when provided.

## Features

- CPU utilization via Windows system times
- Per-GPU engine utilization and adapter matching via Windows performance counters and DXGI identifiers
- NVIDIA GPU temperature via NVML (updates every 2 seconds; 0–100 °C color arc)
- RAM usage via Windows memory status
- Fixed drive capacity, throughput, and pagination
- Network monitoring with live rates, connection checks, ISP speed tests (~25 MB via Cloudflare), diagnostics, incident & speed history, CSV export, plan settings, and Windows startup registration

## Requirements

- Windows x64
- <a href="https://dotnet.microsoft.com/en-us/download/dotnet/10.0" target="_blank" rel="noopener noreferrer">.NET 10 Desktop Runtime</a> (win-x64)
- Microsoft Edge WebView2 Runtime
- Windows PowerShell (used to look up hardware names)

Settings and history are stored under `%LOCALAPPDATA%\DT Visual System Monitor`.

## Install or Update

1. Extract the entire ZIP into a permanent folder.
2. Run `DT-Visual-System-Monitor.exe` (keep the included DLLs, `counters.ps1`, and `ui/` folder together).
3. Pin the shortcut once to the taskbar; for updates, replace the files at the same path to keep the shortcut intact.

## Build & Test

```powershell
dotnet run --project tests/PersistenceHarness/PersistenceHarness.csproj -c Release
dotnet publish src/DTSystemMonitor.csproj -c Release -r win-x64 --no-self-contained -o publish
```

## CI/CD Release Workflow

Pushing changes under `src/`, `tests/`, or `.github/workflows/release.yml` to `main` triggers `.github/workflows/release.yml`:

1. Runs `PersistenceHarness` tests and publishes the Windows x64 package.
2. Zips the build, computes its SHA-256 hash, and generates `version.json`.
3. Creates a GitHub Release (`v<version>`) with the ZIP and `version.json`.
4. When `FTP_SERVER`, `FTP_USERNAME`, and `FTP_PASSWORD` repository secrets are configured, uploads the ZIP and `version.json` to `dennis-tech.com` over FTPES.
