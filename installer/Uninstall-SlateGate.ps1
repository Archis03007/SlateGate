<#
.SYNOPSIS
    Removes SlateGate from every SQL Server Management Studio 21/22 on this PC. Close SSMS first.
    Your settings and snippets in %APPDATA%\SlateGate are kept.
#>
$ErrorActionPreference = 'Stop'
$id = 'SlateGate.4e1b9c63-7a25-4f0d-b8e6-0c3d5a7f2b19'

if (Get-Process -Name Ssms -ErrorAction SilentlyContinue) {
    Write-Host 'SQL Server Management Studio is running. Please close it, then run this again.' -ForegroundColor Yellow
    Read-Host 'Press Enter to exit'
    exit 1
}
$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio\Installer\vswhere.exe'
$installs = @()
if (Test-Path $vswhere) {
    $json = & $vswhere -all -prerelease -products Microsoft.VisualStudio.Product.Ssms -format json | Out-String
    if ($json.Trim()) { $installs = @(ConvertFrom-Json $json) }
}
foreach ($i in $installs) {
    $installer = Join-Path $i.installationPath 'Common7\IDE\VSIXInstaller.exe'
    if (-not (Test-Path $installer)) { continue }
    Write-Host "Removing SlateGate from $($i.displayName) ..."
    $p = Start-Process -FilePath $installer -ArgumentList '/quiet', "/instanceIds:$($i.instanceId)", "/uninstall:$id" -Wait -PassThru
    Write-Host "  Exit code $($p.ExitCode)"
}
Read-Host 'Press Enter to close'
