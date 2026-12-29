<#
.SYNOPSIS
Builds the zip that NinjaTrader imports: Tools > Import > NinjaScript Add-On.

.DESCRIPTION
Builds TradeCopier.dll from a tag, branch or commit in a temporary checkout, so local edits never reach a release,
and writes dist\TradeCopier-<version>.zip holding the DLL and Info.xml.
Needs src\TradeCopier.local.props, as any build does, and Windows PowerShell (not pwsh).

.EXAMPLE
.\scripts\package.ps1 -Ref v1.0.0
#>
#Requires -PSEdition Desktop
param([string]$Ref = 'HEAD')

$ErrorActionPreference = 'Stop'
$repo = Split-Path $PSScriptRoot
$props = Join-Path $repo 'src\TradeCopier.local.props'
if (-not (Test-Path $props)) { throw 'src\TradeCopier.local.props is missing. See docs/development.md.' }

$work = Join-Path ([IO.Path]::GetTempPath()) "trade-copier-package-$PID"
git -C $repo worktree add --quiet --detach $work $Ref
if ($LASTEXITCODE) { throw "Could not check out $Ref." }
try {
    Copy-Item $props (Join-Path $work 'src')
    # Without source link: its map would put this PC's folder, and so the Windows user name, into the DLL.
    dotnet build (Join-Path $work 'src\TradeCopier.csproj') -c Release -p:EnableSourceLink=false
    if ($LASTEXITCODE) { throw 'The build failed.' }

    $dll = Join-Path $work 'src\bin\Release\TradeCopier.dll'
    $version = [Diagnostics.FileVersionInfo]::GetVersionInfo($dll).FileVersion -replace '\.0$'
    # Info.xml names the NinjaTrader version the DLL was compiled against.
    $assembly = [Reflection.Assembly]::ReflectionOnlyLoad([IO.File]::ReadAllBytes($dll))
    $ninjaTrader = ($assembly.GetReferencedAssemblies() | Where-Object Name -eq 'NinjaTrader.Core').Version
    $info = @"
<?xml version="1.0" encoding="utf-8"?>
<NinjaTrader>
  <Export>
    <Version>$ninjaTrader</Version>
    <Agile>None</Agile>
  </Export>
</NinjaTrader>
"@

    $dist = Join-Path $repo 'dist'
    New-Item -ItemType Directory -Force $dist | Out-Null
    $zip = Join-Path $dist "TradeCopier-$version.zip"
    Set-Content (Join-Path $work 'Info.xml') $info -Encoding UTF8
    # Both files sit in the root of the zip; NinjaTrader does not look in folders for a DLL.
    Compress-Archive -Path $dll, (Join-Path $work 'Info.xml') -DestinationPath $zip -Force

    Write-Host "$zip (version $version, NinjaTrader $ninjaTrader)"
    Write-Host "SHA-256 $((Get-FileHash $zip -Algorithm SHA256).Hash)"
}
finally {
    git -C $repo worktree remove --force $work
}
