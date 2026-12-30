$ErrorActionPreference = "Stop"
$Version = "3.3.2"

Write-Host "1/4 Publishing BDM - Beg Download Manager v$Version (.NET 8 Lightweight win-x64)..." -ForegroundColor Cyan
dotnet publish src/BDM/BDM.csproj -c Release -r win-x64 --no-self-contained -p:DebugType=none -p:DebugSymbols=false -o publish

Write-Host "2/4 Bundling yt-dlp.exe & ffmpeg.exe into publish/tools/..." -ForegroundColor Cyan
New-Item -ItemType Directory -Path ".bundled-tools" -Force | Out-Null
if (-not (Test-Path ".bundled-tools/yt-dlp.exe")) {
    curl.exe -fsSL -o ".bundled-tools/yt-dlp.exe" "https://github.com/yt-dlp/yt-dlp/releases/latest/download/yt-dlp.exe"
}
if (-not (Test-Path ".bundled-tools/ffmpeg.exe")) {
    curl.exe -fsSL -o "$env:TEMP/ffmpeg.zip" "https://www.gyan.dev/ffmpeg/builds/ffmpeg-release-essentials.zip"
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $zip = [System.IO.Compression.ZipFile]::OpenRead("$env:TEMP/ffmpeg.zip")
    try {
        $entry = $zip.Entries | Where-Object { $_.Name -ieq "ffmpeg.exe" } | Select-Object -First 1
        [System.IO.Compression.ZipFileExtensions]::ExtractToFile($entry, (Join-Path (Get-Location) ".bundled-tools/ffmpeg.exe"), $true)
    } finally {
        $zip.Dispose()
        Remove-Item "$env:TEMP/ffmpeg.zip" -Force -ErrorAction SilentlyContinue
    }
}
New-Item -ItemType Directory -Path "publish/tools" -Force | Out-Null
Copy-Item ".bundled-tools/yt-dlp.exe" "publish/tools/yt-dlp.exe" -Force
Copy-Item ".bundled-tools/ffmpeg.exe" "publish/tools/ffmpeg.exe" -Force

Write-Host "3/4 Ensuring Velopack CLI (vpk 1.2.161) is installed..." -ForegroundColor Cyan
dotnet tool update -g vpk --version 1.2.161

Write-Host "4/4 Packing Velopack Installer (Setup.exe + Portable.zip)..." -ForegroundColor Cyan
vpk pack -u BDM -v $Version -p publish -e BDM.exe --framework net8.0-x64-desktop --icon src/BDM/Assets/icon.ico --splashImage src/BDM/Assets/splash.png --packTitle "BDM — Beg Download Manager" -o Releases

Write-Host "Done! Installer ready at: .\Releases\BDM-win-Setup.exe" -ForegroundColor Green
