<#
.SYNOPSIS
    Baut alle Bente24-Komponenten und legt sie paketiert unter .\publish ab.

.DESCRIPTION
    Voraussetzungen (Windows): Visual Studio 2019/2022 (Workload ".NET-Desktopentwicklung")
    oder das .NET SDK (6.0+). Das .NET Framework 4.8 Developer Pack ist nicht zwingend nötig,
    da die Projekte das NuGet-Paket Microsoft.NETFramework.ReferenceAssemblies verwenden.

    Ergebnis:
      publish\Server\              -> Bente24.Server.exe (+ wwwroot)
      publish\Agent\               -> Bente24.Agent.exe  (auch für die Deployment-Freigabe \agent)
      publish\ManagementConsole\   -> Bente24.ManagementConsole.exe
      publish\Bente24-*.zip        -> Zip je Komponente

.EXAMPLE
    .\build.ps1
    .\build.ps1 -Configuration Debug
    .\build.ps1 -DeployShare \\SERVER\Bente24Deploy   # kopiert den Agent zusätzlich nach \\SERVER\Bente24Deploy\agent
#>
param(
    [ValidateSet('Release', 'Debug')]
    [string]$Configuration = 'Release',
    [string]$DeployShare
)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $MyInvocation.MyCommand.Path
$publish = Join-Path $root 'publish'

function Invoke-Build([string]$project, [string]$target) {
    Write-Host "==> $project" -ForegroundColor Cyan
    $out = Join-Path $publish $target
    if (Test-Path $out) { Remove-Item $out -Recurse -Force }
    & dotnet build (Join-Path $root "src\$project\$project.csproj") -c $Configuration -o $out --nologo
    if ($LASTEXITCODE -ne 0) { throw "Build von $project fehlgeschlagen." }
    Get-ChildItem $out -Include *.pdb, *.xml -Recurse | Where-Object { $_.Name -notlike '*.config' } | Remove-Item -Force -ErrorAction SilentlyContinue
    $zip = Join-Path $publish "Bente24-$target.zip"
    if (Test-Path $zip) { Remove-Item $zip -Force }
    Compress-Archive -Path (Join-Path $out '*') -DestinationPath $zip
}

$dotnet = Get-Command dotnet -ErrorAction SilentlyContinue
$sdks = if ($dotnet) { & dotnet --list-sdks 2>$null } else { $null }
if (-not $sdks) {
    Write-Host ""
    Write-Host "Das .NET SDK wurde nicht gefunden." -ForegroundColor Red
    Write-Host "Die Projekte zielen auf .NET Framework 4.8, benötigen zum Bauen aber das .NET SDK (6.0 oder neuer)."
    Write-Host "Installation z.B. per:   winget install Microsoft.DotNet.SDK.8"
    Write-Host "oder: https://dotnet.microsoft.com/download  (danach PowerShell neu öffnen)"
    exit 1
}

New-Item -ItemType Directory -Force -Path $publish | Out-Null
Invoke-Build 'Bente24.Server' 'Server'
Invoke-Build 'Bente24.Agent' 'Agent'
Invoke-Build 'Bente24.ManagementConsole' 'ManagementConsole'

# Agent-Zip zusätzlich im Webportal zum Download anbieten (http://server:8080/downloads/Bente24-Agent.zip)
$downloads = Join-Path $publish 'Server\wwwroot\downloads'
New-Item -ItemType Directory -Force -Path $downloads | Out-Null
Copy-Item (Join-Path $publish 'Bente24-Agent.zip') $downloads -Force

if ($DeployShare) {
    $agentTarget = Join-Path $DeployShare 'agent'
    Write-Host "==> Kopiere Agent nach $agentTarget" -ForegroundColor Cyan
    New-Item -ItemType Directory -Force -Path $agentTarget | Out-Null
    Copy-Item (Join-Path $publish 'Agent\*') $agentTarget -Recurse -Force
}

Write-Host ""
Write-Host "Fertig. Ausgabe: $publish" -ForegroundColor Green
