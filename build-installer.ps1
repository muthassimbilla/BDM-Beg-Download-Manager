$ErrorActionPreference = "Stop"
$Version = "3.1.2"

Write-Host "1/3 Publishing BDM 2.0 (.NET 8 Self-Contained win-x64)..." -ForegroundColor Cyan
dotnet publish src/BDM/BDM.csproj -c Release -r win-x64 --self-contained true -o publish

Write-Host "2/3 Ensuring Velopack CLI (vpk 1.3.061) is installed..." -ForegroundColor Cyan
dotnet tool update -g vpk --version 1.2.161

Write-Host "3/3 Packing Velopack Installer (Setup.exe + Portable.zip)..." -ForegroundColor Cyan
vpk pack -u BDM -v $Version -p publish -e BDM.exe --icon src/BDM/Assets/icon.ico --splashImage src/BDM/Assets/splash.png --packTitle "BDM — Beg Download Manager" -o Releases

Write-Host "Done! Installer ready at: .\Releases\BDM-win-Setup.exe" -ForegroundColor Green
