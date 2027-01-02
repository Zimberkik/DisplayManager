# Автономная сборка DisplayManager — не требует установленного .NET на целевой машине.
#   powershell -ExecutionPolicy Bypass -File build-portable.ps1
#
# Результат:
#   dist-full\DisplayManager.exe              — приложение одним файлом (~103 МБ)
#   dist-setup-full\DisplayManagerSetup.exe   — установщик с автономным exe внутри
#
# Обычная (лёгкая) сборка — build.ps1.

$ErrorActionPreference = 'Stop'
Set-Location $PSScriptRoot

Write-Host "== 0/2  иконки из app.png ==" -ForegroundColor Cyan
powershell -ExecutionPolicy Bypass -File make-ico.ps1 -Png app.png -Ico app.ico
powershell -ExecutionPolicy Bypass -File make-ico.ps1 -Png app.png -Ico setup.ico

Write-Host "== 1/2  приложение (self-contained) ==" -ForegroundColor Cyan
dotnet publish DisplayManager.csproj -c Release -r win-x64 --self-contained true -o dist-full
if ($LASTEXITCODE -ne 0) { Write-Host "СБОРКА ПРИЛОЖЕНИЯ УПАЛА" -ForegroundColor Red; exit 1 }

$exe = Join-Path $PSScriptRoot 'dist-full\DisplayManager.exe'
if (-not (Test-Path $exe)) { Write-Host "dist-full\DisplayManager.exe не найден" -ForegroundColor Red; exit 1 }

Write-Host ""
Write-Host "== 2/2  установщик (self-contained, вшивает автономный exe) ==" -ForegroundColor Cyan
dotnet publish Setup\Setup.csproj -c Release -r win-x64 --self-contained true "-p:AppExe=..\dist-full\DisplayManager.exe" -o dist-setup-full
if ($LASTEXITCODE -ne 0) { Write-Host "СБОРКА УСТАНОВЩИКА УПАЛА" -ForegroundColor Red; exit 1 }

$setup = Join-Path $PSScriptRoot 'dist-setup-full\DisplayManagerSetup.exe'
Write-Host ""
if (Test-Path $exe)   { Write-Host ("приложение : " + $exe   + "  (" + [math]::Round((Get-Item $exe).Length/1MB,1)   + " МБ)") -ForegroundColor Green }
if (Test-Path $setup) { Write-Host ("установщик : " + $setup + "  (" + [math]::Round((Get-Item $setup).Length/1MB,1) + " МБ)") -ForegroundColor Green }
