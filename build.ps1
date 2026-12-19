# Builds Awake.exe — needs only the .NET SDK (winget install Microsoft.DotNet.SDK.8)
#   .\build.ps1          build, copy to %LOCALAPPDATA%\Programs\Awake and launch
#   .\build.ps1 -CI      build only, create dist\Awake.exe + dist\Awake.zip (used by Releases)
param([switch]$CI)
$ErrorActionPreference = "Stop"
Set-Location $PSScriptRoot

$out = Join-Path $env:TEMP "AwakeBuild"
Remove-Item $out -Recurse -Force -ErrorAction SilentlyContinue
dotnet build Awake.csproj -c Release -o $out --nologo
if ($LASTEXITCODE -ne 0) { throw "build failed" }

if ($CI) {
  New-Item -ItemType Directory -Force dist | Out-Null
  Copy-Item "$out\Awake.exe" dist\Awake.exe -Force
  Remove-Item dist\Awake.zip -ErrorAction SilentlyContinue
  Compress-Archive -Path dist\Awake.exe -DestinationPath dist\Awake.zip
  Write-Host "OK  dist\Awake.exe + dist\Awake.zip"
  exit 0
}

$dest = Join-Path $env:LOCALAPPDATA "Programs\Awake"
Get-Process Awake -ErrorAction SilentlyContinue | Stop-Process -Force
Start-Sleep -Milliseconds 300
New-Item -ItemType Directory -Force $dest | Out-Null
Copy-Item "$out\Awake.exe" "$dest\Awake.exe" -Force
Start-Process "$dest\Awake.exe"
Write-Host "OK  installed and launched: $dest\Awake.exe"
