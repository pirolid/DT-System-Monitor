# DT System Monitor

A compact Windows desktop monitor for system and network activity.

<img width="507" height="367" alt="image" src="https://github.com/user-attachments/assets/9ce68a03-9d2d-420d-bcfc-e06a13463235" />

## Features

- CPU and RAM usage, separate Intel and NVIDIA GPU activity, and NVIDIA GPU temperature
- Drive capacity and live disk activity
- Live download and upload rates, connection details, Google and DNS checks, and a rolling 60-second latency chart
- Internet speed tests with automatic result history and configurable provider speeds
- Always-on-top and start-with-Windows options

## Install & Update

Requires Windows x64, the <a href="https://dotnet.microsoft.com/en-us/download/dotnet/10.0" target="_blank" rel="noopener noreferrer">.NET 10 Desktop Runtime</a>, and Microsoft Edge WebView2 Runtime.

Get the ZIP from <a href="https://dennis-tech.com/software/visual-system-monitor/" target="_blank" rel="noopener noreferrer">Dennis Tech</a> or <a href="https://github.com/pirolid/DT-System-Monitor/releases" target="_blank" rel="noopener noreferrer">GitHub Releases</a>. Extract it to a permanent folder and run `DT-System-Monitor.exe`.

The app checks for updates automatically. You can also use **Settings → Check for updates**. The update button saves the ZIP to Downloads. To install it, close the app, extract the new files over the existing installation, and relaunch from the same folder.

## Build & Test

```powershell
dotnet run --project tests/PersistenceHarness/PersistenceHarness.csproj -c Release
dotnet publish src/DTSystemMonitor.csproj -c Release -r win-x64 --no-self-contained -o publish
```

## CI/CD

Versioned releases are built and published by [the release workflow](.github/workflows/release.yml).
