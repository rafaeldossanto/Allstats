<#
.SYNOPSIS
  Publishes the app (self-contained, win-x64) and compiles the installer.
.EXAMPLE
  ./installer/build.ps1 -Version 1.2.3
  Leaves installer\dist\Allstats-Setup.exe and Allstats-Setup.exe.sha256. Nothing is installed.
#>
param(
  [Parameter(Mandatory)][string]$Version,
  [string]$InnoCompiler
)

$ErrorActionPreference = 'Stop'
if ($Version -notmatch '^\d+\.\d+\.\d+$') { throw "Version must look like 1.2.3 (got '$Version')." }

$root = Resolve-Path (Join-Path $PSScriptRoot '..')
$out = Join-Path $PSScriptRoot 'out\app'
$dist = Join-Path $PSScriptRoot 'dist'

if (-not $InnoCompiler) {
  $InnoCompiler = @(
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe",
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe"
  ) | Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
}
if (-not $InnoCompiler -or -not (Test-Path -LiteralPath $InnoCompiler)) {
  throw 'Inno Setup 6 (ISCC.exe) was not found. Install it or pass -InnoCompiler.'
}

if (Test-Path $out) { Remove-Item -Recurse -Force $out }
if (Test-Path $dist) { Remove-Item -Recurse -Force $dist }

dotnet publish (Join-Path $root 'src\Allstats.App\Allstats.App.csproj') -c Release -r win-x64 --self-contained true "-p:Version=$Version" -o $out
if ($LASTEXITCODE -ne 0) { throw 'dotnet publish failed.' }

& $InnoCompiler "/DAppVersion=$Version" (Join-Path $PSScriptRoot 'Allstats.iss')
if ($LASTEXITCODE -ne 0) { throw 'The Inno Setup compiler failed.' }

$installer = Join-Path $dist 'Allstats-Setup.exe'
if (-not (Test-Path $installer)) { throw 'The installer was not produced.' }
$hash = (Get-FileHash $installer -Algorithm SHA256).Hash.ToLowerInvariant()
"$hash  Allstats-Setup.exe" | Set-Content "$installer.sha256" -Encoding ascii
Write-Host "Built $installer ($Version), SHA-256 $hash"
