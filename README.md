# BDM — Beg Download Manager (v3.3.1)

**BDM — Beg Download Manager** is a lightweight, native C# (.NET 8 WPF) multi-threaded Windows download manager with an IDM-inspired desktop layout, Velopack 1-click installer & auto-updater, Chrome/Edge browser extension, `yt-dlp` + `FFmpeg` online video engine, and automated GitHub Actions + Telegram Bot release delivery.

---

## Prerequisites (Local Build)
- **Windows 10 / 11 (x64)**
- **.NET 8 SDK** (`dotnet --version` should report `8.0.x`) — https://dotnet.microsoft.com/download/dotnet/8.0
- Optional (for packaging installer locally): **Velopack CLI** (`dotnet tool install -g vpk --version 1.2.161`)

## Build & Run Locally (CLI)
```powershell
# 1. Restore & build Debug
dotnet build src/BDM/BDM.csproj

# 2. Run directly from source
dotnet run --project src/BDM/BDM.csproj

# 3. Publish lightweight framework-dependent Release build
dotnet publish src/BDM/BDM.csproj -c Release -r win-x64 --no-self-contained -p:DebugType=none -p:DebugSymbols=false -o publish
```

## Build Velopack Setup.exe Locally
```powershell
powershell -ExecutionPolicy Bypass -File .\build-installer.ps1
```
Output files are created in `.\Releases\`:
- `BDM-win-Setup.exe` (~3–5 MB lightweight installer; automatically bootstraps `.NET 8 Desktop Runtime` if missing)
- `BDM-win-Portable.zip`

## Automated GitHub Actions + Telegram Delivery
Pushing to `main` or tagging `v*` triggers `.github/workflows/build-release.yml` on `windows-latest`:
1. Restores & publishes lightweight `win-x64` (`--no-self-contained`) with NuGet + `vpk 1.2.161` caching.
2. Packs `BDM-win-Setup.exe` with Velopack (`--framework net8.0-x64-desktop`) and zips `extension/` into `BDM-v3.3.1-Chrome-Extension.zip`.
3. Sends built artifacts (or `BDM-v3.3.1-Build-Error.txt` on failure) to Telegram using GitHub Repository Secrets:
   - `TELEGRAM_BOT_TOKEN`
   - `TELEGRAM_CHAT_ID`
4. Auto-deletes previous failed/cancelled runs and retains only the 2 newest artifacts (3-day retention).

## Important: Fully Exit Old Tray Version Before Installing a New Version
BDM minimizes to the Windows System Tray when you close the main window (`X`) so browser downloads keep working in the background. Before installing a new `BDM-win-Setup.exe`:
1. Click the **`^`** (Show hidden icons) arrow near the Windows taskbar clock (bottom-right).
2. Right-click the **BDM** tray icon and click **Exit**.
3. (Optional check) Open Task Manager (`Ctrl+Shift+Esc`) and confirm no `BDM.exe` process is running.
4. Run the new `BDM-win-Setup.exe` and verify the window titlebar shows **`BDM — Beg Download Manager 3.3.1`**.
