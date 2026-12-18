<#
.SYNOPSIS
    Installs (or upgrades) SlateGate into every SQL Server Management Studio 21/22 found on this PC.
    Per-user install: no administrator rights needed. Close SSMS before running.
#>
[CmdletBinding()]
param([switch]$Quiet)

$ErrorActionPreference = 'Stop'
$here = Split-Path -Parent $MyInvocation.MyCommand.Path
$vsix = Join-Path $here 'SlateGate.vsix'
if (-not (Test-Path $vsix)) { throw "SlateGate.vsix was not found next to this script ($here)." }

if (Get-Process -Name Ssms -ErrorAction SilentlyContinue) {
    Write-Host 'SQL Server Management Studio is running. Please close it, then run this installer again.' -ForegroundColor Yellow
    if (-not $Quiet) { Read-Host 'Press Enter to exit' }
    exit 1
}

# Find SSMS 21+ installations (they are registered with the Visual Studio installer).
$installs = @()
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
if (Test-Path $vswhere) {
    $json = & $vswhere -all -prerelease -products Microsoft.VisualStudio.Product.Ssms -format json | Out-String
    if ($json.Trim()) { $installs = @(ConvertFrom-Json $json) }
}
if ($installs.Count -eq 0) {
    # Fallback: default install folders.
    foreach ($p in "$env:ProgramFiles\Microsoft SQL Server Management Studio 22\Release", "$env:ProgramFiles\Microsoft SQL Server Management Studio 21\Release") {
        if (Test-Path "$p\Common7\IDE\SSMS.exe") { $installs += [pscustomobject]@{ installationPath = $p; instanceId = $null; displayName = Split-Path (Split-Path $p) -Leaf } }
    }
}
if ($installs.Count -eq 0) { throw 'SQL Server Management Studio 21 or 22 was not found on this PC.' }

$failed = $false
foreach ($i in $installs) {
    $installer = Join-Path $i.installationPath 'Common7\IDE\VSIXInstaller.exe'
    if (-not (Test-Path $installer)) { Write-Warning "VSIXInstaller.exe not found in $($i.installationPath)"; continue }
    Write-Host "Installing SlateGate into $($i.displayName) ..."
    $args = @('/quiet')
    if ($i.instanceId) { $args += "/instanceIds:$($i.instanceId)" }
    $args += "`"$vsix`""
    $p = Start-Process -FilePath $installer -ArgumentList $args -Wait -PassThru
    # 1001 = this exact version is already installed.
    if ($p.ExitCode -eq 0) { Write-Host '  Installed.' -ForegroundColor Green }
    elseif ($p.ExitCode -eq 1001) { Write-Host '  This version is already installed.' -ForegroundColor Green }
    else { Write-Warning "  VSIXInstaller exit code $($p.ExitCode). See the newest dd_VSIXInstaller_*.log in $env:TEMP"; $failed = $true }
}

if (-not $failed) {
    Write-Host ''
    Write-Host 'Done. Start SSMS: the SlateGate menu is under Extensions > SlateGate.' -ForegroundColor Green
}
if (-not $Quiet) { Read-Host 'Press Enter to close' }
if ($failed) { exit 2 }
