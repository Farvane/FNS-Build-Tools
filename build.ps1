#Requires -Version 5.1
# Builds and packages a release candidate. Runs on Windows PowerShell 5.1 and on PowerShell 7 (pwsh) on Linux:
#   .\build.ps1 -Game2Path 'C:\...\SpaceEngineers2\Game2'
#   pwsh ./build.ps1 -Game2Path ~/.steam/steam/steamapps/common/SpaceEngineers2/Game2
[CmdletBinding()]
param([Parameter(Mandatory = $true)][string]$Game2Path)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$version = '0.14.0'
function Get-RepoPath([string[]]$Parts) { [IO.Path]::Combine([string[]](@($PSScriptRoot) + $Parts)) }
$game = (Resolve-Path -LiteralPath $Game2Path).ProviderPath
& dotnet test (Get-RepoPath 'Tests', 'Tests.csproj') --nologo
if ($LASTEXITCODE -ne 0) { throw 'Unit tests failed.' }
$project = Get-RepoPath 'ClientPlugin', 'FNSBuildTools.csproj'
& dotnet build $project --configuration Release --nologo "-p:Game2Path=$game"
if ($LASTEXITCODE -ne 0) { throw 'Plugin build failed.' }
$output = Get-RepoPath 'artifacts', "v$version"
$null = New-Item -ItemType Directory -Path $output -Force
$dll = Get-RepoPath 'ClientPlugin', 'bin', 'Release', 'net10.0', 'FNSBuildTools.dll'
$packageFiles = @()
foreach ($file in @($dll, (Get-RepoPath 'FNSBuildTools.xml'), (Get-RepoPath 'README.md'), (Get-RepoPath 'LICENSE'), (Get-RepoPath 'THIRD-PARTY-NOTICES.md'))) {
    $destination = Join-Path $output (Split-Path -Leaf $file)
    Copy-Item -LiteralPath $file -Destination $destination -Force
    $packageFiles += $destination
}
# Managed code only, so one package serves Windows, Proton and Linux.
$archive = Join-Path $output "FNSBuildTools-v$version.zip"
Compress-Archive -LiteralPath $packageFiles -DestinationPath $archive -Force
$checksum = (Get-FileHash -LiteralPath $archive -Algorithm SHA256).Hash.ToLowerInvariant()
$utf8 = New-Object Text.UTF8Encoding($false)
[IO.File]::WriteAllText((Join-Path $output 'SHA256SUMS.txt'), "$checksum  $(Split-Path -Leaf $archive)`n", $utf8)
Write-Output "Release candidate: $archive"
Write-Output 'No game/SDK binaries included. Nothing deployed or published.'
