[CmdletBinding()]
param(
    [Parameter(Mandatory=$true)][string]$ExpectedThumbprint,
    [Parameter(Mandatory=$true)][string]$Setup,
    [Parameter(Mandatory=$true)][string]$InstalledApp
)
$ErrorActionPreference = 'Stop'
[xml]$manifest = Get-Content -LiteralPath (Join-Path $PSScriptRoot '..\LaunchFlow\LaunchFlow.csproj')
$version = [string](@($manifest.Project.PropertyGroup.Version | Where-Object { $_ })[0])
$paths = @((Get-Item -LiteralPath $Setup).FullName, (Get-Item -LiteralPath $InstalledApp).FullName)
if ([IO.Path]::GetFileName($paths[0]) -ne "LaunchFlow-Setup-v$version-x64.exe" -or
    [IO.Path]::GetFileName($paths[1]) -ne 'LaunchFlow.exe') { throw 'Unexpected Setup or application name.' }
& (Join-Path $PSScriptRoot 'Verify-SignedArtifacts.ps1') -ExpectedThumbprint $ExpectedThumbprint -Paths $paths
$files = foreach ($path in $paths) {
    $signature = Get-AuthenticodeSignature -LiteralPath $path
    if ($null -eq $signature.TimeStamperCertificate) { throw 'Missing Authenticode timestamp.' }
    $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($path)
    if ("$($info.FileMajorPart).$($info.FileMinorPart).$($info.FileBuildPart)" -ne $version) {
        throw 'Artifact version does not match the project.'
    }
    [ordered]@{
        Name = [IO.Path]::GetFileName($path)
        Publisher = $signature.SignerCertificate.Thumbprint
        SHA256 = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
    }
}
[ordered]@{Version=$version; CheckedUtc=[DateTime]::UtcNow.ToString('o'); Files=$files} | ConvertTo-Json -Depth 4
