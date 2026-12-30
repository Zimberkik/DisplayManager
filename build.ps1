# Сборка DisplayManager + установщика
#   powershell -ExecutionPolicy Bypass -File build.ps1

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

Write-Host "== 0/3  иконки из app.png ==" -ForegroundColor Cyan
powershell -ExecutionPolicy Bypass -File make-ico.ps1 -Png app.png -Ico app.ico
powershell -ExecutionPolicy Bypass -File make-ico.ps1 -Png app.png -Ico setup.ico

Write-Host "== 1/3  приложение ==" -ForegroundColor Cyan
dotnet publish DisplayManager.csproj -c Release -r win-x64 --self-contained false -o dist
if ($LASTEXITCODE -ne 0) { Write-Host "СБОРКА ПРИЛОЖЕНИЯ УПАЛА" -ForegroundColor Red; exit 1 }

$exe = Join-Path $PSScriptRoot 'dist\DisplayManager.exe'
if (-not (Test-Path $exe)) { Write-Host "dist\DisplayManager.exe не найден" -ForegroundColor Red; exit 1 }

Write-Host ""
Write-Host "== 2/3  установщик (вшивает exe внутрь) ==" -ForegroundColor Cyan
dotnet publish Setup\Setup.csproj -c Release -r win-x64 --self-contained false -o dist-setup
if ($LASTEXITCODE -ne 0) { Write-Host "СБОРКА УСТАНОВЩИКА УПАЛА" -ForegroundColor Red; exit 1 }

$setup = Join-Path $PSScriptRoot 'dist-setup\DisplayManagerSetup.exe'
Write-Host ""
if (Test-Path $exe)    { Write-Host ("приложение : " + $exe    + "  (" + [math]::Round((Get-Item $exe).Length/1KB,1)    + " KB)") -ForegroundColor Green }
if (Test-Path $setup)  { Write-Host ("установщик : " + $setup  + "  (" + [math]::Round((Get-Item $setup).Length/1KB,1) + " KB)") -ForegroundColor Green }

# Полностью автономный вариант (не требует установленного .NET):
#   dotnet publish DisplayManager.csproj -c Release -r win-x64 --self-contained true -o dist-full
