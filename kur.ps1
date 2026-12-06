# TftKayit.exe'yi derler, Windows açılışına ekler ve başlatır.
#   powershell -ExecutionPolicy Bypass -File kur.ps1            (derle + açılışa ekle + başlat)
#   powershell -ExecutionPolicy Bypass -File kur.ps1 -Derle     (yalnız derle)
#   powershell -ExecutionPolicy Bypass -File kur.ps1 -Kaldir    (açılıştan kaldır, programı kapat)
param([switch]$Derle, [switch]$Kaldir)
$ErrorActionPreference = "Stop"
$dir = Split-Path -Parent $MyInvocation.MyCommand.Path
$exe = Join-Path $dir "TftKayit.exe"
$lnkYol = Join-Path ([Environment]::GetFolderPath("Startup")) "TFT Kayit.lnk"

Get-Process TftKayit -ErrorAction SilentlyContinue | ForEach-Object { $_.CloseMainWindow() | Out-Null; $_ | Stop-Process -Force }
Start-Sleep -Milliseconds 300

if ($Kaldir) {
  if (Test-Path $lnkYol) { Remove-Item $lnkYol }
  Write-Output "TFT Kayit acilistan kaldirildi ve kapatildi."
  return
}

# Derleyici: .NET SDK icindeki Roslyn (guncel C#), hedef .NET Framework 4.8 (Windows'ta hazir, hafif).
$sdk = (& dotnet --list-sdks | Select-Object -Last 1) -replace '^(\S+)\s+\[(.*)\]$', '$2\$1'
$csc = Join-Path $sdk "Roslyn\bincore\csc.dll"
if (-not (Test-Path $csc)) { throw "Roslyn csc bulunamadi: $csc (.NET SDK kurulu mu?)" }
$ref = "C:\Program Files (x86)\Reference Assemblies\Microsoft\Framework\.NETFramework\v4.8"
if (-not (Test-Path $ref)) { $ref = "C:\Windows\Microsoft.NET\Framework64\v4.0.30319" }
$refs = "mscorlib.dll", "System.dll", "System.Core.dll", "System.Drawing.dll", "System.Windows.Forms.dll", "System.Web.Extensions.dll" |
  ForEach-Object { "/r:" + (Join-Path $ref $_) }
$src = Get-ChildItem (Join-Path $dir "src") -Filter *.cs | ForEach-Object { $_.FullName }

& dotnet $csc /nologo /noconfig /nostdlib+ /langversion:latest /target:winexe /platform:x64 /optimize+ /codepage:65001 `
  "/out:$exe" @refs @src
if ($LASTEXITCODE -ne 0) { throw "Derleme basarisiz" }
& dotnet build-server shutdown 2>$null | Out-Null
if ($Derle) { Write-Output "Derlendi: $exe"; return }

$shell = New-Object -ComObject WScript.Shell
$lnk = $shell.CreateShortcut($lnkYol)
$lnk.TargetPath = $exe
$lnk.WorkingDirectory = $dir
$lnk.Description = "TFT Kayit (oyun kaydi, ğ+ü klip)"
$lnk.Save()

Start-Process $exe
Write-Output "TFT Kayit hazir: tepside. Oyun acilinca kaydeder, ğ+ü son 2,5 dk'yi klip yapar."
