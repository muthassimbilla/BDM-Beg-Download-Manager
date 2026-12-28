$ErrorActionPreference = "Stop"
$Version = "3.1.3"

Write-Host "1/3 Publishing BDM — Beg Download Manager v$Version (.NET 8 Lightweight win-x64)..." -ForegroundColor Cyan
dotnet publish src/BDM/BDM.csproj -c Release -r win-x64 --no-self-contained -p:DebugType=none -p:DebugSymbols=false -o publish

Write-Host "2/3 Ensuring Velopack CLI (vpk 1.2.161) is installed..." -ForegroundColor Cyan
dotnet tool update -g vpk --version 1.2.161

Write-Host "3/3 Packing Velopack Installer (Setup.exe + Portable.zip)..." -ForegroundColor Cyan
vpk pack -u BDM -v $Version -p publish -e BDM.exe --framework net8.0-x64-desktop --icon src/BDM/Assets/icon.ico --splashImage src/BDM/Assets/splash.png --packTitle "BDM — Beg Download Manager" -o Releases

Write-Host "Done! Installer ready at: .\Releases\BDM-win-Setup.exe" -ForegroundColor Green
